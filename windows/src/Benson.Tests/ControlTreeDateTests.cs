using System.Globalization;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>How the date fields of browsers and of Windows are recognised in a window's tree, and what the list says of them.</summary>
[TestFixture]
public class ControlTreeDateTests
{
    private static ControlNode With(ControlNode n, params ControlNode[] inside)
    {
        foreach (var child in inside) n.Add(child);
        return n;
    }

    private static ControlNode Box(string name, string text, double min, double max, bool hasFocus = false) => new()
    {
        Type = UiaType.Spinner, Name = name, Value = text, IsReadOnly = false, HasFocus = hasFocus, CanFocus = true, Box = new RectD(110, 100, 20, 20), Key = name,
        Number = DateBox.Digits(text) ?? (text == "PM" ? 2 : 0), AskRange = () => (min, max)
    };

    private static ControlNode Page(string name, string? value, int type, params ControlNode[] inside) =>
        With(new() { Type = type, Name = name, Value = value, IsReadOnly = false, CanFocus = true, Box = new RectD(100, 100, 200, 24), Key = $"date/{name}" }, inside);

    /// <summary>As Chrome and Edge have it: the boxes lie in groups of their own, with a button for the calendar beside them.</summary>
    private static ControlNode Chromium(string name, string value, int type, params ControlNode[] boxes) =>
        Page(name, value, type, With(new() { Type = UiaType.Group, Box = new RectD(100, 100, 180, 24), Key = "edit" }, boxes),
            new ControlNode { Type = UiaType.Button, Name = "Show date picker", CanInvoke = true, Box = new RectD(280, 100, 20, 20), Key = "picker" });

    private static ControlNode GeckoBox(string name, string text, bool isHalf = false, bool hasFocus = false) => new()
    {
        Type = isHalf ? UiaType.Edit : UiaType.Spinner, Name = name, Value = text, ClassName = isHalf ? "datetime-edit-field" : "datetime-edit-field numeric", HasFocus = hasFocus, IsReadOnly = false, CanFocus = true,
        Box = new RectD(110, 100, 20, 20), Key = name, AskRange = () => (0, 0)
    };

    private static ControlReading Read(params ControlNode[] inside) =>
        ControlTree.Read(With(new() { Type = UiaType.Window, Name = "My app", Box = new RectD(0, 0, 1000, 700), Key = "window" }, inside), 100, new RectD(0, 0, 1000, 700));

    private static AXNodeSnapshot Only(params ControlNode[] inside)
    {
        var all = Read(inside).Controls.Select(c => c.Snapshot).ToList();
        Assert.That(all, Has.Count.EqualTo(1), string.Join(", ", all.Select(n => $"{n.Role} {n.Title}")));
        return all[0];
    }

    [Test, SetCulture("en-US")]
    public void ChromesFieldIsOneLineWithItsDate()
    {
        ControlNode Arrival(string value, string day, string month, string year, bool hasFocus = false) =>
            Chromium("Arrival", value, UiaType.Edit, Box("Day", day, 1, 31), Box("Month", month, 1, 12, hasFocus), Box("Year", year, 1, 275760));
        Assert.That(Only(Arrival("2027-07-05", "05", "07", "2027")) is { Role: DateField.Role, Title: "Arrival", Value: "2027-07-05", IsFocused: false }, Is.True);
        Assert.That(Only(Arrival("", "", "", "")).Value, Is.Null, "an empty one says nothing");
        Assert.That(Only(Arrival("", "05", "", "", hasFocus: true)) is { Value: null, IsFocused: true }, Is.True, "one that is not complete holds nothing");
    }

