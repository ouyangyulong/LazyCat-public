using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed class SpreadsheetViewer : Grid
{
    private readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    public ScrollViewer SheetTabs { get; } = new() { Name = "OfficeSheets", Height = 26,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly TextBox details = new() { Name = "OfficeCellDetails", IsReadOnly = true, Watermark = "选择单元格查看内容与公式", MinHeight = 30 };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top };
    public SpreadsheetSurface Surface { get; } = new();
    private SpreadsheetDocument? document;
    private readonly Dictionary<int, Vector> offsets = new();
    private int selectedSheet = -1;
    private int cellTextStart, cellTextLength;
    internal bool TextSelectionActive { get; private set; }
    internal string? SelectedCellText => !sourceChanged && document is not null ? details.SelectedText : null;

    internal string? ReadSelectedCellText() => ValidateSource() ? SelectedCellText : null;
    public event Action? ViewChanged;
    public event Action<string>? Notice;
    private bool sourceChanged;
    private bool ValidateSource()
    {
        if (sourceChanged) return false;
        try { document?.ValidateSource(); return true; }
        catch (ContentSourceChangedException error)
        {
            sourceChanged = true;
            Surface.IsEnabled = scroll.IsEnabled = SheetTabs.IsEnabled = false;
            details.Text = error.Message; Notice?.Invoke(error.Message);
            return false;
        }
    }
    public bool HasDocument => document is not null;
    public double ZoomFactor => Surface.Zoom;
    public SpreadsheetViewer()
    {
        RowDefinitions = new("Auto,*");
        Background = Brushes.White;
        Surface.HorizontalAlignment = HorizontalAlignment.Left; Surface.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(details);
        scroll.Content = Surface; Children.Add(scroll); Grid.SetRow(scroll, 1);
        SheetTabs.Content = tabs;
        SheetTabs.PointerWheelChanged += (_, e) =>
        {
            if (SheetTabs.Extent.Width <= SheetTabs.Viewport.Width) return;
            SheetTabs.Offset = new Vector(Math.Clamp(SheetTabs.Offset.X - (e.Delta.X + e.Delta.Y) * 64,
                0, SheetTabs.Extent.Width - SheetTabs.Viewport.Width), 0);
            e.Handled = true;
        };
        Surface.PanRequested += value => scroll.Offset = value;
        scroll.ScrollChanged += (_, _) => { if (ValidateSource()) Surface.SetViewport(scroll.Offset, scroll.Viewport); };
        scroll.SizeChanged += (_, _) => { if (ValidateSource()) Surface.SetViewport(scroll.Offset, scroll.Viewport); };
        Surface.ValidateSource = ValidateSource;
        Surface.CellSelected += (row, column, cell) =>
        {
            var prefix = $"{SpreadsheetSurface.ColumnName(column)}{row + 1}  ";
            var value = cell?.Text ?? "";
            details.Text = prefix + value
                + (cell?.Formula is { } formula ? $"    公式：{(formula.Length == 0 ? SpreadsheetDocument.UnavailableText : "=" + formula)}" : "");
            cellTextStart = prefix.Length;
            cellTextLength = value.Length;
            if (TextSelectionActive) SelectCellDetails();
        };
        Surface.KeyDown += (_, e) =>
        {
            if (!ValidateSource()) { e.Handled = true; return; }
            var movement = e.Key switch { Key.Left => new Vector(-80, 0), Key.Right => new Vector(80, 0), Key.Up => new Vector(0, -30), Key.Down => new Vector(0, 30), _ => default };
            if (movement == default) return;
            scroll.Offset += movement; e.Handled = true;
        };
    }
    public void Open(SpreadsheetDocument value)
    {
        value.ValidateSource();
        Clear(); document = value;
        for (var index = 0; index < value.Sheets.Count; index++)
        {
            var target = index;
            var tab = new ToggleButton { Name = $"OfficeSheet{index}", Tag = index, Focusable = false,
                Content = new TextBlock { Text = value.Sheets[index].Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 } };
            tab.Classes.Add("sheet-tab");
            tab.Click += (_, _) => { SelectSheet(target); Surface.Focus(); };
            tabs.Children.Add(tab);
        }
        SelectSheet(0);
    }
    public void SelectSheet(int index)
    {
        if (document is null || !ValidateSource() || index < 0 || index >= document.Sheets.Count) return;
        if (selectedSheet != index)
        {
            if (selectedSheet >= 0) offsets[selectedSheet] = scroll.Offset;
            selectedSheet = index;
            Surface.SetSheet(document.Sheets[index]); details.Text = "";
            cellTextStart = cellTextLength = 0;
            scroll.Offset = offsets.GetValueOrDefault(index);
        }
        foreach (var tab in tabs.Children.OfType<ToggleButton>()) tab.IsChecked = tab.Tag is int target && target == index;
        var expected = document;
        Dispatcher.UIThread.Post(() =>
        {
            if (document == expected && selectedSheet == index && index < tabs.Children.Count)
            {
                if (tabs.GetVisualParent() is Control presenter) { presenter.InvalidateMeasure(); presenter.InvalidateArrange(); }
                SheetTabs.UpdateLayout();
                tabs.Children[index].BringIntoView();
            }
        }, DispatcherPriority.Loaded);
        ViewChanged?.Invoke();
    }
    public void SetZoom(double factor)
    {
        if (!double.IsFinite(factor) || !ValidateSource()) return;
        var previous = Surface.Zoom;
        Surface.SetZoom(Math.Clamp(factor, .5, 16));
        var ratio = Surface.Zoom / previous;
        foreach (var index in offsets.Keys.ToArray()) offsets[index] *= ratio;
        var target = scroll.Offset * ratio;
        scroll.UpdateLayout(); scroll.Offset = target;
        ViewChanged?.Invoke();
    }
    public void Clear()
    {
        document = null; selectedSheet = -1; offsets.Clear(); tabs.Children.Clear(); SheetTabs.Offset = default;
        sourceChanged = false; Surface.IsEnabled = scroll.IsEnabled = SheetTabs.IsEnabled = true;
        TextSelectionActive = false; cellTextStart = cellTextLength = 0;
        details.Text = ""; Surface.SetZoom(1); Surface.SetSheet(null); scroll.Offset = default;
    }

    internal void SetTextSelection(bool enabled, Point? point)
    {
        if (!ValidateSource() || document is null) return;
        TextSelectionActive = enabled;
        if (!enabled)
        {
            details.SelectionStart = details.SelectionEnd = 0;
            Surface.Focus();
            return;
        }
        if (point is { } at && Surface.SelectAt(at)) return;
        SelectCellDetails();
    }

    private void SelectCellDetails()
    {
        var expected = document;
        Dispatcher.UIThread.Post(() =>
        {
            if (!TextSelectionActive || !ReferenceEquals(document, expected) || !ValidateSource() || cellTextLength == 0) return;
            if (!details.Focus()) return;
            details.SelectionStart = cellTextStart;
            details.SelectionEnd = cellTextStart + cellTextLength;
        }, DispatcherPriority.Background);
    }
}

