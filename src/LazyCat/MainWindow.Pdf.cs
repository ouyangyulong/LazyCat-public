using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private async Task<OfficeDocumentPages?> OpenPdfWithPasswordAsync(ContentLocation location, CancellationToken token, Window? owner = null)
    {
        using var opening = new OfficeDocumentPages.PdfOpening(location.FilePath);
        try { return await opening.OpenAsync(null, token); }
        catch (PdfPasswordException) { }
        token.ThrowIfCancellationRequested();
        var input = new TextBox { Name = "PdfPasswordInput", PasswordChar = '●', Watermark = "密码" };
        var error = new TextBlock { Name = "PdfPasswordError", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed };
        var accept = new Button { Content = "确定", IsDefault = true };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window
        {
            Title = "PDF 密码", Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children =
            {
                new TextBlock { Text = $"请输入 PDF 密码：\n{Path.GetFileName(location.FilePath)}", TextWrapping = TextWrapping.Wrap },
                input, error,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, accept } }
            } }
        };
        if (OperatingSystem.IsMacOS()) dialog.Classes.Add("mac");
        OfficeDocumentPages? result = null;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, windowCancellation.Token);
        Task? verification = null;
        async Task Verify()
        {
            accept.IsEnabled = false; input.IsReadOnly = true; error.Text = "正在验证…";
            try
            {
                var pages = await opening.OpenAsync(input.Text ?? "", pending.Token);
                if (pending.IsCancellationRequested) { pages.Dispose(); return; }
                result = pages; dialog.Close();
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch (PdfPasswordException) { error.Text = "密码不正确，请重试。"; }
            catch (Exception ex) { error.Text = ex.Message; }
            finally
            {
                accept.IsEnabled = true; input.IsReadOnly = false;
                if (!pending.IsCancellationRequested) { input.Focus(); input.SelectAll(); }
            }
        }
        accept.Click += (_, _) => { if (verification is null || verification.IsCompleted) verification = Verify(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); } };
        dialog.Opened += (_, _) => input.Focus();
        dialog.Closed += (_, _) => { input.Text = ""; pending.Cancel(); };
        using var registration = pending.Token.Register(() => Dispatcher.UIThread.Post(() => dialog.Close()));
        fileOperationDialogOpen = true;
        try
        {
            await dialog.ShowDialog(owner ?? this);
            if (verification is not null) await verification;
            if (token.IsCancellationRequested || windowCancellation.IsCancellationRequested)
            { result?.Dispose(); token.ThrowIfCancellationRequested(); return null; }
            return result;
        }
        finally { fileOperationDialogOpen = false; }
    }
}