    [Test, SetCulture("en-US")]
    public void ChromesTimeIsAGroup()
    {
        var field = Only(Chromium("Start", "14:30", UiaType.Group, Box("Hours", "02", 1, 12), Box("Minutes", "30", 0, 59), Box("AM/PM", "PM", 1, 2)));
        Assert.That((field.Role, field.Value), Is.EqualTo((DateField.Role, "14:30")));
        field = Only(Chromium("When", "2027-07-05T14:30", UiaType.Edit, Box("Month", "07", 1, 12), Box("Day", "05", 1, 31), Box("Year", "2027", 1, 275760), Box("Hours", "02", 1, 12), Box("Minutes", "30", 0, 59), Box("AM/PM", "PM", 1, 2)));
        Assert.That((field.Role, field.Value), Is.EqualTo((DateField.Role, "2027-07-05 14:30")));
    }

    /// <summary>The month is a word there, and its box still tells which one it is.</summary>
    [Test]
    public void ChromesMonth()
    {
        var month = new ControlNode { Type = UiaType.Spinner, Name = "Month", Value = "July", Number = 7, Box = new RectD(110, 100, 60, 20), Key = "month", AskRange = () => (1, 12) };
        var field = Only(Chromium("From", "2027-07", UiaType.Edit, month, Box("Year", "2027", 1, 275760)));
        Assert.That((field.Role, field.Value), Is.EqualTo((DateField.Role, "2027-07")));
    }

    /// <summary>A week is no date, and neither is anything else that is made of numbers.</summary>
    [Test]
    public void OtherFieldsStayWhatTheyAre()
    {
        Assert.That(ControlTree.DateOf(Chromium("Week", "2027-W27", UiaType.Edit, Box("Week", "27", 1, 53), Box("Year", "2027", 1, 275760))), Is.Null);
        Assert.That(ControlTree.DateOf(Page("Size", "", UiaType.Group, Box("Width", "100", 1, 5000), Box("Height", "80", 1, 5000))), Is.Null);
        Assert.That(ControlTree.DateOf(Page("Rooms", null, UiaType.Group, Box("Adults", "2", 1, 12), Box("Children", "0", 0, 12), Box("Rooms", "1", 1, 9))), Is.Null, "a group that has no value itself");
        Assert.That(ControlTree.DateOf(Page("Name", "Kim", UiaType.Edit)), Is.Null);
    }

    [Test, SetCulture("en-US")]
    public void FirefoxMarksItsBoxes()
    {
        var picker = new ControlNode { Type = UiaType.Button, Name = "Calendar", CanInvoke = true, Box = new RectD(280, 100, 20, 20), Key = "picker" };
        ControlNode Arrival(string month, string day, string year, bool hasFocus = false) => Page("Arrival", null, UiaType.Group, GeckoBox("Month", month), GeckoBox("Day", day), GeckoBox("Year", year, hasFocus: hasFocus), picker);
        Assert.That(Only(Arrival("07", "25", "2027", hasFocus: true)) is { Role: DateField.Role, Title: "Arrival", Value: "2027-07-25", IsFocused: true }, Is.True);
        Assert.That(Only(Arrival("07", "05", "2027")).Value, Is.EqualTo("07/05/2027"), "nobody can tell which is the month");
        Assert.That(Only(Arrival("", "", "")).Value, Is.Null);
        Assert.That(ControlTree.DateOf(Arrival("", "", ""))!.Boxes, Has.Count.EqualTo(3));

        var start = ControlTree.DateOf(Page("Start", null, UiaType.Group, GeckoBox("Hour", "02"), GeckoBox("Minute", "30"), GeckoBox("AM/PM", "PM", isHalf: true), picker));
        Assert.That(start?.Boxes.Select(b => (b.Text, b.IsHalf, b.TellsRange)), Is.EqualTo(new (string, bool?, bool)[] { ("02", false, false), ("30", false, false), ("PM", true, false) }));
        start = ControlTree.DateOf(Page("Start", null, UiaType.Group, GeckoBox("Hour", ""), GeckoBox("Minute", ""), GeckoBox("AM/PM", "--", isHalf: true)));
        Assert.That(start?.Boxes[2].Text, Is.Empty, "the dashes stand there while nothing is in it");
    }

