using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Linux.Platform.AtSpi;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>How the date fields of Chromium and Firefox are read over AT-SPI, and what the list makes of them.</summary>
[TestFixture]
public class DateFieldTests
{
    private const ulong Usable = 1UL << AtspiState.Showing | 1UL << AtspiState.Enabled | 1UL << AtspiState.Sensitive, Focused = 1UL << AtspiState.Focused;

    private static AtspiRef At(string path) => new(":1.7", path);
    private static AtspiDateBox Chromium(string text, double number, double min, double max, ulong states = Usable) => new(At("/b"), "spin button", states, text, number, min, max);
    /// <summary>It says nothing of the numbers that a box takes, which arrives as 0.</summary>
    private static AtspiDateBox Firefox(string text, ulong states = Usable, double max = 0) => new(At("/b"), "spin button", states, text, 0, 0, max);
    private static AtspiDateBox FirefoxHalf(string text) => new(At("/b"), "entry", Usable, text);

    private static string? Shown(params AtspiDateBox[] boxes) => DateField.Shown(AtspiDates.Of(boxes, Usable), [DatePart.Month, DatePart.Day, DatePart.Year]);

    [TestCase("date", true)]
    [TestCase("time", true)]
    [TestCase("datetime-local", true)]
    [TestCase("month", true)]
    [TestCase("week", false)]
    [TestCase("number", false)]
    [TestCase(null, false)]
    public void TheFieldSaysWhatKindItIs(string? type, bool isDate) =>
        Assert.That(AtspiDates.IsDate(type is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["text-input-type"] = type }), Is.EqualTo(isDate));

    [Test]
    public void ChromiumTellsTheNumbersThatItsBoxesTake()
    {
        Assert.That(Shown(Chromium("05", 5, 1, 31), Chromium("07", 7, 1, 12), Chromium("2027", 2027, 1, 275760)), Is.EqualTo("2027-07-05"));
        Assert.That(Shown(Chromium("02", 2, 1, 12), Chromium("30", 30, 0, 59), Chromium("PM", 2, 1, 2)), Is.EqualTo("14:30"));
        Assert.That(Shown(Chromium("July", 7, 1, 12), Chromium("2027", 2027, 1, 275760)), Is.EqualTo("2027-07"));
        Assert.That(Shown(Chromium("", 0, 1, 31), Chromium("07", 7, 1, 12), Chromium("2027", 2027, 1, 275760)), Is.Null, "one that is not complete holds nothing");
    }

    [Test]
    public void FirefoxTellsOnlyWhatItsBoxesShow()
    {
        Assert.That(Shown(Firefox("07"), Firefox("25"), Firefox("2027")), Is.EqualTo("2027-07-25"));
        Assert.That(Shown(Firefox("07", max: 100), Firefox("25", max: 100), Firefox("2027", max: 100)), Is.EqualTo("2027-07-25"), "0 to 100 is what a browser says that does not know");
        Assert.That(Shown(Firefox("07"), Firefox("05"), Firefox("2027")), Is.EqualTo("07/05/2027"), "nobody can tell which is the month");
        Assert.That(Shown(Firefox("14"), Firefox("30")), Is.EqualTo("14:30"));
        Assert.That(Shown(Firefox(""), Firefox(""), Firefox("")), Is.Null);
        var time = AtspiDates.Of([Firefox("02"), Firefox("30", Usable | Focused), FirefoxHalf("--")], Usable);
        Assert.That(time.Boxes.Select(b => (b.Text, b.IsHalf, b.Holds, b.HasKeyboard)), Is.EqualTo(new (string, bool?, int?, bool)[] { ("02", false, 2, false), ("30", false, 30, true), ("", true, null, false) }));
    }

    private static AtspiNode Node(string path, string role, string name, double x, double y, double width = 20) =>
        new() { Ref = At(path), RoleName = role, Name = name, Box = new RectD(x, y, width, 20), Depth = 1, States = Usable };

    [Test]
    public void AFieldStandsInThePlaceOfItsBoxes()
    {
        List<AtspiNode> controls =
        [
            Node("/name", "entry", "Name", 100, 40, 200), Node("/m", "spin button", "Month", 100, 100), Node("/d", "spin button", "Day", 120, 100), Node("/y", "spin button", "Year", 140, 100),
            Node("/picker", "push button", "Show date picker", 280, 100), Node("/guests", "spin button", "Guests", 100, 140, 60), Node("/go", "push button", "Search", 100, 180, 80)
        ];
        controls[1].InPopup = true;
        List<AtspiNode> words = [Node("/w1", "static", "Arrival", 20, 100, 60), Node("/w2", "static", "05", 122, 102, 10)];
        var field = Node("/arrival", "date editor", "Arrival", 100, 100, 200);
        AtspiDates.Join(controls, words, [(field, new HashSet<AtspiRef> { At("/m"), At("/d"), At("/y"), At("/picker") }, "2027-07-05", true)]);

        Assert.That(controls.Select(n => n.Name), Is.EqualTo(new[] { "Name", "Arrival", "Guests", "Search" }));
        Assert.That(field is { Says: "2027-07-05", InPopup: true } && field.Is(AtspiState.Focused), Is.True);
        Assert.That(words.Select(w => w.Name), Is.EqualTo(new[] { "Arrival" }), "what the boxes show is no text beside them");
        var info = AtspiRoles.Classify(field.RoleName, editable: false);
        Assert.That((info.Role, info.Kind), Is.EqualTo((DateField.Role, AtspiRoleKind.Interactive)));
        Assert.That(TargetResolver.IsInteractive(info.Role));
    }

    [Test]
    public void AFieldOutOfSightIsLeftAsItWas()
    {
        List<AtspiNode> controls = [Node("/m", "spin button", "Month", 100, 100)];
        var field = Node("/arrival", "date editor", "Arrival", 0, 0);
        field.Box = null;
        AtspiDates.Join(controls, [], [(field, new HashSet<AtspiRef> { At("/m") }, null, false)]);
        Assert.That(controls.Single().Name, Is.EqualTo("Month"));
    }

    /// <summary>A date editor of another program, such as a calendar's, is what it was before.</summary>
    [Test]
    public void ADateEditorWithoutBoxesIsWalkedLikeAnyOtherGroup() =>
        Assert.That(AtspiRoles.Classify("date editor", editable: false).Kind, Is.EqualTo(AtspiRoleKind.Container));
}
