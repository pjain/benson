using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

public sealed class LaunchAtLoginSetupTests
{
    [TestCase(false, false, true, TestName = "A first setup shows it on")]
    [TestCase(false, true, false, TestName = "Later it stays off for someone who said no")]
    [TestCase(true, true, true, TestName = "It shows what is registered")]
    [TestCase(true, false, true, TestName = "Registered before setup finished")]
    public void SwitchStartsWhereItShould(bool registered, bool setupDone, bool expected) =>
        Assert.That(LaunchAtLoginSetup.StartsOn(registered, setupDone), Is.EqualTo(expected));
}
