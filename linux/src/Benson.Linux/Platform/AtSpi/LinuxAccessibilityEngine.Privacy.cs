using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Linux.Platform.Apps;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>Which windows must not be in a picture of the screen, and where they are. Only X11 says where a window is.</summary>
internal sealed partial class LinuxAccessibilityEngine
{
    private (long At, List<(WindowOnScreen Window, AtspiRef Frame)> Windows)? _withoutPlace;
    private readonly Dictionary<AtspiRef, IntPtr> _numbers = [];

    /// <summary>What to paint over: what shows of the windows of hidden apps and pages.</summary>
    public List<RectD> PartsToPaintOver(IReadOnlySet<string> excluded)
    {
        // The live picture asks for this on every frame, and mostly there is nothing to hide.
        if (!VisibleWindows().Exists(w => MustStayOut(w.Title, w.App, excluded))) return [];
        // A list that is a moment old may say that a window is covered still.
        lock (_lock) _windowsCache = null;
        return WindowsInView.PartsOf(WindowsFromTop(), w => MustStayOut(w.Title, w.App, excluded));
    }

    /// <summary>
    /// The windows that a page can show in, for <see cref="SensitiveSiteGuard"/>. Without X11 nobody knows where they are, so every
    /// one that is open counts.
    /// </summary>
    public IReadOnlyList<WindowOnScreen> WindowsForPages() => _desktop is { } desktop
        ? [.. WindowsFromTop().Where(w => desktop.IsOnThisWorkspace((nuint)(long)w.App.MainWindowHandle))]
        : [.. WindowsWithoutPlace().Select(static w => w.Window)];

    /// <summary>An app that must not be in a picture and has a window open, when nobody knows where that is. Null when there is none.</summary>
    public string? InTheWayOfPictures(IReadOnlySet<string> excluded) => _desktop is not null ? null : WindowsWithoutPlace().Select(static w => w.Window)
        .FirstOrDefault(w => !PrivacyAppPolicy.IsSelf(w.App.AppName, w.App.ProcessName, w.App.Pid) && MustStayOut(w.Title, w.App, excluded))?.App.AppName;

    private static bool MustStayOut(string title, RunningAppInfo app, IReadOnlySet<string> excluded) => app.Pid != Environment.ProcessId &&
        (PrivacyAppPolicy.IsSystemSecurityOrSelf(app.ProcessName, app.Pid) ||
         PrivacyAppPolicy.IsPrivacyBlocked(app.AppName, app.ProcessName, excluded) ||
         (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, app.ProcessName, excluded)) ||
         SensitiveSiteGuard.Shared.IsPaintedOver(app.MainWindowHandle));

    /// <summary>The open windows as the accessibility bus tells them.</summary>
    private List<(WindowOnScreen Window, AtspiRef Frame)> WindowsWithoutPlace()
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_withoutPlace is { } known && now - known.At < 1_000) return known.Windows;
        }
        var read = GetClient(waitMs: 0) is { } client ? Run(() => ReadWindowsWithoutPlaceAsync(client), TimeSpan.FromSeconds(2)) : null;
        lock (_lock)
        {
            // While an app does not answer, what was open before counts.
            if (read is null) return _withoutPlace?.Windows ?? [];
            _withoutPlace = (now, read);
            return read;
        }
    }

    private async Task<List<(WindowOnScreen, AtspiRef)>> ReadWindowsWithoutPlaceAsync(AtspiClient client)
    {
        var open = new List<(WindowOnScreen, AtspiRef)>();
        foreach (var app in await client.GetChildrenAsync(AtspiRef.Desktop).ConfigureAwait(false))
        {
            var frames = await client.GetChildrenAsync(app).ConfigureAwait(false);
            if (frames.Count == 0) continue;
            int pid = await client.GetProcessIdAsync(app.Bus).ConfigureAwait(false);
            string told = await client.GetNameAsync(app).ConfigureAwait(false), process = AppIdentity.ProcessName(pid);
            string name = AppIdentity.FriendlyName(told, told, process, SafeEntries());
            foreach (var frame in frames.Take(20))
            {
                ulong states = await client.GetStatesAsync(frame).ConfigureAwait(false);
                if (!AtspiState.Has(states, AtspiState.Showing) || AtspiState.Has(states, AtspiState.Iconified)) continue;
                string title = await client.GetNameAsync(frame).ConfigureAwait(false);
                open.Add((new WindowOnScreen(new RunningAppInfo(pid, name, process.Length > 0 ? process : told, NumberOf(frame)), RectD.Empty, title, Covers: false), frame));
            }
        }
        return open;
    }

    /// <summary>A window has no number of its own there, and two of one app can have the same title.</summary>
    private IntPtr NumberOf(AtspiRef frame)
    {
        lock (_lock) return _numbers.TryGetValue(frame, out var known) ? known : _numbers[frame] = _numbers.Count + 1;
    }
}