    /// <summary>What is around two fields is not a field with twice as many boxes.</summary>
    [Test]
    public void TwoFieldsBesideEachOtherAreTwo()
    {
        ControlNode Day(string name) => Page(name, null, UiaType.Group, GeckoBox("Month", ""), GeckoBox("Day", ""), GeckoBox("Year", ""));
        ControlNode Other(string name) => Chromium(name, "", UiaType.Edit, Box("Month", "", 1, 12), Box("Day", "", 1, 31), Box("Year", "", 1, 275760));
        var far = new ControlNode { Type = UiaType.Group, Box = new RectD(0, 50, 900, 200), Key = "form" };
        Assert.That(Read(With(far, Day("Arrival"), Day("Departure"), Other("From"), Other("To"))).Controls.Select(c => (c.Snapshot.Role, c.Snapshot.Title)),
            Is.EqualTo(new[] { "Arrival", "Departure", "From", "To" }.Select(n => (DateField.Role, n))));
    }

    /// <summary>The pickers of Windows programs have no box for each part. Their text and their numbers are listed as ever.</summary>
    [Test]
    public void WindowsOwnPickersStayWhatTheyAre()
    {
        ControlNode Picker(int type, string className, string? value) => new() { Type = type, Name = "Due", ClassName = className, Value = value, CanFocus = true, Box = new RectD(100, 100, 200, 24), Key = "due" };
        var text = new ControlNode { Type = UiaType.Edit, Name = "Day", Value = "05/07/2027", IsReadOnly = false, CanFocus = true, Box = new RectD(100, 100, 150, 24), Key = "text" };
        var wpf = With(Picker(UiaType.Custom, "DatePicker", "05/07/2027"), text);
        Assert.That(ControlTree.DateOf(wpf), Is.Null);
        Assert.That(Read(wpf).Controls.Select(c => c.Snapshot).Single(c => c.Role == "Edit"), Has.Property("Title").EqualTo("Day").And.Property("Value").EqualTo("05/07/2027"));
        foreach (int type in new[] { UiaType.Pane, UiaType.ComboBox, UiaType.Edit, UiaType.Group })
        {
            var old = Picker(type, "WindowsForms10.SysDateTimePick32.app.0.1", "05 July 2027");
            Assert.That(ControlTree.DateOf(old), Is.Null);
            Assert.That(Read(old).Controls.Select(c => c.Snapshot.Role), Has.None.EqualTo(DateField.Role));
        }
    }

    [Test, SetCulture("en-US")]
    public void ReadAgain_ItSaysWhatIsInItNow()
    {
        ControlNode Arrival(string value, bool hasFocus) => Chromium("Arrival", value, UiaType.Edit, Box("Month", "07", 1, 12, hasFocus), Box("Day", "05", 1, 31), Box("Year", "2027", 1, 275760));
        var before = Only(Arrival("", hasFocus: false));
        Assert.That(ControlTree.ReadAgain(Arrival("2027-07-05", hasFocus: true), before) is { Role: DateField.Role, Value: "2027-07-05", IsFocused: true }, Is.True);
    }

    [Test]
    public void APrivateOneSaysNothing()
    {
        var r = Read(Chromium("PIN", "2027-07-05", UiaType.Edit, Box("Month", "07", 1, 12), Box("Day", "05", 1, 31), Box("Year", "2027", 1, 275760)));
        Assert.That(r.Controls.Select(c => (c.Snapshot.Title, c.Snapshot.Value)), Is.EqualTo(new[] { (SensitiveFields.Title, (string?)null) }));
        Assert.That(r.SecureRects, Is.Not.Empty);
    }

    [Test]
    public void ItGetsTheWordsBesideItForAName()
    {
        var r = Read(new ControlNode { Type = UiaType.Text, Name = "Arrival", Box = new RectD(20, 100, 70, 20), Key = "label" }, Chromium("", "", UiaType.Edit, Box("Month", "", 1, 12), Box("Day", "", 1, 31), Box("Year", "", 1, 275760)));
        Assert.That(r.Controls.Select(c => c.Snapshot).Single(s => s.Role == DateField.Role).Title, Is.EqualTo("Arrival"));
    }
}
