using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;
using ICSharpCode.SharpZipLib.Zip;

namespace LazyCat;

public partial class MainWindow
{
    private async Task<bool> UnlockZipAsync(ContentLocation location, CancellationToken token)
    {
        if (location.IsLocal || !FileFormats.IsReadableArchive(location.FilePath) || FileFormats.IsTar(location.FilePath)) return true;
        var zip = FileFormats.IsZip(location.FilePath);
        if (!(zip ? await ZipPasswords.NeedsPasswordAsync(location.FilePath, token)
            : await RarSevenZipContentSource.NeedsPasswordAsync(location.FilePath, token))) return true;
        token.ThrowIfCancellationRequested();
        PausePlayback();
        var input = new TextBox { Name = "ArchivePasswordInput", PasswordChar = '●', Watermark = "密码" };
        var error = new TextBlock { Name = "ArchivePasswordError", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed };
        var accept = new Button { Content = "确定", IsDefault = true };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var dialog = new Window
        {
            Title = "压缩包密码", Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children =
            {
                new TextBlock { Text = $"请输入压缩包密码：\n{Path.GetFileName(location.FilePath)}", TextWrapping = TextWrapping.Wrap },
                input, error,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, accept } }
            } }
        };
        if (OperatingSystem.IsMacOS()) dialog.Classes.Add("mac");
        var unlocked = false;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, windowCancellation.Token);
        var verifying = false;
        accept.Click += async (_, _) =>
        {
            if (verifying) return;
            verifying = true;
            accept.IsEnabled = false; input.IsReadOnly = true;
            error.Text = "正在验证…";
            try
            {
                if (zip) await ZipPasswords.UnlockAsync(location.FilePath, input.Text ?? "", pending.Token);
                else await RarSevenZipContentSource.UnlockAsync(location.FilePath, input.Text ?? "", pending.Token);
                if (!pending.IsCancellationRequested) { unlocked = true; dialog.Close(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is ZipException or System.Security.Cryptography.CryptographicException
                or SharpCompress.Common.SharpCompressException or InvalidDataException)
            { error.Text = ContentDisplayIssues.PasswordReason(location, ex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { error.Text = ContentDisplayIssues.Reason(location, ex); }
            finally
            {
                verifying = false; accept.IsEnabled = true; input.IsReadOnly = false;
                if (!pending.IsCancellationRequested && !unlocked) { input.Focus(); input.SelectAll(); }
            }
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); } };
        dialog.Opened += (_, _) => input.Focus();
        dialog.Closed += (_, _) => { input.Text = ""; pending.Cancel(); };
        using var cancellation = pending.Token.Register(() => Dispatcher.UIThread.Post(() => dialog.Close()));
        fileOperationDialogOpen = true;
        try { await dialog.ShowDialog(this); }
        finally { fileOperationDialogOpen = false; }
        return unlocked && !token.IsCancellationRequested && !windowCancellation.IsCancellationRequested;
    }
}
