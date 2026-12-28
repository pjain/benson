using Benson.Core.Abstractions;
using Benson.Core.Models;

namespace Benson.Core.Brain;

internal enum ArrangeResult
{
    Arranged,
    /// <summary>On its side, with a size of its own: wider than the half it was given, or a window that cannot grow.</summary>
    OwnSize,
    NoWindow,
    StillFullScreen,
    DidNotMove
}

/// <param name="Frame">Where the window is, when that is not where it was sent.</param>
internal readonly record struct ArrangeOutcome(ArrangeResult Result, RectD Frame = default, bool LeftFullScreen = false)
{
    public bool Worked => Result is ArrangeResult.Arranged or ArrangeResult.OwnSize;

    /// <summary>Said when a spoken "snap left" did not work; nothing is said when it did.</summary>
    public string Reply(string app) => Result switch
    {
        ArrangeResult.NoWindow => $"{app} has no window to move.",
        ArrangeResult.StillFullScreen => $"I couldn't get {app} out of full screen.",
        ArrangeResult.DidNotMove => $"{app} didn't let me move its window.",
        _ => string.Empty
    };

    /// <summary>The result line a model reads.</summary>
    public string Detail(WindowTileLayout layout, string app) => Result switch
    {
        ArrangeResult.Arranged => $"{app} is {WindowArranger.Place(layout)} now (checked){(LeftFullScreen ? ", out of full screen" : "")}",
        ArrangeResult.OwnSize => $"{app} is {WindowArranger.Place(layout)} now (checked), but keeps its own size: {(int)Frame.Width}x{(int)Frame.Height}",
        ArrangeResult.StillFullScreen => $"{app} did not leave full screen, so its window can't be moved",
        ArrangeResult.DidNotMove => $"{app}'s window did not move: it is still at {(int)Frame.X},{(int)Frame.Y}, {(int)Frame.Width}x{(int)Frame.Height}",
        _ => $"{app} has no window to arrange"
    };
}

/// <summary>
/// Puts one window on a half, in a corner or across the screen, and reports what the window did. An app may
/// refuse a size or put its window back, and one in full screen does not move at all. So that leaves full screen first,
/// and the window's own frame decides whether it worked.
/// </summary>
internal static class WindowArranger
{
    /// <summary>How far an edge may be off: terminals round to whole characters, and tiled windows may keep a margin.</summary>
    private const double Tolerance = 24;
    private const int LeaveFullScreenMs = 4_000, AskAgainMs = 1_500;
    private const int Tries = 3;

