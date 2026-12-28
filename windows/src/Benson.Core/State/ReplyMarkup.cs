using System.Text;

namespace Benson.Core.State;

[Flags]
public enum ReplyLook
{
    Plain = 0,
    Bold = 1,
    Italic = 2,
    Code = 4,
    Struck = 8
}

/// <summary>Words of a reply that look the same.</summary>
public readonly record struct ReplyRun(string Text, ReplyLook Look);

/// <summary>
/// The bold, slanted, struck and code words of a reply, without the marks around them. Lines and lists stay as they were
/// written. A link keeps its words only and can't be pressed: where it goes may have come from a page.
/// </summary>
public static class ReplyMarkup
{
    private static readonly char[] Marks = ['*', '_', '`', '~', '['];

    /// <summary>Words, or marks like "**" that may stand around words.</summary>
    private sealed class Piece
    {
        public string Words = string.Empty;
        public ReplyLook Look;
        public char Mark;
        /// <summary>How many marks it had, and how many are left.</summary>
        public int Length, Left;
        public bool Opens, Closes;
    }

    public static IReadOnlyList<ReplyRun> Parse(string text)
    {
        if (text.Length == 0) return [];
        if (text.IndexOfAny(Marks) < 0) return [new ReplyRun(text, ReplyLook.Plain)];
        var pieces = Split(text);
        Pair(pieces);
        var runs = new List<ReplyRun>();
        foreach (var piece in pieces)
        {
            // Marks without a partner are only letters.
            string words = piece.Length > 0 ? new string(piece.Mark, piece.Left) : piece.Words;
            if (words.Length == 0) continue;
            if (runs.Count > 0 && runs[^1].Look == piece.Look) runs[^1] = new ReplyRun(runs[^1].Text + words, piece.Look);
            else runs.Add(new ReplyRun(words, piece.Look));
        }
        return runs;
    }

    public static string Plain(IReadOnlyList<ReplyRun> runs) => string.Concat(runs.Select(run => run.Text));

    public static string Plain(string text) => Plain(Parse(text));

    /// <summary>The first letters, for a reply that writes itself.</summary>
    public static IReadOnlyList<ReplyRun> Take(IReadOnlyList<ReplyRun> runs, int letters)
    {
        var taken = new List<ReplyRun>();
        foreach (var run in runs)
        {
            if (letters <= 0) break;
            taken.Add(run.Text.Length <= letters ? run : new ReplyRun(run.Text[..letters], run.Look));
            letters -= run.Text.Length;
        }
        return taken;
    }

    private static List<Piece> Split(string text)
    {
        var pieces = new List<Piece>();
        var words = new StringBuilder();
        void EndWords()
        {
            if (words.Length > 0) pieces.Add(new Piece { Words = words.ToString() });
            words.Clear();
        }

        int at = 0;
        while (at < text.Length)
        {
            char c = text[at];
            if (c == '\\' && at + 1 < text.Length && Marks.Contains(text[at + 1]))
            {
                // The backslash stays: in "C:\Temp\*.txt" it belongs to the words.
                words.Append(c).Append(text[at + 1]);
                at += 2;
            }
            else if (c == '`')
            {
                int count = CountAt(text, at);
                int end = EndOfCode(text, at + count, count);
                if (end < 0) words.Append(c, count);
                else
                {
                    EndWords();
                    string code = text[(at + count)..end].Trim('\r', '\n');
                    if (code.Length > 2 && code[0] == ' ' && code[^1] == ' ') code = code[1..^1];
                    pieces.Add(new Piece { Words = code, Look = ReplyLook.Code });
                }
                at = end < 0 ? at + count : end + count;
            }
            else if (c == '[' && LinkAt(text, at) is { } link)
            {
                EndWords();
                pieces.AddRange(Split(link.Words));
                at = link.End;
            }
            else if (c is '*' or '_' or '~')
            {
                int count = CountAt(text, at);
                EndWords();
                pieces.Add(MarksAt(text, at, count));
                at += count;
            }
            else
            {
                words.Append(c);
                at++;
            }
        }
        EndWords();
        return pieces;
    }

