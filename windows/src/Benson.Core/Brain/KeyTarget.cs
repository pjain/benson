using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// Keys go to whatever has the keyboard, and not to the window that the step was meant for. A click that lands beside a
/// small window gives the keyboard to the desktop behind it, and there letters choose other files. Enter only opens the
/// chosen file, so it may be pressed.
/// </summary>
public static class KeyTargetPolicy
{
    /// <summary>On some systems the desktop with its files belongs to them too.</summary>
    private static readonly HashSet<string> FileManagers = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "file explorer", "windows explorer", "nautilus", "org.gnome.nautilus", "nautilus-desktop", "dolphin", "org.kde.dolphin",
        "thunar", "xfdesktop", "nemo", "nemo-desktop", "caja", "pcmanfm", "pcmanfm-qt", "io.elementary.files"
    };

    /// <summary>In one of these, what has the keyboard and is no field for text is a file, a folder or a list of them.</summary>
    public static bool IsFileManager(RunningAppInfo app) =>
        FileManagers.Contains(PrivacyAppPolicy.NormalizeProcessName(app.ProcessName)) || FileManagers.Contains(PrivacyAppPolicy.NormalizeProcessName(app.AppName));

    /// <summary>Why text must not be typed now, in words for the model, or null when it may.</summary>
    /// <param name="field">Whether what has the keyboard takes text. Null when the app does not say.</param>
    /// <param name="cameByPress">The app that was in front before the last press of this reply, when that went to another one.</param>
    public static string? TypingRefusal(RunningAppInfo front, bool? field, string? cameByPress)
    {
        if (field == true) return null;
        // The Run box belongs to Explorer too, so when nothing is known about the keyboard it may be in a field.
        if (IsFileManager(front) && (field == false || cameByPress is not null))
            return $"{front.AppName} has the keyboard and no text field in it, so nothing was typed. " +
                   (cameByPress is null ? string.Empty : $"The last press went there and not to {cameByPress}: open {cameByPress} again. ") + "To choose a file, press its name.";
        if (cameByPress is null || SafetyGate.TakesTextWithoutAField(front.AppName, front.ProcessName)) return null;
        return $"the last press went to {front.AppName} and not to {cameByPress}, and no text field has the keyboard there, so nothing was typed. " +
               "Open the app that the text is for, then type.";
    }
}
