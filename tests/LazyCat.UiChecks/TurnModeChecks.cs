using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class HeldTurnDecoder : IPageDecoder
    {
        private readonly ImagePageDecoder inner = new(new ContentSources(new LocalContentSource(), new ZipContentSource()));
        public TaskCompletionSource? Release;
        public int Started;
        public async Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token)
        {
            Interlocked.Increment(ref Started);
            if (Release is { } release) await release.Task.WaitAsync(token);
            return await inner.DecodeAsync(location, token);
        }
    }

    private static void CheckTurnModeMatrix(string fixture, bool checkSorting = true)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "turn-mode-matrix")).FullName;
        var images = Directory.CreateDirectory(Path.Combine(area, "images")).FullName;
        for (var i = 0; i < 9; i++)
        {
            using var pixels = new SkiaSharp.SKBitmap(80 + i * 4, 160 + i * 3);
            pixels.Erase(new SkiaSharp.SKColor((byte)(20 + i * 20), 80, 160));
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var file = File.Create(Path.Combine(images, $"{i}.png")); data.SaveTo(file);
        }
        var archive = Path.Combine(area, "pages.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
            for (var i = 0; i < 9; i++) zip.CreateEntryFromFile(Path.Combine(images, $"{i}.png"), $"{i}.png");

        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (var zipped in new[] { false, true })
        foreach (var paired in new[] { false, true })
        foreach (var rtl in new[] { false, true })
        foreach (var delayed in new[] { false, true })
        {
            var id = $"{(zipped ? "ZIP" : "folder")}-{(paired ? "double" : "single")}-{(rtl ? "RTL" : "LTR")}-{(delayed ? "slow" : "cached")}";
            var settings = Directory.CreateDirectory(Path.Combine(area, id)).FullName;
            var held = delayed ? new HeldTurnDecoder() : null;
            var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")),
                sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")),
                thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumb.json")),
                themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")),
                playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "playback.json")), pageDecoder: held)
                { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
            window.Show();
            try
            {
                var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
                var cache = (ReadingPageCache?)typeof(MainWindow).GetField("pageCache", flags)!.GetValue(window);
                var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
                var first = window.FindControl<Image>("PageImage")!;
                var second = window.FindControl<Image>("SecondPageImage")!;
                var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
                bool Ready() => !effect.IsVisible && !loading.IsVisible && first.Source is not null
                    && window.FindControl<TextBlock>("StatusText")!.Text == "阅读中";
                void Menu(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                void Key(int direction)
                {
                    var oldFirst = first.Source; var oldSecond = second.Source;
                    window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs
                        { RoutedEvent = InputElement.KeyDownEvent, Key = direction > 0 != rtl ? Avalonia.Input.Key.Right : Avalonia.Input.Key.Left });
                    if (effect.IsVisible || loading.IsVisible)
                        Check(window.FindControl<TextBlock>("PageNumberText")!.Text == (session.SpreadStart == session.SpreadEnd
                            ? $"页码：{session.Index + 1} / 9" : $"页码：{session.SpreadStart + 1}–{session.SpreadEnd + 1} / 9")
                            && window.FindControl<TextBox>("PageJumpInput")!.Text == (session.Index + 1).ToString()
                            && ReferenceEquals(first.Source, oldFirst) && ReferenceEquals(second.Source, oldSecond),
                            $"{id}: every navigation input immediately updates the target page number while image decoding is pending");
                }
                void Start(int page)
                {
                    if (held is not null) held.Release = null;
                    session.MoveTo(page); typeof(MainWindow).GetMethod("ShowPage", flags)!.Invoke(window, null);
                    WaitUntil(Ready); Layout(window);
                    WaitUntil(Ready);
                    if (cache is not null)
                    {
                        var sizeMethod = typeof(MainWindow).GetMethod("GetPageDecodeSize", flags)!;
                        WaitUntil(() => Equals(typeof(MainWindow).GetField("requestedPageSize", flags)!.GetValue(window), sizeMethod.Invoke(window, null)) && Ready());
                        cache.PauseNavigationReads();
                        var size = (PageDecodeSize)sizeMethod.Invoke(window, null)!;
                        var step = paired ? 2 : 1;
                        var pages = page == 0 ? session.Pages.Take(step * 3) : session.Pages.Skip(Math.Max(0, page - step * 2));
                        foreach (var item in pages) { var read = cache.ReadAsync(item.Location, size, CancellationToken.None); Pump(read); read.Result.Dispose(); }
                    }
                }
                int Pixel(Image image)
                {
                    using var data = new MemoryStream(); ((Bitmap)image.Source!).Save(data); data.Position = 0;
                    using var bitmap = SkiaSharp.SKBitmap.Decode(data); return bitmap.GetPixel(0, 0).Red;
                }
                void Verify(int page, string label)
                {
                    WaitUntil(Ready);
                    var start = session.Group.Start;
                    var hasPartner = paired && session.Group.Count == 2;
                    int Colour(int index) => 20 + int.Parse(Path.GetFileNameWithoutExtension(session.Pages[index].Name)) * 20;
                    Check(session.Index == page && session.SpreadStart == start && Pixel(first) == Colour(start)
                        && window.FindControl<TextBlock>("PageNumberText")!.Text == (hasPartner ? $"页码：{start + 1}–{start + 2} / 9" : $"页码：{page + 1} / 9")
                        && window.FindControl<TextBox>("PageJumpInput")!.Text == (page + 1).ToString()
                        && second.IsVisible == hasPartner && (!hasPartner || Pixel(second) == Colour(start + 1))
                        && Grid.GetColumn(first) == (rtl && paired ? 1 : 0) && (!hasPartner || Grid.GetColumn(second) == (rtl ? 0 : 1))
                        && effect.CurrentLeft.Image is null && effect.CurrentRight is null && effect.IncomingLeft is null && effect.IncomingRight is null,
                        $"{id}: {label} displays the exact complete group in reading order and clears animation images");
                }

                Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window,
                    new object[] { zipped ? archive : Path.Combine(images, "0.png") })!);
                WaitUntil(Ready);
                // The timing matrix exercises already established groups; unknown
                // dimensions and queued classification are covered by MixedPageChecks.
                if (paired)
                    for (var page = 0; page < session.Pages.Count; page += 2)
                        Pump(session.MixedLayout!.ResolveAsync(page, 1, (_, _) => Task.FromResult(ReadingPageKind.Portrait), CancellationToken.None));
                if (paired) { Menu("PageLayoutMenu"); WaitUntil(Ready); }
                if (rtl) { Menu("ReadingDirectionMenu"); WaitUntil(Ready); }
                var step = paired ? 2 : 1;
                foreach (var direction in new[] { 1, -1 })
                {
                    var initial = direction > 0 ? 0 : 8;
                    if (!delayed)
                    {
                        foreach (var interval in new[] { 180, 260, 330, 390, 500 })
                        {
                            Start(initial); Key(direction); Pump(Task.Delay(interval));
                            var previous = effect.Progress; var active = effect.IsVisible;
                            Key(direction);
                            Check(session.Index == initial + direction * step * 2 && effect.TurnsLeft == (direction > 0 != rtl)
                                && effect.UseCurrentImageForPreview == !active && effect.Progress < 0.02,
                                $"{id}: {(direction > 0 ? "forward" : "backward")} {interval} ms input uses completion state, not its time interval, to choose ordinary or rapid turning");
                            Verify(initial + direction * step * 2, $"{interval} ms two-key sequence");
                        }
                        foreach (var interval in new[] { 180, 360 })
                        {
                            Start(initial); Key(direction); Pump(Task.Delay(interval)); Key(-direction);
                            Check(session.Index == initial && effect.TurnsLeft == (direction < 0 != rtl) && effect.Progress < 0.02,
                                $"{id}: reversing at {interval} ms cancels the old direction and starts the opposite turn cleanly (page={session.Index}, phase={effect.Progress:F3})");
                            Verify(initial, $"{interval} ms reversal");
                        }
                    }
                    else
                    {
                        Start(initial);
                        held!.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        Key(direction); Pump(Task.Delay(80));
                        Check(effect.Progress > 0 && effect.Progress < 1 && !effect.ContentReady && !loading.IsVisible,
                            $"{id}: animation starts before the held decoder completes and defers the loading hint");
                        var oldFirst = first.Source; var oldSecond = second.Source;
                        Key(direction); Pump(Task.Delay(350));
                        WaitUntil(() => effect.Progress >= 1);
                        Check(effect.IsVisible && !effect.ContentReady && !effect.UseCurrentImageForPreview && loading.IsVisible
                            && ReferenceEquals(first.Source, oldFirst) && ReferenceEquals(second.Source, oldSecond),
                            $"{id}: {(direction > 0 ? "forward" : "backward")} unfinished animation joins rapid input and preserves ownership of the old complete group");
                        held.Release.SetResult(); Verify(initial + direction * step * 2, "slow two-key sequence");

                        Start(initial); held.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        var reads = held.Started;
                        Key(direction); Pump(Task.Delay(500));
                        Layout(window);
                        var hint = loading.TranslatePoint(new Point(loading.Bounds.Width / 2, loading.Bounds.Height / 2), effect)!.Value;
                        var board = effect.CurrentLeft.Bounds;
                        if (effect.CurrentRight is { } partner) board = board.Union(partner.Bounds);
                        using (var render = new RenderTargetBitmap(new PixelSize((int)effect.Bounds.Width, (int)effect.Bounds.Height)))
                        {
                            render.Render(effect);
                            using var bytes = new MemoryStream(); render.Save(bytes); bytes.Position = 0;
                            using var pixels = SkiaSharp.SKBitmap.Decode(bytes);
                            var white = pixels.GetPixel((int)effect.CurrentLeft.Bounds.Center.X,
                                (int)(effect.CurrentLeft.Bounds.Top + effect.CurrentLeft.Bounds.Height * 0.25));
                            Check(white == SkiaSharp.SKColors.White, $"{id}: completed slow animation renders white paper over the old image");
                        }
                        if (direction > 0)
                        {
                            var reader = window.FindControl<Grid>("ReaderArea")!;
                            using var preview = new RenderTargetBitmap(new PixelSize((int)reader.Bounds.Width, (int)reader.Bounds.Height));
                            preview.Render(reader); preview.Save(Path.Combine(area, id + "-waiting.png"));
                        }
                        Check(held.Started == reads + 1 && effect.UseCurrentImageForPreview && !effect.ContentReady && effect.Progress == 1 && loading.IsVisible
                            && Math.Abs(hint.X - board.Center.X) < 2 && Math.Abs(hint.Y + loading.Bounds.Height / 2 - (board.Bottom - 16)) < 2,
                            $"{id}: a slow read finishes its animation and shows white paper with a hint 16 pixels inside its bottom edge");
                        Key(direction);
                        Check(!effect.UseCurrentImageForPreview && session.Index == initial + direction * step * 2 && effect.Progress < 0.02,
                            $"{id}: a same-direction key on the waiting sheet advances exactly one target and immediately starts another animation");
                        Pump(Task.Delay(350)); held.Release.SetResult();
                        Verify(initial + direction * step * 2, "long-delay slow input uses its final requested target");
                    }
                }
                if (paired)
                {
                    Start(4); Key(1); WaitUntil(Ready); Key(1); Verify(8, "unpaired final page");
                    var last = first.Source; Key(1); Pump(Task.Delay(40));
                    Check(session.Index == 8 && Ready() && ReferenceEquals(last, first.Source), $"{id}: final boundary ignores an extra forward key without starting an empty turn");
                    Key(-1); Verify(6, "return from unpaired page to a complete pair");
                }
                Start(0); var cover = first.Source; Key(-1); Pump(Task.Delay(40));
                Check(session.Index == 0 && Ready() && ReferenceEquals(cover, first.Source), $"{id}: first boundary ignores a backward key without changing the picture");

                if (!checkSorting) continue;
                void Sort(string order) => window.FindControl<MenuItem>("SortMenu")!.Items.OfType<MenuItem>()
                    .Single(item => item.Header as string == order).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Start(0); Sort("降序"); WaitUntil(() => session.Index == 8 && Ready());
                Verify(8, "descending sort remaps the same file and resolves its current group");
                if (paired) { Key(-1); Verify(6, "turning after descending sort uses the newly ordered pair"); }
                var sortedPage = int.Parse(Path.GetFileNameWithoutExtension(session.Current!.Name));
                Sort("升序"); WaitUntil(() => session.Pages[0].Name == "0.png" && Ready());
                Verify(sortedPage, "ascending sort restores the correct page number with its image");
                if (held is not null)
                {
                    Start(0); held.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var displayed = first.Source;
                    Key(1); Sort("降序");
                    WaitUntil(() => session.Pages[0].Name == "8.png" && loading.IsVisible);
                    Check(ReferenceEquals(first.Source, displayed) && window.FindControl<TextBlock>("PageNumberText")!.Text ==
                        (session.SpreadStart == session.SpreadEnd ? $"页码：{session.Index + 1} / 9"
                            : $"页码：{session.SpreadStart + 1}–{session.SpreadEnd + 1} / 9"),
                        $"{id}: sorting a pending target retains the old picture while the page number reflects its remapped target");
                    held.Release.SetResult(); Verify(8 - step, "sorting during a pending decode rejects the old sequence and publishes its new group");
                }
            }
            finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        }
    }
}
