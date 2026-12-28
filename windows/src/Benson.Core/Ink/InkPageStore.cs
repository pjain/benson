using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>Keeps the page of one screen between redraws: what is behind it is looked at once, when something new is drawn.</summary>
public sealed class InkPageStore
{
    private IReadOnlyList<HUDDrawing> _items = [];
    private SizeD _screen;

    public InkPage Page { get; private set; } = InkPage.Empty;

    /// <summary>Where the same drawing was before it was moved, seen from where it is now. It slides from there.</summary>
    public PointD CameFrom { get; private set; }

    /// <summary>The parameters are those of <see cref="InkPage.Compose"/>.</summary>
    /// <returns>False when nothing has changed, so that what is being drawn goes on.</returns>
    public bool Update(IReadOnlyList<HUDDrawing> items, SizeD screen, Func<string, double, SizeD> textSize, Func<RectD, double?> luminance)
    {
        bool isSameScreen = screen == _screen;
        if (isSameScreen && items.SequenceEqual(_items)) return false;
        bool isMoved = isSameScreen && items.Count > 0 && items.Select(item => item.Id).SequenceEqual(_items.Select(item => item.Id));
        CameFrom = isMoved ? new PointD(_items[0].X - items[0].X, _items[0].Y - items[0].Y) : PointD.Zero;
        Page = InkPage.Compose(items, screen, isSameScreen ? _items.Select(item => item.Id).ToHashSet() : null, textSize, luminance);
        (_items, _screen) = ([.. items], screen);
        return true;
    }
}
