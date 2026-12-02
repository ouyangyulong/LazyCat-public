using Avalonia;
using Avalonia.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private sealed class TurnFrameHost : IDisposable
    {
        private readonly ResourceLease<Window> host;
        private Uri? expected;
        private TaskCompletionSource<bool>? loaded;

        public NativeWebView Web => (NativeWebView)host.Value.Content!;
        public double Scale => host.Value.RenderScaling;

        public TurnFrameHost(Size size)
        {
            host = ResourceLease<Window>.Create(() => new Window
            {
                Name = "EpubTurnFrameWindow", Content = new NativeWebView(), Width = size.Width, Height = size.Height,
                MinWidth = 0, MinHeight = 0, SystemDecorations = SystemDecorations.None, ShowInTaskbar = false,
                ShowActivated = false, Position = new PixelPoint(-20000, -20000)
            }, window => window.Close(), "epub-prefetch-native-estimate", 64L << 20);
            try
            {
                Web.EnvironmentRequested += ReadingWebViewEnvironment.Configure;
                Web.NavigationStarted += (_, e) =>
                {
                    if (e.Request?.ToString() == "about:blank") return;
                    if (e.Request?.AbsoluteUri != expected?.AbsoluteUri) { e.Cancel = true; return; }
                    ReadingWebViewEnvironment.DisableNativeZoom(Web);
                };
                Web.NavigationCompleted += (_, e) =>
                { if (e.Request?.AbsoluteUri == expected?.AbsoluteUri) loaded?.TrySetResult(e.IsSuccess); };
                Web.NewWindowRequested += (_, e) => e.Handled = true;
                host.Value.Show();
                ReadingWebViewEnvironment.HideMeasurementWindow(host.Value);
            }
            catch { host.Dispose(); throw; }
        }

        public Task<bool> NavigateAsync(Uri uri, Size size, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Web.Width = host.Value.Width = size.Width;
            Web.Height = host.Value.Height = size.Height;
            host.Value.UpdateLayout();
            loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            expected = uri;
            Web.Navigate(uri);
            return loaded.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
        }

        public void Dispose() => host.Dispose();
    }
}
