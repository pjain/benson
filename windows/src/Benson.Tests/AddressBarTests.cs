using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>What a browser adds to an address while it is typed is taken away before Enter.</summary>
[TestFixture]
public sealed class AddressBarTests
{
    private static AddressField Field(string own, string added) => new(own + added, added);

    [TestCase("https://example.com", "/someone/status/12345", "https://example.com")]
    [TestCase("example.com", "/news", "https://example.com")]
    [TestCase("Weather", " in Oslo", "weather")]
    public void WhatTheBrowserAddedIsFound(string own, string added, string typed) =>
        Assert.That(AddressBar.HasAddition(Field(own, added), typed), Is.True);

    [Test]
    public void OtherSelectionsStay()
    {
        Assert.That(AddressBar.HasAddition(Field("https://example.com", ""), "https://example.com"), Is.False);
        Assert.That(AddressBar.HasAddition(Field("", "https://example.com"), "example.org"), Is.False, "everything is selected, as after Ctrl+L: nothing was typed yet");
        Assert.That(AddressBar.HasAddition(new("https://example.com/a/b"), "https://"), Is.False, "selected in the middle");
        Assert.That(AddressBar.HasAddition(Field("somewhere.else", "/page"), "example.com"), Is.False, "not the words that were typed");
        Assert.That(AddressBar.HasAddition(Field("example.com", "/news"), " "), Is.False);
    }

    /// <summary>A browser that ends every address with a page it knows, until Delete takes that away.</summary>
    private static LoopTests.Desk Browser(string step)
    {
        var desk = new LoopTests.Desk(n => n == 1
            ? [new(0, $$"""{"say":"","actions":[{{step}}],"more_steps":true}""")]
            : [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")]) { SaysYes = true };
        desk.App.AppName = "Google Chrome";
        desk.App.Set(Text("A page", 100, 60));
        desk.App.Address = new("");
        desk.Input.WhenTyped = text =>
        {
            desk.App.Picture++;
            if (text == "\n") { desk.Tools.Opened.Add(desk.App.Address!.Value); return; }
            desk.App.Address = Field(text, "/seen/last/week");
        };
        desk.Input.WhenKey = key =>
        {
            if (key == "delete") desk.App.Address = new(desk.App.Address!.Value[..^desk.App.Address.SelectedAtEnd.Length]);
        };
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task EnterOpensWhatWasTyped()
    {
        using var desk = Browser("""{"op":"type_text","text":"example.com\n"}""");
        await desk.Do("open that page of mine in this tab");
        Assert.That(desk.Tools.Opened, Is.EqualTo(new[] { "example.com" }), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatStandsInAPageStays()
    {
        using var desk = Browser("""{"op":"type_text","text":"example.com"}""");
        desk.Input.WhenTyped = _ => desk.App.Picture++;
        desk.App.Address = null;
        await desk.Do("write the address of that page into the form");
        Assert.That(desk.Input.Keys, Does.Not.Contain("delete"));
    }
}
