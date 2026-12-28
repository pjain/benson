using System.Collections.Concurrent;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>The part of a web page that one would have to scroll to.</summary>
internal sealed partial class LinuxAccessibilityEngine
{
    /// <summary>So many hidden controls of a page are all looked at. A page with more is asked only for those around what shows of it.</summary>
    private const int FewHidden = 300;
    private const int MostAbove = 30;
    /// <summary>What is above has mostly been on screen before, so looking for it may not take long.</summary>
    private const int AboveMs = 120;
    /// <summary>The list itself matters more than that a date in it is one line.</summary>
    private const int DatesMs = 150;

    private async Task<List<AXNodeSnapshot>> OutsideViewAsync(AtspiClient client, AtspiNode page, IReadOnlyList<AtspiNode> shown, int atMostBelow)
    {
        var reader = new AtspiWindowReader(client, null, Coords);
        await reader.BoxesAsync([page]).ConfigureAwait(false);
        if (page.Box is not { Height: > 40 } seen) return [];
        double end = _desktop?.Connection.Monitors() is { Count: > 0 } screens ? screens.Max(s => s.Bounds.Y + s.Bounds.Height) : double.MaxValue;
        var view = seen with { Height = Math.Min(seen.Bottom, end) - seen.Y };
        if (await client.FindAsync(page.Ref, AtspiWindowReader.PageControls, AtspiState.Showing, inState: false, FewHidden).ConfigureAwait(false) is not { } hidden) return [];
        // The first ones of a long page are all far above when one has scrolled down in it.
        if (hidden.Count == FewHidden && await AroundViewAsync(client, page.Ref, [.. shown.Where(n => n.Box is { } b && view.Contains(b.Center)).Select(n => n.Ref)], atMostBelow).ConfigureAwait(false) is { Count: > 0 } near) hidden = near;

        var nodes = hidden.Select(r => new AtspiNode { Ref = r }).ToList();
        await Task.WhenAll(reader.DescribeAsync(nodes, withChildCount: false), reader.BoxesAsync(nodes)).ConfigureAwait(false);
        await reader.JoinDatesAsync(nodes, DatesMs).ConfigureAwait(false);
        nodes.RemoveAll(n => n.Box is not { Width: >= 4, Height: >= 4 } || n.Name.Trim().Length == 0);
        return
        [
            .. Told(nodes.Where(n => ControlTree.IsBelow(n.Box!.Value, view)).OrderBy(n => n.Box!.Value.Y).ThenBy(n => n.Box!.Value.X)).Take(atMostBelow),
            .. Told(nodes.Where(n => ControlTree.IsAbove(n.Box!.Value, view)).OrderByDescending(n => n.Box!.Value.Bottom).ThenBy(n => n.Box!.Value.X)).Take(MostAbove).Select(n => n with { IsAbove = true })
        ];

        IEnumerable<AXNodeSnapshot> Told(IEnumerable<AtspiNode> controls)
        {
            foreach (var n in controls)
            {
                var info = AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable));
                if (info.Kind != AtspiRoleKind.Interactive || SensitiveFields.Hides(info.Role, n.Name)) continue;
                if (Describe(n, new AXNodeSnapshot(0, info.Role, string.Empty, info.Role == DateField.Role ? n.Says : null, 0, 0, 0, 0) { Key = n.Ref.Bus + n.Ref.Path }) is { } told) yield return told;
            }
        }
    }

    /// <summary>
    /// The hidden controls just before and just after what shows of a long page. All of them would take the browser a
    /// quarter of a second at each look.
    /// </summary>
    private static async Task<List<AtspiRef>> AroundViewAsync(AtspiClient client, AtspiRef page, IReadOnlyList<AtspiRef> shown, int atMostBelow)
    {
        if (shown.Count == 0) return [];
        // A heading or a button that stays where it is can come first or last in the page, and so can a column at the side.
        var starts = new[] { 1, .75, .4 }.Select(part => shown[(int)((shown.Count - 1) * part)]).Distinct();
        var ways = (await Task.WhenAll(starts.Select(s => WayUpAsync(client, s, page))).ConfigureAwait(false)).OfType<List<(AtspiRef Around, int Index, AtspiRef Part)>>().ToList();
        var after = Task.WhenAll(ways.Select(w => client.FindAfterAsync(page, w[0].Part, AtspiWindowReader.PageControls, AtspiState.Showing, inState: false, atMostBelow)));
        var before = new ConcurrentQueue<AtspiRef>();
        var above = Task.WhenAll(ways.TakeLast(2).Select(w => LookBackAsync(client, w, before)));
        var below = await after.ConfigureAwait(false);
        await Task.WhenAny(above, Task.Delay(AboveMs)).ConfigureAwait(false);
        return [.. below.OfType<List<AtspiRef>>().SelectMany(b => b).Concat([.. before]).Distinct()];
    }

    /// <summary>What a control is in, up to the page, and the how manieth part of that. Null when it is not on that page, such as a bubble of the browser over it.</summary>
    private static async Task<List<(AtspiRef Around, int Index, AtspiRef Part)>?> WayUpAsync(AtspiClient client, AtspiRef control, AtspiRef page)
    {
        const int deepest = 60;
        var way = new List<(AtspiRef, int, AtspiRef)>();
        for (var part = control; part != page;)
        {
            var around = client.GetParentAsync(part);
            var index = client.GetIndexInParentAsync(part);
            if (await around.ConfigureAwait(false) is not { } up || await index.ConfigureAwait(false) is not { } at || way.Count == deepest) return null;
            way.Add((up, at, part));
            part = up;
        }
        return way.Count > 0 ? way : null;
    }

    /// <summary>The hidden controls before a place in the page, the last ones of them first.</summary>
    private static async Task LookBackAsync(AtspiClient client, IReadOnlyList<(AtspiRef Around, int Index, AtspiRef Part)> way, ConcurrentQueue<AtspiRef> found)
    {
        const int atOnce = 12, deepest = 30, mostParts = 240;
        int left = MostAbove, parts = 0;
        foreach (var (around, index, _) in way) await BackAsync(around, index - 1, 0).ConfigureAwait(false);

        async Task BackAsync(AtspiRef around, int last, int depth)
        {
            for (; last >= 0 && left > 0 && parts < mostParts; last -= atOnce)
            {
                var some = await Task.WhenAll(Enumerable.Range(0, Math.Min(atOnce, last + 1)).Select(k => LookAsync(around, last - k))).ConfigureAwait(false);
                parts += some.Length;
                foreach (var (part, isHidden, inside) in some)
                {
                    if (left <= 0) return;
                    // It holds more than are wanted, and these are the first of them. The last ones are near.
                    if (inside.Count == MostAbove && depth < deepest) await BackAsync(part, await client.GetChildCountAsync(part).ConfigureAwait(false) - 1, depth + 1).ConfigureAwait(false);
                    else foreach (var control in Enumerable.Reverse(inside)) Add(control);
                    if (isHidden) Add(part);
                }
            }
        }

        void Add(AtspiRef control)
        {
            if (left-- > 0) found.Enqueue(control);
        }

        async Task<(AtspiRef Part, bool IsHidden, List<AtspiRef> Inside)> LookAsync(AtspiRef around, int index)
        {
            if (await client.GetChildAtIndexAsync(around, index).ConfigureAwait(false) is not { } part) return (default, false, []);
            var role = client.GetRoleAsync(part);
            var states = client.GetStatesAsync(part);
            var inside = client.FindAsync(part, AtspiWindowReader.PageControls, AtspiState.Showing, inState: false, MostAbove);
            bool isHidden = AtspiWindowReader.PageControls.Contains((int)await role.ConfigureAwait(false)) && !AtspiState.Has(await states.ConfigureAwait(false), AtspiState.Showing);
            return (part, isHidden, await inside.ConfigureAwait(false) ?? []);
        }
    }
}
