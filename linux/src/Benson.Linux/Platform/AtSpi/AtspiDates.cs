using Benson.Core.Accessibility;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>What one box of a date field tells of itself.</summary>
/// <param name="Text">What it shows. A number field has no text of its own over AT-SPI, and gives it as an attribute.</param>
internal readonly record struct AtspiDateBox(AtspiRef Ref, string RoleName, ulong States, string Text, double? Number = null, double? Min = null, double? Max = null);

/// <summary>
/// Fields for a date or a time on web pages. Chromium and Firefox both say on the field itself what kind of input it is, and
/// both make it of one number field for each part. GTK has no such field, and that of Qt is an ordinary number field.
/// </summary>
internal static class AtspiDates
{
    private const int SpinButton = 52, Entry = 79;
    private const int MostBoxes = 12;
    /// <summary>So far up from a box is the field that it belongs to.</summary>
    private const int MostAround = 4;

    /// <summary>A week is no date.</summary>
    public static bool IsDate(IReadOnlyDictionary<string, string> attributes) => attributes.GetValueOrDefault("text-input-type") is "date" or "time" or "datetime-local" or "month";

    /// <summary>The date field that a number field is a part of. Null when it is one by itself.</summary>
    public static async Task<AtspiRef?> AroundAsync(AtspiClient client, AtspiRef box)
    {
        var part = box;
        for (int i = 0; i < MostAround && await client.GetParentAsync(part).ConfigureAwait(false) is { } up; i++)
        {
            if (IsDate(await client.GetAttributesAsync(up).ConfigureAwait(false))) return up;
            part = up;
        }
        return null;
    }

    /// <summary>Its boxes in the order in which they stand. Only Firefox has no number field for the half of the day.</summary>
    public static async Task<IReadOnlyList<AtspiRef>> BoxesAsync(AtspiClient client, AtspiRef field) =>
        await client.FindAsync(field, [SpinButton, Entry], null, inState: false, MostBoxes).ConfigureAwait(false) ?? [];

    /// <summary>What it holds now. Null when it is gone.</summary>
    public static async Task<DateReading?> ReadAsync(AtspiClient client, AtspiRef field)
    {
        var states = client.GetStatesAsync(field);
        var boxes = await Task.WhenAll((await BoxesAsync(client, field).ConfigureAwait(false)).Select(b => BoxAsync(client, b))).ConfigureAwait(false);
        return boxes.Length == 0 ? null : Of(boxes, await states.ConfigureAwait(false));
    }

    private static async Task<AtspiDateBox> BoxAsync(AtspiClient client, AtspiRef box)
    {
        var states = client.GetStatesAsync(box);
        if (await client.GetRoleAsync(box).ConfigureAwait(false) == Entry)
            return new(box, "entry", await states.ConfigureAwait(false), await client.GetTextAsync(box, 0, -1).ConfigureAwait(false));
        var attributes = client.GetAttributesAsync(box);
        var (number, min, max) = await client.GetValueAndRangeAsync(box).ConfigureAwait(false);
        return new(box, "spin button", await states.ConfigureAwait(false), (await attributes.ConfigureAwait(false)).GetValueOrDefault("valuetext", string.Empty), number, min, max);
    }

    internal static DateReading Of(IEnumerable<AtspiDateBox> boxes, ulong states) =>
        new(null, [.. boxes.Select(BoxOf)]) { HasKeyboard = AtspiState.Has(states, AtspiState.Focused) };

    private static DateBox BoxOf(AtspiDateBox box)
    {
        string text = box.Text.Trim();
        bool isHalf = box.RoleName == "entry", hasKeyboard = AtspiState.Has(box.States, AtspiState.Focused);
        bool isEnabled = AtspiState.Has(box.States, AtspiState.Enabled) || AtspiState.Has(box.States, AtspiState.Sensitive);
        // Dashes stand in the one for the half of the day while it is empty.
        if (isHalf) return new(text.Any(char.IsLetter) ? text : string.Empty) { IsHalf = true, HasKeyboard = hasKeyboard, IsEnabled = isEnabled };
        // Firefox tells no range. Then there is no number either, and 0 or 0 to 100 stands for "nobody said".
        bool isTold = box is { Min: { } min, Max: { } max } && max >= min && (min, max) is not ((0, 0) or (0, 100));
        return new(text) { Number = isTold ? box.Number : null, Min = isTold ? box.Min : null, Max = isTold ? box.Max : null, IsHalf = isTold ? null : false, HasKeyboard = hasKeyboard, IsEnabled = isEnabled };
    }

    /// <summary>Puts each field in the place of its boxes, and leaves out what else is in it: the button for its calendar, and the words between the boxes.</summary>
    /// <param name="fields">Each with everything that is in it, and with what it holds.</param>
    internal static void Join(List<AtspiNode> controls, List<AtspiNode> words, IEnumerable<(AtspiNode Field, IReadOnlySet<AtspiRef> Inside, string? Holds, bool HasKeyboard)> fields)
    {
        foreach (var (field, inside, holds, hasKeyboard) in fields)
        {
            int at = controls.FindIndex(n => inside.Contains(n.Ref));
            if (at < 0 || field.Box is not { Width: > 0, Height: > 0 } box) continue;
            var first = controls[at];
            (field.RoleName, field.Says) = (AtspiRoles.DateField, holds);
            (field.Depth, field.InPopup, field.Layer, field.Covered) = (first.Depth, first.InPopup, first.Layer, first.Covered);
            if (hasKeyboard) field.States |= 1UL << AtspiState.Focused;
            controls[at] = field;
            controls.RemoveAll(n => inside.Contains(n.Ref));
            words.RemoveAll(w => w.Box is { } b && box.Contains(b.Center));
        }
    }
}