    private static int CountAt(string text, int at)
    {
        int end = at;
        while (end < text.Length && text[end] == text[at]) end++;
        return end - at;
    }

    /// <summary>Where as many backticks stand as opened it, or -1.</summary>
    private static int EndOfCode(string text, int from, int count)
    {
        int at = text.IndexOf('`', from);
        while (at >= 0)
        {
            int found = CountAt(text, at);
            if (found == count) return at;
            at = text.IndexOf('`', at + found);
        }
        return -1;
    }

    /// <summary>Marks open before a word and close after one, so "2 * 3" and "a_file_name" stay as they are.</summary>
    private static Piece MarksAt(string text, int at, int count)
    {
        char before = at > 0 ? text[at - 1] : ' ', after = at + count < text.Length ? text[at + count] : ' ';
        bool isSignBefore = char.IsPunctuation(before) || char.IsSymbol(before), isSignAfter = char.IsPunctuation(after) || char.IsSymbol(after);
        bool isAtStart = !char.IsWhiteSpace(after) && (!isSignAfter || char.IsWhiteSpace(before) || isSignBefore);
        bool isAtEnd = !char.IsWhiteSpace(before) && (!isSignBefore || char.IsWhiteSpace(after) || isSignAfter);
        char mark = text[at];
        return new Piece
        {
            Mark = mark,
            Length = count,
            Left = count,
            Opens = mark == '_' ? isAtStart && (!isAtEnd || isSignBefore) : isAtStart && (mark != '~' || count == 2),
            Closes = mark == '_' ? isAtEnd && (!isAtStart || isSignAfter) : isAtEnd && (mark != '~' || count == 2)
        };
    }

    /// <summary>The words of "[words](address)", and where it ends.</summary>
    private static (string Words, int End)? LinkAt(string text, int at)
    {
        int close = PartnerOf(text, at, '[', ']');
        if (close <= at + 1 || close + 1 >= text.Length || text[close + 1] != '(') return null;
        int end = PartnerOf(text, close + 1, '(', ')');
        if (end < 0) return null;
        string address = text[(close + 2)..end].Trim();
        int gap = address.IndexOfAny([' ', '\n']);
        // After the address only a title in quotes may follow. Anything else is words in brackets.
        if (gap >= 0 && address[gap..].TrimStart() is not ['"' or '\'', ..]) return null;
        return (text[(at + 1)..close], end + 1);
    }

    private static int PartnerOf(string text, int at, char open, char close)
    {
        int depth = 0;
        for (int i = at; i < text.Length; i++)
        {
            if (text[i] == open) depth++;
            else if (text[i] == close && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>Two marks around words are bold and one is slanted. The nearest partner counts.</summary>
    private static void Pair(List<Piece> pieces)
    {
        for (int close = 0; close < pieces.Count; close++)
        {
            var end = pieces[close];
            while (end.Closes && end.Left > 0)
            {
                int open = close - 1;
                while (open >= 0 && !IsPartner(pieces[open], end)) open--;
                if (open < 0) break;
                var start = pieces[open];
                int used = start.Left >= 2 && end.Left >= 2 ? 2 : 1;
                var look = end.Mark == '~' ? ReplyLook.Struck : used == 2 ? ReplyLook.Bold : ReplyLook.Italic;
                for (int i = open + 1; i < close; i++)
                {
                    pieces[i].Look |= look;
                    pieces[i].Opens = pieces[i].Closes = false;
                }
                start.Left -= used;
                end.Left -= used;
            }
        }
    }

    private static bool IsPartner(Piece start, Piece end) =>
        start.Opens && start.Left > 0 && start.Mark == end.Mark
        && (!(start.Closes || end.Opens) || (start.Length + end.Length) % 3 != 0 || start.Length % 3 == 0 && end.Length % 3 == 0);
}
