using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

// Fields for a date or a time.
public static partial class TargetResolver
{
    /// <summary>
    /// The date field that a typing step is for: a whole date goes into the field that is named or was just pressed. One that
    /// is named exactly is meant whatever the text is, and tells then what it takes. Null when the text belongs elsewhere.
    /// </summary>
    /// <param name="pressed">What the step before pressed.</param>
    public static AXNodeSnapshot? DateFieldFor(ActionStep step, AXNodeSnapshot? pressed, IReadOnlyList<AXNodeSnapshot> seen)
    {
        if (string.IsNullOrWhiteSpace(step.Text)) return null;
        var dates = seen.Where(n => DateField.IsOne(n.Role)).ToList();
        if (step.Id is { } id) return dates.Find(n => n.Number == id);
        bool isDate = WrittenDate.Read(step.Text, DateField.Order()) is not null;
        string name = (step.Target ?? step.Label ?? string.Empty).Trim();
        if (pressed is not null && !(isDate && DateField.IsOne(pressed.Role))) pressed = null;
        if (name.Length == 0 || (pressed is not null && NameMatching.Fit(name, pressed.Title) != NameFit.None)) return pressed;
        if (isDate && BestMatch(name, dates, null, step.Near) is { Ties: 0 } best) return best.Node;
        return dates.Where(n => NameMatching.Fit(name, n.Title) == NameFit.Same).Take(2).ToList() is [var one] ? one : null;
    }
}
