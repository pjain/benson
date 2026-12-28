using System.Buffers;
using System.Globalization;
using System.Text;

namespace Benson.Core.Brain;

/// <summary>
/// Finds a post, a paragraph or any other passage in the window in front by its first and last words, and gives it back
/// word for word, with the part that is off screen. Nothing is selected, scrolled or clicked: dragging over a long text
/// only ever reaches what is on screen.
/// </summary>
public static class TextPassage
{
    /// <summary>What a part of the window is to the text around it.</summary>
    public enum Part { Group, Text, Link, Image, Button, Field, Row }

    /// <summary>What matters of a control, so that the rest can be tested without one.</summary>
    public sealed record Node(Part Part, string Text = "")
    {
        public IReadOnlyList<Node> Children { get; init; } = [];
        /// <summary>A web page: all its text in one piece, which knows the line breaks the parts leave out.</summary>
        public string? Whole { get; init; }
    }

    /// <summary>One run of text.</summary>
    /// <param name="Joint">What stands between it and the run before.</param>
    /// <param name="IsControl">The words on a button: they are no part of the text around it.</param>
    public sealed record Piece(string Text, string Joint = "", bool IsLink = false, bool IsControl = false)
    {
        /// <summary>The boxes it is in, from the window down.</summary>
        public IReadOnlyList<int> Blocks { get; init; } = [];
    }

    /// <summary>What came of looking: the passage, or how much of it is there.</summary>
    internal abstract record Found
    {
        internal sealed record Passage(string Text, string After) : Found;
        internal sealed record NoStart : Found;
        /// <summary>The first words are there, the last ones are not. The text goes on from the first words like this.</summary>
        internal sealed record NoEnd(string GoesOn) : Found;
    }

    // ---------------- from parts to text ----------------

    public static List<Piece> PiecesOf(Node root)
    {
        int lastBlock = 0;
        return Flow(root, [0], inLink: false);

        List<Piece> Flow(Node node, int[] blocks, bool inLink) =>
            node.Children.Count > 0 ? Container(node, blocks, inLink)
                : node.Text.Length == 0 ? []
                : [new Piece(node.Text, IsLink: inLink || node.Part == Part.Link, IsControl: node.Part == Part.Button) { Blocks = blocks }];

        List<Piece> Container(Node node, int[] blocks, bool inLink)
        {
            var pieces = new List<Piece>();
            bool wasInline = false, hasOwnText = node.Children.Any(c => c.Part == Part.Text);
            foreach (var child in node.Children)
            {
                bool isInline = child.Part is Part.Text or Part.Link or Part.Image || (hasOwnText && IsOnlyALink(child));
                if (!isInline) lastBlock++;
                var run = Flow(child, isInline ? blocks : [.. blocks, lastBlock], inLink || node.Part == Part.Link);
                if (run.Count == 0) continue;
                if (pieces.Count > 0)
                {
                    run[0] = run[0] with
                    {
                        Joint = node.Part == Part.Row ? "\t" : !isInline || !wasInline ? "\n" : pieces[^1].IsLink && run[0].IsLink ? " " : ""
                    };
                }
                wasInline = isInline;
                pieces.AddRange(run);
            }
            if (node.Whole is { } whole) AddMissingBreaks(pieces, whole);
            return pieces;
        }
    }

    /// <summary>A name or a link that a page puts in a box of its own in the middle of a sentence.</summary>
    private static bool IsOnlyALink(Node node)
    {
        while (node is { Part: Part.Group, Children.Count: 1 }) node = node.Children[0];
        return node.Part == Part.Link;
    }

    /// <summary>Two runs in the same paragraph can have a line break between them that neither holds.</summary>
    private static void AddMissingBreaks(List<Piece> pieces, string whole)
    {
        const char box = '\uFFFC';
        int at = 0;
        for (int i = 0; i < pieces.Count; i++)
        {
            string text = pieces[i].Text;
            int found = whole.IndexOf(text, at, Math.Min(whole.Length - at, text.Length + 2000), StringComparison.Ordinal);
            if (found < 0) continue;
            if (i > 0 && at > 0 && pieces[i].Joint.Length == 0 && found - at <= 4)
            {
                string gap = whole[at..found];
                if (gap.All(c => c == box || char.IsWhiteSpace(c))) pieces[i] = pieces[i] with { Joint = gap.Replace(box.ToString(), "", StringComparison.Ordinal) };
            }
            at = found + text.Length;
        }
    }

