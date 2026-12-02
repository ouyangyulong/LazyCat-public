using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Input;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed class MarkdownReaderView : Panel
{
    private readonly Border paper = new()
    {
        Name = "MarkdownPaper",
        BorderThickness = new Thickness(1),
        ClipToBounds = true
    };
    private readonly ReadingScrollBar scrollBar = new()
    {
        Name = "MarkdownScrollBar",
        Visibility = ScrollBarVisibility.Auto,
        ViewportSize = 0,
        Maximum = 0,
        SmallChange = 48
    };
    private readonly LatestWorkQueue scrolling = new();
    private ResourceLease<NativeWebView>? engine;
    private ResourceLease<MarkdownDocument>? document;
    private ReadingWebServer? server;
    private bool wide;

    internal IReadOnlyList<ReadingNavigationNode<ReadingDestination>>? Contents { get; private set; }
    internal event Action<string>? HostCommand;
    internal event Action<ReadingPointerPhase, Point, MouseButton>? HostPointer;
    internal object? FindIdentity => document?.Value;
    internal bool CanFindText => engine is not null && Contents is not null;


    public MarkdownReaderView()
    {
        paper.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LazyCatSeparatorBrush"));
        Children.Add(paper);
        Children.Add(scrollBar);
        AutomationProperties.SetName(scrollBar, "Markdown 纵向滚动");
        scrollBar.NavigationRequested += value => _ = ScrollFromBarAsync(value);
        ActualThemeVariantChanged += async (_, _) =>
        {
            if (Contents is null || engine is not { } current) return;
            try { await ApplyThemeAsync(current.Value, default); }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Markdown theme: " + error.Message); }
        };
    }

    internal void SetWide(bool value)
    {
        if (wide == value) return;
        wide = value;
        InvalidateArrange();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Reserve the reader-edge column even while a short document hides the track.
        var scrollWidth = Math.Min(finalSize.Width, scrollBar.ReservedWidth);
        var contentWidth = finalSize.Width - scrollWidth;
        var geometry = new ReadingViewportGeometry(contentWidth, finalSize.Height)
            .Inset(16, 16)
            .FitPaper(new(210, 297), wide, ReadingScrollWindow.PaperGap, snap: true);
        var width = Math.Min(geometry.Width, contentWidth);
        var height = Math.Min(geometry.Height, finalSize.Height);
        var boundary = new Rect((contentWidth - width) / 2, (finalSize.Height - height) / 2, width, height);
        paper.Arrange(boundary);
        scrollBar.Arrange(new Rect(contentWidth, 0, scrollWidth, finalSize.Height));
        return finalSize;
    }

    internal async Task OpenAsync(ResourceLease<MarkdownDocument> prepared, CancellationToken token)
    {
        Clear();
        document = prepared;
        try
        {
            var source = prepared.Value;
            var origin = new ReadingWebServer((uri, stream, target, requestToken) => RespondAsync(source, uri, stream, target, requestToken),
                ContentWorkPriority.Reading);
            server = origin;
            var address = new Uri(origin.Origin, "document");
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var viewLease = ResourceLease<NativeWebView>.Create(() => new() { Name = "MarkdownWebView" },
                _ => paper.Child = null, "markdown-web-native-estimate", 64L << 20);
            engine = viewLease;
            var web = viewLease.Value;

            web.EnvironmentRequested += ReadingWebViewEnvironment.Configure;
            web.NavigationStarted += (_, args) =>
            {
                if (!ReferenceEquals(engine, viewLease)) { args.Cancel = true; return; }
                if (args.Request is { IsAbsoluteUri: true } request && request.GetLeftPart(UriPartial.Path) == address.AbsoluteUri)
                {
                    if (!ready.Task.IsCompleted) ReadingWebViewEnvironment.DisableNativeZoom(web);
                    return;
                }
                args.Cancel = true;
                if (ready.Task.IsCompletedSuccessfully) _ = OpenExternalAsync(args.Request);
            };
            web.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (ReferenceEquals(engine, viewLease) && ready.Task.IsCompletedSuccessfully) _ = OpenExternalAsync(args.Request);
            };
            web.NavigationCompleted += (_, args) =>
            {
                if (ReferenceEquals(engine, viewLease) && args.Request?.AbsoluteUri == address.AbsoluteUri)
                    ready.TrySetResult(args.IsSuccess);
            };
            web.WebMessageReceived += (_, args) =>
            {
                if (!ReferenceEquals(engine, viewLease) || args.Body is not { } message) return;
                if (message.StartsWith("scroll:", StringComparison.Ordinal))
                    SyncScrollBar(message[7..], updateValue: scrolling.WhenIdle.IsCompleted);
                else if (message.StartsWith("{", StringComparison.Ordinal)) WebFindMessage(web, message);
                else HostCommand?.Invoke(message);
            };
            paper.Child = web;
            web.Navigate(address);
            if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), token))
                throw new IOException("Markdown 页面加载失败。");
            await ApplyThemeAsync(web, token);
            var headings = await web.InvokeReadingScript(InitializePage, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(engine, viewLease)) throw new OperationCanceledException();
            if (headings is null) throw new IOException("Markdown 页面无法初始化。");
            await web.InvokeReadingScript("window.__lazycatFindContinuous=true;" + ReadingWebFind.Script
                + ";" + EpubReaderView.PointerScript, token);
            Contents = BuildContents(headings);
        }
        catch
        {
            if (ReferenceEquals(document, prepared)) Clear();
            throw;
        }
    }

    private void WebFindMessage(NativeWebView web, string message)
    {
        if (message.Length > 4096) return;
        try
        {
            using var json = JsonDocument.Parse(message);
            var data = json.RootElement;
            if (data.GetProperty("url").GetString() != web.Source.AbsoluteUri) return;
            switch (data.GetProperty("kind").GetString())
            {
                case "pointer" when Enum.TryParse<ReadingPointerPhase>(data.GetProperty("phase").GetString(), out var phase)
                    && data.GetProperty("button").GetInt32() == 2:
                    var point = new Point(data.GetProperty("x").GetDouble(), data.GetProperty("y").GetDouble());
                    if (double.IsFinite(point.X) && double.IsFinite(point.Y) && web.TranslatePoint(point, this) is { } position)
                        HostPointer?.Invoke(phase, position, MouseButton.Right);
                    break;
                case "command" when data.GetProperty("command").GetString() is "find-next" or "find-previous" or "find-close" or "selection-close":
                    HostCommand?.Invoke(data.GetProperty("command").GetString()!);
                    break;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
    }

    internal bool TextSelectionActive { get; private set; }

    internal async Task SetTextSelectionAsync(bool enabled)
    {
        if (!CanFindText) return;
        TextSelectionActive = enabled;
        await FindScriptAsync("window.__lazycatFind.setSelection(" +
            (enabled ? "{bounds:()=>({top:-innerHeight,bottom:innerHeight*5})}" : "null") + ")", default);
    }

    internal async Task<ReadingWebFind.ReadResult> FindStartAsync(string query, CancellationToken token) =>
        ReadingWebFind.Parse(await FindScriptAsync(ReadingWebFind.Search(query, fromViewport: true), token));

    internal async Task<int> CountFindAsync(string query, CancellationToken token) =>
        ReadingWebFind.Parse(await FindScriptAsync(ReadingWebFind.Search(query), token)).Count;

    internal Task<string?> ReadSelectedTextAsync() => FindScriptAsync(ReadingWebFind.SelectedText, default);

    internal async Task<bool> ShowFindMatchAsync(string query, int occurrence, int direction, CancellationToken token) =>
        await FindScriptAsync("window.__lazycatFind.mark(" + JsonSerializer.Serialize(query) + "," + occurrence
            + ",{direction:" + direction + "},true)", token) == "true";

    internal async Task ResetFindAsync(bool open)
    {
        if (engine is not { } view) return;
        await view.Value.InvokeReadingScript("window.__lazycatFind?.clear();window.__lazycatFind?.setOpen("
            + (open ? "true" : "false") + ");true");
    }

    internal bool ShowFindHoldFeedback(Point position, double progress, Avalonia.Media.Color color)
    {
        if (engine is not { } view || this.TranslatePoint(position, view.Value) is not { } point) return false;
        point = ReadingHoldIndicator.ClampPosition(point, view.Value.Bounds.Size);
        _ = EpubReaderView.UpdateHoldFeedbackAsync(view.Value, JsonSerializer.Serialize(new
        {
            x = point.X, y = point.Y, progress, track = ReadingHoldIndicator.CssColor(color)
        }), ++findHoldRevision);
        return true;
    }

    private long findHoldRevision;
    internal void HideFindHoldFeedback()
    {
        if (engine is { } view) _ = EpubReaderView.UpdateHoldFeedbackAsync(view.Value, "null", ++findHoldRevision);
    }

    private async Task<string?> FindScriptAsync(string script, CancellationToken token)
    {
        if (engine is not { } view || document is not { } opened) throw new OperationCanceledException();
        var source = opened.Value;
        if (SourceVersion.Capture(source.SourcePath) != source.Version) throw new ContentSourceChangedException();
        var result = await view.Value.InvokeReadingScript(script, token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(engine, view)) throw new OperationCanceledException();
        if (SourceVersion.Capture(source.SourcePath) != source.Version) throw new ContentSourceChangedException();
        return result;
    }

    private async Task ScrollFromBarAsync(double value)
    {
        if (engine is not { } current) return;
        var position = value.ToString(CultureInfo.InvariantCulture);
        try
        {
            await scrolling.Replace(async token =>
            {
                if (!ReferenceEquals(engine, current)) return;
                // Wait for the native mutation to finish before applying the latest drag.
                var metrics = await current.Value.InvokeReadingScript("window.__lazycatMarkdownScroll.to(" + position + ")");
                if (!token.IsCancellationRequested && ReferenceEquals(engine, current) && metrics is not null)
                    SyncScrollBar(metrics, updateValue: true);
            });
        }
        catch (Exception error)
        {
            if (ReferenceEquals(engine, current)) System.Diagnostics.Trace.WriteLine("Markdown scroll: " + error.Message);
        }
    }

    private void SyncScrollBar(string metrics, bool updateValue)
    {
        if (JsonSerializer.Deserialize<double[]>(metrics) is not [var position, var maximum, var viewport]) return;
        scrollBar.LargeChange = Math.Max(1, viewport * .85);
        scrollBar.Synchronize(updateValue ? position : null, maximum, viewport);
    }

    private static async Task RespondAsync(MarkdownDocument source, Uri origin, Stream stream, string? target, CancellationToken token)
    {
        var prefix = origin.AbsolutePath;
        if (target is null || !target.StartsWith(prefix, StringComparison.Ordinal))
        {
            await ReadingWebServer.WriteHeadersAsync(stream, 404, "text/plain", 0, MarkdownDocument.Policy, token);
            return;
        }
        var resource = target[prefix.Length..];
        if (resource == "document")
        {
            await ReadingWebServer.WriteHeadersAsync(stream, 200, "text/html; charset=utf-8", source.Html.Length, MarkdownDocument.Policy, token);
            await stream.WriteAsync(source.Html, token);
        }
        else await source.WriteImageAsync(stream, resource, token);
    }

    private async Task OpenExternalAsync(Uri? request)
    {
        if (request is not { IsAbsoluteUri: true } || MarkdownDocument.ExternalLink(request.AbsoluteUri) is not { } uri
            || TopLevel.GetTopLevel(this) is not { } owner) return;
        try { await owner.Launcher.LaunchUriAsync(uri); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("Markdown link: " + error.Message); }
    }

    private Task<string?> ApplyThemeAsync(NativeWebView web, CancellationToken token) =>
        web.InvokeReadingScript(ActualThemeVariant == ThemeVariant.Dark
            ? "document.documentElement.setAttribute('data-dark','');true"
            : "document.documentElement.removeAttribute('data-dark');true", token);

    internal async Task NavigateAsync(string id, CancellationToken token)
    {
        if (engine is not { } current) return;
        await current.Value.InvokeReadingScript("document.getElementById(" + JsonSerializer.Serialize(id) + ")?.scrollIntoView();true", token);
    }

    internal void FocusReading()
    {
        if (engine is { } current) ReadingWebViewEnvironment.FocusReading(current.Value);
    }

    internal void Clear()
    {
        TextSelectionActive = false;
        scrolling.Cancel();
        scrollBar.Synchronize(0, 0, 0);
        var oldView = engine; engine = null;
        oldView?.Dispose();
        var oldServer = server; server = null;
        var oldDocument = document; document = null;
        oldServer?.Dispose();
        if (oldServer is null) oldDocument?.Dispose();
        else if (oldDocument is not null) _ = ReleaseDocumentAsync(oldServer, oldDocument);
        Contents = null;
    }

    private static async Task ReleaseDocumentAsync(ReadingWebServer server, ResourceLease<MarkdownDocument> document)
    {
        using (document)
        {
            try { await server.Completion.ConfigureAwait(false); }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Markdown server: " + error.Message); }
        }
    }

    private static IReadOnlyList<ReadingNavigationNode<ReadingDestination>> BuildContents(string json)
    {
        using var data = JsonDocument.Parse(json);
        var headings = data.RootElement.EnumerateArray().ToArray();
        var index = 0;
        List<ReadingNavigationNode<ReadingDestination>> ReadLevel(int parentLevel)
        {
            var items = new List<ReadingNavigationNode<ReadingDestination>>();
            while (index < headings.Length && headings[index][0].GetInt32() > parentLevel)
            {
                var heading = headings[index++];
                var children = ReadLevel(heading[0].GetInt32());
                items.Add(new(heading[2].GetString()!, new ReadingDestination.Resource(heading[1].GetString()!), children));
            }
            return items;
        }
        return ReadLevel(0);
    }

    private const string InitializePage = """
        (() => {
            for (const table of document.querySelectorAll('table')) {
                const wrapper = document.createElement('div');
                wrapper.className = 'table-scroll';
                table.before(wrapper);
                wrapper.append(table);
            }
            const viewport = document.scrollingElement;
            const metrics = () => JSON.stringify([viewport.scrollTop,
                Math.max(0, viewport.scrollHeight - viewport.clientHeight), viewport.clientHeight]);
            let reportPending = false;
            const reportScroll = () => {
                if (reportPending) return;
                reportPending = true;
                requestAnimationFrame(() => {
                    reportPending = false;
                    invokeCSharpAction('scroll:' + metrics());
                });
            };
            window.__lazycatMarkdownScroll = {
                to: position => {
                    viewport.scrollTop = position;
                    return metrics();
                }
            };
            window.addEventListener('scroll', reportScroll, {passive:true});
            window.addEventListener('resize', reportScroll);
            const documentSize = new ResizeObserver(reportScroll);
            documentSize.observe(document.querySelector('main'));
            reportScroll();
            document.addEventListener('keydown', e => {
                if ((e.ctrlKey || e.metaKey) && ['+','-','=','0','Add','Subtract'].includes(e.key)) {
                    e.preventDefault(); return;
                }
                if (e.key === ' ' && (e.isComposing || e.target?.closest?.('input,textarea,select,button,[contenteditable]'))) return;
                const key = e.key.toLowerCase();
                const command = e.ctrlKey || e.metaKey
                    ? ({o:'open-file',d:'open-folder'})[key] ??
                        (e.metaKey && key === 'r' ? 'refresh' : e.metaKey && e.ctrlKey && key === 'f' ? 'fullscreen' : null)
                    : !e.altKey && !e.shiftKey ? ({Escape:'exit',Backspace:'parent',F5:'refresh',F11:'fullscreen',' ':'reader-space'})[e.key] : null;
                if (command) { e.preventDefault(); invokeCSharpAction(command); }
            });
            document.addEventListener('wheel', e => { if (e.ctrlKey || e.metaKey) e.preventDefault(); }, {passive:false});
            return JSON.stringify(Array.from(document.querySelectorAll('h1[id],h2[id],h3[id],h4[id],h5[id],h6[id]'),
                h => [Number(h.tagName[1]), h.id, h.textContent]).filter(h => h[2].trim()).slice(0, 4096));
        })()
        """;
}
