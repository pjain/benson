namespace Benson.Core.State;

/// <summary>
/// "Launch at login" in setup. A first setup shows it switched on, in plain view, and nothing is registered until
/// Finish Setup. Later it shows what is really set.
/// </summary>
public static class LaunchAtLoginSetup
{
    public static bool StartsOn(bool isRegistered, bool setupDone) => isRegistered || !setupDone;
}