// One lightweight visual. Drawing is bounded by the viewport, never by the total cell count.
public sealed class SpreadsheetSurface : Control
{
    internal Func<bool>? ValidateSource { get; set; }
    private const double HeaderWidth = 54, HeaderHeight = 28;
    private SpreadsheetSheet? sheet;
    private double[] xs = [HeaderWidth, HeaderWidth + 100], ys = [HeaderHeight, HeaderHeight + 26];
    private Vector offset; private Size viewport = new(800, 600);
    private (int Row, int Column)? selected;
    private (bool Column, int Index, double Start, double Size)? resize;
    private IPointer? cellPointer;
    private Point pressRoot;
    private Vector pressOffset;
    private (int Row, int Column)? pressedCell;
    private bool panning;
    private Point lastPointer;
    private ReadingPanCursors? panCursors;
    private static readonly Cursor columnCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor rowCursor = new(StandardCursorType.SizeNorthSouth);
    private readonly Pen grid = new(Brushes.LightGray, 1);
    private sealed record MeasuredText(FormattedText Text, Rect Ink, IDisposable? Reservation = null);
    private readonly Dictionary<(SpreadsheetCell Cell, double Width),
        (MeasuredText Measurement, LinkedListNode<(SpreadsheetCell Cell, double Width)> Node)> textCache = new();
    private readonly LinkedList<(SpreadsheetCell Cell, double Width)> textOrder = new();
    public double Zoom { get; private set; } = 1;
    public event Action<int, int, SpreadsheetCell?>? CellSelected;
    internal bool SelectAt(Point location)
    {
        if (sheet is null) return false;
        var point = location / Zoom;
        if (point.X < HeaderWidth || point.Y < HeaderHeight || point.X >= xs[^1] || point.Y >= ys[^1]) return false;
        var row = At(ys, point.Y);
        var column = At(xs, point.X);
        var merge = sheet.Merges.FirstOrDefault(m => row >= m.FirstRow && row <= m.LastRow && column >= m.FirstColumn && column <= m.LastColumn);
        if (merge is not null) (row, column) = (merge.FirstRow, merge.FirstColumn);
        SelectCell(row, column);
        return true;
    }

