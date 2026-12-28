using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.State;
using Path = Avalonia.Controls.Shapes.Path;

namespace Benson.Linux.UI;

/// <summary>
/// A click-through, transparent layer over one monitor for Benson's on-screen drawings (circles, boxes,
/// arrows, highlights, labels), the agent cursor, guide steps and the amber spotlight on a step that
/// needs confirmation. Needs a compositor; without one Benson keeps the overlay hidden.
/// </summary>
internal sealed class OverlayWindow : Window
{
    private readonly Screen _screen;
    private readonly AppState _state;
    private readonly InkView _ink = new();
    private readonly InkPageStore _pages = new();
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Path _cursor;
    private readonly Ellipse _ring = new() { Stroke = UiKit.Hex("#FF2A8CFA"), StrokeThickness = 2 };

    public OverlayWindow(Screen screen, AppState state)
    {
        _screen = screen;
        _state = state;
        Title = "Benson Overlay";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = screen.Bounds.Position;
        Width = screen.Bounds.Width / screen.Scaling;
        Height = screen.Bounds.Height / screen.Scaling;

        _cursor = new Path
        {
            Data = UiKit.Geo("M 0,0 L 0,17 L 4.5,13 L 7.5,20 L 10.5,18.8 L 7.6,12 L 13.5,12 Z"),
            Fill = UiKit.Hex("#FF2A8CFA"),
            Stroke = Brushes.White,
            StrokeThickness = 1.4,
            IsVisible = false
        };
        Content = new Panel { Children = { _ink, _canvas }, IsHitTestVisible = false };
        WindowHints.SetWindowType(this, "NOTIFICATION");
        WindowHints.KeepOnEveryDesktop(this);
        Opened += (_, _) => WindowHints.SetClickThrough(this, true);
    }

    public RectD Bounds_ => new(_screen.Bounds.X, _screen.Bounds.Y, _screen.Bounds.Width, _screen.Bounds.Height);

    private Point Local(double gx, double gy) =>
        new((gx - _screen.Bounds.X) / _screen.Scaling, (gy - _screen.Bounds.Y) / _screen.Scaling);

    /// <summary>The ink of the drawings on this monitor. It goes on by itself, whatever else is on the layer.</summary>
    private bool RenderInk(IReadOnlyList<HUDDrawing> drawings)
    {
        double scale = _screen.Scaling;
        var bounds = Bounds_;
        var area = bounds.InsetBy(-80, -80);
        var here = drawings.Where(d => area.Contains(d.X, d.Y)).Select(d => d with
        {
            X = (d.X - bounds.X) / scale,
            Y = (d.Y - bounds.Y) / scale,
            EndX = (d.EndX - bounds.X) / scale,
            EndY = (d.EndY - bounds.Y) / scale,
            Width = d.Width / scale,
            Height = d.Height / scale
        }).ToList();
        double? Luminance(RectD r) =>
            _state.RegionLuminanceSampler?.Invoke(new RectD(bounds.X + r.X * scale, bounds.Y + r.Y * scale, r.Width * scale, r.Height * scale));
        if (_pages.Update(here, new SizeD(bounds.Width / scale, bounds.Height / scale), InkView.TextSize, Luminance))
            _ink.Show(_pages.Page, _pages.CameFrom, _state.KeepsStill);
        return here.Count > 0;
    }

    public bool Render(IReadOnlyList<HUDDrawing> drawings, PointD? cursor, GuideStepItem? guideStep, string guideLabel, PendingConfirmation? pending, double? pressed = null)
    {
        _canvas.Children.Clear();
        var area = Bounds_.InsetBy(-80, -80);
        bool any = RenderInk(drawings);

        if (guideStep is { } step && area.Contains(step.Rect.Center))
        {
            any = true;
            var p = Local(step.Rect.X, step.Rect.Y);
            var r = new Rectangle
            {
                Width = Math.Max(24, step.Rect.Width / _screen.Scaling),
                Height = Math.Max(24, step.Rect.Height / _screen.Scaling),
                RadiusX = 10,
                RadiusY = 10,
                Stroke = UiKit.Accent,
                StrokeThickness = 2.6,
                Fill = new SolidColorBrush(Color.Parse("#FF5BC7FF"), 0.10)
            };
            Canvas.SetLeft(r, p.X);
            Canvas.SetTop(r, p.Y);
            _canvas.Children.Add(r);
            AddChip($"{guideLabel}  {step.Label}", Color.Parse("#FF5BC7FF"), p.X + r.Width / 2, Math.Max(20, p.Y - 26));
        }

        if (pending?.TargetRect is { } target && area.Contains(target.Center))
        {
            any = true;
            var p = Local(target.X, target.Y);
            var r = new Rectangle
            {
                Width = Math.Max(24, target.Width / _screen.Scaling) + 12,
                Height = Math.Max(24, target.Height / _screen.Scaling) + 12,
                RadiusX = 10,
                RadiusY = 10,
                Stroke = UiKit.Amber,
                StrokeThickness = 3,
                Fill = new SolidColorBrush(Color.Parse("#FFFFB340"), 0.12)
            };
            Canvas.SetLeft(r, p.X - 6);
            Canvas.SetTop(r, p.Y - 6);
            _canvas.Children.Add(r);
        }

        if (cursor is { } c && Bounds_.Contains(c))
        {
            any = true;
            var p = Local(c.X, c.Y);
            _cursor.IsVisible = true;
            Canvas.SetLeft(_cursor, p.X);
            Canvas.SetTop(_cursor, p.Y);
            _canvas.Children.Add(_cursor);
            if (pressed is { } part)
            {
                double size = 14 + 26 * part;
                _ring.Width = _ring.Height = size;
                _ring.Opacity = 1 - part;
                Canvas.SetLeft(_ring, p.X - size / 2);
                Canvas.SetTop(_ring, p.Y - size / 2);
                _canvas.Children.Add(_ring);
            }
        }
        return any;
    }

