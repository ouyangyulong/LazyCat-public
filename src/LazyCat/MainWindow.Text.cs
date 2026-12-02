using Avalonia;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat.Services;
using LazyCat.Controls;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private readonly LazyCat.Core.TextAppearanceSettingsStore textAppearanceSettings;
    private readonly TextEncodingSettingsStore textEncodingSettings;
    private readonly LatestOperationScope textAppearanceSaves = new();
    private LazyCat.Core.TextAppearanceSettings? pendingTextAppearance;
    private async void SaveTextAppearance(LazyCat.Core.TextAppearanceSettings value)
    {
        var operation=textAppearanceSaves.Begin();
        var token=operation.Token;pendingTextAppearance=value;
        try
        {
            await Task.Delay(200,token);await textAppearanceSettings.SaveAsync(value,token);
            if(textAppearanceSaves.CanPublish(operation))pendingTextAppearance=null;
        }
        catch(OperationCanceledException){}
        catch(Exception error)
        {System.Diagnostics.Trace.WriteLine(error);if(textAppearanceSaves.CanPublish(operation))StatusText.Text="文字设置已应用，但暂未保存到本机。";}
        finally{textAppearanceSaves.Complete(operation);}
    }

    private void ApplyReadingPageLayout(TextAppearanceSettings layout)
    {
        TextView.SetAppearance(TextView.Surface.Appearance.WithPageLayout(layout));
        if (IsEpub) EpubView.SetAppearance(EpubView.Appearance.WithPageLayout(layout));
    }

    private void TextAppearanceClick(object? sender, RoutedEventArgs e)
    {
        if ((!IsText && !IsEpub) || !ReaderInteraction.CanChangeLayout) return;
        SidebarSettingsClick(sender, e);
        if (sidebarSettingsWindow?.Content is ScrollViewer { Content: PreviewSettingsPanel panel }) panel.SelectTypography();
    }

    private void InitializeTextReader()
    {
        TextView.SetAppearance(textAppearanceSettings.Load());
        TextView.AppearanceChanged+=SaveTextAppearance;
        EpubView.AppearanceChanged+=settings=>TextView.SetAppearance(TextView.Surface.Appearance with
            {Background=settings.Background,DarkBackground=settings.DarkBackground});
        EpubView.ReadPagePreferences = document =>
            EpubPageSettings(document).Resolve(readingPreferences, TextView.Surface.Appearance.Vertical);
        TextView.Surface.EnablePageNumbers();
        Closed+=(_,_)=>
        {
            readerFocusWork.Cancel();textAppearanceSaves.Cancel();
            if(pendingTextAppearance is not { } pending)return;
            try{textAppearanceSettings.SaveAsync(pending).GetAwaiter().GetResult();}
            catch(Exception error){System.Diagnostics.Trace.WriteLine("TXT preferences: "+error);}
        };
        EpubView.FocusRestoreAllowed=()=>pagePress is null;
        EpubView.KeyboardInputAllowed=()=>IsEpub&&sidebarSettingsWindow is null&&!PlaybackMenuOpen
            &&!fileOperationBusy&&!fileOperationDialogOpen;
        EpubView.HostCommand += async command =>
        {
            if (IsEpub) await RunWebReaderHostCommandAsync(command);
        };
        EpubView.HostPointer+=(phase,point,button)=>
        {
            if(IsEpub)HandleNativeReadingPointer(phase,EpubView.TranslatePoint(point,ReaderArea)??point,button);
        };
        EpubView.ViewChanged += () => { if (IsEpub) {RefreshContentsPageNumbers();RefreshCurrentEpubChapter();UpdateMenuState();} };
        EpubView.TurnTargetChanged += UpdateEpubPageNumbers;
        EpubView.Notice += message => { if (IsEpub) StatusText.Text = message; };
        TextView.ViewChanged += () => { if (IsText) { UpdateMenuState(); } };
        TextView.Notice += message => { if (IsText) StatusText.Text = message; };
    }
    private async Task RunWebReaderHostCommandAsync(string command)
    {
        switch (command)
        {
            case "find-next": await FindInWebReaderAsync(false); break;
            case "find-previous": await FindInWebReaderAsync(true); break;
            case "find-close" when webFindPopup.IsOpen: CloseWebFind(); break;
            case "selection-close" when ReaderTextSelectionActive: await ToggleReaderTextSelectionAsync(null); break;
            case "exit": await ReturnFromReading(); break;
            case "parent": await HandleBackspaceAsync(); break;
            case "open-file": await PickFile(); break;
            case "open-folder": await PickFolder(); break;
            case "refresh": await RefreshCurrentDirectory(); break;
            case "fullscreen": FullscreenClick(null, new()); break;
            case "appearance": TextAppearanceClick(null, new()); break;
            case "reader-space" when !PlaybackMenuOpen:
                if (SupportsPageLayout) await TogglePageLayoutAsync();
                else if (IsEpub && EpubView.Scrolls) EpubView.ScrollBy(EpubView.ScrollViewportLength * .85);
                else if (IsEpub) await EpubView.TurnAsync(1);
                break;
        }
    }
    private void UpdateTextMenuState()
    {
        UpdateTextBookmarks();
        ReadingFooter.IsVisible = PageNavigationControls.IsVisible = true;
        PreviousPageMenu.IsEnabled = FirstPageButton.IsEnabled = TextView.Surface.CanTurnPrevious;
        NextPageMenu.IsEnabled = LastPageButton.IsEnabled = TextView.Surface.CanTurnNext;
        FirstPageButton.Content = TextView.Continuous ? "开头" : "首页";
        LastPageButton.Content = TextView.Continuous ? "结尾" : "尾页";
        var shown=TextView.DisplayPageNumbers;var total=shown.Total;var current=shown.First;var last=shown.Last;
        PageJumpInput.IsVisible = PageJumpButton.IsVisible = !TextView.Continuous;
        if (TextView.Continuous) PageJumpError.IsVisible = false;
        PageJumpButton.IsEnabled = PageJumpInput.IsEnabled = total is >0;
        PageNumberText.MinWidth=120;
        PageNumberText.Text=TextView.Continuous ? $"进度：{TextView.Percent:0.0}%" : shown.Footer(TextView.Surface.PageCountProgress,TextView.Surface.PageCountError);
        if(!PageJumpInput.IsFocused)PageJumpInput.Text=current?.ToString(CultureInfo.CurrentCulture)??"";
        ApplyReaderCapabilities(TextSession);
        PreviousFolderMenu.IsEnabled = NextFolderMenu.IsEnabled = false;
        UpdateReaderMinimumSize();UpdateReaderInteraction();
    }
    private async void JumpTextPage()
    {
        if(TextView.Surface.TotalPages is not { } total)return;
        if(!int.TryParse(PageJumpInput.Text,NumberStyles.Integer,CultureInfo.CurrentCulture,out var page)||page<1||page>total)
        {
            PageJumpError.Text=$"请输入 1—{total} 之间的整数。";PageJumpError.IsVisible=true;PageJumpInput.Focus();PageJumpInput.SelectAll();return;
        }
        PageJumpError.IsVisible=false;await RunReaderCommandAsync(()=>TextView.JumpToPageAsync(page));
    }
    private int textEncodingRequest;
    private void TextFindClick(object? sender, RoutedEventArgs e) { if (IsText) TextView.ShowFind(); }
    private async Task ChangeTextEncoding(string choice)
    {
        if(!ReaderInteraction.CanNavigate)return;
        await ReopenTextEncodingAsync(choice);
    }
    private async Task<bool> ReopenTextEncodingAsync(string choice, bool fromSettings = false)
    {
        if (fromSettings ? !ReaderInteraction.CanAdjustAppearance : !ReaderInteraction.CanNavigate) return false;
        if (officeOriginal is not { } original || !IsText || officeCancellation is null) return false;
        var percent = TextView.Percent; var zoom = TextView.Zoom; var version = ++textEncodingRequest;
        var token = officeCancellation.Token;
        try
        {
            var document = await TextDocument.OpenAsync(original.FilePath, choice, token);
            if (token.IsCancellationRequested || version != textEncodingRequest || !IsText || officeOriginal != original) { document.Dispose(); return false; }
            await TextView.OpenAsync(document, reading.DoublePage, percent, token);
            if (token.IsCancellationRequested || version != textEncodingRequest || !IsText || officeOriginal != original) return false;
            TextView.SetZoom(zoom); await TextView.WaitForLayoutAsync(token); UpdateMenuState();
            return true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested && version == textEncodingRequest) StatusText.Text = "无法切换编码：" + error.Message; }
        finally
        {
            if (fromSettings && version == textEncodingRequest && IsText && sidebarSettingsWindow is { IsVisible: true }) TextView.BeginAppearanceEdit();
        }
        return false;
    }
    private bool HandleTextKey(KeyEventArgs e)
    {
        if (!IsText) return false;
        if (e.Key == Key.Escape && TextView.FindVisible)
        { TextView.HideFind(); e.Handled = true; return true; }
        if (ReferenceEquals(e.Source, TextView.Surface) && TextView.TryHandleFindKey(e)) return true;
        var command = (e.KeyModifiers & (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) != 0;
        if (command && e.Key is Key.O or Key.D) return false;
        if (command && ReferenceEquals(e.Source, TextView.Surface) && (TextView.FindVisible || TextView.Surface.TextSelectionActive))
        {
            if (e.Key == Key.C && TextView.Surface.TryCopyFindSelection() || e.Key == Key.V)
            { e.Handled = true; return true; }
        }
        if (TextView.IsFindSource(e.Source) || e.Source is TextBox && !ReferenceEquals(e.Source, PageJumpInput) && !ReferenceEquals(e.Source, ZoomPercentInput))
            return e.Key is not (Key.F5 or Key.F11);
        if (e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return false;
        switch (e.Key)
        {
            case Key.Up: TextView.Scroll(-TextView.Surface.FontSize * 1.6); break;
            case Key.Down: TextView.Scroll(TextView.Surface.FontSize * 1.6); break;
            case Key.PageUp: TextView.Scroll(-TextView.ScrollViewportLength * .85); break;
            case Key.PageDown: TextView.Scroll(TextView.ScrollViewportLength * .85); break;
            case Key.Home: _ = TextView.JumpAsync(0); break;
            case Key.End: _ = TextView.JumpAsync(100); break;
            case Key.Left: case Key.Right:
                _=TextView.TurnPhysicalAsync(e.Key==Key.Left?-1:1);
                break;
            default: return false;
        }
        e.Handled = true; return true;
    }
}
