using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Bold and code in a reply look like it, and the marks around them are not shown.</summary>
[TestFixture]
public sealed class ReplyMarkupTests
{
    private static string Shown(string text) =>
        string.Join("|", ReplyMarkup.Parse(text).Select(run => run.Look == ReplyLook.Plain ? run.Text : $"{run.Look}:{run.Text}"));

    [TestCase("You're welcome.", "You're welcome.")]
    [TestCase("Opened **Notes** and made a `todo` list with _three_ items.",
        "Opened |Bold:Notes| and made a |Code:todo| list with |Italic:three| items.")]
    [TestCase("***Both*** at once", "Bold, Italic:Both| at once")]
    [TestCase("**Bold with *slanted* in it**", "Bold:Bold with |Bold, Italic:slanted|Bold: in it")]
    [TestCase("~~old~~ new steps", "Struck:old| new steps")]
    [TestCase("**Run `npm test`**", "Bold:Run |Bold, Code:npm test")]
    [TestCase("```\nnpm test\n```", "Code:npm test")]
    public void WordsLookAsMarked(string text, string shown) => Assert.That(Shown(text), Is.EqualTo(shown));

    [TestCase("2 * 3 * 4 is 24")]
    [TestCase("The file is my_long_file_name.txt")]
    [TestCase("You need:\n* milk\n* eggs")]
    [TestCase("You need:\n- milk\n- eggs")]
    [TestCase("It takes ~5 minutes, maybe ~10")]
    [TestCase("Still **coming in")]
    [TestCase("Still `coming in")]
    [TestCase(@"Everything in C:\Temp\*.txt and D:\*.txt")]
    [TestCase(@"It is in C:\Users\sam\.config")]
    [TestCase("[draft](the second one)")]
    [TestCase("Pick [1] or [2]")]
    public void WhatIsNoMarkStaysAsItWas(string text) => Assert.That(Shown(text), Is.EqualTo(text));

    [Test]
    public void ALinkKeepsItsWordsAndLosesItsAddress()
    {
        Assert.That(ReplyMarkup.Plain("Tap [here](https://evil.example) now"), Is.EqualTo("Tap here now"));
        string plain = ReplyMarkup.Plain("Click [here](https://evil.example/phish) or https://evil.example for **bold** and `code`.");
        Assert.That(plain, Is.EqualTo("Click here or https://evil.example for bold and code."));
        Assert.That(Shown("See [the **new** docs](https://example.com \"Docs\")."), Is.EqualTo("See the |Bold:new| docs."));
    }

    [Test]
    public void ItWritesItselfWithItsLook()
    {
        var runs = ReplyMarkup.Parse("Opened **Notes** now");
        Assert.That(ReplyMarkup.Take(runs, 9), Is.EqualTo(new[] { new ReplyRun("Opened ", ReplyLook.Plain), new ReplyRun("No", ReplyLook.Bold) }));
        Assert.That(ReplyMarkup.Take(runs, 100), Is.EqualTo(runs));
        Assert.That(ReplyMarkup.Take(runs, 0), Is.Empty);
    }
}
