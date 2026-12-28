using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Benson.Core.State;
using Orientation = System.Windows.Controls.Orientation;
using Size = System.Windows.Size;

namespace Benson.Windows.UI;

/// <summary>A line of the bar: its own text or, while the user speaks, their words with the unsure ones dimmed.</summary>
internal sealed class HeardLine : Grid
{
    private readonly TextBlock _usual;
    private readonly LiveCaption _caption;
    private readonly TextBlock _sure = Words(FontWeights.Medium, "#EBFFFFFF"), _unsure = Words(FontWeights.Normal, "#75FFFFFF");
    private readonly StackPanel _words = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

    public HeardLine(TextBlock usual, LiveCaption caption)
    {
        (_usual, _caption) = (usual, caption);
        VerticalAlignment = VerticalAlignment.Center;
        _words.Children.Add(_sure);
        _words.Children.Add(_unsure);
        Children.Add(usual);
        Children.Add(_words);
    }

    /// <summary>Only while Benson listens for a command do the words show.</summary>
    public bool Refresh(bool isListening)
    {
        bool shows = isListening && _caption.HasText;
        _usual.Visibility = shows ? Visibility.Collapsed : Visibility.Visible;
        _words.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        if (shows) Fit(ActualWidth);
        return shows;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_words.Visibility == Visibility.Visible) Fit(sizeInfo.NewSize.Width);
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
        _sure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _sure.DesiredSize.Width + 4;
    }

    private static TextBlock Words(FontWeight weight, string color) => new()
    {
        FontFamily = WpfHelpers.UiFont, FontSize = 12, FontWeight = weight, Foreground = WpfHelpers.HexBrush(color), VerticalAlignment = VerticalAlignment.Center
    };
}
