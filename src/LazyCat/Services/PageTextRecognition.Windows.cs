using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

internal static partial class PageTextRecognition
{
    // Keep the shared net10.0 assembly platform-neutral. Like FolderSizeReader,
    // use the system Windows PowerShell WinRT bridge, with no user profile or image files.
    internal static class WindowsSystem
    {
        private static readonly Lazy<bool> available = new(() => Probe());
        internal static bool IsAvailable => OperatingSystem.IsWindows() && available.Value;

        private static ProcessStartInfo StartInfo(bool probe, PixelSize? scaled)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", Command })
                info.ArgumentList.Add(argument);
            info.Environment["LAZYCAT_OCR_PROBE"] = probe ? "1" : "0";
            info.Environment["LAZYCAT_OCR_WIDTH"] = scaled?.Width.ToString(CultureInfo.InvariantCulture) ?? "";
            info.Environment["LAZYCAT_OCR_HEIGHT"] = scaled?.Height.ToString(CultureInfo.InvariantCulture) ?? "";
            return info;
        }

        private static bool Probe()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { return Run(null, deadline.Token) is not null; }
            catch (OperationCanceledException) { return false; }
        }

        internal static PdfPageText? Read(Bitmap bitmap, CancellationToken token)
        {
            // The caller already accounts for the source bitmap. This estimate
            // covers the additional child bitmap/stream and bridge overhead; WinRT's
            // internal allocations cannot be hard bounded by ResourceBudget.
            var size = bitmap.PixelSize;
            using var budget = ResourceBudget.Shared.Reserve("windows-system-ocr", PixelBytes(size) + (32L << 20));
            if (Run(bitmap, token) is not { } lines) return null;
            CompleteLines(lines, () => ReadAtAnotherScale(bitmap, token), token);

            var builder = new TextBuilder();
            foreach (var line in lines)
            {
                var previousEnd = '\0';
                foreach (var word in line.Words)
                {
                    var box = word.Bounds;
                    var normalized = new Rect(box.X / size.Width, box.Y / size.Height, box.Width / size.Width, box.Height / size.Height);
                    var value = word.Text;
                    var separator = previousEnd == '\0' ? '\n' : IsCjkText(previousEnd) && IsCjkText(value[0]) ? '\0' : ' ';
                    if (!builder.Add(value, separator, (_, _) => normalized)) throw new IOException("识别出的文字过多。");
                    previousEnd = value[^1];
                }
            }
            return builder.Build() with { RecognitionBackend = "Windows.Media.Ocr" };
        }

        private static bool IsCjkText(char value) => IsCjk(value) || value is >= '\uFF01' and <= '\uFF60';

        private static long PixelBytes(PixelSize size) => checked((long)size.Width * size.Height * 8);

        internal sealed record OcrWord(string Text, Rect Bounds);

        internal sealed class OcrLine(List<OcrWord> words)
        {
            internal List<OcrWord> Words { get; } = words;
            internal Rect Bounds { get; } = words.Select(word => word.Bounds).Aggregate((left, right) => left.Union(right));
            internal bool IsLeftToRight => Words.Count > 1 && Words[0].Bounds.Left < Words[^1].Bounds.Left;
        }

        [Flags]
        private enum LineEdge { None, Left = 1, Right = 2 }

        private static void JoinSplitLineEdges(List<OcrLine> lines)
        {
            for (var index = 0; index + 1 < lines.Count; index++)
            {
                var first = lines[index];
                var next = lines[index + 1];
                var (body, fragment) = first.Bounds.Width >= next.Bounds.Width ? (first, next) : (next, first);
                var height = body.Bounds.Height;
                if (!body.IsLeftToRight || fragment.Words.Count > 3 || fragment.Bounds.Width > height * 3.5
                    || fragment.Bounds.Width >= body.Bounds.Width / 3
                    || Math.Abs(fragment.Bounds.Center.Y - body.Bounds.Center.Y) >= height * .5) continue;

                var left = fragment.Bounds.Left < body.Bounds.Left;
                var gap = left ? body.Bounds.Left - fragment.Bounds.Right : fragment.Bounds.Left - body.Bounds.Right;
                if (gap < -height * .12 || gap > height * 1.1) continue;

                // A neighboring body line must extend into the fragment's column.
                // This keeps independent short columns and annotations separate.
                var edge = left ? LineEdge.Left : LineEdge.Right;
                var previous = index > 0 ? ShortEdges(body.Bounds, lines[index - 1].Bounds) : LineEdge.None;
                var following = index + 2 < lines.Count ? ShortEdges(body.Bounds, lines[index + 2].Bounds) : LineEdge.None;
                if (((previous | following) & edge) == 0) continue;
                lines[index] = left ? new([..fragment.Words, ..body.Words]) : new([..body.Words, ..fragment.Words]);
                lines.RemoveAt(index + 1);
            }
        }

        private static LineEdge[] FindIncompleteLineEdges(IReadOnlyList<OcrLine> lines)
        {
            var edges = new LineEdge[lines.Count];
            for (var index = 0; index < lines.Count; index++)
            {
                if (!lines[index].IsLeftToRight) continue;
                if (index > 0) edges[index] |= ShortEdges(lines[index].Bounds, lines[index - 1].Bounds);
                if (index + 1 < lines.Count) edges[index] |= ShortEdges(lines[index].Bounds, lines[index + 1].Bounds);
            }
            return edges;
        }

        private static LineEdge ShortEdges(Rect line, Rect neighbor)
        {
            var height = Math.Max(line.Height, neighbor.Height);
            var verticalDistance = Math.Abs(line.Center.Y - neighbor.Center.Y);
            if (verticalDistance < height * .6 || verticalDistance > height * 4
                || HorizontalOverlap(line, neighbor) < Math.Min(line.Width, neighbor.Width) * .8) return LineEdge.None;

            var leftGap = line.Left - neighbor.Left;
            var rightGap = neighbor.Right - line.Right;
            return (leftGap >= height * .45 && leftGap <= height * 3.5 ? LineEdge.Left : LineEdge.None)
                | (rightGap >= height * .45 && rightGap <= height * 3.5 ? LineEdge.Right : LineEdge.None);
        }

        private static List<OcrLine>? ReadAtAnotherScale(Bitmap bitmap, CancellationToken token)
        {
            const int maximumSide = 2300;
            var size = bitmap.PixelSize;
            var extent = Math.Max(size.Width, size.Height);
            var scale = extent <= maximumSide / 1.5 ? 1.5 : .8;
            var alternateSize = new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)),
                Math.Max(1, (int)Math.Round(size.Height * scale)));
            if (alternateSize == size) return null;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var budget = ResourceBudget.Shared.Reserve("windows-system-ocr", PixelBytes(alternateSize), background: true);
                return Run(bitmap, deadline.Token, alternateSize);
            }
            catch (ResourceLimitException) { return null; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        }

        internal static void CompleteLines(List<OcrLine> lines, Func<List<OcrLine>?> readAlternate, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            JoinSplitLineEdges(lines);
            var edges = FindIncompleteLineEdges(lines);
            if (!Array.Exists(edges, edge => edge != LineEdge.None)) return;
            var remaining = PdfPageText.MaximumCharacters - lines.Sum(line => line.Words.Sum(word => word.Text.Length + 1));
            if (remaining <= 0 || readAlternate() is not { Count: > 0 } alternate) return;
            JoinSplitLineEdges(alternate);
            for (var index = 0; index < lines.Count; index++)
            {
                var edgesToRecover = edges[index];
                if (edgesToRecover == LineEdge.None) continue;
                token.ThrowIfCancellationRequested();
                var line = lines[index];
                // Choose the corresponding row in the same column, then verify
                // that the boundary and a neighboring word both match.
                var match = alternate.Where(candidate => candidate.IsLeftToRight && SameRow(line, candidate)
                        && HorizontalOverlap(candidate.Bounds, line.Bounds) >= line.Bounds.Width * .7)
                    .MaxBy(candidate => HorizontalOverlap(candidate.Bounds, line.Bounds));
                if (match is null) continue;
                var otherWords = lines.Where(other => !ReferenceEquals(other, line) && SameRow(line, other))
                    .SelectMany(other => other.Words).ToArray();

                if ((edgesToRecover & LineEdge.Left) != 0) AddMissingWords(left: true);
                if ((edgesToRecover & LineEdge.Right) != 0) AddMissingWords(left: false);

                void AddMissingWords(bool left)
                {
                    var boundary = left ? line.Words[0] : line.Words[^1];
                    var height = line.Bounds.Height;
                    var anchor = match.Words.FindIndex(word => SameWord(word, boundary));
                    var nearEdge = left ? line.Words.Skip(1).Take(2) : line.Words.Take(line.Words.Count - 1).TakeLast(2);
                    if (anchor < 0 || !nearEdge.Any(known => match.Words.Any(word => SameWord(word, known)))) return;

                    var direction = left ? -1 : 1;
                    var gap = match.Words[anchor].Bounds;
                    var edge = left ? line.Bounds.Left : line.Bounds.Right;
                    for (var offset = anchor + direction; (uint)offset < (uint)match.Words.Count; offset += direction)
                    {
                        var word = match.Words[offset];
                        var distance = left ? gap.Left - word.Bounds.Right : word.Bounds.Left - gap.Right;
                        var overlap = left ? word.Bounds.Right - edge : edge - word.Bounds.Left;
                        var reach = left ? edge - word.Bounds.Left : word.Bounds.Right - edge;
                        if (word.Bounds.Width <= 0 || word.Bounds.Height <= 0
                            || overlap > height * .12 || distance > height * 1.1 || reach > height * 3.5
                            || reach < height * .2 || word.Text.Length + 1 > remaining
                            || otherWords.Any(existing => existing.Bounds.Contains(word.Bounds.Center))) break;
                        line.Words.Insert(left ? 0 : line.Words.Count, word);
                        remaining -= word.Text.Length + 1;
                        gap = word.Bounds;
                    }

                    bool SameWord(OcrWord candidate, OcrWord known) => candidate.Text == known.Text
                        && Math.Abs(candidate.Bounds.Center.X - known.Bounds.Center.X) < height * .35
                        && Math.Abs(candidate.Bounds.Center.Y - known.Bounds.Center.Y) < height * .35;
                }
            }
        }

        private static bool SameRow(OcrLine body, OcrLine candidate) =>
            Math.Abs(candidate.Bounds.Center.Y - body.Bounds.Center.Y) < body.Bounds.Height * .5;

        private static double HorizontalOverlap(Rect first, Rect second) =>
            Math.Min(first.Right, second.Right) - Math.Max(first.Left, second.Left);

        private static List<OcrLine>? Run(Bitmap? bitmap, CancellationToken token, PixelSize? scaled = null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.Start(StartInfo(bitmap is null, scaled));
                if (process is null) return null;
                using var stop = token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                });
                // Drain output while supplying PNG bytes so neither pipe can deadlock.
                var receive = ReceiveAsync();
                var error = process.StandardError.ReadToEndAsync(token);
                try
                {
                    bitmap?.Save(process.StandardInput.BaseStream);
                    process.StandardInput.Close();
                    process.WaitForExitAsync(token).GetAwaiter().GetResult();
                    var result = receive.GetAwaiter().GetResult();
                    _ = error.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    return process.ExitCode == 0 ? result : null;
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try { process.Kill(entireProcessTree: true); }
                        catch (InvalidOperationException) { }
                        catch (Win32Exception) { }
                        process.WaitForExit();
                    }
                    // Do not release the request's budget while the child still owns pixels.
                    try { receive.GetAwaiter().GetResult(); }
                    catch (Exception failure) when (failure is IOException or OperationCanceledException or FormatException) { }
                    try { error.GetAwaiter().GetResult(); }
                    catch (Exception failure) when (failure is IOException or OperationCanceledException) { }
                }

                async Task<List<OcrLine>> ReceiveAsync()
                {
                    var lines = new List<OcrLine>();
                    var words = new List<OcrWord>();
                    var line = "";
                    var x = bitmap is not null && scaled is { } width ? (double)bitmap.PixelSize.Width / width.Width : 1;
                    var y = bitmap is not null && scaled is { } height ? (double)bitmap.PixelSize.Height / height.Height : 1;
                    while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } row)
                    {
                        var columns = row.Split('\t');
                        if (columns.Length == 2 && columns[0] == "engine")
                        { Trace.WriteLine("OCR: Windows.Media.Ocr " + columns[1]); continue; }
                        if (columns.Length != 6 || bitmap is null) continue;
                        var word = Encoding.UTF8.GetString(Convert.FromBase64String(columns[5]));
                        if (!PdfPageText.HasText(word)) continue;
                        var values = columns.Skip(1).Take(4).Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                        if (values.Any(value => !double.IsFinite(value))) throw new FormatException("Invalid OCR bounds.");
                        if (line != columns[0] && words.Count > 0)
                        {
                            lines.Add(new(words));
                            words = [];
                        }
                        line = columns[0];
                        words.Add(new(word, new Rect(values[0] * x, values[1] * y, values[2] * x, values[3] * y)));
                    }
                    if (words.Count > 0) lines.Add(new(words));
                    return lines;
                }
            }
            catch (Exception failure) when (failure is IOException or Win32Exception or UnauthorizedAccessException or FormatException)
            {
                token.ThrowIfCancellationRequested();
                Trace.WriteLine("Windows system OCR unavailable: " + failure.Message);
                return null;
            }
        }

        private const string Command = """
            $ErrorActionPreference='Stop'
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            try {
                Add-Type -AssemblyName System.Runtime.WindowsRuntime
                $ocr=[Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
                $engine=$ocr::TryCreateFromUserProfileLanguages()
                if($null -eq $engine){exit 3}
                [Console]::WriteLine("engine`t"+$engine.RecognizerLanguage.LanguageTag)
                if($env:LAZYCAT_OCR_PROBE -eq '1'){exit 0}
                $asTask=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
                    $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetParameters().Count -eq 1 -and
                    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
                } | Select-Object -First 1
                function Await($operation,$type) {
                    $task=$asTask.MakeGenericMethod($type).Invoke($null,@($operation))
                    $task.GetAwaiter().GetResult()
                }
                $bytes=[IO.MemoryStream]::new()
                try {
                    [Console]::OpenStandardInput().CopyTo($bytes)
                    $bytes.Position=0
                    $random=[System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($bytes)
                    $decoderType=[Windows.Graphics.Imaging.BitmapDecoder,Windows.Foundation,ContentType=WindowsRuntime]
                    $decoder=Await ($decoderType::CreateAsync($random)) $decoderType
                    if($decoder.PixelWidth -gt $ocr::MaxImageDimension -or $decoder.PixelHeight -gt $ocr::MaxImageDimension){exit 3}
                    $bitmapType=[Windows.Graphics.Imaging.SoftwareBitmap,Windows.Foundation,ContentType=WindowsRuntime]
                    $format=[Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8
                    $alpha=[Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied
                    if($env:LAZYCAT_OCR_WIDTH) {
                        $transform=[Windows.Graphics.Imaging.BitmapTransform,Windows.Foundation,ContentType=WindowsRuntime]::new()
                        $transform.ScaledWidth=[uint32]$env:LAZYCAT_OCR_WIDTH
                        $transform.ScaledHeight=[uint32]$env:LAZYCAT_OCR_HEIGHT
                        if([Math]::Max($transform.ScaledWidth,$transform.ScaledHeight) -gt $ocr::MaxImageDimension){exit 3}
                        $transform.InterpolationMode=[Windows.Graphics.Imaging.BitmapInterpolationMode]::Cubic
                        $bitmap=Await ($decoder.GetSoftwareBitmapAsync($format,$alpha,$transform,
                            [Windows.Graphics.Imaging.ExifOrientationMode]::IgnoreExifOrientation,
                            [Windows.Graphics.Imaging.ColorManagementMode]::DoNotColorManage)) $bitmapType
                    } else {
                        $bitmap=Await ($decoder.GetSoftwareBitmapAsync($format,$alpha)) $bitmapType
                    }
                    try {
                        $result=Await ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime])
                        $line=0; $characters=0
                        foreach($row in $result.Lines){
                            foreach($word in $row.Words){
                                $characters += $word.Text.Length+1
                                if($characters -gt 100000){exit 4}
                                $box=$word.BoundingRect
                                $encoded=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($word.Text))
                                [Console]::WriteLine([string]::Join("`t",@($line,
                                    $box.X.ToString('R',[Globalization.CultureInfo]::InvariantCulture),
                                    $box.Y.ToString('R',[Globalization.CultureInfo]::InvariantCulture),
                                    $box.Width.ToString('R',[Globalization.CultureInfo]::InvariantCulture),
                                    $box.Height.ToString('R',[Globalization.CultureInfo]::InvariantCulture),$encoded)))
                            }
                            $line++
                        }
                    } finally {$bitmap.Dispose()}
                } finally {$bytes.Dispose()}
                exit 0
            } catch {[Console]::Error.WriteLine('Windows OCR unavailable: '+$_.Exception.Message); exit 3}
            """;
    }
}
