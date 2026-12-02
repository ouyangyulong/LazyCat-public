using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Input;
using LazyCat.Core;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private readonly Dictionary<Key, long> turnKeysDown = [];
    private readonly LatestWorkQueue heldTurnKeyWork = new();
    private Key? heldTurnKey;
    private TaskCompletionSource? heldTurnRelease;
    private long lastTurnKeyPress;
    private int rapidTurnKeyPresses;
    private bool keyboardTurnDrain, keyboardBurstPending;
    private Action? promoteKeyboardPreview;

    internal static bool IsTurnArrow(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down;

    internal void TurnKeyDown(Key key, bool repeat, bool physical)
    {
        if (!IsTurnArrow(key) || repeat || !CanUseTurnKeys()) return;
        var pressed = Stopwatch.GetTimestamp();
        if (!turnKeysDown.TryAdd(key, pressed)) return;
        var direction = key switch
        {
            Key.Left => Direction.LogicalFromPhysical(-1),
            Key.Right => Direction.LogicalFromPhysical(1),
            Key.Up => -1,
            _ => 1
        };

        StopHeldTurnKey();
        heldTurnKey = key;
        var rapid = lastTurnKeyPress != 0 && Stopwatch.GetElapsedTime(lastTurnKeyPress, pressed).TotalMilliseconds
            <= PageTurnController.InputDelayMilliseconds;
        rapidTurnKeyPresses = rapid ? Math.Min(rapidTurnKeyPresses + 1, PageTurnController.KeyboardBurstPressCount) : 1;
        lastTurnKeyPress = pressed;
        _ = QueuePageTurn(direction, keyboard: true, burst: rapidTurnKeyPresses >= PageTurnController.KeyboardBurstPressCount);
        _ = heldTurnKeyWork.Replace(token => RepeatHeldTurnKeyAsync(key, direction, pressed, physical, token));
    }

    internal void TurnKeyUp(Key key)
    {
        turnKeysDown.Remove(key);
        if (heldTurnKey == key) StopHeldTurnKey();
    }

    internal void ClearTurnKeys()
    {
        StopHeldTurnKey();
        turnKeysDown.Clear();
        lastTurnKeyPress = 0;
        rapidTurnKeyPresses = 0;
    }

    private void StopHeldTurnKey()
    {
        heldTurnKey = null;
        heldTurnKeyWork.Cancel();
        var released = heldTurnRelease;
        heldTurnRelease = null;
        released?.TrySetResult();
    }

    private bool CanUseTurnKeys() => !Scrolls && Document is not null && engine is not null && Interaction.CanTurn
        && KeyboardInputAllowed?.Invoke() != false && EnsureSourceCurrent();

    private async Task RepeatHeldTurnKeyAsync(Key key, int direction, long pressed, bool physical, CancellationToken token)
    {
        var windows = physical && OperatingSystem.IsWindows();
        var repeatAt = (double)PageTurnController.KeyboardHoldMilliseconds;
        try
        {
            while (heldTurnKey == key && turnKeysDown.GetValueOrDefault(key) == pressed)
            {
                var elapsed = Stopwatch.GetElapsedTime(pressed).TotalMilliseconds;
                var remaining = repeatAt - elapsed;
                if (remaining > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(windows ? Math.Min(30, remaining) : remaining), token);
                    token.ThrowIfCancellationRequested();
                    // The focused WebView can hide before receiving keyup. Only
                    // poll a physical key already initiated in this reading view.
                    if (windows && !WindowsTurnKeyIsDown(key)) { TurnKeyUp(key); return; }
                    continue;
                }
                if (!CanUseTurnKeys()) { TurnKeyUp(key); return; }
                if (!ready || turnRequests.HasPending || (direction > 0 ? CanTurnNext : CanTurnPrevious))
                {
                    heldTurnRelease ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = QueuePageTurn(direction, keyboard: true, burst: true);
                }
                repeatAt = elapsed + PageTurnController.DurationMilliseconds;
            }
        }
        finally
        {
            if (heldTurnKey == key && turnKeysDown.GetValueOrDefault(key) == pressed && heldTurnRelease is not null)
                TurnKeyUp(key);
        }
    }

    private async Task WaitForKeyboardBurstAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (heldTurnRelease is { } release) { await release.Task.WaitAsync(token); continue; }
            if (lastTurnKeyPress == 0) return;
            var remaining = PageTurnController.InputDelayMilliseconds - Stopwatch.GetElapsedTime(lastTurnKeyPress).TotalMilliseconds;
            if (remaining <= 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(remaining), token);
        }
    }

    private static bool WindowsTurnKeyIsDown(Key key) => GetAsyncKeyState(key switch
    {
        Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, _ => 0x28
    }) < 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
