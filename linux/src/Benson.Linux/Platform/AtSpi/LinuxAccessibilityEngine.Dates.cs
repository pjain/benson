using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Linux.Platform.AtSpi;

// Fields for a date or a time.
internal sealed partial class LinuxAccessibilityEngine
{
    private static readonly TimeSpan DateAnswers = TimeSpan.FromSeconds(2);

    public DateReading? ReadDate(AXNodeSnapshot field)
    {
        if (field.Title == SensitiveFields.Title) return DateReading.Refused("Blocked: sensitive field");
        if (RefOf(field) is not { } at) return null;
        if (GetClient() is not { } client) return DateReading.Refused("Accessibility bus unavailable");
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return DateReading.Refused("Blocked by Privacy Shield");
        return Run(() => AtspiDates.ReadAsync(client, at), DateAnswers);
    }

    public void FocusDate(AXNodeSnapshot field, int box)
    {
        if (RefOf(field) is not { } at || GetClient() is not { } client) return;
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return;
        lock (_lock) _focusCache = null;
        Run(async () =>
        {
            var boxes = await AtspiDates.BoxesAsync(client, at).ConfigureAwait(false);
            return box < boxes.Count && await client.GrabFocusAsync(boxes[box]).ConfigureAwait(false);
        }, DateAnswers);
        // Whoever asks next where the keyboard is wants to know it anew.
        lock (_lock) _focusCache = null;
    }

    /// <summary>The keyboard goes to its first box, where a person would begin.</summary>
    private static ToolExecResult PressDate(AtspiClient client, AtspiRef field, AXNodeSnapshot snap) =>
        Run(async () => await AtspiDates.BoxesAsync(client, field).ConfigureAwait(false) is [var first, ..] && await client.GrabFocusAsync(first).ConfigureAwait(false), DateAnswers)
            ? new ToolExecResult(true, $"Pressed {snap.Role} \"{snap.Title}\"")
            : new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" does not take the keyboard this way");
}
