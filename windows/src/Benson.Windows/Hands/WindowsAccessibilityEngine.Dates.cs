using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Windows.Hands;

// Fields for a date or a time.
public sealed partial class WindowsAccessibilityEngine
{
    public DateReading? ReadDate(AXNodeSnapshot field)
    {
        if (NodeOf(field) is not { } known) return null;
        if (known.IsPassword) return DateReading.Refused("Blocked: password input");
        if (field.Title == SensitiveFields.Title) return DateReading.Refused("Blocked: sensitive field");
        if (!IsElementAllowed(known, out string blockReason)) return DateReading.Refused(blockReason);
        return InTime(() => Quietly(() => Uia.ReadAgainWithParts(known) is not { } now ? null : now.IsEnabled ? ControlTree.DateOf(now) : DateReading.Refused($"{Name(field)} is disabled")), PressMs, null);
    }

    public void FocusDate(AXNodeSnapshot field, int box)
    {
        if (NodeOf(field) is { } known && IsElementAllowed(known, out _)) InTime(() => Quietly(() => Focus(known, box)), PressMs, null);
    }

    private static ControlNode? Focus(ControlNode field, int box)
    {
        if (Uia.ReadAgainWithParts(field) is not { } now) return null;
        var boxes = ControlTree.DateBoxesOf(now);
        if (box >= boxes.Count) return null;
        Uia.SetFocus(boxes[box]);
        return boxes[box];
    }

    /// <summary>The keyboard goes to its first box, where a person would begin.</summary>
    private ToolExecResult PressDate(ControlNode known, AXNodeSnapshot field) =>
        InTime(() => Quietly(() => Focus(known, 0)), PressMs, null) is not null
            ? new ToolExecResult(true, $"Pressed {Name(field)}")
            : new ToolExecResult(false, $"{Name(field)} does not take the keyboard this way");
}
