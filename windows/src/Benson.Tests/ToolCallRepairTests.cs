using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Small slips in the model's reply that are put right without asking it again. The same examples as on the Mac.</summary>
[TestFixture]
public sealed class ToolCallRepairTests
{
    private static ActionStep Step(string json)
    {
        Assert.That(JarvisPrompts.TryDecodeActionStep(json, out var step), Is.True, json);
        return step!;
    }

    // ---------------- the name of a step in its own text ----------------

    [TestCase("How is it going?type_text", "How is it going?")]
    [TestCase("See you theretype_text", "See you there")]
    [TestCase("The function is called type_text", "The function is called type_text")]
    [TestCase("type_text", "type_text")]
    [TestCase("How is it going?", "How is it going?")]
    [TestCase("Copy this?copy_text", "Copy this?copy_text", TestName = "Only its own name")]
    public void TheNameOfTheStepIsNotTyped(string text, string typed) =>
        Assert.That(Step($$"""{"op":"type_text","text":"{{text}}"}""").Text, Is.EqualTo(typed));

    [Test]
    public void TheRestOfTheStepStays()
    {
        var step = Step("""{"op":"type_text","text":"Hi!type_text","label":"greeting","expect":"Hi!"}""");
        Assert.That((step.Op, step.Text, step.Label, step.Expect), Is.EqualTo(("type_text", "Hi!", "greeting", "Hi!")));
    }

    // ---------------- the name of a step ----------------

    [TestCase("openURL", "open_url")]
    [TestCase("Open-Url", "open_url")]
    [TestCase("open url", "open_url")]
    [TestCase("clik", "click")]
    [TestCase("type_txt", "type_text")]
    [TestCase("hotkeys", "hotkey")]
    [TestCase("click", null)]
    [TestCase("draw", null)]
    [TestCase("wait_ms", null)]
    [TestCase("say", null)]
    [TestCase("teleport", null)]
    [TestCase("go", null)]
    [TestCase("", null)]
    [TestCase(null, null)]
    // Never taken for one that runs a command or a script.
    [TestCase("shel", null)]
    [TestCase("applescrpt", null)]
    [TestCase("cdp_evl", null)]
    public void AMisspeltStepIsPutRightOnlyWhenItIsClear(string? op, string? meant) =>
        Assert.That(ToolCallRepair.CorrectedOp(op), Is.EqualTo(meant));

    [Test]
    public void TheStreamAndThePlanAgree()
    {
        const string raw = """{"ignore":false,"actions":[{"op":"clik","x":1,"y":2},{"op":"scroll","dy":"-6.0"},{"op":"type_text","text":"hi"}],"done":true}""";
        var streamed = new List<ActionStep>();
        var scanner = new StreamingActionScanner();
        foreach (char c in raw) scanner.Feed(c.ToString(), streamed.Add);
        Assert.That(streamed.Select(s => s.Op), Is.EqualTo(new[] { "click", "scroll", "type_text" }));
        Assert.That(JarvisPrompts.ParsePlanJson(raw).Actions, Is.EqualTo(streamed));
    }

    // ---------------- keys in another field ----------------

    [TestCase("""{"op":"press","keys":["ctrl","s"]}""", "ctrl+s")]
    [TestCase("""{"op":"hotkey","target":"Ctrl+Left"}""", "ctrl+left")]
    [TestCase("""{"op":"hotkey","text":"ctrl + left"}""", "ctrl+left")]
    [TestCase("""{"op":"key","label":"Ctrl+Left"}""", "ctrl+left")]
    [TestCase("""{"op":"hotkey","keys":["ctrl","s"],"label":"Escape"}""", "ctrl+s")]
    [TestCase("""{"op":"hotkey","label":"Save the letter"}""", "", TestName = "It only says what for")]
    public void TheKeysCountWhereverTheyAre(string json, string keys)
    {
        var step = Step(json);
        Assert.That((step.Op, string.Join("+", step.Keys ?? [])), Is.EqualTo(("hotkey", keys)));
    }

