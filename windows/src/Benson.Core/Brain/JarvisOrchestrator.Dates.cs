using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

// Fields for a date or a time: found for a typing step, and filled in part by part.
public sealed partial class JarvisOrchestrator
{
    /// <summary>The date field that a typing step is for. Null when it is for something else.</summary>
    private async Task<StepTarget?> FindDateAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        var watch = run.Watch;
        if (TargetResolver.DateFieldFor(step, run.EndedWithPress ? run.Last : null, watch.Seen.Nodes) is { } field)
            return StepTarget.Of(await watch.FollowAsync(field, ct).ConfigureAwait(false));
        if (step.Id is not null || NameOf(step).Length > 0 || WrittenDate.Read(step.Text, DateField.Order()) is null || DateWriter.WithKeyboard(_ax, watch.Now.Nodes) is not { } current) return null;
        return await TextWouldGoElsewhereAsync(run, ct).ConfigureAwait(false) is { } elsewhere ? StepTarget.Missing(elsewhere) : new StepTarget { Control = current, At = current.Center, ByName = true };
    }

    /// <summary>Its boxes take keys, and keys go to the app in front.</summary>
    private async Task<SingleExecResult> WriteDateAsync(StepRun run, AXNodeSnapshot field, string text, CancellationToken ct)
    {
        var watch = run.Watch;
        var front = _ax.GetFrontmostApp();
        if (front.Pid != watch.Now.Pid) return new(false, DateField.InFrontOnly(TargetResolver.Describe(field.Role, field.Title, _state.EnablePrivacyShield)));
        watch.BeforeTyping();
        var token = _input.BeginAgentActing();
        ToolExecResult written;
        try { written = await DateWriter.WriteAsync(_ax, _input, watch.Clock, field, text, ct).ConfigureAwait(false); }
        finally { _input.EndAgentActing(token); }
        // What it says now is no news for the steps after this one.
        watch.ReadValue(field);
        watch.WasUsed(field);
        if (!written.Ok) return new(false, written.Output);
        NoteTypedText(text);
        _journal.Record(ReversibleEntry.TypedText(text.Length, front.ProcessName, front.AppName, front.MainWindowHandle));
        return new(true, written.Output, LastClickLogical: field.Center);
    }
}
