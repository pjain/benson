using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>A line of the bar: its own text or, while the user speaks, their words with the unsure ones dimmed.</summary>
internal sealed class HeardLine : Grid
{
    private readonly TextBlock _usual;
    private readonly LiveCaption _caption;
    private readonly TextBlock _sure = UiKit.Text(string.Empty, 12, UiKit.Hex("#EBFFFFFF"), FontWeight.Medium), _unsure = UiKit.Text(string.Empty, 12, UiKit.Hex("#75FFFFFF"));
    private readonly StackPanel _words;

    public HeardLine(TextBlock usual, LiveCaption caption)
    {
        (_usual, _caption) = (usual, caption);
        (Margin, usual.Margin) = (usual.Margin, default);
        VerticalAlignment = VerticalAlignment.Center;
        _words = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Children = { _sure, _unsure } };
        Children.Add(usual);
        Children.Add(_words);
    }

    /// <summary>Only while Benson listens for a command do the words show.</summary>
    public bool Refresh(bool isListening)
    {
        bool shows = isListening && _caption.HasText;
        _usual.IsVisible = !shows;
        _words.IsVisible = shows;
        if (shows) Fit(Bounds.Width);
        return shows;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_words.IsVisible) Fit(e.NewSize.Width);
    }

    private void Fit(double room)
    {
        var (sure, unsure) = LiveCaption.Fitting(_caption.Words, text => room <= 0 || WidthOf(text) <= room);
        _sure.Text = sure;
        _unsure.Text = unsure;
        _unsure.Margin = new Thickness(sure.Length > 0 && unsure.Length > 0 ? 3.5 : 0, 0, 0, 0);
        AutomationProperties.SetName(_sure, _caption.Spoken);
    }

    private double WidthOf(string text)
    {
        _sure.Text = text;
        _sure.Measure(Size.Infinity);
        return _sure.DesiredSize.Width + 4;
    }
}