    private static string[] Words(string? raw) =>
        string.Concat((raw ?? string.Empty).ToLowerInvariant().Select(static c => char.IsLetter(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// "left", "right half", "tile left", "top-left corner", "full": what a model may write. Half without a side is the left
    /// half. Null for anything else.
    /// </summary>
    public static WindowTileLayout? LayoutOf(string? raw)
    {
        var words = Words(raw);
        bool isLeft = words.Contains("left"), isRight = !isLeft && words.Contains("right");
        if (words.Any(static w => w is "top" or "upper")) return isLeft ? WindowTileLayout.TopLeft : isRight ? WindowTileLayout.TopRight : WindowTileLayout.TopHalf;
        if (words.Any(static w => w is "bottom" or "lower")) return isLeft ? WindowTileLayout.BottomLeft : isRight ? WindowTileLayout.BottomRight : WindowTileLayout.BottomHalf;
        return isLeft ? WindowTileLayout.LeftHalf
            : isRight ? WindowTileLayout.RightHalf
            : words.Contains("half") ? WindowTileLayout.LeftHalf
            : words.Any(static w => w is "max" or "maximize" or "maximise" or "full" or "fill" or "zoom") ? WindowTileLayout.Maximize
            : null;
    }

    private static readonly HashSet<string> PlaceWords =
    [
        "left", "right", "top", "upper", "bottom", "lower", "half", "side", "corner", "quarter", "tile", "snap", "move", "the", "of", "on", "in", "to", "screen",
        "window", "max", "maximize", "maximise", "full", "fill", "zoom"
    ];

    /// <summary>Nothing but a place, so it names no app or window: "right half" does, "Top stories" doesn't.</summary>
    public static bool IsOnlyAPlace(string? raw) => LayoutOf(raw) is not null && Words(raw).All(PlaceWords.Contains);

    /// <summary>What a model writes for it: "left", "top_right".</summary>
    public static string Key(WindowTileLayout layout) => layout switch
    {
        WindowTileLayout.LeftHalf => "left",
        WindowTileLayout.RightHalf => "right",
        WindowTileLayout.TopHalf => "top",
        WindowTileLayout.BottomHalf => "bottom",
        WindowTileLayout.TopLeft => "top_left",
        WindowTileLayout.TopRight => "top_right",
        WindowTileLayout.BottomLeft => "bottom_left",
        WindowTileLayout.BottomRight => "bottom_right",
        _ => "maximize"
    };

    /// <summary>The words that name this place. A model may well write a place that nobody has said yet.</summary>
    public static string[] OwnWords(WindowTileLayout layout) => layout == WindowTileLayout.Maximize ? [] : Key(layout).Split('_');

    /// <summary>How often each word was said.</summary>
    public static Dictionary<string, int> WordCounts(string said) => Words(said).GroupBy(static w => w).ToDictionary(static g => g.Key, static g => g.Count());

    public static bool IsFull(string word) => word is "max" or "maximize" or "maximise" or "full" or "fill" or "zoom" or "fullscreen";

    private static bool IsRight(WindowTileLayout layout) => layout is WindowTileLayout.RightHalf or WindowTileLayout.TopRight or WindowTileLayout.BottomRight;
    private static bool IsBottom(WindowTileLayout layout) => layout is WindowTileLayout.BottomHalf or WindowTileLayout.BottomLeft or WindowTileLayout.BottomRight;
    private static bool IsCorner(WindowTileLayout layout) => layout is WindowTileLayout.TopLeft or WindowTileLayout.TopRight or WindowTileLayout.BottomLeft or WindowTileLayout.BottomRight;

    /// <summary>Where the window belongs in <paramref name="area"/>, the screen without the taskbar and panels.</summary>
    public static RectD FrameIn(WindowTileLayout layout, RectD area)
    {
        double halfWidth = Math.Floor(area.Width / 2), halfHeight = Math.Floor(area.Height / 2);
        var frame = area;
        if (layout is WindowTileLayout.LeftHalf or WindowTileLayout.RightHalf || IsCorner(layout))
            frame = IsRight(layout) ? frame with { X = area.X + halfWidth, Width = area.Width - halfWidth } : frame with { Width = halfWidth };
        if (layout is WindowTileLayout.TopHalf or WindowTileLayout.BottomHalf || IsCorner(layout))
            frame = IsBottom(layout) ? frame with { Y = area.Y + halfHeight, Height = area.Height - halfHeight } : frame with { Height = halfHeight };
        return frame;
    }

    public static string Place(WindowTileLayout layout) => layout switch
    {
        WindowTileLayout.Maximize => "across the screen",
        _ when IsCorner(layout) => $"in the {Key(layout).Replace('_', ' ')} corner",
        _ => $"on the {Key(layout)} half"
    };

    /// <summary>Benson is only the bar at the top of the screen, so there is nothing of its own to put on a side.</summary>
    public static bool IsBenson(string? target) => target?.Trim().ToLowerInvariant() is "benson" or "benson.exe" or "jarvis";

    private static bool Fits(RectD frame, RectD wanted) =>
        Math.Abs(frame.Left - wanted.Left) <= Tolerance && Math.Abs(frame.Right - wanted.Right) <= Tolerance &&
        Math.Abs(frame.Top - wanted.Top) <= Tolerance && Math.Abs(frame.Bottom - wanted.Bottom) <= Tolerance;

    /// <summary>On the side it was asked to be on, whatever its size.</summary>
    private static bool IsInPlace(RectD frame, WindowTileLayout layout, RectD area)
    {
        var wanted = FrameIn(layout, area);
        bool isAcross = IsRight(layout)
            ? Math.Abs(frame.Right - area.Right) <= Tolerance || Math.Abs(frame.Left - wanted.Left) <= Tolerance && frame.Right <= area.Right + Tolerance
            : Math.Abs(frame.Left - area.Left) <= Tolerance;
        bool isDown = IsBottom(layout)
            ? Math.Abs(frame.Bottom - area.Bottom) <= Tolerance || Math.Abs(frame.Top - wanted.Top) <= Tolerance && frame.Bottom <= area.Bottom + Tolerance
            : Math.Abs(frame.Top - area.Top) <= Tolerance;
        return isAcross && isDown;
    }

    public static async Task<ArrangeOutcome> RunAsync(WindowTileLayout layout, IArrangedWindow window)
    {
        if (window.State() is not { } now) return new(ArrangeResult.NoWindow);
        if (now.IsMinimized)
        {
            // Minimized it takes a new frame without showing it, so it comes back first.
            window.BringBack();
            for (int i = 0; i < 20 && now.IsMinimized; i++)
            {
                await window.PauseAsync(100).ConfigureAwait(false);
                now = window.State() ?? now;
            }
        }
        bool wasFullScreen = now.IsFullScreen;
        if (wasFullScreen)
        {
            window.LeaveFullScreen();
            for (int waited = 0; now.IsFullScreen;)
            {
                if (waited >= LeaveFullScreenMs) return new(ArrangeResult.StillFullScreen);
                await window.PauseAsync(100).ConfigureAwait(false);
                waited += 100;
                // Asked while the window was still coming forward, it is ignored: ask again.
                if (waited % AskAgainMs == 0) window.LeaveFullScreen();
                now = window.State() ?? now;
            }
        }

        var area = now.Area;
        var wanted = FrameIn(layout, area);
        for (int attempt = 1; attempt <= Tries; attempt++)
        {
            // The system has keys for the left, the right and the whole screen only.
            if (attempt == Tries && layout is (WindowTileLayout.LeftHalf or WindowTileLayout.RightHalf or WindowTileLayout.Maximize)) window.TileWithSystem(layout);
            else window.Place(wanted);
            if (await SettleAsync(wanted, window).ConfigureAwait(false) is not { } settled) return new(ArrangeResult.NoWindow);
            now = settled;
            if (Fits(now.Frame, wanted)) return new(ArrangeResult.Arranged, LeftFullScreen: wasFullScreen);
            // A window with a smallest size: against the edge of its side instead of over the end of the screen.
            bool isTooWide = IsRight(layout) && now.Frame.Width > wanted.Width + Tolerance, isTooHigh = IsBottom(layout) && now.Frame.Height > wanted.Height + Tolerance;
            if (isTooWide || isTooHigh)
            {
                var fitting = wanted;
                if (isTooWide) fitting = fitting with { X = Math.Max(area.X, area.Right - now.Frame.Width), Width = now.Frame.Width };
                if (isTooHigh) fitting = fitting with { Y = Math.Max(area.Y, area.Bottom - now.Frame.Height), Height = now.Frame.Height };
                window.Place(fitting);
                await window.PauseAsync(50).ConfigureAwait(false);
                now = window.State() ?? now;
            }
            if (attempt > 1 && IsInPlace(now.Frame, layout, area)) return new(ArrangeResult.OwnSize, now.Frame);
        }
        return new(ArrangeResult.DidNotMove, now.Frame);
    }

    /// <summary>Reads the frame until it fits, and once more a moment later: some apps put their window back.</summary>
    private static async Task<WindowPlacement?> SettleAsync(RectD wanted, IArrangedWindow window)
    {
        var last = window.State();
        for (int i = 0; i < 6; i++)
        {
            if (last is { } state && Fits(state.Frame, wanted))
            {
                await window.PauseAsync(120).ConfigureAwait(false);
                if (window.State() is not { } again) return state;
                if (Fits(again.Frame, wanted)) return again;
                last = again;
            }
            await window.PauseAsync(50).ConfigureAwait(false);
            last = window.State() ?? last;
        }
        return last;
    }
}

/// <summary>The window being arranged, and what can be done to it.</summary>
internal interface IArrangedWindow
{
    /// <summary>Null when it is gone.</summary>
    WindowPlacement? State();
    void BringBack();
    void LeaveFullScreen();
    void Place(RectD frame);
    /// <summary>The system's own tiling, for a window that ignores a direct move.</summary>
    void TileWithSystem(WindowTileLayout layout);
    Task PauseAsync(int ms);
}

/// <summary>A real window.</summary>
internal sealed class LiveWindow(IAccessibilityEngine ax, IInputInjector input, IntPtr window, CancellationToken ct) : IArrangedWindow
{
    private int _keysPressed;

    private bool IsInFront => ax.GetFrontmostApp().MainWindowHandle == window;

    public WindowPlacement? State() => ax.PlacementOf(window);

    public void BringBack() => ax.ActivateWindow(window);

    public void LeaveFullScreen()
    {
        if (ax.LeaveFullScreen(window)) return;
        // Windows has no way to ask for this. The key goes to the app in front, so it is pressed only there.
        if (!IsInFront) ax.ActivateWindow(window);
        // F11 is for a browser or an editor in full screen, Escape for a video or a presentation.
        else input.PressKey(_keysPressed++ % 2 == 0 ? "f11" : "escape");
    }

    public void Place(RectD frame) => ax.PlaceWindow(window, frame);

    public void TileWithSystem(WindowTileLayout layout)
    {
        // The shortcut goes to the app in front.
        if (IsInFront) input.PressHotkey(["win", layout switch { WindowTileLayout.LeftHalf => "left", WindowTileLayout.RightHalf => "right", _ => "up" }]);
    }

    public Task PauseAsync(int ms) => Task.Delay(ms, ct);
}
