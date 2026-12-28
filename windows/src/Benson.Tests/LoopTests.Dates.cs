using Benson.Core.Accessibility;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

// Steps that fill in a field for a date or a time.
public sealed partial class LoopTests
{
    private const DatePart Year = DatePart.Year, Month = DatePart.Month, Day = DatePart.Day;

    private static AXNodeSnapshot DateNode(string title, int y) => new(0, DateField.Role, title, null, 100, y, 160, 24, IsEnabled: true) { Key = title };

    /// <summary>A form with two dates, a name and a button.</summary>
    private static (FakeDateField Arrival, FakeDateField Departure) ShowForm(Desk desk)
    {
        FakeDateField arrival = new FakeChromiumDate([Day, Month, Year], tellsWhole: true), departure = new FakeFirefoxDate([Month, Day, Year]);
        (desk.App.Dates["Arrival"], desk.App.Dates["Departure"]) = (arrival, departure);
        desk.App.Set(DateNode("Arrival", 100), DateNode("Departure", 140), Field("Name", 100, 180), Button("Search", 100, 220));
        desk.App.TakesValues = _ => true;
        return (arrival, departure);
    }

    [TestCase("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05"}""")]
    [TestCase("""{"op":"ax_set_value","id":1,"text":"2027-07-05"}""")]
    [TestCase("""{"op":"type_text","target":"Arrival","text":"2027-07-05"}""")]
    [TestCase("""{"op":"type_text","id":1,"text":"5 July 2027"}""")]
    [TestCase("""{"op":"press","target":"Arrival"},{"op":"type_text","text":"2027-07-05"}""")]
    [CancelAfter(30_000)]
    public async Task ADateIsWrittenIntoItsBoxes(string steps)
    {
        using var desk = new Desk(_ => Plan(steps, done: true));
        var (arrival, departure) = ShowForm(desk);

        await desk.Do("arrive on 5 July 2027");

        Assert.That(arrival.Holds, Is.EqualTo("2027-07-05"), desk.Told());
        Assert.That(departure.Keys, Is.Empty);
    }

    [Test, CancelAfter(30_000)]
    public async Task ADateGoesWhereTheKeyboardIs()
    {
        using var desk = new Desk(_ => Plan("""{"op":"type_text","text":"2027-07-05"}""", done: true));
        var (arrival, departure) = ShowForm(desk);
        departure.Focus(0);

        await desk.Do("it is 5 July 2027");

        Assert.That((arrival.Holds, departure.Holds), Is.EqualTo(("", "2027-07-05")), desk.Told());
    }

    [TestCase("""{"op":"ax_set_value","target":"Arrival","text":"soon"}""")]
    [TestCase("""{"op":"type_text","target":"Arrival","text":"soon"}""")]
    [CancelAfter(30_000)]
    public async Task WhatIsNoDateIsExplainedAndNotTyped(string step)
    {
        using var desk = new Desk(n => n == 1 ? Plan(step, done: false) : Plan("", done: true));
        var (arrival, _) = ShowForm(desk);

        await desk.Do("arrive soon");

        Assert.That(desk.Model.Asked(2), Does.Contain("takes a full date or time, such as 2027-03-04 or 14:30, so \"soon\" was not typed."), desk.Told());
        Assert.That(arrival.Keys, Is.Empty);
        Assert.That(desk.Input.TypedAt, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task ADateThatDidNotArriveIsNoSuccess()
    {
        using var desk = new Desk(n => n == 1 ? Plan("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05"},{"op":"press","target":"Search"}""", done: true) : Plan("", done: true));
        ShowForm(desk);
        desk.App.Dates["Arrival"] = new FakeChromiumDate([Day, Month, Year], tellsWhole: true) { IsDeaf = true };

        await desk.Do("search from 5 July 2027");

        Assert.That(desk.Model.Asked(2), Does.Contain("is not complete after 2027-07-05"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Not.Contain("Search"), "what counts on the date is not done");
    }

    /// <summary>The boxes take keys, and keys go to the app in front.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ADateIsAlsoWrittenWhileBensonWorksInTheBackground()
    {
        using var desk = new Desk(_ => Plan("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05"}""", done: true));
        desk.State.BackgroundModeEnabled = true;
        var (arrival, _) = ShowForm(desk);

        await desk.Do("arrive on 5 July 2027");

        Assert.That(arrival.Holds, Is.EqualTo("2027-07-05"), desk.Told());
    }
}
