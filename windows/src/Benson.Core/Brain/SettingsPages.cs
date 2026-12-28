namespace Benson.Core.Brain;

/// <summary>A page of the system's own settings.</summary>
public enum SettingsPage
{
    Home,
    Wifi,
    Bluetooth,
    Network,
    Sound,
    Display,
    Notifications,
    Focus,
    Appearance,
    Battery,
    Keyboard,
    Touchpad,
    Mouse,
    SoftwareUpdate,
    Privacy,
    Security,
    Accessibility,
    ScreenRecording,
    Microphone,
    Camera,
    Wallpaper,
    Desktop,
    Users
}

/// <summary>Which page of the settings a name means.</summary>
public static class SettingsPages
{
    private static readonly (string Name, SettingsPage Page)[] Names =
    [
        ("wifi", SettingsPage.Wifi), ("wi-fi", SettingsPage.Wifi), ("bluetooth", SettingsPage.Bluetooth), ("network", SettingsPage.Network),
        ("sound", SettingsPage.Sound), ("audio", SettingsPage.Sound), ("display", SettingsPage.Display), ("displays", SettingsPage.Display),
        ("notifications", SettingsPage.Notifications), ("focus", SettingsPage.Focus), ("appearance", SettingsPage.Appearance),
        ("battery", SettingsPage.Battery), ("keyboard", SettingsPage.Keyboard), ("trackpad", SettingsPage.Touchpad), ("touchpad", SettingsPage.Touchpad),
        ("mouse", SettingsPage.Mouse), ("general", SettingsPage.Home), ("software update", SettingsPage.SoftwareUpdate), ("windows update", SettingsPage.SoftwareUpdate),
        ("privacy", SettingsPage.Privacy), ("security", SettingsPage.Security), ("accessibility", SettingsPage.Accessibility),
        ("screen recording", SettingsPage.ScreenRecording), ("microphone", SettingsPage.Microphone), ("camera", SettingsPage.Camera),
        ("wallpaper", SettingsPage.Wallpaper), ("background", SettingsPage.Wallpaper), ("desktop", SettingsPage.Desktop), ("taskbar", SettingsPage.Desktop),
        ("dock", SettingsPage.Desktop), ("users", SettingsPage.Users)
    ];

    /// <summary>The page that <paramref name="name"/> means, whole or in part. Null when there is none.</summary>
    public static SettingsPage? Named(string? name)
    {
        string wanted = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (wanted.Length == 0) return null;
        foreach (var (known, page) in Names) if (known == wanted) return page;
        foreach (var (known, page) in Names) if (wanted.Contains(known, StringComparison.Ordinal) || known.Contains(wanted, StringComparison.Ordinal)) return page;
        return null;
    }
}
