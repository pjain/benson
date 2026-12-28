using Benson.Linux.Platform.AtSpi;
using NUnit.Framework;
using static Benson.Core.Brain.TextPassage;

namespace Benson.Linux.Tests;

/// <summary>A page tells the text of a box with a mark in it for each box that is in it.</summary>
public class PassageTests
{
    private const string Told = "It boils in \uFFFC, says \uFFFC.";
    private static readonly Node Link = new(Part.Link, "#nineseconds"), Name = new(Part.Link, "Marta Lind");

    private static string Together(string text, params Node[] parts) =>
        string.Concat(PiecesOf(AtspiPassageReader.Together(Part.Group, text, parts)).Select(p => p.Joint + p.Text));

    [Test]
    public void WhatIsInABoxIsReadWhereItStands()
    {
        Assert.That(Together(Told, Link, Name), Is.EqualTo("It boils in #nineseconds, says Marta Lind."));
        // Some browsers list the words in between as well.
        Assert.That(Together(Told, new Node(Part.Text, "It boils in "), Link, new Node(Part.Text, ", says "), Name, new Node(Part.Text, ".")), Is.EqualTo("It boils in #nineseconds, says Marta Lind."));
    }

    [Test]
    public void WhenTheMarksDoNotFitTheBoxesNothingIsLost()
    {
        Assert.That(Together(Told, Link), Is.EqualTo("#nineseconds"));
        Assert.That(Together(Told), Is.EqualTo("It boils in , says ."));
        Assert.That(Together("", Link, Name), Is.EqualTo("#nineseconds Marta Lind"));
    }
}
