using Benson.Core.Audio;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Names that sound alike, whatever the recognizer wrote. The same pairs as on the Mac.</summary>
[TestFixture]
public sealed class SoundMatchTests
{
    [TestCase("eggs", "X")]
    [TestCase("critter", "Krita")]
    [TestCase("clawed", "Claude")]
    [TestCase("recast", "Raycast")]
    [TestCase("be hands", "Behance")]
    public void TheseSoundAlike(string heard, string name) => Assert.That(SoundMatch.Likeness(heard, name), Is.GreaterThan(0.7));

    [TestCase("eggs", "Etsy")]
    [TestCase("menu", "Miro")]
    [TestCase("door", "Docker")]
    [TestCase("settings", "Slack")]
    [TestCase("page", "Pages app store")]
    public void TheseDoNot(string heard, string name) => Assert.That(SoundMatch.Likeness(heard, name), Is.LessThan(0.7));

    [TestCase("eggs", "X")]
    [TestCase("Krita", "critter")]
    [TestCase("", "X")]
    [TestCase("日本", "X")]
    [TestCase("a", "b")]
    [TestCase("Ana\u00efs", "Anais")]
    public void ItWorksBothWaysAndNeverFails(string a, string b)
    {
        double there = SoundMatch.Likeness(a, b);
        Assert.That(SoundMatch.Likeness(b, a), Is.EqualTo(there).Within(0.0001));
        Assert.That(there, Is.InRange(0.0, 1.0));
    }

    [Test]
    public void AnAccentDoesNotCount() => Assert.That(SoundMatch.Likeness("Anais", "Ana\u00efs"), Is.EqualTo(1));
}