    private void AddChip(string text, Color color, double centerX, double top)
    {
        var chip = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F0101114")),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3),
            Child = new TextBlock { Text = text.Length > 80 ? text[..80] : text, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeight.SemiBold }
        };
        chip.Measure(Size.Infinity);
        Canvas.SetLeft(chip, Math.Max(4, centerX - chip.DesiredSize.Width / 2));
        Canvas.SetTop(chip, Math.Max(4, top));
        _canvas.Children.Add(chip);
    }
}

/// <summary>Keeps one overlay per monitor in step with the drawings, agent cursor and guide state.</summary>
internal sealed class OverlayManager : IDisposable
{
    private readonly AppState _state;
    private readonly GuideModeController _guide;
    private readonly Func<Window> _anyWindow;
    private readonly List<OverlayWindow> _overlays = [];
    private readonly bool _enabled;
    private bool _disposed;

    public OverlayManager(AppState state, GuideModeController guide, Func<Window> anyWindow)
    {
        _state = state;
        _guide = guide;
        _anyWindow = anyWindow;
        _enabled = WindowHints.HasCompositor();
        _state.DrawingsChanged += Refresh;
        _state.PropertyChanged += OnState;
        _state.CursorOverlay.PropertyChanged += OnCursor;
        _guide.StateChanged += Refresh;
    }

    /// <summary>False when no compositor runs: transparent windows would then paint the screen black.</summary>
    public bool IsEnabled => _enabled;

    public IEnumerable<Window> Windows => _overlays;

    private void OnState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.PendingConfirmation)) Refresh();
    }

    private const int RingMs = 260;
    private long _pressedAt = -RingMs;

    private void OnCursor(object? sender, PropertyChangedEventArgs e)
    {
        Refresh();
        if (e.PropertyName != nameof(CursorOverlayState.AgentCursorClickTick) || _state.KeepsStill) return;
        Interlocked.Exchange(ref _pressedAt, Environment.TickCount64);
        _ = Task.Run(async () =>
        {
            for (int at = 0; at < RingMs + 30 && !_disposed; at += 30)
            {
                Refresh();
                await Task.Delay(30).ConfigureAwait(false);
            }
        });
    }

    public void Rebuild()
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var o in _overlays) { try { o.Close(); } catch { } }
            _overlays.Clear();
            Refresh();
        });
    }

    public void Refresh()
    {
        if (_disposed || !_enabled) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            var drawings = _state.DrawingsInSight;
            var cursor = _state.CursorOverlay.AgentCursorPoint;
            var step = _guide.IsActive ? _guide.CurrentStep : null;
            var pending = _state.PendingConfirmation;
            bool anything = drawings.Count > 0 || cursor is not null || step is not null || pending?.TargetRect is not null;
            if (!anything)
            {
                foreach (var o in _overlays) if (o.IsVisible) o.Hide();
                return;
            }
            if (_overlays.Count == 0)
            {
                foreach (var s in _anyWindow().Screens.All)
                    _overlays.Add(new OverlayWindow(s, _state));
            }
            foreach (var o in _overlays)
            {
                double part = (Environment.TickCount64 - Interlocked.Read(ref _pressedAt)) / (double)RingMs;
                bool show = o.Render(drawings, cursor, step, _guide.StepProgressLabel, pending, part < 1 ? part : null);
                if (show && !o.IsVisible) o.Show();
                else if (!show && o.IsVisible) o.Hide();
            }
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _state.DrawingsChanged -= Refresh;
        _state.PropertyChanged -= OnState;
        _state.CursorOverlay.PropertyChanged -= OnCursor;
        _guide.StateChanged -= Refresh;
        foreach (var o in _overlays) { try { o.Close(); } catch { } }
        _overlays.Clear();
    }
}
