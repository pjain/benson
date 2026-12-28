using System.Diagnostics;
using Benson.Core.Brain;
using Benson.Core.Security;
using static Benson.Core.Brain.TextPassage;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>
/// Reads all the text of a window in the order it is read, also what is off screen, for <see cref="TextPassage"/>.
/// A page tells its text box by box, with a mark in it for each box that is in it.
/// </summary>
internal sealed class AtspiPassageReader(AtspiClient client, CancellationToken ct)
{
    private const char Box = '\uFFFC';
    private const int MostParts = 20_000;
    private const int Deepest = 80;
    private const int LongestText = 400_000;
    private static readonly TimeSpan MayTake = TimeSpan.FromSeconds(2.5);
    private static readonly Node Nothing = new(Part.Group);

    private readonly SemaphoreSlim _gate = new(80);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _read;

    public async Task<Node> ReadAsync(AtspiRef at, int depth = 0)
    {
        if (depth > Deepest || Interlocked.Increment(ref _read) > MostParts) return Nothing;
        string role, text;
        bool isField;
        List<AtspiRef> parts = [];
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_clock.Elapsed > MayTake) return Nothing;
            role = await client.GetRoleNameAsync(at).ConfigureAwait(false);
            if (IsLeftOut(role)) return Nothing;
            // The pages of the other tabs can be there too.
            if (role is "document web" or "document frame" or "internal frame" && !AtspiState.Has(await client.GetStatesAsync(at).ConfigureAwait(false), AtspiState.Showing)) return Nothing;
            if (role is "push button" or "toggle button") return new Node(Part.Button, await client.GetNameAsync(at).ConfigureAwait(false));
            if (role is "image" or "icon") return new Node(Part.Image, EmojiIn(await client.GetNameAsync(at).ConfigureAwait(false)));
            // Pages call a piece of a sentence that as well.
            isField = role is "entry" or "terminal" || (role == "text" && AtspiState.Has(await client.GetStatesAsync(at).ConfigureAwait(false), AtspiState.Editable));
            int count = await client.GetCharacterCountAsync(at).ConfigureAwait(false);
            text = count > 0 ? await client.GetTextAsync(at, 0, Math.Min(count, LongestText)).ConfigureAwait(false) : string.Empty;
            if (role == "entry" && SensitiveFields.Suggests(text)) return Nothing;
            if (text.Length == 0 || text.Contains(Box)) parts = await client.GetFewChildrenAsync(at).ConfigureAwait(false);
            // Only what holds nothing else is read by its name, which can also be all that is in it.
            if (text.Length == 0 && parts.Count == 0 && role is "label" or "static" or "link") text = await client.GetNameAsync(at).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        return Together(isField ? Part.Field : PartOf(role), text, parts.Count == 0 ? [] : await Task.WhenAll(parts.Select(p => ReadAsync(p, depth + 1))).ConfigureAwait(false));
    }

    /// <summary>Puts what is in a box where the marks in its text are.</summary>
    internal static Node Together(Part part, string text, IReadOnlyList<Node> parts)
    {
        string[] runs = text.Split(Box);
        // The words between the boxes are parts of their own for some browsers, and are in the text already.
        var boxes = parts.Count == runs.Length - 1 ? parts : parts.Where(p => p.Part != Part.Text).ToList();
        if (runs.Length == 1 || boxes.Count != runs.Length - 1)
            return text.Length > 0 && !parts.Any(HasText) ? new Node(part, text.Replace(Box.ToString(), string.Empty, StringComparison.Ordinal)) : new Node(part) { Children = parts };
        var children = new List<Node>();
        for (int i = 0; i < runs.Length; i++)
        {
            if (runs[i].Length > 0) children.Add(new Node(Part.Text, runs[i]));
            if (i < boxes.Count) children.Add(boxes[i]);
        }
        return new Node(part) { Children = children };
    }

    private static bool HasText(Node node) => node.Text.Length > 0 || node.Children.Any(HasText);

    private static Part PartOf(string role) => role switch
    {
        "static" or "label" or "text" => Part.Text,
        "link" => Part.Link,
        "table row" => Part.Row,
        _ => Part.Group
    };

    private static bool IsLeftOut(string role) => AtspiRoles.IsPasswordRole(role) ||
        role is "menu bar" or "menu" or "popup menu" or "menu item" or "tool bar" or "scroll bar" or "page tab list" or "tool tip" or "separator" or "title bar";
}
