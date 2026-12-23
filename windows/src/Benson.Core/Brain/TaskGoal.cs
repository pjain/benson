namespace Benson.Core.Brain;

/// <summary>
/// The whole job: the first command, and what the user added while Benson worked, in the order they said it. The first
/// command stays the goal. The model decides whether later words add to it, change it or replace a part.
/// </summary>
internal sealed class TaskGoal(string command)
{
    /// <summary>Goal lines and the completion check show this much.</summary>
    public const int MaxLength = 1_000;
    private const int MaxFirstLength = 260;
    private const int MaxAdditionLength = 200;

    private readonly List<string> _additions = [];

    public void Add(string said)
    {
        string addition = said.Trim();
        if (addition.Length > 0) _additions.Add(addition);
    }

    /// <summary>The newest words count most, so a long first command makes room for them, and then the oldest additions do.</summary>
    public override string ToString()
    {
        if (_additions.Count == 0) return command;
        string first = Shorten(command, MaxFirstLength);
        int left = MaxLength - first.Length;
        var lines = new List<string>();
        for (int i = _additions.Count - 1; i >= 0; i--)
        {
            string line = $"then the user said: {Shorten(_additions[i], MaxAdditionLength)}";
            left -= line.Length + 3;
            if (left < 0) break;
            lines.Insert(0, line);
        }
        return string.Join('\n', [first, .. lines]);
    }

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + "...";
}
