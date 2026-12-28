using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The bar shows for a moment that Benson took in what was said while it works.</summary>
[TestFixture]
public sealed class NotedTests
{
    private NameCheckTests.TempFolder _folder = null!;
    private AppState _state = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = new NameCheckTests.TempFolder();
        _state = _folder.NewState(new InMemorySecretStore());
    }

    [TearDown]
    public void TearDown() => _folder.Dispose();

    [Test]
    public async Task ItShowsForAMomentAndGoes()
    {
        _state.FlashNoted(0.2);
        Assert.That((_state.IsNoted, _state.LiveStatusText), Is.EqualTo((true, "Noted")));
        await Task.Delay(700);
        Assert.That((_state.IsNoted, _state.LiveStatusText), Is.EqualTo((false, string.Empty)));
    }

    [Test]
    public async Task WhatBensonDoesNextIsNotWipedAway()
    {
        _state.FlashNoted(0.2);
        _state.LiveStatusText = "Typing";
        await Task.Delay(700);
        Assert.That((_state.IsNoted, _state.LiveStatusText), Is.EqualTo((false, "Typing")));
    }

    [Test]
    public async Task TheSecondTimeItStartsAgain()
    {
        _state.FlashNoted(0.3);
        _state.FlashNoted(30);
        await Task.Delay(900);
        Assert.That(_state.IsNoted, Is.True, "the first one's end leaves it alone");
    }
}
