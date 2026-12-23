namespace Benson.Core.Security;

/// <summary>A dialog in front: what it says, and the button Enter would press in it.</summary>
/// <param name="Text">Its texts, one per line, without the names of its buttons.</param>
/// <param name="DefaultButton">Empty when the app does not say which button that is.</param>
public sealed record DialogFacts(string Text, string DefaultButton = "");

/// <summary>What a control is to a reader of dialogs.</summary>
public enum DialogPart
{
    /// <summary>Holds other controls.</summary>
    Group,
    Dialog,
    Text,
    Heading,
    Button,
    Link,
    /// <summary>A field of several lines, where Enter starts a new line.</summary>
    LongText,
    /// <summary>Another control or a long list: its text is a name or content, not what the dialog says.</summary>
    Other
}

/// <summary>
/// Reads what the dialog around a control says. Works on any tree of controls, so the rules can be tested without a
/// desktop; each platform gives it the live one.
/// </summary>
public sealed class DialogReader<TNode>(
    Func<TNode, (DialogPart Part, string Text)> describe,
    Func<TNode, TNode?> parent,
    Func<TNode, IReadOnlyList<TNode>> children,
    Func<TNode, TNode?>? defaultButton = null,
    Func<bool>? isOutOfTime = null)
    where TNode : class
{
    public const int MaxDepth = 40;
    public const int MaxNodes = 200;
    public const int MaxTextLength = 1600;

    private bool IsOutOfTime => isOutOfTime?.Invoke() ?? false;

    /// <summary>The nearest dialog that holds <paramref name="node"/> (or is it).</summary>
    public TNode? DialogAround(TNode node)
    {
        TNode? current = node;
        for (int i = 0; i < MaxDepth && current is not null && !IsOutOfTime; i++)
        {
            if (describe(current).Part == DialogPart.Dialog) return current;
            current = parent(current);
        }
        return null;
    }

    /// <summary>
    /// The dialog that takes the keys. Null when there is none, or when Enter would only start a new line in it.
    /// <paramref name="bySpace"/>: Space, which only presses the button that has the focus.
    /// </summary>
    public DialogFacts? ReadFocused(TNode focused, bool bySpace = false)
    {
        var part = describe(focused).Part;
        if (bySpace ? part != DialogPart.Button : part == DialogPart.LongText) return null;
        return DialogAround(focused) is { } dialog ? Read(dialog, focused) : null;
    }

    /// <param name="focused">The control with the keyboard focus. Enter presses it when it is a button, else the default button.</param>
    public DialogFacts Read(TNode dialog, TNode? focused = null)
    {
        var lines = new List<string>();
        int visited = 0;

        void Add(string raw, bool joined)
        {
            string text = raw.Trim();
            if (text.Length == 0 || lines.Contains(text)) return;
            // A sentence on a web page comes in pieces when a part of it is bold or a link.
            if (joined && lines.Count > 0 && !".!?:".Contains(lines[^1][^1])) lines[^1] += " " + text;
            else lines.Add(text);
        }

        void Walk(TNode node, bool isRoot, int depth)
        {
            if (depth >= MaxDepth) return;
            bool afterText = false;
            foreach (var child in children(node))
            {
                if (visited++ >= MaxNodes || IsOutOfTime || lines.Sum(l => l.Length) >= MaxTextLength) return;
                var (part, text) = describe(child);
                switch (part)
                {
                    case DialogPart.Text:
                        Add(text, joined: afterText && !isRoot);
                        afterText = true;
                        break;
                    // A link in the middle of a sentence is part of it.
                    case DialogPart.Link when afterText:
                        Add(text, joined: !isRoot);
                        break;
                    case DialogPart.Group or DialogPart.Heading:
                        if (part == DialogPart.Heading) Add(text, joined: false);
                        afterText = false;
                        Walk(child, isRoot: false, depth + 1);
                        break;
                    default:
                        afterText = false;
                        break;
                }
            }
        }

        Add(describe(dialog).Text, joined: false);
        Walk(dialog, isRoot: true, depth: 0);

        var button = focused is not null && describe(focused).Part == DialogPart.Button ? focused : defaultButton?.Invoke(dialog);
        string all = string.Join('\n', lines);
        return new DialogFacts(all.Length > MaxTextLength ? all[..MaxTextLength] : all, button is null ? string.Empty : describe(button).Text.Trim());
    }
}