    /// <summary>
    /// Text that came without its parts (a document, a page read through the browser): each line is a run, and the lines up
    /// to an empty one belong together.
    /// </summary>
    public static List<Piece> PiecesOfText(string text)
    {
        int block = 1;
        var pieces = new List<Piece>();
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) block++;
            pieces.Add(new Piece(line, pieces.Count == 0 ? "" : "\n") { Blocks = [0, block] });
        }
        return pieces;
    }

    // ---------------- the passage ----------------

    /// <summary>Without <paramref name="until"/> it is the whole post, paragraph or field that starts with, or holds, the first words.</summary>
    internal static Found Find(string from, string? until, IReadOnlyList<Piece> pieces)
    {
        var joined = new StringBuilder();
        var owner = new List<int>();
        // Where each box ends, for a passage that runs to the end of its own.
        var ends = new Dictionary<int, int>();
        for (int i = 0; i < pieces.Count; i++)
        {
            if (i > 0) joined.Append(pieces[i].Joint);
            joined.Append(pieces[i].Text);
            while (owner.Count < joined.Length) owner.Add(i);
            foreach (int block in pieces[i].Blocks) ends[block] = joined.Length;
        }
        string text = joined.ToString();
        var page = Words.Of(text);
        string start = Words.Of(from).Plain, end = Words.Of(until ?? "").Plain;
        if (start.Length == 0) return new Found.NoStart();
        var starts = new List<int>();
        for (int at = page.Plain.IndexOf(start, StringComparison.Ordinal); at >= 0; at = page.Plain.IndexOf(start, at + 1, StringComparison.Ordinal)) starts.Add(at);
        if (starts.Count == 0) return new Found.NoStart();

        (int From, int To)? best = null;
        int stop = -1;
        foreach (int begin in starts)
        {
            int first = page.At[begin], to;
            if (end.Length == 0)
            {
                to = pieces[owner[first]].Blocks is [.., var block] ? ends[block] : first + 1;
                if (best is null || to - first > best.Value.To - best.Value.From) best = (first, to);
                continue;
            }
            // The last words may be the first ones too, but they never end before those.
            int earliest = Math.Max(begin, begin + start.Length - end.Length);
            if (stop < earliest) stop = page.Plain.IndexOf(end, earliest, StringComparison.Ordinal);
            // No later start finds what this one does not.
            if (stop < 0) break;
            to = page.After[stop + end.Length - 1];
            if (best is null || to - first < best.Value.To - best.Value.From) best = (first, to);
        }
        if (best is not { } found)
        {
            int goesOn = page.At[starts[0]];
            return new Found.NoEnd(text[goesOn..Math.Min(text.Length, goesOn + 600)]);
        }

        // An emoji, a quote mark or a bullet before the first word belongs to it, and so does what closes the last one.
        var (left, right) = found;
        int lineStart = left;
        while (lineStart > 0 && !IsNewline(text[lineStart - 1]) && !page.IsWord[lineStart - 1]) lineStart--;
        if (lineStart == 0 || IsNewline(text[lineStart - 1])) left = lineStart;
        else while (left > 0 && !char.IsWhiteSpace(text[left - 1]) && !page.IsWord[left - 1]) left--;

        int lineEnd = right;
        while (lineEnd < text.Length && !IsNewline(text[lineEnd]) && !page.IsWord[lineEnd]) lineEnd++;
        if (lineEnd == text.Length || IsNewline(text[lineEnd])) right = lineEnd;
        else while (right < text.Length && !char.IsWhiteSpace(text[right]) && !page.IsWord[right] && !"@#([{“‘".Contains(text[right])) right++;

        var passage = new StringBuilder();
        for (int i = left; i < right; i++)
            if (!pieces[owner[i]].IsControl) passage.Append(text[i]);
        string its = passage.ToString().Trim();
        return its.Length == 0 ? new Found.NoStart() : new Found.Passage(its, text[right..Math.Min(text.Length, right + 200)].Trim());
    }

    private static bool IsNewline(char c) => c is '\n' or '\r' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>
    /// The letters and digits of a text, and where in it they are. Only these count when words are compared: quotes, dots
    /// and spaces are often written another way.
    /// </summary>
    private sealed record Words(string Plain, List<int> At, List<int> After, bool[] IsWord)
    {
        public static Words Of(string text)
        {
            var plain = new StringBuilder(text.Length);
            var (at, after) = (new List<int>(text.Length), new List<int>(text.Length));
            var isWord = new bool[text.Length];
            bool before = false;
            for (int i = 0; i < text.Length;)
            {
                bool isWhole = Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out int length) == OperationStatus.Done;
                // An accent can be a character of its own, and then it belongs to the letter before it.
                before = isWhole && (Rune.IsLetter(rune) || Rune.IsNumber(rune) || (before && IsAccent(rune)));
                if (before)
                {
                    for (int k = 0; k < length; k++) isWord[i + k] = true;
                    foreach (char c in Rune.ToLowerInvariant(rune).ToString().Normalize(NormalizationForm.FormD))
                    {
                        plain.Append(c);
                        at.Add(i);
                        after.Add(i + length);
                    }
                }
                i += length;
            }
            return new Words(plain.ToString(), at, after, isWord);
        }

        /// <summary>The signs that only choose how an emoji looks are not meant.</summary>
        private static bool IsAccent(Rune rune) =>
            rune.Value is < 0xFE00 or > 0xFE0F && Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>Pages often draw emoji as small pictures whose description is the emoji.</summary>
    public static string EmojiIn(string? description)
    {
        var start = new StringBuilder();
        bool isEmoji = false;
        foreach (var rune in (description ?? string.Empty).EnumerateRunes())
        {
            if (Rune.IsLetter(rune) || Rune.IsWhiteSpace(rune) || rune.Value is '.' or ',' or ':' or ';') break;
            isEmoji |= rune.Value > 0x7F && Rune.GetUnicodeCategory(rune) is UnicodeCategory.OtherSymbol;
            start.Append(rune.ToString());
        }
        return isEmoji ? start.ToString() : string.Empty;
    }
}
