using Benson.Linux.Platform.DBus;
using Benson.Linux.Platform.Tools;
using Tmds.DBus.Protocol;

namespace Benson.Linux.Platform;

/// <summary>
/// Hands words to the screen reader. Orca can't see Benson's windows, so it is asked by name to say something. One that is
/// too old to be asked has it said by the desktop's speech service, the one that it speaks with itself.
/// </summary>
internal static class ScreenReader
{
    private const string Orca = "org.gnome.Orca.Service";
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    public static async Task AnnounceAsync(string words)
    {
        await OneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            using var bus = await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
            if (bus is null) return;
            if (await bus.NameHasOwnerAsync(Orca).ConfigureAwait(false))
            {
                await bus.CallVoidAsync(Orca, "/org/gnome/Orca/Service", Orca, "PresentMessage", "s", (ref MessageWriter w) => w.WriteString(words)).ConfigureAwait(false);
                return;
            }
            var isOn = await bus.GetPropertyAsync("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Status", "ScreenReaderEnabled").ConfigureAwait(false);
            if (isOn.Type == VariantValueType.Bool && isOn.GetBool() && ProcessRunner.FindOnPath("spd-say") is { } say)
                ProcessRunner.LaunchDetached([say, "-P", "message", "--", words]);
        }
        catch
        {
        }
        finally
        {
            OneAtATime.Release();
        }
    }
}
