using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Text that would go to another app than the one the step is for.</summary>
public class KeyTargetTests
{
    private static string? Refusal(string app, string process, bool? field, string? cameByPress) =>
        KeyTargetPolicy.TypingRefusal(new RunningAppInfo(5, app, process), field, cameByPress);

    [TestCase("File Explorer", "explorer.exe")]
    [TestCase("Files", "nautilus")]
    [TestCase("Dolphin", "dolphin")]
    [TestCase("Thunar", "Thunar")]
    public void NothingIsTypedAmongTheFilesOfAFolder(string app, string process)
    {
        foreach (bool? field in new bool?[] { null, false })
            Assert.That(Refusal(app, process, field, "Calculator"), Does.StartWith($"{app} has the keyboard").And.Contain("open Calculator again"));
        Assert.That(Refusal(app, process, false, null), Is.Not.Null.And.Not.Contain("last press"), "also when no press led there");
        Assert.That(Refusal(app, process, null, null), Is.Null, "nothing is known, and the Run box belongs to Explorer too");
        Assert.That(Refusal(app, process, true, null), Is.Null, "its search, or a name being changed");
    }

    [Test]
    public void OtherAppsTakeTextUnlessAPressWentThereByMistake()
    {
        Assert.That(Refusal("LibreOffice Writer", "soffice.bin", null, null), Is.Null);
        Assert.That(Refusal("Notes", "notes", true, "Calculator"), Is.Null, "the press was into its text");
        Assert.That(Refusal("Photos", "photos", null, "Calculator"), Does.Contain("went to Photos and not to Calculator"));
        Assert.That(Refusal("Windows Terminal", "WindowsTerminal", null, "Calculator"), Is.Null, "a terminal takes text wherever it was clicked");
        Assert.That(Refusal("Search", "SearchHost", null, "Calculator"), Is.Null, "typing is what the Start menu is for");
    }
}
