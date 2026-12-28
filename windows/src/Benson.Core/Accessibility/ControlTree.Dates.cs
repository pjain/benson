namespace Benson.Core.Accessibility;

// Fields for a date or a time.
public static partial class ControlTree
{
    /// <summary>
    /// The field for a date or a time that this control is, when it was read with what is in it. Null when it is none.
    /// Nothing calls itself a date in UI Automation, so it is known by what it is made of.
    /// </summary>
    /// <remarks>
    /// Chrome and Edge: a field or a group with a value, which is the whole date, and in it a number field for each part that
    /// tells which numbers it takes. Firefox: a group without a value, and the browser itself has marked each box in it.
    /// The date pickers of Windows programs are none of these, and stay what they are.
    /// </remarks>
    public static DateReading? DateOf(ControlNode n)
    {
        if (n.Type is not (UiaType.Edit or UiaType.Group) || n.Children.Count == 0) return null;
        bool isGecko = n.Children.Exists(IsGeckoBox);
        if (!isGecko && n.Value is null) return null;
        List<DateBox> boxes = [.. DateBoxesOf(n).Select(b => BoxOf(b, isGecko))];
        return DateField.IsMadeOf(boxes, isMarked: isGecko) ? new(isGecko ? null : n.Value, boxes) { HasKeyboard = n.HasFocus } : null;
    }

    /// <summary>The boxes of a date field, in the order in which they stand.</summary>
    public static IReadOnlyList<ControlNode> DateBoxesOf(ControlNode n)
    {
        if (n.Children.Where(IsGeckoBox).ToList() is { Count: > 0 } marked) return marked;
        var level = n.Children;
        for (int i = 0; i < 4 && level.Count > 0; i++)
        {
            if (level.Where(c => c.Type == UiaType.Spinner).ToList() is { Count: > 0 } found) return found;
            level = [.. level.SelectMany(c => c.Children)];
        }
        return [];
    }

    private static bool IsGeckoBox(ControlNode n) => n.Type is UiaType.Spinner or UiaType.Edit && n.ClassName.Split(' ').Contains("datetime-edit-field");

    private static DateBox BoxOf(ControlNode n, bool isGecko)
    {
        string text = Clean(n.Value ?? string.Empty);
        // The box for the half of the day is no number field there, and shows two dashes while it is empty.
        if (isGecko) return new(n.Type != UiaType.Edit || text.Any(char.IsLetter) ? text : string.Empty) { IsHalf = n.Type == UiaType.Edit, HasKeyboard = n.HasFocus, IsEnabled = n.IsEnabled };
        return new(text) { Number = n.Number, Min = n.Range?.Min, Max = n.Range?.Max, HasKeyboard = n.HasFocus, IsEnabled = n.IsEnabled };
    }

    private static bool IsDate(ControlNode n) => DateOf(n) is not null;
}