    private void SelectCell(int row, int column)
    {
        selected = (row, column);
        CellSelected?.Invoke(row, column, sheet?.Cells.GetValueOrDefault((row, column)));
        InvalidateVisual();
    }
    public event Action<Vector>? PanRequested;
    private bool CanPan => sheet is not null && (Width > viewport.Width + .5 || Height > viewport.Height + .5);
    public SpreadsheetSurface() { Focusable = true; ClipToBounds = true; }
    public void SetSheet(SpreadsheetSheet? value)
    {
        CancelGesture(); sheet = value; selected = null;
        foreach (var item in textCache.Values) item.Measurement.Reservation?.Dispose();
        textCache.Clear(); textOrder.Clear();
        if (value is null) { Cursor = null; panCursors?.Dispose(); panCursors = null; }
        Rebuild();
    }
    public void SetZoom(double value) { Zoom = Math.Clamp(value, .25, 16); Rebuild(); }
    public void SetViewport(Vector value, Size size) { offset = value; viewport = size; UpdateCursor(); InvalidateVisual(); }
    private void Rebuild()
    {
        static double[] Positions(double[] sizes, double header)
        {
            var positions = new double[sizes.Length + 1]; positions[0] = header;
            for (int i = 0; i < sizes.Length; i++) positions[i + 1] = positions[i] + sizes[i];
            return positions;
        }
        xs = Positions(sheet?.ColumnWidths ?? [100], HeaderWidth); ys = Positions(sheet?.RowHeights ?? [26], HeaderHeight);
        Width = xs[^1] * Zoom; Height = ys[^1] * Zoom; UpdateCursor(); InvalidateVisual();
        // A reused scroll presenter can retain its previous extent when this
        // surface changes while hidden. Invalidate its visual layout explicitly.
        if (this.GetVisualParent() is Control presenter) { presenter.InvalidateMeasure(); presenter.InvalidateArrange(); }
    }
    private static int At(double[] positions, double coordinate)
    {
        var found = Array.BinarySearch(positions, coordinate);
        return Math.Clamp(found >= 0 ? found : ~found - 1, 0, positions.Length - 2);
    }
    public static string ColumnName(int index)
    {
        var text = "";
        for (index++; index > 0; index = (index - 1) / 26) text = (char)('A' + (index - 1) % 26) + text;
        return text;
    }
    public static string DisplayText(SpreadsheetCell cell, double width, double height)
    {
        if (cell.Unavailable) return SpreadsheetDocument.UnavailableText;
        if (cell.Text.Length == 0) return "";
        return Fits(Measure(cell, Math.Max(1, width - 8)), width, height) ? cell.Text : SpreadsheetDocument.UnavailableText;
    }
    private static bool Fits(MeasuredText measured, double width, double height) =>
        Math.Max(measured.Text.Width, measured.Ink.Right) - Math.Min(0, measured.Ink.Left) <= width - 8 + .1
        && measured.Ink.Height <= height - 2 + .1;
    private static MeasuredText Measure(SpreadsheetCell cell, double width)
    {
        var text = Layout(cell, width);
        // Line metrics include font leading. Only the actual glyph bounds decide clipping;
        // use those same bounds when placing the text, including multi-line merged cells.
        var ink = text.BuildGeometry(default)?.Bounds ?? default;
        if ((ink.Width <= 0 || ink.Height <= 0) && !string.IsNullOrWhiteSpace(cell.Text)) ink = new Rect(0, 0, text.Width, text.Height);
        // Glyph geometry omits decoration strokes. Reserve room so bottom-aligned
        // underlines remain visible rather than being clipped by the cell border.
        if ((cell.Underline != "none" || cell.Runs?.Any(run => run.Underline is not (null or "none")) == true) && ink.Height > 0)
        {
            var largest = cell.Runs?.Max(run => run.FontSize ?? cell.FontSize) ?? cell.FontSize;
            var doubleLine = cell.Underline.StartsWith("double", StringComparison.Ordinal)
                || cell.Runs?.Any(run => run.Underline?.StartsWith("double", StringComparison.Ordinal) == true) == true;
            ink = new Rect(ink.X, ink.Y, ink.Width, ink.Height + Math.Max(doubleLine ? 5 : 2, largest / 8));
        }
        return new(text, ink);
    }
    private MeasuredText CachedText(SpreadsheetCell cell, double width)
    {
        while (LazyCat.Core.ResourceBudget.Shared.UnderPressure && textCache.Count > 128)
        {
            var oldest = textOrder.First!; textOrder.RemoveFirst();
            textCache[oldest.Value].Measurement.Reservation?.Dispose();
            textCache.Remove(oldest.Value);
        }
        var key = (cell, cell.Wrap ? width : 0);
        if (textCache.TryGetValue(key, out var cached))
        {
            textOrder.Remove(cached.Node); textOrder.AddLast(cached.Node);
            return cached.Measurement;
        }
        if (textCache.Count >= (LazyCat.Core.ResourceBudget.Shared.UnderPressure ? 128 : 2048))
        {
            var oldest = textOrder.First!; textOrder.RemoveFirst();
            textCache[oldest.Value].Measurement.Reservation?.Dispose();
            textCache.Remove(oldest.Value);
        }
        IDisposable reservation;
        try { reservation = LazyCat.Core.ResourceBudget.Shared.Reserve("spreadsheet-layout", checked(1024L + cell.Text.Length * 128L)); }
        catch (LazyCat.Core.ResourceLimitException)
        { return Measure(cell with { Text = "资源预算不足", Wrap = false }, width); }
        MeasuredText measured;
        try { measured = Measure(cell, width) with { Reservation = reservation }; }
        catch { reservation.Dispose(); throw; }
        textCache[key] = (measured, textOrder.AddLast(key));
        return measured;
    }
    private static FormattedText Layout(SpreadsheetCell cell, double width)
    {
        var text = new FormattedText(cell.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(CellFont(cell.FontName), cell.Italic ? FontStyle.Italic : FontStyle.Normal, cell.Bold ? FontWeight.Bold : FontWeight.Normal), cell.FontSize, Brush(cell.Foreground, Brushes.Black));
        if (cell.Wrap) text.MaxTextWidth = width;
        if (cell.Underline != "none" || cell.Strike)
        {
            var decorations = new TextDecorationCollection();
            if (cell.Underline != "none") foreach (var item in TextDecorations.Underline) decorations.Add(item);
            if (cell.Underline.StartsWith("double", StringComparison.Ordinal)) decorations.Add(new TextDecoration
            {
                Location = TextDecorationLocation.Underline, StrokeOffset = 3, StrokeOffsetUnit = TextDecorationUnit.Pixel,
                StrokeThickness = 1, StrokeThicknessUnit = TextDecorationUnit.Pixel
            });
            if (cell.Strike) foreach (var item in TextDecorations.Strikethrough) decorations.Add(item);
            text.SetTextDecorations(decorations);
        }
        if (cell.Runs is { Count: > 0 } runs && string.Concat(runs.Select(run => run.Text)) == cell.Text)
        {
            var offset = 0;
            foreach (var run in runs)
            {
                var length = run.Text.Length;
                if (length == 0) continue;
                if (run.FontName != null) text.SetFontFamily(CellFont(run.FontName), offset, length);
                if (run.FontSize is { } size) text.SetFontSize(size, offset, length);
                if (run.Bold is { } bold) text.SetFontWeight(bold ? FontWeight.Bold : FontWeight.Normal, offset, length);
                if (run.Italic is { } italic) text.SetFontStyle(italic ? FontStyle.Italic : FontStyle.Normal, offset, length);
                if (run.Foreground != null) text.SetForegroundBrush(Brush(run.Foreground, Brushes.Black), offset, length);
                var underline = run.Underline ?? cell.Underline;
                var strike = run.Strike ?? cell.Strike;
                var decorations = new TextDecorationCollection();
                if (underline != "none") foreach (var decoration in TextDecorations.Underline) decorations.Add(decoration);
                if (underline.StartsWith("double", StringComparison.Ordinal)) decorations.Add(new TextDecoration
                {
                    Location = TextDecorationLocation.Underline, StrokeOffset = 3, StrokeOffsetUnit = TextDecorationUnit.Pixel,
                    StrokeThickness = 1, StrokeThicknessUnit = TextDecorationUnit.Pixel
                });
                if (strike) foreach (var decoration in TextDecorations.Strikethrough) decorations.Add(decoration);
                text.SetTextDecorations(decorations, offset, length);
                offset += length;
            }
        }
        return text;
    }
    private static FontFamily CellFont(string? name)
    {
        // A document's font name must remain a system family name, never a resource URI.
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(char.IsControl)
            || name.IndexOfAny([':', '/', '\\', '#']) >= 0) return FontFamily.Default;
        return InstalledFontNames.ResolveFamily(name);
    }
    private static IBrush Brush(string? color, IBrush fallback)
    {
        try { return color is null ? fallback : new SolidColorBrush(Color.Parse(color)); } catch (FormatException) { return fallback; }
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (sheet is null) return;
        using var scale = context.PushTransform(Matrix.CreateScale(Zoom, Zoom));
        var visible = new Rect(offset.X / Zoom, offset.Y / Zoom, viewport.Width / Zoom, viewport.Height / Zoom);
        var firstRow = At(ys, visible.Top); var lastRow = At(ys, visible.Bottom);
        var firstColumn = At(xs, visible.Left); var lastColumn = At(xs, visible.Right);
        void Cell(int row, int column, Rect bounds)
        {
            var cell = sheet.Cells.GetValueOrDefault((row, column));
            context.DrawRectangle(Brush(cell?.Background, Brushes.White), grid, bounds);
            if (selected == (row, column)) context.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 2), bounds.Deflate(1));
            if (cell is null || bounds.Width < 2 || bounds.Height < 2) return;
            if (cell.Text.Length == 0 && !cell.Unavailable) return;
            var measured = CachedText(cell, Math.Max(1, bounds.Width - 8));
            if (cell.Unavailable || !Fits(measured, bounds.Width, bounds.Height))
                measured = CachedText(cell with { Text = SpreadsheetDocument.UnavailableText, Wrap = false }, Math.Max(1, bounds.Width - 8));
            var text = measured.Text;
            var x = cell.Alignment switch { "center" => Math.Max(4, (bounds.Width - text.Width) / 2), "right" => Math.Max(4, bounds.Width - text.Width - 4), _ => 4 };
            using var clip = context.PushClip(bounds.Deflate(1));
            var y = cell.VerticalAlignment switch { "top" => 1d, "center" => (bounds.Height - measured.Ink.Height) / 2,
                _ => Math.Max(1, bounds.Height - measured.Ink.Height - 1) };
            context.DrawText(text, new(bounds.Left + x - Math.Min(0, measured.Ink.Left), bounds.Top + y - measured.Ink.Top));
        }
        for (var row = firstRow; row <= lastRow; row++)
            for (var column = firstColumn; column <= lastColumn; column++)
            {
                if (sheet.Merges.Any(m => row >= m.FirstRow && row <= m.LastRow && column >= m.FirstColumn && column <= m.LastColumn)) continue;
                Cell(row, column, new(xs[column], ys[row], xs[column + 1] - xs[column], ys[row + 1] - ys[row]));
            }
        foreach (var merge in sheet.Merges)
        {
            var bounds = new Rect(xs[merge.FirstColumn], ys[merge.FirstRow], xs[merge.LastColumn + 1] - xs[merge.FirstColumn], ys[merge.LastRow + 1] - ys[merge.FirstRow]);
            if (bounds.Intersects(visible)) Cell(merge.FirstRow, merge.FirstColumn, bounds);
        }
        foreach (var item in sheet.UnsupportedObjects)
        {
            var bounds = new Rect(xs[item.FirstColumn], ys[item.FirstRow], xs[item.LastColumn + 1] - xs[item.FirstColumn], ys[item.LastRow + 1] - ys[item.FirstRow]);
            if (!bounds.Intersects(visible)) continue;
            context.DrawRectangle(Brushes.WhiteSmoke, grid, bounds);
            using var clip = context.PushClip(bounds);
            context.DrawText(Layout(new(SpreadsheetDocument.UnavailableText), Math.Max(1, bounds.Width - 8)), bounds.TopLeft + new Vector(4, 4));
        }
        for (var c = firstColumn; c <= lastColumn; c++) Header(new(xs[c], 0, xs[c + 1] - xs[c], HeaderHeight), ColumnName(c));
        for (var r = firstRow; r <= lastRow; r++) Header(new(0, ys[r], HeaderWidth, ys[r + 1] - ys[r]), (r + 1).ToString(CultureInfo.InvariantCulture));
        void Header(Rect bounds, string label)
        {
            context.DrawRectangle(Brushes.WhiteSmoke, grid, bounds);
            using var clip = context.PushClip(bounds);
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 12, Brushes.Black);
            context.DrawText(text, new(bounds.X + 6, bounds.Y + 5));
        }
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (ValidateSource?.Invoke() == false) { e.Handled = true; return; }
        base.OnPointerPressed(e);
        if (sheet is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        var point = e.GetPosition(this) / Zoom;
        lastPointer = point;
        var column = At(xs, point.X); var row = At(ys, point.Y);
        if (point.Y < HeaderHeight && point.X >= HeaderWidth)
        {
            var edge = Math.Abs(point.X - xs[column]) < 5 && column > 0 ? column - 1 : column;
            if (Math.Abs(point.X - xs[edge + 1]) < 6) resize = (true, edge, point.X, sheet.ColumnWidths[edge]);
        }
        else if (point.X < HeaderWidth && point.Y >= HeaderHeight)
        {
            var edge = Math.Abs(point.Y - ys[row]) < 5 && row > 0 ? row - 1 : row;
            if (Math.Abs(point.Y - ys[edge + 1]) < 6) resize = (false, edge, point.Y, sheet.RowHeights[edge]);
        }
        else if (point.X >= HeaderWidth && point.Y >= HeaderHeight)
        {
            var merge = sheet.Merges.FirstOrDefault(m => row >= m.FirstRow && row <= m.LastRow && column >= m.FirstColumn && column <= m.LastColumn);
            if (merge is not null) { row = merge.FirstRow; column = merge.FirstColumn; }
            // Select on release, so dragging a magnified sheet never changes the selected cell.
            pressedCell = (row, column); cellPointer = e.Pointer;
            pressRoot = e.GetPosition(null); pressOffset = offset; panning = false;
            e.Pointer.Capture(this);
        }
        if (resize is not null) e.Pointer.Capture(this);
        e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if ((resize is not null || cellPointer is not null) && ValidateSource?.Invoke() == false) { CancelGesture(); e.Handled = true; return; }
        base.OnPointerMoved(e);
        var point = e.GetPosition(this) / Zoom;
        lastPointer = point;
        if (cellPointer == e.Pointer && pressedCell is not null)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { CancelGesture(); return; }
            var delta = e.GetPosition(null) - pressRoot;
            if (Math.Abs(delta.X) > 4 || Math.Abs(delta.Y) > 4) panning = true;
            if (panning && CanPan) PanRequested?.Invoke(new Vector(Math.Max(0, pressOffset.X - delta.X), Math.Max(0, pressOffset.Y - delta.Y)));
            e.Handled = true;
        }
        if (resize is { } drag && sheet is not null)
        {
            var value = Math.Clamp(drag.Size + (drag.Column ? point.X : point.Y) - drag.Start, 12, drag.Column ? 4000 : 2000);
            if (drag.Column) sheet.ColumnWidths[drag.Index] = value; else sheet.RowHeights[drag.Index] = value;
            Rebuild(); e.Handled = true;
        }
        UpdateCursor();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (ValidateSource?.Invoke() == false) { CancelGesture(); e.Handled = true; return; }
        base.OnPointerReleased(e);
        if (cellPointer == e.Pointer && e.InitialPressMouseButton == MouseButton.Left)
        {
            var target = pressedCell; var moved = panning;
            CancelGesture();
            if (!moved && target is { } cell && sheet is not null)
            {
                SelectCell(cell.Row, cell.Column);
            }
            e.Handled = true;
        }
        else if (resize is not null) { resize = null; e.Pointer.Capture(null); e.Handled = true; }
    }
    private void CancelGesture()
    {
        var pointer = cellPointer; cellPointer = null; pressedCell = null; panning = false; resize = null;
        if (pointer?.Captured == this) pointer.Capture(null);
        UpdateCursor();
    }
    private void UpdateCursor()
    {
        if (sheet is null) { Cursor = null; return; }
        Cursor = lastPointer.Y < HeaderHeight && lastPointer.X >= HeaderWidth ? columnCursor
            : lastPointer.X < HeaderWidth && lastPointer.Y >= HeaderHeight ? rowCursor
            : CanPan && lastPointer.X >= HeaderWidth && lastPointer.Y >= HeaderHeight
                ? panning ? (panCursors ??= new()).Closed : (panCursors ??= new()).Open : null;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); CancelGesture(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelGesture(); Cursor = null; panCursors?.Dispose(); panCursors = null;
        base.OnDetachedFromVisualTree(e);
    }
}
