using Benson.Core.Accessibility;

namespace Benson.Linux.Platform.AtSpi;

// Fields for a date or a time.
internal sealed partial class AtspiWindowReader
{
    /// <summary>The date fields that the number fields among these controls are parts of, with what is in them and what they hold.</summary>
    private async Task<List<(AtspiNode Field, IReadOnlySet<AtspiRef> Inside, string? Holds, bool HasKeyboard)>> DatesOfAsync(IReadOnlyList<AtspiNode> controls)
    {
        var around = await Task.WhenAll(controls.Where(n => n.RoleName == "spin button").Select(n => LimitedAsync(() => AtspiDates.AroundAsync(client, n.Ref)))).ConfigureAwait(false);
        var fields = around.OfType<AtspiRef>().Distinct().Select(r => new AtspiNode { Ref = r }).ToList();
        if (fields.Count == 0) return [];
        var described = Task.WhenAll(DescribeAsync(fields, withChildCount: false), BoxesAsync(fields));
        var found = await Task.WhenAll(fields.Select(f => LimitedAsync(async () =>
        {
            var inside = client.FindAsync(f.Ref, PageControls, null, inState: false, 40);
            var now = await AtspiDates.ReadAsync(client, f.Ref).ConfigureAwait(false);
            return (Inside: await inside.ConfigureAwait(false) ?? [], Now: now);
        }))).ConfigureAwait(false);
        await described.ConfigureAwait(false);
        return [.. fields.Zip(found).Where(f => f.Second.Now is not null).Select(f => (f.First, (IReadOnlySet<AtspiRef>)f.Second.Inside.ToHashSet(), DateField.Shown(f.Second.Now!), f.Second.Now!.Boxes.Any(b => b.HasKeyboard)))];
    }

    /// <summary>Makes one control of each date field among these. When the app takes too long to tell of them, they stay as they are.</summary>
    public async Task JoinDatesAsync(List<AtspiNode> controls, int atMostMs)
    {
        var dates = DatesOfAsync([.. controls]);
        if (await Task.WhenAny(dates, Task.Delay(atMostMs)).ConfigureAwait(false) == dates && dates.IsCompletedSuccessfully) AtspiDates.Join(controls, [], dates.Result);
    }
}
