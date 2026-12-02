using Avalonia.Controls;
using Avalonia.Platform;
using LazyCat.Core;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace LazyCat.Services;

public static class ReadingWebViewEnvironment
{
    // The SDK exposes the native ICoreWebView2 pointer. Its base ABI is stable;
    // the internal generated COM wrappers are not part of Avalonia's public API.
    // Invoke this from NavigationStarted so settings apply to that navigation.
    public static unsafe void DisableNativeZoom(NativeWebView web)
    {
        if(OperatingSystem.IsMacOS())
        {
            if(web.TryGetPlatformHandle() is not IAppleWKWebViewPlatformHandle apple||apple.WKWebView==IntPtr.Zero)
                throw new IOException("Mac EPUB 原生阅读引擎尚未就绪。");
            // WKWebView magnification is independent of DOM zoom prevention.
            // Keep foreground, companion and measurement views at the same scale.
            MacNative.SetFlag(apple.WKWebView,MacNative.Sel("setAllowsMagnification:"),0);
            MacNative.SetScale(apple.WKWebView,MacNative.Sel("setMagnification:"),1);
            return;
        }
        if(!OperatingSystem.IsWindows())return;
        if(web.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle handle||handle.CoreWebView2==IntPtr.Zero)
            throw new IOException("Windows EPUB 原生阅读引擎尚未就绪。");
        var core=handle.CoreWebView2;
        var methods=*(IntPtr**)core;
        IntPtr settings=IntPtr.Zero;
        // ICoreWebView2::get_Settings, after IUnknown's three entries.
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,IntPtr*,int>)methods[3])(core,&settings));
        try
        {
            var entries=*(IntPtr**)settings;
            // ICoreWebView2Settings::put_IsZoomControlEnabled (BOOL false).
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,int,int>)entries[18])(settings,0));
            var enabled=1;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,int*,int>)entries[17])(settings,&enabled));
            if(enabled!=0)throw new IOException("Windows EPUB 原生缩放未能禁用。");
        }
        finally{if(settings!=IntPtr.Zero)Marshal.Release(settings);}
    }

    public static unsafe bool FocusReading(NativeWebView web)
    {
        web.Focus();
        // A managed control can still be marked focused after its native child
        // was hidden. Reassert native focus even when managed Focus is a no-op.
        if(OperatingSystem.IsMacOS()&&web.TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle apple)
        {
            var window=MacNative.Send(apple.WKWebView,MacNative.Sel("window"));
            return window!=IntPtr.Zero&&MacNative.MakeFirstResponder(window,MacNative.Sel("makeFirstResponder:"),apple.WKWebView)!=0;
        }
        if(OperatingSystem.IsWindows()&&web.TryGetPlatformHandle() is IWindowsWebView2PlatformHandle windows
            &&windows.CoreWebView2Controller!=IntPtr.Zero)
        {
            var controller=windows.CoreWebView2Controller;var methods=*(IntPtr**)controller;
            // ICoreWebView2Controller::MoveFocus(PROGRAMMATIC=0).
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,int,int>)methods[12])(controller,0));
            return true;
        }
        return web.IsFocused;
    }

    private static class MacNative
    {
        private const string ObjC="/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC,EntryPoint="sel_registerName")]public static extern IntPtr Sel(string name);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern IntPtr Send(IntPtr target,IntPtr selector);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern byte MakeFirstResponder(IntPtr target,IntPtr selector,IntPtr responder);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void SetFlag(IntPtr target,IntPtr selector,byte value);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void SetScale(IntPtr target,IntPtr selector,double value);
    }

    public static void HideMeasurementWindow(Window window)
    {
        if(!OperatingSystem.IsWindows())return;
        var handle=window.TryGetPlatformHandle()?.Handle??IntPtr.Zero;
        if(handle==IntPtr.Zero)throw new IOException("无法隐藏 EPUB 计页窗口。");
        var cloak=1;
        Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(handle,13,ref cloak,sizeof(int)));
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);

    // WKWebView returns the SDK string directly (including literal "null"); WebView2 returns its JSON encoding.
    // Decode exactly one outer layer, leaving JSON.stringify payloads intact.
    public static async Task<string?> InvokeReadingScript(this NativeWebView web, string script,
        CancellationToken token = default, TimeSpan? timeout = null)
    {
        token.ThrowIfCancellationRequested();
        var result = await web.InvokeScript(script).WaitAsync(timeout ?? TimeSpan.FromSeconds(15), token);
        if (!OperatingSystem.IsWindows() || result is null) return result;
        using var value = JsonDocument.Parse(result);
        return value.RootElement.ValueKind switch
        {
            JsonValueKind.String => value.RootElement.GetString(),
            JsonValueKind.Null => null,
            _ => result
        };
    }

    public static void Configure(object? sender, WebViewEnvironmentRequestedEventArgs args)
    {
        if (args is AppleWKWebViewEnvironmentRequestedEventArgs apple)
            apple.NonPersistentDataStore = true;
        else if (args is WindowsWebView2EnvironmentRequestedEventArgs windows)
        {
            if (ProjectStorage.PortableCacheDirectory is { } cache)
            {
                windows.BrowserExecutableFolder = WindowsPortableWebView2.RuntimeDirectory;
                windows.UserDataFolder = Path.Combine(cache, "webview2");
            }
            else
            {
                // An installed app's executable directory can be read-only.
                windows.UserDataFolder = Path.Combine(ProjectStorage.LocalDirectory, "WebView2");
            }
            windows.IsInPrivateModeEnabled = true;
        }
    }
}
