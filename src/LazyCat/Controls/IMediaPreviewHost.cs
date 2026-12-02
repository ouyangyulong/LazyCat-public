using Avalonia;
using Avalonia.Media;

namespace LazyCat.Controls;

// Playback stays platform-specific; the reader owns navigation and hold gestures.
public interface IMediaPreviewHost
{
    void Stop();
    void TogglePlayback();
    void ShowHoldIndicator(Point position, double progress, Color color);
    void HideHoldIndicator();
}
