using System.Diagnostics;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Windows.Native;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Uia = System.Windows.Automation;
using Win = System.Windows;

namespace Benson.Windows.Hands;

/// <summary>
/// Windows UI Automation (<see cref="System.Windows.Automation"/>) engine providing bounded tree
/// snapshots, password/sensitive field masking rects, HUD-piercing hit testing, safe selected-text
/// reading, menu bar caching/invocation, discrete background press, and DWM-border-compensated
/// window tiling.
/// </summary>
public sealed class WindowsAccessibilityEngine : IAccessibilityEngine
{
    private const int MaxVisitedNodes = 750;
    private const long SnapshotDeadlineMs = 220;
    private const int MaxMenuItems = 260;
    private const int MaxMenuDepth = 4;
    private const long MenuDeadlineMs = 220;
    private const long MenuCacheTtlMs = 10_000;
    private const int MaxSelectedTextChars = 2500;
    private const long ProcessCacheTtlMs = 5_000;

    private static readonly string[] SensitiveFieldHints =
    [
        "password", "passcode", "pin", "cvv", "cvc", "otp",
        "secret", "api key", "private key", "token"
    ];

    private static readonly HashSet<int> InteractiveControlTypes =
    [
        Uia.ControlType.Button.Id,
        Uia.ControlType.Edit.Id,
        Uia.ControlType.Document.Id,
        Uia.ControlType.CheckBox.Id,
        Uia.ControlType.RadioButton.Id,
        Uia.ControlType.ComboBox.Id,
        Uia.ControlType.Hyperlink.Id,
        Uia.ControlType.TabItem.Id,
        Uia.ControlType.MenuItem.Id,
        Uia.ControlType.ListItem.Id,
        Uia.ControlType.TreeItem.Id,
        Uia.ControlType.Slider.Id,
        Uia.ControlType.SplitButton.Id,
        Uia.ControlType.Spinner.Id,
        Uia.ControlType.DataItem.Id,
        Uia.ControlType.ToolBar.Id,
        Uia.ControlType.Tab.Id
    ];

    private static readonly HashSet<int> DiscretePressableControlTypes =
    [
        Uia.ControlType.Button.Id,
        Uia.ControlType.CheckBox.Id,
        Uia.ControlType.RadioButton.Id,
        Uia.ControlType.Hyperlink.Id,
        Uia.ControlType.TabItem.Id,
        Uia.ControlType.MenuItem.Id,
        Uia.ControlType.ListItem.Id,
        Uia.ControlType.TreeItem.Id
    ];

    private static readonly HashSet<int> PositionalOrTextControlTypes =
    [
        Uia.ControlType.Slider.Id,
        Uia.ControlType.ScrollBar.Id,
        Uia.ControlType.Edit.Id,
        Uia.ControlType.Document.Id,
        Uia.ControlType.ComboBox.Id,
        Uia.ControlType.Thumb.Id,
        Uia.ControlType.Spinner.Id
    ];

    private static readonly HashSet<int> LeafControlTypes =
    [
        Uia.ControlType.Text.Id,
        Uia.ControlType.Image.Id,
        Uia.ControlType.CheckBox.Id,
        Uia.ControlType.RadioButton.Id,
        Uia.ControlType.Separator.Id
    ];

    private static readonly object ProcessCacheLock = new();
    private static readonly Dictionary<int, (string ProcessName, string AppName, long ExpiresAt)> ProcessCache = [];

