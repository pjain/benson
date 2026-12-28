using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// What Benson does at once, without the model, is a line of the conversation. "Close that as well" after "close this tab"
/// means the next tab, and the model has to know that.
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class InstantCommandTests
{
    private const string Nothing = """{"say":"","actions":[],"more_steps":false}""";

    /// <summary>An app in front that can be changed.</summary>
    private sealed class Ax : HeadlessRunTests.StubAx
    {
        public RunningAppInfo Front { get; set; } = new(4242, "Text Editor", "gnome-text-editor");
        public bool IsInPasswordField { get; set; }
        public override RunningAppInfo GetFrontmostApp() => Front;
        public override bool IsSecureInputEnabled() => IsInPasswordField;
    }

    /// <summary>Gives the commands one after the other, and returns what the model was sent with the last one.</summary>
    private static async Task<string> SentAfter(Ax ax, Action<Ax>? beforeTheLast, params string[] commands)
    {
        using var rig = new NameCheckTests.Rig(_ => Nothing, judge: null, ax: ax);
        for (int i = 0; i < commands.Length; i++)
        {
            Assert.That(rig.Model.Turns, Is.Zero, "the ones before the last need no model");
            if (i == commands.Length - 1) beforeTheLast?.Invoke(ax);
            int done = i + 1;
            rig.Brain.HandleUserCommand(commands[i]);
            await NameCheckTests.Until(() => rig.Tasks.Count == done, $"\"{commands[i]}\" is over");
        }
        return rig.Model.Bodies.Last().Replace("\\u0022", "\"").Replace("\\\"", "\"");
    }

    [Test]
    public void ItIsToldInTheWordsOfTheUser()
    {
        Assert.That(JarvisOrchestrator.InstantSummary("Close this tab.", "Brave Browser"), Is.EqualTo("\"Close this tab\" in Brave Browser"));
        Assert.That(JarvisOrchestrator.InstantSummary(" volume up ", null), Is.EqualTo("\"volume up\""));
        Assert.That(JarvisOrchestrator.InstantSummary(string.Concat(Enumerable.Repeat("a ", 400)), "Notes"), Has.Length.LessThan(150));
    }

    [Test, CancelAfter(30_000)]
    public async Task TheModelKnowsWhatWasJustDone()
    {
        string sent = await SentAfter(new Ax(), null, "close this tab", "effort high", "what did I just ask you for");
        Assert.That(sent, Does.Contain("USER COMMAND: close this tab").And.Contain("Ran: \"close this tab\" in Text Editor"));
        Assert.That(sent, Does.Contain($"Replied: Effort: {ReasoningEffortLevel.High.DisplayName()}"), "what was shown is told instead");
    }

    [Test, CancelAfter(30_000)]
    public async Task NothingIsToldOfWhatWasKeptFromHappening()
    {
        var hidden = new Ax { Front = new(77, "KeePassXC", "keepassxc") };
        string sent = await SentAfter(hidden, ax => ax.Front = new(4242, "Text Editor", "gnome-text-editor"), "copy that", "volume up", "what did I just ask you for");
        Assert.That(sent, Does.Not.Contain("copy that"), "nothing was copied");
        Assert.That(sent, Does.Contain("Ran: \"volume up\"").And.Not.Contain("KeePassXC"));

        var secret = new Ax { IsInPasswordField = true };
        sent = await SentAfter(secret, ax => ax.IsInPasswordField = false, "find yellow daffodils on this page", "what did I just ask you for");
        Assert.That(sent, Does.Not.Contain("daffodils"), "a password field had the keyboard, so nothing was looked for");
    }
}