    [TestCase("Ctrl+Shift+T", "ctrl+shift+t")]
    [TestCase("F5", "f5")]
    [TestCase("Escape", "escape")]
    [TestCase("Ctrl+", null)]
    [TestCase("left+ctrl", null)]
    [TestCase("F99", null)]
    [TestCase("Tab bar", null)]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void OnlyTextThatIsNothingButKeysIsKeys(string? text, string? keys) =>
        Assert.That(ToolCallRepair.KeysIn(text) is { } found ? string.Join("+", found) : null, Is.EqualTo(keys));

    // ---------------- the shape of the JSON ----------------

    private const string ValidPlan = """{"ignore":false,"actions":[{"op":"click","x":10,"y":20}],"done":false,"need_screenshot":false}""";

    [Test]
    public void AValidPlanIsLeftAlone()
    {
        Assert.That(ToolCallRepair.RepairedPlan(ValidPlan), Is.Null);
        Assert.That(JarvisPrompts.ParsePlanJson(ValidPlan).Actions.Single(), Is.EqualTo(new ActionStep { Op = "click", X = 10, Y = 20 }));
    }

    [Test]
    public void WrongTypesArePutRight()
    {
        var plan = JarvisPrompts.ParsePlanJson(
            """{"ignore":"false","actions":[{"op":"scroll","dy":"-6.0"},{"op":"hotkey","keys":"ctrl+t"},{"op":"click","x":"120","y":"88.5","id":"12"}],"done":"true","need_screenshot":0,"say":42}""");
        Assert.That((plan.Done, plan.Ignore, plan.NeedScreenshot, plan.Say), Is.EqualTo((true, false, false, "42")));
        Assert.That(plan.Actions, Has.Count.EqualTo(3));
        Assert.That(plan.Actions[0].Dy, Is.EqualTo(-6));
        Assert.That(plan.Actions[1].Keys, Is.EqualTo(new[] { "ctrl", "t" }));
        Assert.That((plan.Actions[2].X, plan.Actions[2].Y, plan.Actions[2].Id), Is.EqualTo(((double?)120, (double?)88.5, (int?)12)));
    }

    [Test]
    public void StrayWrappersAreTakenOff()
    {
        var one = JarvisPrompts.ParsePlanJson("""{"execute_batch":{"ignore":false,"actions":{"op":"open_url","url":"https://x.com"},"done":true}}""");
        Assert.That((one.Actions.Single().Op, one.Done), Is.EqualTo(("open_url", true)));

        string encoded = System.Text.Json.JsonSerializer.Serialize(ValidPlan);
        Assert.That(JarvisPrompts.ParsePlanJson($$"""{"name":"execute_batch","arguments":{{encoded}}}""").Actions.Single().Op, Is.EqualTo("click"));
        Assert.That(JarvisPrompts.ParsePlanJson(encoded).Actions.Single().Op, Is.EqualTo("click"), "encoded twice");
        Assert.That(JarvisPrompts.ParsePlanJson("""{"actions":"[{\"op\":\"click\",\"x\":1,\"y\":2}]","done":true}""").Actions.Single().Op, Is.EqualTo("click"));
    }

    [Test]
    public void NothingIsInvented()
    {
        // A number of a control with a fraction cannot be rounded to that of another one.
        Assert.That(() => JarvisPrompts.ParsePlanJson("""{"actions":[{"op":"click","id":12.5}],"done":false}"""), Throws.InstanceOf<LLMClientException>());
        Assert.That(() => JarvisPrompts.ParsePlanJson("I will click the button"), Throws.InstanceOf<LLMClientException>());
        var none = JarvisPrompts.ParsePlanJson("""{"ignore":"no","actions":[],"done":"yes"}""");
        Assert.That((none.Actions.Count, none.Done), Is.EqualTo((0, true)));
        Assert.That(Step("""{"op":"teleport"}""").Op, Is.EqualTo("teleport"), "the model hears that there is no such step");
    }

    [Test]
    public void AStepUnderAnotherName_AndAPlaceAsAPair()
    {
        Assert.That(JarvisPrompts.TryDecodeActionStep("""{"action":"left_click","coordinate":[100,200]}""", out _), Is.False, "no step of Benson's");
        foreach (string place in new[] { "\"coordinate\":[100,200]", "\"position\":{\"x\":\"100\",\"y\":200}" })
            Assert.That(Step("{\"action\":\"click\"," + place + "}"), Is.EqualTo(new ActionStep { Op = "click", X = 100, Y = 200 }));
    }
}