    private readonly PopoverMetricsState _metrics;
    private readonly object _lock = new();
    private readonly Dictionary<int, (Uia.AutomationElement Element, AXNodeSnapshot Snapshot)> _cache = [];
    private IReadOnlySet<string> _liveExcludedApps = PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps);
    private (int Pid, long ExpiresAt, List<CachedMenuItem> Items)? _menuCache;
    private AccessibilitySnapshot? _lastSnapshot;

    private sealed record CachedMenuItem(string Title, string FullPath, Uia.AutomationElement Element);

    public WindowsAccessibilityEngine(PopoverMetricsState metrics)
    {
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
    }

    public bool HasPermission => true;

    public void UpdateExcludedApps(IReadOnlySet<string> excluded)
    {
        var copy = excluded is null
            ? PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps)
            : new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            _liveExcludedApps = copy;
            _menuCache = null;
            _cache.Clear();
            _lastSnapshot = null;
        }
    }

    private IReadOnlySet<string> GetLiveExcludedApps()
    {
        lock (_lock) return _liveExcludedApps;
    }

    public RectD? GetFocusedElementBounds(IReadOnlySet<string>? excludedAppNames = null, bool privacyShieldEnabled = true)
    {
        try
        {
            var front = GetFrontmostApp();
            if (front.Pid <= 0 || front.MainWindowHandle == IntPtr.Zero) return null;
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid)) return null;
            var excluded = excludedAppNames ?? GetLiveExcludedApps();
            if (privacyShieldEnabled && PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, excluded))
                return null;

            var sw = Stopwatch.StartNew();
            var focused = Uia.AutomationElement.FocusedElement;
            if (focused is null) return null;
            RectD? focusedRect = ToFiniteRect(focused.Current.BoundingRectangle);

            var walker = Uia.TreeWalker.ControlViewWalker;
            var current = focused;
            int mainHwnd = unchecked((int)front.MainWindowHandle.ToInt64());
            for (int i = 0; i < 5 && sw.ElapsedMilliseconds < 60; i++)
            {
                Uia.AutomationElement? parent;
                try { parent = walker.GetParent(current); }
                catch { break; }
                if (parent is null || Equals(parent, Uia.AutomationElement.RootElement)) break;

                Uia.AutomationElement.AutomationElementInformation cur;
                try { cur = parent.Current; }
                catch { break; }
                if (cur.NativeWindowHandle == mainHwnd && mainHwnd != 0) break;

                bool isDialog = (cur.ControlType.Id == Uia.ControlType.Window.Id && cur.NativeWindowHandle != mainHwnd)
                    || (cur.LocalizedControlType?.Contains("dialog", StringComparison.OrdinalIgnoreCase) ?? false);
                if (isDialog && ToFiniteRect(cur.BoundingRectangle) is { Width: >= 120 and <= 1400, Height: >= 80 and <= 1200 } dr)
                    return dr;
                current = parent;
            }

            return focusedRect is { Width: >= 16, Height: >= 12 } fr ? fr : null;
        }
        catch
        {
            return null;
        }
    }

    public bool IsSecureInputEnabled()
    {
        try
        {
            var focused = Uia.AutomationElement.FocusedElement;
            if (focused is null) return false;
            var cur = focused.Current;
            if (cur.IsPassword) return true;
            int typeId = cur.ControlType.Id;
            bool isInputLike = typeId == Uia.ControlType.Edit.Id ||
                               typeId == Uia.ControlType.Document.Id ||
                               typeId == Uia.ControlType.ComboBox.Id ||
                               typeId == Uia.ControlType.Custom.Id;
            if (isInputLike && ContainsSensitiveHint(cur.Name, cur.AutomationId, cur.HelpText))
            {
                return true;
            }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (Uia.ElementNotAvailableException)
        {
            return false;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070005))
        {
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public RunningAppInfo GetFrontmostApp()
    {
        IntPtr hwnd = Win32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return new RunningAppInfo(0, string.Empty, string.Empty, IntPtr.Zero);
        }

        var (pid, procName, appName) = ResolveEffectiveWindowProcess(hwnd);
        if (pid <= 0)
        {
            return new RunningAppInfo(0, string.Empty, string.Empty, hwnd);
        }

        return new RunningAppInfo(pid, appName, procName, hwnd);
    }

    public string FocusedWindowHint(int pid)
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            var (fgPid, _, _) = ResolveEffectiveWindowProcess(fg);
            _ = Win32.GetWindowThreadProcessId(fg, out uint rawFgPid);
            if (pid <= 0 || fgPid == pid || (int)rawFgPid == pid)
            {
                string title = Win32.ReadWindowText(fg);
                if (!string.IsNullOrEmpty(title)) return title;
            }
        }

        if (pid <= 0) return string.Empty;
        IntPtr hwnd = FindPrimaryWindowForPid(pid);
        return hwnd != IntPtr.Zero ? Win32.ReadWindowText(hwnd) : string.Empty;
    }

    public AccessibilitySnapshot CaptureFrontmostSnapshot(
        int maxElements = 90,
        int maxDepth = 9,
        IReadOnlySet<string>? excludedAppNames = null)
    {
        int cap = Math.Clamp(maxElements, 1, 250);
        int depthCap = Math.Clamp(maxDepth, 1, 16);
        var excluded = excludedAppNames ?? GetLiveExcludedApps();

        var front = GetFrontmostApp();
        bool secureInput = IsSecureInputEnabled();
        RectD? windowFrame = null;
        if (front.MainWindowHandle != IntPtr.Zero && Win32.TryGetVisibleWindowBounds(front.MainWindowHandle, out var wr))
        {
            windowFrame = new RectD(wr.Left, wr.Top, wr.Width, wr.Height);
        }

        if (front.Pid <= 0 || front.MainWindowHandle == IntPtr.Zero)
        {
            var empty = new AccessibilitySnapshot(front.Pid, front.AppName, front.ProcessName, string.Empty, windowFrame, [], [], false, secureInput);
            lock (_lock)
            {
                _cache.Clear();
                _lastSnapshot = empty;
            }
            return empty;
        }

        _ = Win32.GetWindowThreadProcessId(front.MainWindowHandle, out uint rawFrontPidU);
        int rawFrontPid = (int)rawFrontPidU;
        string winTitle = Win32.ReadWindowText(front.MainWindowHandle);

        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, excluded) ||
            (!string.IsNullOrEmpty(winTitle) && PrivacyAppPolicy.IsPrivacyBlocked(winTitle, front.ProcessName, excluded)))
        {
            var blocked = new AccessibilitySnapshot(front.Pid, front.AppName, front.ProcessName, string.Empty, windowFrame, [], [], IsPrivacyBlocked: true, IsSecureInput: secureInput);
            lock (_lock)
            {
                _cache.Clear();
                _lastSnapshot = blocked;
            }
            return blocked;
        }
        var nodes = new List<AXNodeSnapshot>(Math.Min(cap, 96));
        var secureRects = new List<RectD>();
        var newCache = new Dictionary<int, (Uia.AutomationElement, AXNodeSnapshot)>(Math.Min(cap, 96));

        var sw = Stopwatch.StartNew();
        int visited = 0;
        int nextId = 1;

        try
        {
            var root = Uia.AutomationElement.FromHandle(front.MainWindowHandle);
            if (root is not null)
            {
                var walker = Uia.TreeWalker.ControlViewWalker;
                var queue = new Queue<(Uia.AutomationElement El, int Depth)>(128);
                queue.Enqueue((root, 0));

                while (queue.Count > 0 && visited < MaxVisitedNodes && sw.ElapsedMilliseconds < SnapshotDeadlineMs)
                {
                    var (el, depth) = queue.Dequeue();
                    visited++;

                    Uia.AutomationElement.AutomationElementInformation cur;
                    try
                    {
                        cur = el.Current;
                    }
                    catch
                    {
                        continue;
                    }

                    int typeId = cur.ControlType.Id;
                    bool isPassword = cur.IsPassword;
                    bool isSensitive = isPassword || ContainsSensitiveHint(cur.Name, cur.AutomationId, cur.HelpText);
                    RectD? rect = ToFiniteRect(cur.BoundingRectangle);

                    if (isSensitive && rect is { Width: >= 4, Height: >= 4 } sr)
                    {
                        secureRects.Add(sr);
                    }

                    bool isOffscreen = false;
                    try { isOffscreen = cur.IsOffscreen; } catch { }

                    if (!isPassword && depth > 0 && !isOffscreen && rect is { Width: >= 4, Height: >= 4 } r && nodes.Count < cap)
                    {
                        string role = ShortControlRole(cur.ControlType);
                        string rawTitle = FirstNonEmpty(cur.Name, cur.HelpText, cur.AutomationId) ?? string.Empty;
                        bool isInteractive = InteractiveControlTypes.Contains(typeId);
                        bool isContentLeaf = (typeId == Uia.ControlType.Text.Id || typeId == Uia.ControlType.Image.Id) &&
                                             rawTitle.Length >= 2 && rawTitle.Length <= 80 &&
                                             r.Width <= 420 && r.Height <= 80;

                        if (isInteractive || isContentLeaf)
                        {
                            string safeTitle = isSensitive ? "[Sensitive Field]" : PrivacyRedactor.RedactText(rawTitle);
                            if (safeTitle.Length > 100) safeTitle = safeTitle[..100];

                            string? safeVal = null;
                            if (!isSensitive && (typeId == Uia.ControlType.Edit.Id ||
                                                 typeId == Uia.ControlType.ComboBox.Id ||
                                                 typeId == Uia.ControlType.Slider.Id ||
                                                 typeId == Uia.ControlType.CheckBox.Id ||
                                                 typeId == Uia.ControlType.RadioButton.Id))
                            {
                                string? rawVal = TryReadElementValue(el, typeId);
                                if (!string.IsNullOrEmpty(rawVal))
                                {
                                    safeVal = PrivacyRedactor.RedactText(rawVal);
                                    if (safeVal.Length > 80) safeVal = safeVal[..80];
                                }
                            }

                            if (safeTitle.Length > 0 || safeVal is not null || typeId == Uia.ControlType.Edit.Id || typeId == Uia.ControlType.Document.Id)
                            {
                                bool isFocused = false;
                                try { isFocused = cur.HasKeyboardFocus; } catch { }
                                bool? isEnabled = null;
                                try { isEnabled = cur.IsEnabled; } catch { }
                                bool? isSelected = TryReadElementSelected(el, typeId);
                                bool? isExpanded = TryReadElementExpanded(el, typeId);

                                int id = nextId++;
                                var snap = new AXNodeSnapshot(
                                    id,
                                    role,
                                    safeTitle,
                                    safeVal,
                                    (int)Math.Round(r.X),
                                    (int)Math.Round(r.Y),
                                    (int)Math.Round(r.Width),
                                    (int)Math.Round(r.Height),
                                    isFocused,
                                    isEnabled,
                                    isSelected,
                                    isExpanded);
                                nodes.Add(snap);
                                newCache[id] = (el, snap);
                            }
                        }
                    }

                    if (depth < depthCap && !LeafControlTypes.Contains(typeId) && !isPassword)
                    {
                        bool allowChildren = !isOffscreen ||
                                             typeId == Uia.ControlType.Window.Id ||
                                             typeId == Uia.ControlType.Pane.Id ||
                                             typeId == Uia.ControlType.ToolBar.Id ||
                                             typeId == Uia.ControlType.Tab.Id ||
                                             typeId == Uia.ControlType.MenuBar.Id;
                        if (allowChildren)
                        {
                            try
                            {
                                var child = walker.GetFirstChild(el);
                                while (child is not null && visited + queue.Count < MaxVisitedNodes * 2 && sw.ElapsedMilliseconds < SnapshotDeadlineMs)
                                {
                                    queue.Enqueue((child, depth + 1));
                                    child = walker.GetNextSibling(child);
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }

            // Always check the currently focused element so a deep password box past the node cap is still masked.
            if (secureInput)
            {
                try
                {
                    var focused = Uia.AutomationElement.FocusedElement;
                    if (focused is not null)
                    {
                        var fCur = focused.Current;
                        if (fCur.ProcessId == front.Pid || fCur.ProcessId == rawFrontPid)
                        {
                            var fr = ToFiniteRect(fCur.BoundingRectangle);
                            if (fr is { Width: >= 4, Height: >= 4 } fRect && !secureRects.Contains(fRect))
                            {
                                secureRects.Add(fRect);
                            }
                        }
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        var snapshot = new AccessibilitySnapshot(
            front.Pid,
            front.AppName,
            front.ProcessName,
            winTitle,
            windowFrame,
            nodes,
            secureRects,
            IsPrivacyBlocked: false,
            IsSecureInput: secureInput);

        lock (_lock)
        {
            _cache.Clear();
            foreach (var kv in newCache) _cache[kv.Key] = kv.Value;
            _lastSnapshot = snapshot;
        }
        return snapshot;
    }

    public AXNodeSnapshot? CachedNode(int id)
    {
        Uia.AutomationElement el;
        AXNodeSnapshot snap;
        lock (_lock)
        {
            if (!_cache.TryGetValue(id, out var entry))
            {
                return null;
            }
            el = entry.Element;
            snap = entry.Snapshot;
        }

        // Refresh live bounding rect when still available so cached clicks follow scrolled/relayout controls.
        if (TryReadFreshRect(el) is { Width: >= 2, Height: >= 2 } freshRect)
        {
            var refreshed = snap with
            {
                X = (int)Math.Round(freshRect.X),
                Y = (int)Math.Round(freshRect.Y),
                W = (int)Math.Round(freshRect.Width),
                H = (int)Math.Round(freshRect.Height)
            };
            lock (_lock)
            {
                if (_cache.TryGetValue(id, out var cur) && ReferenceEquals(cur.Element, el))
                {
                    _cache[id] = (el, refreshed);
                }
            }
            return refreshed;
        }

        return snap;
    }

    /// <summary>The control at a point, looking through Benson's own overlays.</summary>
    private (Uia.AutomationElement Element, int Pid)? ElementAt(PointD globalPoint)
    {
        var el = Uia.AutomationElement.FromPoint(new Win.Point(globalPoint.X, globalPoint.Y));
        if (el is null) return null;
        int pid = el.Current.ProcessId;
        if (pid == Environment.ProcessId && ShouldPierceSelfWindow(el, globalPoint))
        {
            // Pierce click-through transparent HUD overlays only; never pierce interactive self windows.
            var front = GetFrontmostApp();
            if (front.Pid > 0 && front.Pid != Environment.ProcessId && front.MainWindowHandle != IntPtr.Zero &&
                FindDeepestElementAtPoint(front.MainWindowHandle, globalPoint) is { } under)
            {
                return (under, front.Pid);
            }
        }
        return (el, pid);
    }

    public DialogFacts? DialogAt(PointD globalPoint)
    {
        try
        {
            if (ElementAt(globalPoint) is not { } found || !IsElementAllowed(found.Element, out _)) return null;
            var reader = LiveDialogReader();
            return reader.DialogAround(found.Element) is { } dialog ? reader.Read(dialog) : null;
        }
        catch
        {
            return null;
        }
    }

    public DialogFacts? DialogWithKeyboard(bool bySpace = false)
    {
        try
        {
            var focused = Uia.AutomationElement.FocusedElement;
            return focused is null || !IsElementAllowed(focused, out _) ? null : LiveDialogReader().ReadFocused(focused, bySpace);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads live dialogs. A slow app gets 350 ms in all.</summary>
    private static DialogReader<Uia.AutomationElement> LiveDialogReader()
    {
        var clock = Stopwatch.StartNew();
        var walker = Uia.TreeWalker.ControlViewWalker;
        return new DialogReader<Uia.AutomationElement>(
            el =>
            {
                try
                {
                    var cur = el.Current;
                    return (DialogPartOf(el, cur), cur.IsPassword ? string.Empty : cur.Name ?? string.Empty);
                }
                catch
                {
                    return (DialogPart.Other, string.Empty);
                }
            },
            el =>
            {
                try { return walker.GetParent(el); }
                catch { return null; }
            },
            el =>
            {
                var children = new List<Uia.AutomationElement>();
                try
                {
                    for (var child = walker.GetFirstChild(el); child is not null && children.Count < 80; child = walker.GetNextSibling(child))
                        children.Add(child);
                }
                catch
                {
                }
                return children;
            },
            dialog =>
            {
                try
                {
                    IntPtr button = Win32.DefaultDialogButton(new IntPtr(dialog.Current.NativeWindowHandle));
                    return button == IntPtr.Zero ? null : Uia.AutomationElement.FromHandle(button);
                }
                catch
                {
                    return null;
                }
            },
            () => clock.ElapsedMilliseconds > 350);
    }

    private static bool SaysItIsADialog(Uia.AutomationElement el)
    {
        try { return el.GetCurrentPropertyValue(Uia.AutomationElementIdentifiers.IsDialogProperty, ignoreDefaultValue: true) is true; }
        catch { return false; }
    }

    private static DialogPart DialogPartOf(Uia.AutomationElement el, Uia.AutomationElement.AutomationElementInformation cur)
    {
        int type = cur.ControlType.Id;
        // A web page's dialog is only a group, marked as a dialog. Older apps give it just the name of its type.
        if (SaysItIsADialog(el) || cur.LocalizedControlType?.Contains("dialog", StringComparison.OrdinalIgnoreCase) == true) return DialogPart.Dialog;
        if (type == Uia.ControlType.Window.Id)
        {
            bool isModal = el.TryGetCurrentPattern(Uia.WindowPattern.Pattern, out var raw) && raw is Uia.WindowPattern window && window.Current.IsModal;
            return isModal || cur.ClassName is "#32770" or "ContentDialog" ? DialogPart.Dialog : DialogPart.Group;
        }
        if (type == Uia.ControlType.Text.Id) return DialogPart.Text;
        if (type == Uia.ControlType.Button.Id || type == Uia.ControlType.SplitButton.Id) return DialogPart.Button;
        if (type == Uia.ControlType.Hyperlink.Id) return DialogPart.Link;
        if (type == Uia.ControlType.Pane.Id || type == Uia.ControlType.Group.Id || type == Uia.ControlType.Custom.Id ||
            type == Uia.ControlType.List.Id || type == Uia.ControlType.ListItem.Id) return DialogPart.Group;
        if (type == Uia.ControlType.Document.Id)
        {
            // A page holds the dialog's texts; an editor is a field of several lines.
            return el.TryGetCurrentPattern(Uia.ValuePattern.Pattern, out var value) && value is Uia.ValuePattern { Current.IsReadOnly: false }
                ? DialogPart.LongText
                : DialogPart.Group;
        }
        return DialogPart.Other;
    }

    public HitTestResult? HitTestElement(PointD globalPoint)
    {
        try
        {
            if (ElementAt(globalPoint) is not { } found) return null;
            var (el, pid) = found;

            var cur = el.Current;
            var (procName, appName) = ResolveProcessInfo(pid);
            if (PrivacyAppPolicy.NormalizeProcessName(procName).Equals("applicationframehost", StringComparison.Ordinal))
            {
                IntPtr rootHwnd = ResolveRootHwnd(el, globalPoint);
                if (rootHwnd != IntPtr.Zero)
                {
                    (pid, procName, appName) = ResolveEffectiveWindowProcess(rootHwnd);
                }
            }

            bool isPassword = cur.IsPassword || ContainsSensitiveHint(cur.Name, cur.AutomationId, cur.HelpText);
            string role = ShortControlRole(cur.ControlType);
            string rawTitle = FirstNonEmpty(cur.Name, cur.HelpText, cur.AutomationId) ?? string.Empty;
            RectD? rect = ToFiniteRect(cur.BoundingRectangle);

            // When hit-testing lands on an unlabeled decorative leaf (e.g. an icon inside a button/link),
            // promote up to two hops within the same process to report the clickable interactive control clearly.
            if (!isPassword &&
                !InteractiveControlTypes.Contains(cur.ControlType.Id) &&
                (rawTitle.Length == 0 || cur.ControlType.Id == Uia.ControlType.Image.Id || cur.ControlType.Id == Uia.ControlType.Text.Id))
            {
                try
                {
                    var walker = Uia.TreeWalker.ControlViewWalker;
                    var parent = walker.GetParent(el);
                    for (int hop = 0; hop < 2 && parent is not null; hop++)
                    {
                        var pCur = parent.Current;
                        if (pCur.ProcessId != cur.ProcessId || pCur.ControlType.Id == Uia.ControlType.Window.Id)
                        {
                            break;
                        }
                        if (pCur.IsPassword || ContainsSensitiveHint(pCur.Name, pCur.AutomationId, pCur.HelpText))
                        {
                            isPassword = true;
                            break;
                        }
                        if (InteractiveControlTypes.Contains(pCur.ControlType.Id))
                        {
                            string pTitle = FirstNonEmpty(pCur.Name, pCur.HelpText, pCur.AutomationId) ?? string.Empty;
                            if (pTitle.Length > 0 || rawTitle.Length == 0)
                            {
                                role = ShortControlRole(pCur.ControlType);
                                if (pTitle.Length > 0) rawTitle = pTitle;
                                rect = ToFiniteRect(pCur.BoundingRectangle) ?? rect;
                            }
                            break;
                        }
                        parent = walker.GetParent(parent);
                    }
                }
                catch
                {
                }
            }

            string title = isPassword
                ? "[Sensitive Field]"
                : PrivacyRedactor.RedactText(rawTitle);
            if (title.Length > 120) title = title[..120];
            return new HitTestResult(pid, appName, procName, role, title, rect, isPassword);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>What has the keyboard, unless it is a password field or in a protected or hidden app.</summary>
    private Uia.AutomationElement? FocusedElementIfReadable()
    {
        if (IsSecureInputEnabled()) return null;
        var focused = Uia.AutomationElement.FocusedElement;
        if (focused is null) return null;

        var cur = focused.Current;
        if (cur.IsPassword || ContainsSensitiveHint(cur.Name, cur.AutomationId, cur.HelpText))
        {
            return null;
        }

        int focusedPid = cur.ProcessId;
        var (procName, appName) = ResolveProcessInfo(focusedPid);
        if (PrivacyAppPolicy.NormalizeProcessName(procName).Equals("applicationframehost", StringComparison.Ordinal))
        {
            IntPtr hwnd = FindNativeWindowHandle(focused);
            if (hwnd != IntPtr.Zero)
            {
                IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
                (focusedPid, procName, appName) = ResolveEffectiveWindowProcess(root != IntPtr.Zero ? root : hwnd);
            }
        }
        return PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, focusedPid) ||
               PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, GetLiveExcludedApps())
            ? null
            : focused;
    }

    public FocusedField? ReadFocusedField()
    {
        try
        {
            if (FocusedElementIfReadable() is not { } focused) return null;
            var cur = focused.Current;
            string? value = null;
            if (focused.TryGetCurrentPattern(Uia.ValuePattern.Pattern, out var valuePattern) && valuePattern is Uia.ValuePattern vp)
            {
                if (vp.Current.IsReadOnly) return null;
                value = vp.Current.Value ?? string.Empty;
            }
            // A rich text field may keep its text only here. Without a value the text itself says whether it can be
            // changed: a web page cannot.
            if (string.IsNullOrEmpty(value) &&
                focused.TryGetCurrentPattern(Uia.TextPattern.Pattern, out var textPattern) && textPattern is Uia.TextPattern tp &&
                (value is not null || tp.DocumentRange.GetAttributeValue(Uia.TextPattern.IsReadOnlyAttribute) is false))
            {
                value = tp.DocumentRange.GetText(MaxFieldChars);
            }
            if (value is null) return null;
            string label = new[] { cur.Name, cur.HelpText }.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;
            bool isSearch = OutboundSendPolicy.Field(cur.LocalizedControlType, isSearchField: false) == MessageField.Search;
            return new FocusedField(value.Length <= MaxFieldChars ? value : value[^MaxFieldChars..], label, isSearch);
        }
        catch
        {
            return null;
        }
    }

    private const int MaxFieldChars = 20_000;

    public string? ReadSelectedTextIfSafe()
    {
        try
        {
            if (FocusedElementIfReadable() is not { } focused) return null;

            if (focused.TryGetCurrentPattern(Uia.TextPattern.Pattern, out var pat) && pat is Uia.TextPattern textPat)
            {
                var ranges = textPat.GetSelection();
                if (ranges is { Length: > 0 })
                {
                    string raw = ranges[0].GetText(MaxSelectedTextChars + 256) ?? string.Empty;
                    if (raw.Length == 0) return null;
                    string redacted = PrivacyRedactor.RedactText(raw).Trim();
                    if (redacted.Length == 0) return null;
                    return redacted.Length <= MaxSelectedTextChars ? redacted : redacted[..MaxSelectedTextChars];
                }
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public bool IsFocusedElementTextInput()
    {
        try
        {
            var focused = Uia.AutomationElement.FocusedElement;
            if (focused is null) return false;
            var cur = focused.Current;
            int id = cur.ControlType.Id;
            if (id == Uia.ControlType.Edit.Id ||
                id == Uia.ControlType.Document.Id ||
                id == Uia.ControlType.ComboBox.Id ||
                cur.IsPassword)
            {
                return true;
            }
            if (focused.TryGetCurrentPattern(Uia.ValuePattern.Pattern, out var pat) && pat is Uia.ValuePattern vp)
            {
                return !vp.Current.IsReadOnly;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public string? CachedMenuSummary(int pid)
    {
        if (pid <= 0) return null;
        var (procName, appName) = ResolveProcessInfo(pid);
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, GetLiveExcludedApps()))
        {
            return null;
        }

        var items = GetOrLoadMenuItems(pid);
        if (items.Count == 0) return null;
        return string.Join(", ", items.Take(24).Select(i => i.FullPath));
    }

    public ToolExecResult InvokeMenuItem(string query, int pid)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return new ToolExecResult(false, "Empty menu query");
        if (pid <= 0) pid = GetFrontmostApp().Pid;
        if (pid <= 0) return new ToolExecResult(false, "No active window");

        var (procName, appName) = ResolveProcessInfo(pid);
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, GetLiveExcludedApps()))
        {
            return new ToolExecResult(false, "Blocked by Privacy Shield");
        }

        var items = GetOrLoadMenuItems(pid);
        if (items.Count == 0)
        {
            return new ToolExecResult(false, $"No menu bar items exposed by {appName}");
        }

        static string Norm(string s) => s.Trim().Replace("...", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        string qLow = Norm(q);

        var match =
            items.FirstOrDefault(i => Norm(i.FullPath) == qLow) ??
            items.FirstOrDefault(i => Norm(i.Title) == qLow) ??
            items.FirstOrDefault(i => Norm(i.Title).StartsWith(qLow, StringComparison.Ordinal)) ??
            items.FirstOrDefault(i => Norm(i.FullPath).EndsWith($"> {qLow}", StringComparison.Ordinal)) ??
            items.FirstOrDefault(i => Norm(i.Title).Contains(qLow, StringComparison.Ordinal) || Norm(i.FullPath).Contains(qLow, StringComparison.Ordinal));

        if (match is null)
        {
            return new ToolExecResult(false, $"Menu item '{q}' not found in {appName}");
        }

        // Many menu items open a dialog, and some apps answer only once that dialog is closed.
        return PressOnce(match.Element) switch
        {
            PressOutcome.Pressed => new ToolExecResult(true, $"Menu '{match.FullPath}' invoked"),
            PressOutcome.Uncertain => PressCheck.Uncertain($"Menu '{match.FullPath}'"),
            _ => new ToolExecResult(false, $"Failed to invoke menu '{match.FullPath}'")
        };
    }

    public PressOutcome BackgroundPress(PointD globalPoint)
    {
        bool pressing = false;
        try
        {
            var el = Uia.AutomationElement.FromPoint(new Win.Point(globalPoint.X, globalPoint.Y));
            if (el is null) return PressOutcome.NotPressed;

            if (el.Current.ProcessId == Environment.ProcessId)
            {
                if (!ShouldPierceSelfWindow(el, globalPoint))
                {
                    return PressOutcome.NotPressed;
                }
                var front = GetFrontmostApp();
                if (front.Pid <= 0 || front.Pid == Environment.ProcessId || front.MainWindowHandle == IntPtr.Zero)
                {
                    return PressOutcome.NotPressed;
                }
                el = FindDeepestElementAtPoint(front.MainWindowHandle, globalPoint);
                if (el is null) return PressOutcome.NotPressed;
            }

            if (!IsElementAllowed(el, out _))
            {
                return PressOutcome.NotPressed;
            }

            if (PositionalOrTextControlTypes.Contains(el.Current.ControlType.Id))
            {
                return PressOutcome.NotPressed;
            }

            var walker = Uia.TreeWalker.ControlViewWalker;
            Uia.AutomationElement? current = el;
            for (int hop = 0; hop < 4 && current is not null; hop++)
            {
                var cur = current.Current;
                int typeId = cur.ControlType.Id;
                if (typeId == Uia.ControlType.Window.Id || PositionalOrTextControlTypes.Contains(typeId))
                {
                    break;
                }

                if (DiscretePressableControlTypes.Contains(typeId))
                {
                    var rect = ToFiniteRect(cur.BoundingRectangle);
                    if (rect is { } r && (r.Width > 360 || r.Height > 120))
                    {
                        return PressOutcome.NotPressed;
                    }
                    // On to what contains it only when this control was certainly not pressed: a row often does
                    // the same as the button in it.
                    pressing = true;
                    var outcome = PressOnce(current);
                    if (outcome != PressOutcome.NotPressed) return outcome;
                    pressing = false;
                }

                current = walker.GetParent(current);
            }
            return PressOutcome.NotPressed;
        }
        catch
        {
            return pressing ? PressOutcome.Uncertain : PressOutcome.NotPressed;
        }
    }

    public ToolExecResult Press(int id, bool backgroundOnly = false)
    {
        Uia.AutomationElement? el;
        AXNodeSnapshot? snap;
        lock (_lock)
        {
            if (!_cache.TryGetValue(id, out var entry))
            {
                return new ToolExecResult(false, $"UI element #{id} not found in cache");
            }
            el = entry.Element;
            snap = entry.Snapshot;
        }

        if (!IsElementAllowed(el, out string blockReason))
        {
            return new ToolExecResult(false, blockReason);
        }

        switch (PressOnce(el))
        {
            case PressOutcome.Pressed: return new ToolExecResult(true, $"Invoked UI element #{id}");
            case PressOutcome.Uncertain: return PressCheck.Uncertain($"Invoked UI element #{id}");
        }

        PointD? clickPoint = null;
        if (TryReadFreshRect(el) is { Width: >= 2, Height: >= 2 } freshRect)
        {
            clickPoint = freshRect.Center;
        }
        else if (snap is { W: > 0, H: > 0 })
        {
            var hit = HitTestElement(snap.Center);
            if (hit is not null && !TargetResolver.CachedCenterStillMatches(snap.Role, snap.Title, hit.Role, hit.Title))
            {
                return new ToolExecResult(false, $"UI element #{id} moved or is no longer at its previous position");
            }
            clickPoint = snap.Center;
        }

        if (clickPoint is { } targetPt)
        {
            if (!IsElementAllowed(el, out blockReason) || !IsPointAllowedForRawInput(targetPt, out blockReason))
            {
                return new ToolExecResult(false, blockReason);
            }
            Win32.SendTaggedLeftClick(targetPt.X, targetPt.Y, backgroundOnly);
            return new ToolExecResult(true, backgroundOnly
                ? $"Background clicked UI element #{id}"
                : $"Clicked center of UI element #{id}");
        }

        return new ToolExecResult(false, $"UI element #{id} does not support invoke");
    }

    public ToolExecResult SetValue(int id, string value, bool backgroundOnly = false)
    {
        if (IsSecureInputEnabled())
        {
            return new ToolExecResult(false, "Paused: secure password field is focused");
        }

        Uia.AutomationElement? el;
        AXNodeSnapshot? snap;
        lock (_lock)
        {
            if (!_cache.TryGetValue(id, out var entry))
            {
                return new ToolExecResult(false, $"UI element #{id} not found in cache");
            }
            el = entry.Element;
            snap = entry.Snapshot;
        }

        if (!IsElementAllowed(el, out string blockReason))
        {
            return new ToolExecResult(false, blockReason);
        }

        try
        {
            if (el.Current.IsPassword)
            {
                return new ToolExecResult(false, "Blocked: password input");
            }
            if (!backgroundOnly)
            {
                try { el.SetFocus(); } catch { }
            }
            if (el.TryGetCurrentPattern(Uia.ValuePattern.Pattern, out var pat) &&
                pat is Uia.ValuePattern vp &&
                !vp.Current.IsReadOnly)
            {
                vp.SetValue(value ?? string.Empty);
                return new ToolExecResult(true, $"Set value on UI element #{id}");
            }
        }
        catch (Exception ex)
        {
            return new ToolExecResult(false, $"SetValue #{id} failed: {ex.Message}");
        }

        PointD? focusPoint = TryReadFreshRect(el) is { Width: >= 2, Height: >= 2 } freshEditRect
            ? freshEditRect.Center
            : (snap is { W: > 0, H: > 0 } ? snap.Center : null);

        if (focusPoint is { } editPt)
        {
            if (!IsElementAllowed(el, out blockReason) || !IsPointAllowedForRawInput(editPt, out blockReason))
            {
                return new ToolExecResult(false, blockReason);
            }
            try { el.SetFocus(); } catch { }
            if (!backgroundOnly)
            {
                if (IsSecureInputEnabled())
                {
                    return new ToolExecResult(false, "Paused: secure password field is focused");
                }
                Win32.SendTaggedLeftClick(editPt.X, editPt.Y, preserveCursor: false);
            }
            return new ToolExecResult(false, $"UI element #{id} is read-only or lacks ValuePattern");
        }

        return new ToolExecResult(false, $"UI element #{id} lacks ValuePattern");
    }

    public AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return null;
        var excluded = GetLiveExcludedApps();
        var snap = snapshot ?? CaptureFrontmostSnapshot(maxElements: 100, maxDepth: 9, excludedAppNames: excluded);
        if (snap.IsPrivacyBlocked || IsSnapshotBlocked(snap, excluded) || snap.Nodes.Count == 0) return null;

        return snap.Nodes.FirstOrDefault(n => n.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
               ?? snap.Nodes.FirstOrDefault(n => n.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
               ?? snap.Nodes.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null)
    {
        string q = (query ?? string.Empty).Trim();
        var excluded = GetLiveExcludedApps();
        var snap = snapshot ?? CaptureFrontmostSnapshot(maxElements: 90, maxDepth: 9, excludedAppNames: excluded);
        if (snap.IsPrivacyBlocked || IsSnapshotBlocked(snap, excluded)) return null;
        var textInputs = snap.Nodes.Where(n =>
            n.Role.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
            n.Role.Equals("Document", StringComparison.OrdinalIgnoreCase) ||
            n.Role.Equals("ComboBox", StringComparison.OrdinalIgnoreCase)).ToList();

        if (q.Length > 0)
        {
            var hit = textInputs.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
            var any = FindBestMatch(q, snap);
            if (any is not null) return any;
        }
        return textInputs.FirstOrDefault();
    }

    public ToolExecResult ArrangeFrontmostWindow(WindowTileLayout layout)
    {
        var front = GetFrontmostApp();
        IntPtr hwnd = front.MainWindowHandle;
        if (hwnd == IntPtr.Zero) return new ToolExecResult(false, "No active window");

        var excluded = GetLiveExcludedApps();
        string title = Win32.ReadWindowText(hwnd);
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, excluded) ||
            (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, front.ProcessName, excluded)))
        {
            return new ToolExecResult(false, "Refused to resize protected or Benson window");
        }

        try
        {
            Drawing.Rectangle work = Forms.Screen.FromHandle(hwnd).WorkingArea;
            if (work.Width <= 0 || work.Height <= 0)
            {
                return new ToolExecResult(false, "Unable to determine screen working area");
            }

            if (Win32.IsIconic(hwnd) || Win32.IsZoomed(hwnd))
            {
                Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
            }

            int halfW = work.Width / 2;
            Drawing.Rectangle target = layout switch
            {
                WindowTileLayout.LeftHalf => new Drawing.Rectangle(work.Left, work.Top, halfW, work.Height),
                WindowTileLayout.RightHalf => new Drawing.Rectangle(work.Left + halfW, work.Top, work.Width - halfW, work.Height),
                WindowTileLayout.Maximize => work,
                _ => work
            };

            int padL = 0, padT = 0, padR = 0, padB = 0;
            if (Win32.GetWindowRect(hwnd, out var wr) &&
                Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out Win32.RECT ext, Marshal.SizeOf<Win32.RECT>()) == 0)
            {
                padL = Math.Clamp(ext.Left - wr.Left, 0, 24);
                padT = Math.Clamp(ext.Top - wr.Top, 0, 24);
                padR = Math.Clamp(wr.Right - ext.Right, 0, 24);
                padB = Math.Clamp(wr.Bottom - ext.Bottom, 0, 24);
            }

            bool ok = Win32.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                target.Left - padL,
                target.Top - padT,
                target.Width + padL + padR,
                target.Height + padT + padB,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);

            if (!ok && layout == WindowTileLayout.Maximize)
            {
                ok = Win32.ShowWindow(hwnd, Win32.SW_MAXIMIZE);
            }

            return ok
                ? new ToolExecResult(true, $"Arranged window: {layout}")
                : new ToolExecResult(false, $"Failed to arrange window: {layout}");
        }
        catch (Exception ex)
        {
            return new ToolExecResult(false, $"Arrange window failed: {ex.Message}");
        }
    }

    public bool FillFrontmostWindowIfCompact(int pid)
    {
        IntPtr hwnd = Win32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero && pid > 0)
        {
            hwnd = FindPrimaryWindowForPid(pid);
        }
        if (hwnd == IntPtr.Zero) return false;

        var (actualPid, procName, appName) = ResolveEffectiveWindowProcess(hwnd);
        var excluded = GetLiveExcludedApps();
        string title = Win32.ReadWindowText(hwnd);
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, actualPid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, excluded) ||
            (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, procName, excluded)))
        {
            return false;
        }
        if (Win32.IsIconic(hwnd) || Win32.IsZoomed(hwnd)) return false;

        try
        {
            Drawing.Rectangle work = Forms.Screen.FromHandle(hwnd).WorkingArea;
            if (work.Width <= 0 || work.Height <= 0) return false;
            if (Win32.TryGetVisibleWindowBounds(hwnd, out var rect))
            {
                if (rect.Width >= work.Width * 0.85 && rect.Height >= work.Height * 0.85)
                {
                    return false;
                }
            }
            return Win32.ShowWindow(hwnd, Win32.SW_MAXIMIZE);
        }
        catch
        {
            return false;
        }
    }

    public void ActivateWindow(IntPtr hwnd, string? processName = null)
    {
        try
        {
            if (hwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(processName))
            {
                string norm = PrivacyAppPolicy.NormalizeProcessName(processName);
                var processes = Process.GetProcesses();
                try
                {
                    foreach (var p in processes)
                    {
                        try
                        {
                            if (PrivacyAppPolicy.NormalizeProcessName(p.ProcessName) == norm)
                            {
                                IntPtr candidate = p.MainWindowHandle != IntPtr.Zero ? p.MainWindowHandle : FindPrimaryWindowForPid(p.Id);
                                if (candidate != IntPtr.Zero)
                                {
                                    hwnd = candidate;
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (var p in processes) p.Dispose();
                }
            }

            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) return;

            if (Win32.IsIconic(hwnd))
            {
                Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
            }

            if (Win32.SetForegroundWindow(hwnd)) return;

            uint curTid = Win32.GetCurrentThreadId();
            IntPtr fg = Win32.GetForegroundWindow();
            uint fgTid = fg != IntPtr.Zero ? Win32.GetWindowThreadProcessId(fg, out _) : 0;
            uint targetTid = Win32.GetWindowThreadProcessId(hwnd, out _);

            bool attachedFg = fgTid != 0 && fgTid != curTid && Win32.AttachThreadInput(curTid, fgTid, true);
            bool attachedTarget = targetTid != 0 && targetTid != curTid && targetTid != fgTid && Win32.AttachThreadInput(curTid, targetTid, true);
            try
            {
                Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);
                Win32.BringWindowToTop(hwnd);
                Win32.ShowWindow(hwnd, Win32.SW_SHOW);
                Win32.SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedTarget) Win32.AttachThreadInput(curTid, targetTid, false);
                if (attachedFg) Win32.AttachThreadInput(curTid, fgTid, false);
            }
        }
        catch
        {
        }
    }

    public PointD? ResolveScrollFallbackPoint(PointD cursor)
    {
        if (!double.IsFinite(cursor.X) || !double.IsFinite(cursor.Y)) return null;
        try
        {
            IntPtr fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero || Win32.IsIconic(fg)) return null;

            string fgClass = Win32.ReadWindowClassName(fg);
            if (IsShellNonScrollableClass(fgClass)) return null;

            var (fgPid, fgProc, fgApp) = ResolveEffectiveWindowProcess(fg);
            var excluded = GetLiveExcludedApps();
            string fgTitle = Win32.ReadWindowText(fg);
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(fgProc, fgPid) ||
                PrivacyAppPolicy.IsPrivacyBlocked(fgApp, fgProc, excluded) ||
                (!string.IsNullOrEmpty(fgTitle) && PrivacyAppPolicy.IsPrivacyBlocked(fgTitle, fgProc, excluded)))
            {
                return null;
            }

            if (!Win32.TryGetVisibleWindowBounds(fg, out var fgRect) || fgRect.Width < 40 || fgRect.Height < 40)
                return null;

            var pt = new Win32.POINT((int)Math.Round(cursor.X), (int)Math.Round(cursor.Y));
            var work = Forms.Screen.FromPoint(new Drawing.Point(pt.X, pt.Y)).WorkingArea;
            bool needsFallback = !work.IsEmpty && !work.Contains(pt.X, pt.Y);

            if (!needsFallback)
            {
                IntPtr hitHwnd = Win32.WindowFromPoint(pt);
                if (hitHwnd == IntPtr.Zero)
                {
                    needsFallback = true;
                }
                else
                {
                    IntPtr rootHwnd = Win32.GetAncestor(hitHwnd, Win32.GA_ROOT);
                    if (rootHwnd == IntPtr.Zero) rootHwnd = hitHwnd;

                    string hitClass = Win32.ReadWindowClassName(hitHwnd);
                    string rootClass = rootHwnd == hitHwnd ? hitClass : Win32.ReadWindowClassName(rootHwnd);
                    if (IsShellNonScrollableClass(hitClass) || IsShellNonScrollableClass(rootClass))
                    {
                        needsFallback = true;
                    }
                    else
                    {
                        _ = Win32.GetWindowThreadProcessId(rootHwnd, out uint rootPid);
                        if (rootPid == (uint)Environment.ProcessId)
                        {
                            needsFallback = true;
                        }
                        else
                        {
                            IntPtr lParam = unchecked((IntPtr)(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF)));
                            IntPtr sent = Win32.SendMessageTimeoutW(
                                rootHwnd,
                                Win32.WM_NCHITTEST,
                                UIntPtr.Zero,
                                lParam,
                                Win32.SMTO_ABORTIFHUNG,
                                35,
                                out UIntPtr htResult);
                            if (sent != IntPtr.Zero)
                            {
                                int ht = unchecked((int)htResult.ToUInt64());
                                if (ht is Win32.HTCAPTION or Win32.HTSYSMENU or Win32.HTMINBUTTON or Win32.HTMAXBUTTON or Win32.HTCLOSE)
                                {
                                    needsFallback = true;
                                }
                            }
                            if (!needsFallback && rootHwnd == fg && pt.Y >= fgRect.Top && pt.Y < fgRect.Top + 42)
                            {
                                needsFallback = true;
                            }
                        }
                    }
                }
            }

            if (!needsFallback) return null;

            double centerX = fgRect.Left + fgRect.Width * 0.5;
            double centerY = fgRect.Height > 120
                ? Math.Max(fgRect.Top + 64.0, fgRect.Top + fgRect.Height * 0.5)
                : fgRect.Top + fgRect.Height * 0.5;
            return new PointD(centerX, centerY);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsShellNonScrollableClass(string className) =>
        className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase);

    private List<CachedMenuItem> GetOrLoadMenuItems(int pid)
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_menuCache is { } cached && cached.Pid == pid && now < cached.ExpiresAt)
            {
                return cached.Items;
            }
        }

        var items = new List<CachedMenuItem>();
        IntPtr hwnd = FindPrimaryWindowForPid(pid);
        if (hwnd != IntPtr.Zero)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var root = Uia.AutomationElement.FromHandle(hwnd);
                var menuBars = root?.FindAll(
                    Uia.TreeScope.Descendants,
                    new Uia.PropertyCondition(Uia.AutomationElement.ControlTypeProperty, Uia.ControlType.MenuBar));
                if (menuBars is not null)
                {
                    var walker = Uia.TreeWalker.ControlViewWalker;
                    for (int i = 0; i < menuBars.Count && items.Count < MaxMenuItems && sw.ElapsedMilliseconds < MenuDeadlineMs; i++)
                    {
                        var bar = menuBars[i];
                        WalkMenuNode(walker, bar, string.Empty, 0, items, sw);
                    }
                }
            }
            catch
            {
            }
        }

        lock (_lock)
        {
            _menuCache = (pid, now + MenuCacheTtlMs, items);
        }
        return items;
    }

    private static void WalkMenuNode(
        Uia.TreeWalker walker,
        Uia.AutomationElement node,
        string prefix,
        int depth,
        List<CachedMenuItem> items,
        Stopwatch sw)
    {
        if (depth > MaxMenuDepth || items.Count >= MaxMenuItems || sw.ElapsedMilliseconds >= MenuDeadlineMs)
            return;

        Uia.AutomationElement? child;
        try { child = walker.GetFirstChild(node); }
        catch { return; }

        while (child is not null && items.Count < MaxMenuItems && sw.ElapsedMilliseconds < MenuDeadlineMs)
        {
            try
            {
                var cur = child.Current;
                if (cur.ControlType.Id == Uia.ControlType.MenuItem.Id)
                {
                    string name = (cur.Name ?? string.Empty).Trim();
                    if (name.Length > 0 && cur.IsEnabled)
                    {
                        string path = prefix.Length == 0 ? name : $"{prefix} > {name}";
                        items.Add(new CachedMenuItem(name, path, child));
                        WalkMenuNode(walker, child, path, depth + 1, items, sw);
                    }
                }
                else if (cur.ControlType.Id == Uia.ControlType.Menu.Id)
                {
                    WalkMenuNode(walker, child, prefix, depth + 1, items, sw);
                }
                child = walker.GetNextSibling(child);
            }
            catch
            {
                break;
            }
        }
    }

    private static Uia.AutomationElement? FindDeepestElementAtPoint(IntPtr rootHwnd, PointD globalPoint)
    {
        try
        {
            var root = Uia.AutomationElement.FromHandle(rootHwnd);
            if (root is null) return null;
            var rootRect = ToFiniteRect(root.Current.BoundingRectangle);
            if (rootRect is null || !rootRect.Value.Contains(globalPoint)) return null;

            var walker = Uia.TreeWalker.ControlViewWalker;
            Uia.AutomationElement best = root;
            for (int depth = 0; depth < 12; depth++)
            {
                Uia.AutomationElement? next = null;
                var child = walker.GetFirstChild(best);
                while (child is not null)
                {
                    try
                    {
                        var r = ToFiniteRect(child.Current.BoundingRectangle);
                        if (r is { } cr && cr.Contains(globalPoint) && !child.Current.IsOffscreen)
                        {
                            next = child;
                            break;
                        }
                        child = walker.GetNextSibling(child);
                    }
                    catch
                    {
                        break;
                    }
                }
                if (next is null) break;
                best = next;
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Presses once. When the app does not confirm it, looks for a sign that it worked.</summary>
    private static PressOutcome PressOnce(Uia.AutomationElement el)
    {
        int pid = 0;
        try { pid = el.Current.ProcessId; } catch { }
        return PressCheck.Attempt(() => InvokeElement(el), () => PressFacts(el, pid));
    }

    /// <summary>What shows that a press did something: the control, the focus and the app's windows. For comparison only.</summary>
    private static Dictionary<string, string> PressFacts(Uia.AutomationElement el, int pid)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        void Read(string name, Func<string?> read)
        {
            try { if (read() is { } value) facts[name] = value; }
            catch (Uia.ElementNotAvailableException) { if (name == "control") facts[name] = "gone"; }
            catch { }
        }
        // The windows as Windows lists them, which works while the app is busy. Read first: the rest asks the app.
        if (pid > 0)
        {
            Read("windows", () =>
            {
                var open = new List<string>();
                Win32.EnumWindows((hwnd, _) =>
                {
                    Win32.GetWindowThreadProcessId(hwnd, out uint owner);
                    if (owner == (uint)pid && Win32.IsWindowVisible(hwnd)) open.Add(hwnd.ToString());
                    return true;
                }, IntPtr.Zero);
                open.Sort(StringComparer.Ordinal);
                return string.Join(",", open);
            });
        }
        Read("control", () => $"{el.Current.Name}|{el.Current.IsEnabled}");
        Read("toggle", () => el.TryGetCurrentPattern(Uia.TogglePattern.Pattern, out var p) ? ((Uia.TogglePattern)p).Current.ToggleState.ToString() : null);
        Read("selected", () => el.TryGetCurrentPattern(Uia.SelectionItemPattern.Pattern, out var p) ? ((Uia.SelectionItemPattern)p).Current.IsSelected.ToString() : null);
        Read("expanded", () => el.TryGetCurrentPattern(Uia.ExpandCollapsePattern.Pattern, out var p) ? ((Uia.ExpandCollapsePattern)p).Current.ExpandCollapseState.ToString() : null);
        // The focus of this app only: the user may be moving about in another one.
        Read("focus", () => Uia.AutomationElement.FocusedElement is { } focused && focused.Current.ProcessId == pid
            ? string.Join(".", focused.GetRuntimeId())
            : null);
        return facts;
    }

    internal static bool TryInvokeElement(Uia.AutomationElement el) => InvokeElement(el) == PressOutcome.Pressed;

    private static PressOutcome InvokeElement(Uia.AutomationElement el)
    {
        // Set just before the control is asked to act; an error before that proves that nothing happened.
        bool asked = false;
        try
        {
            if (el.TryGetCurrentPattern(Uia.InvokePattern.Pattern, out var inv) && inv is Uia.InvokePattern invoke)
            {
                asked = true;
                invoke.Invoke();
                return PressOutcome.Pressed;
            }
            if (el.TryGetCurrentPattern(Uia.TogglePattern.Pattern, out var tog) && tog is Uia.TogglePattern toggle)
            {
                asked = true;
                toggle.Toggle();
                return PressOutcome.Pressed;
            }
            if (el.TryGetCurrentPattern(Uia.SelectionItemPattern.Pattern, out var sel) && sel is Uia.SelectionItemPattern select)
            {
                asked = true;
                select.Select();
                return PressOutcome.Pressed;
            }
            if (el.TryGetCurrentPattern(Uia.ExpandCollapsePattern.Pattern, out var exp) && exp is Uia.ExpandCollapsePattern expand)
            {
                bool isOpen = expand.Current.ExpandCollapseState == Uia.ExpandCollapseState.Expanded;
                asked = true;
                if (isOpen) expand.Collapse();
                else expand.Expand();
                return PressOutcome.Pressed;
            }
        }
        // Documented answers of a control that cannot do it: disabled, or no such action in its present state.
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or NotImplementedException)
        {
            return PressOutcome.NotPressed;
        }
        catch
        {
            // A timeout, a lost connection, or the control going away while it was pressed: it may have acted.
            return asked ? PressOutcome.Uncertain : PressOutcome.NotPressed;
        }
        return PressOutcome.NotPressed;
    }

    private static string? TryReadElementValue(Uia.AutomationElement el, int typeId)
    {
        try
        {
            if (typeId == Uia.ControlType.CheckBox.Id || typeId == Uia.ControlType.RadioButton.Id)
            {
                if (el.TryGetCurrentPattern(Uia.TogglePattern.Pattern, out var tp) && tp is Uia.TogglePattern toggle)
                {
                    return toggle.Current.ToggleState.ToString();
                }
                if (el.TryGetCurrentPattern(Uia.SelectionItemPattern.Pattern, out var sp) && sp is Uia.SelectionItemPattern sel)
                {
                    return sel.Current.IsSelected ? "Selected" : "Unselected";
                }
                return null;
            }

            if (el.TryGetCurrentPattern(Uia.ValuePattern.Pattern, out var vp) && vp is Uia.ValuePattern valuePat)
            {
                string? v = valuePat.Current.Value?.Trim();
                return string.IsNullOrEmpty(v) ? null : v;
            }
        }
        catch
        {
        }
        return null;
    }

    private static RectD? TryReadFreshRect(Uia.AutomationElement el)
    {
        try
        {
            var cur = el.Current;
            if (cur.IsOffscreen) return null;
            return ToFiniteRect(cur.BoundingRectangle);
        }
        catch
        {
            return null;
        }
    }

    private static bool? TryReadElementSelected(Uia.AutomationElement el, int typeId)
    {
        try
        {
            if (typeId == Uia.ControlType.TabItem.Id ||
                typeId == Uia.ControlType.ListItem.Id ||
                typeId == Uia.ControlType.RadioButton.Id ||
                typeId == Uia.ControlType.TreeItem.Id ||
                typeId == Uia.ControlType.DataItem.Id ||
                typeId == Uia.ControlType.MenuItem.Id)
            {
                if (el.TryGetCurrentPattern(Uia.SelectionItemPattern.Pattern, out var sp) &&
                    sp is Uia.SelectionItemPattern sel)
                {
                    return sel.Current.IsSelected;
                }
            }

            if (typeId == Uia.ControlType.CheckBox.Id ||
                typeId == Uia.ControlType.Button.Id ||
                typeId == Uia.ControlType.RadioButton.Id ||
                typeId == Uia.ControlType.MenuItem.Id)
            {
                if (el.TryGetCurrentPattern(Uia.TogglePattern.Pattern, out var tp) &&
                    tp is Uia.TogglePattern toggle)
                {
                    return toggle.Current.ToggleState switch
                    {
                        Uia.ToggleState.On => true,
                        Uia.ToggleState.Off => false,
                        _ => null
                    };
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool? TryReadElementExpanded(Uia.AutomationElement el, int typeId)
    {
        try
        {
            if (typeId == Uia.ControlType.ComboBox.Id ||
                typeId == Uia.ControlType.TreeItem.Id ||
                typeId == Uia.ControlType.MenuItem.Id ||
                typeId == Uia.ControlType.Button.Id ||
                typeId == Uia.ControlType.SplitButton.Id ||
                typeId == Uia.ControlType.ListItem.Id ||
                typeId == Uia.ControlType.DataItem.Id)
            {
                if (el.TryGetCurrentPattern(Uia.ExpandCollapsePattern.Pattern, out var ep) &&
                    ep is Uia.ExpandCollapsePattern exp)
                {
                    return exp.Current.ExpandCollapseState switch
                    {
                        Uia.ExpandCollapseState.Expanded or Uia.ExpandCollapseState.PartiallyExpanded => true,
                        Uia.ExpandCollapseState.Collapsed => false,
                        _ => null
                    };
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private bool ShouldPierceSelfWindow(Uia.AutomationElement el, PointD globalPoint)
    {
        if (_metrics.IsPointInsideOpenSettingsPopover(globalPoint))
        {
            return false;
        }

        IntPtr hwnd = FindNativeWindowHandle(el);
        if (hwnd == IntPtr.Zero)
        {
            // Fail closed: never pierce our own window unless we can confirm it is click-through.
            return false;
        }

        IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;

        _ = Win32.GetWindowThreadProcessId(root, out uint ownerPid);
        if ((int)ownerPid != Environment.ProcessId)
        {
            return false;
        }

        uint exStyle = unchecked((uint)Win32.GetWindowLongW(root, Win32.GWL_EXSTYLE));
        return (exStyle & Win32.WS_EX_TRANSPARENT) != 0;
    }

    private static IntPtr FindNativeWindowHandle(Uia.AutomationElement el)
    {
        try
        {
            Uia.AutomationElement? cur = el;
            var walker = Uia.TreeWalker.ControlViewWalker;
            for (int hop = 0; hop < 16 && cur is not null; hop++)
            {
                int native = cur.Current.NativeWindowHandle;
                if (native != 0)
                {
                    return new IntPtr(native);
                }
                cur = walker.GetParent(cur);
            }
        }
        catch
        {
        }
        return IntPtr.Zero;
    }

    private static IntPtr ResolveRootHwnd(Uia.AutomationElement el, PointD globalPoint)
    {
        IntPtr hwnd = FindNativeWindowHandle(el);
        if (hwnd == IntPtr.Zero)
        {
            hwnd = Win32.WindowFromPoint(new Win32.POINT((int)Math.Round(globalPoint.X), (int)Math.Round(globalPoint.Y)));
        }
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;
        IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
        return root != IntPtr.Zero ? root : hwnd;
    }

    private bool IsElementAllowed(Uia.AutomationElement el, out string blockReason)
    {
        try
        {
            int pid = el.Current.ProcessId;
            var (procName, appName) = ResolveProcessInfo(pid);
            if (PrivacyAppPolicy.NormalizeProcessName(procName).Equals("applicationframehost", StringComparison.Ordinal))
            {
                IntPtr hwnd = FindNativeWindowHandle(el);
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
                    (pid, procName, appName) = ResolveEffectiveWindowProcess(root != IntPtr.Zero ? root : hwnd);
                }
            }

            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid))
            {
                blockReason = "Blocked: protected system or Benson UI element";
                return false;
            }
            if (PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, GetLiveExcludedApps()))
            {
                blockReason = "Blocked by Privacy Shield";
                return false;
            }
            blockReason = string.Empty;
            return true;
        }
        catch
        {
            blockReason = "UI element is no longer available";
            return false;
        }
    }

    private bool IsPointAllowedForRawInput(PointD globalPoint, out string blockReason)
    {
        try
        {
            IntPtr hwnd = Win32.WindowFromPoint(new Win32.POINT((int)Math.Round(globalPoint.X), (int)Math.Round(globalPoint.Y)));
            if (hwnd != IntPtr.Zero)
            {
                IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
                IntPtr target = root != IntPtr.Zero ? root : hwnd;
                var (pid, procName, appName) = ResolveEffectiveWindowProcess(target);
                string title = Win32.ReadWindowText(target);
                var excluded = GetLiveExcludedApps();
                if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid))
                {
                    blockReason = "Blocked: protected system or Benson window at target";
                    return false;
                }
                if (PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, excluded) ||
                    (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, procName, excluded)))
                {
                    blockReason = "Blocked by Privacy Shield";
                    return false;
                }
            }
            blockReason = string.Empty;
            return true;
        }
        catch
        {
            blockReason = "Unable to verify target window";
            return false;
        }
    }

    private static bool IsSnapshotBlocked(AccessibilitySnapshot snap, IReadOnlySet<string> excluded) =>
        PrivacyAppPolicy.IsSystemSecurityOrSelf(snap.ProcessIdOrBundle, snap.Pid) ||
        PrivacyAppPolicy.IsPrivacyBlocked(snap.AppName, snap.ProcessIdOrBundle, excluded);

    internal static (int Pid, string ProcessName, string AppName) ResolveEffectiveWindowProcess(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (0, string.Empty, string.Empty);
        _ = Win32.GetWindowThreadProcessId(hwnd, out uint pidU);
        int pid = (int)pidU;
        if (pid <= 0) return (0, string.Empty, string.Empty);

        var (procName, appName) = ResolveProcessInfo(pid);
        if (!PrivacyAppPolicy.NormalizeProcessName(procName).Equals("applicationframehost", StringComparison.Ordinal))
        {
            return (pid, procName, appName);
        }

        int coreWindowPid = 0;
        int otherChildPid = 0;
        Win32.EnumChildWindows(hwnd, (childHwnd, _) =>
        {
            Win32.GetWindowThreadProcessId(childHwnd, out uint childPidU);
            int childPid = (int)childPidU;
            if (childPid <= 0 || childPid == pid) return true;

            string cls = Win32.ReadWindowClassName(childHwnd);
            if (cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
            {
                coreWindowPid = childPid;
                return false;
            }
            if (otherChildPid == 0)
            {
                otherChildPid = childPid;
            }
            return true;
        }, IntPtr.Zero);

        int effectivePid = coreWindowPid != 0 ? coreWindowPid : otherChildPid;
        if (effectivePid > 0)
        {
            var (effProc, effApp) = ResolveProcessInfo(effectivePid);
            return (effectivePid, effProc, effApp);
        }

        return (pid, procName, appName);
    }

    private static bool ContainsSensitiveHint(string? name, string? automationId, string? helpText)
    {
        foreach (string? raw in new[] { name, automationId, helpText })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string low = raw.Trim().ToLowerInvariant();
            foreach (string hint in SensitiveFieldHints)
            {
                if (hint == "pin")
                {
                    if (SafetyGate.ContainsWholePhrase(hint, low)) return true;
                }
                else if (low.Contains(hint, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string ShortControlRole(Uia.ControlType ct)
    {
        string prog = ct.ProgrammaticName ?? string.Empty;
        const string prefix = "ControlType.";
        return prog.StartsWith(prefix, StringComparison.Ordinal) ? prog[prefix.Length..] : prog;
    }

    private static RectD? ToFiniteRect(Win.Rect r)
    {
        if (r.IsEmpty || !double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height))
        {
            return null;
        }
        if (r.Width <= 0 || r.Height <= 0) return null;
        return new RectD(r.X, r.Y, r.Width, r.Height);
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c)) return c.Trim();
        }
        return null;
    }

    internal static IntPtr FindPrimaryWindowForPid(int pid)
    {
        IntPtr found = IntPtr.Zero;
        long bestArea = -1;
        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsWindowCloaked(hwnd)) return true;
            Win32.GetWindowThreadProcessId(hwnd, out uint wPid);
            if ((int)wPid != pid && ResolveEffectiveWindowProcess(hwnd).Pid != pid) return true;
            if (Win32.TryGetVisibleWindowBounds(hwnd, out var r))
            {
                long area = (long)r.Width * r.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    found = hwnd;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    internal static (string ProcessName, string AppName) ResolveProcessInfo(int pid)
    {
        if (pid <= 0) return (string.Empty, string.Empty);
        long now = Environment.TickCount64;

        lock (ProcessCacheLock)
        {
            if (ProcessCache.TryGetValue(pid, out var cached) && now < cached.ExpiresAt)
            {
                return (cached.ProcessName, cached.AppName);
            }
        }

        string procName = string.Empty;
        string appName = string.Empty;
        try
        {
            using var proc = Process.GetProcessById(pid);
            procName = proc.ProcessName ?? string.Empty;
            appName = BrowserUrlHelpers.CanonicalAppName(procName);
            if (string.Equals(appName, procName, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string? desc = proc.MainModule?.FileVersionInfo.FileDescription?.Trim();
                    if (!string.IsNullOrEmpty(desc) && desc.Length <= 64)
                    {
                        appName = desc;
                    }
                }
                catch
                {
                    // Elevated or protected process; fall back to process name.
                }
            }
        }
        catch
        {
        }

        lock (ProcessCacheLock)
        {
            if (ProcessCache.Count > 256) ProcessCache.Clear();
            ProcessCache[pid] = (procName, appName, now + ProcessCacheTtlMs);
        }
        return (procName, appName);
    }

    internal static List<Drawing.Rectangle> EnumerateExcludedWindowRects(
        IReadOnlySet<string> excludedAppNames,
        bool includePrivacyBlocked,
        bool skipSelfProcess = true)
    {
        var rects = new List<Drawing.Rectangle>();
        int selfPid = Environment.ProcessId;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd) || Win32.IsWindowCloaked(hwnd))
            {
                return true;
            }

            var (pid, procName, appName) = ResolveEffectiveWindowProcess(hwnd);
            if (pid <= 0) return true;
            if (pid == selfPid)
            {
                if (skipSelfProcess) return true;
                if (Win32.GetWindowDisplayAffinity(hwnd, out uint affinity) &&
                    affinity == Win32.WDA_EXCLUDEFROMCAPTURE)
                {
                    return true;
                }
                // Keep full-monitor click-through transparent HUD overlays unmasked when stealth is off,
                // while still masking SettingsWindow and the non-stealth StatusPillWindow (the top bar).
                uint exStyle = unchecked((uint)Win32.GetWindowLongW(hwnd, Win32.GWL_EXSTYLE));
                if ((exStyle & (Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED | Win32.WS_EX_NOACTIVATE)) ==
                    (Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED | Win32.WS_EX_NOACTIVATE))
                {
                    return true;
                }
            }

            bool blocked = PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid);
            if (!blocked && includePrivacyBlocked)
            {
                blocked = PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, excludedAppNames);
                if (!blocked)
                {
                    string title = Win32.ReadWindowText(hwnd);
                    if (!string.IsNullOrEmpty(title))
                    {
                        blocked = PrivacyAppPolicy.IsPrivacyBlocked(title, procName, excludedAppNames);
                    }
                }
            }

            if (blocked && Win32.TryGetVisibleWindowBounds(hwnd, out var r) && r.Width > 0 && r.Height > 0)
            {
                rects.Add(new Drawing.Rectangle(r.Left, r.Top, r.Width, r.Height));
            }
            return true;
        }, IntPtr.Zero);

        return rects;
    }
}
