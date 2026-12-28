using System.Globalization;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>What the model hears after something was copied.</summary>
internal static class CopyResult
{
    internal const string Nothing = "nothing was copied. Select the text first, then copy";
    /// <summary>Not every system says that the clipboard was filled again.</summary>
    internal const string Same = "the clipboard holds what it held before: it was copied already, or nothing was selected";

    /// <param name="text">Null for a picture, a file or something a password manager put there.</param>
    internal static string Words(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return "copied something that is not text";
        int count = new StringInfo(text).LengthInTextElements;
        var line = new StringInfo(OneLine(PrivacyRedactor.RedactText(text)));
        int length = line.LengthInTextElements;
        return length > 90
            ? $"copied {count} characters, from “{line.SubstringByTextElements(0, 40)}…” to “…{line.SubstringByTextElements(length - 40)}”"
            : $"copied {count} characters: “{line.String}”";
    }

    internal static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Ctrl+C or Ctrl+X. In a terminal that ends the program instead, and Ctrl+Shift+C copies.</summary>
    internal static bool IsCopy(ActionStep step, bool inTerminal)
    {
        if (step.Op != "hotkey") return false;
        var keys = SafetyGate.KeyTokens(step);
        if (!keys.Any(k => k is "ctrl" or "control" or "⌃" or "cmd" or "command" or "⌘")) return false;
        return inTerminal ? keys.Count == 3 && keys.Contains("shift") && keys.Contains("c") : keys.Count == 2 && (keys.Contains("c") || keys.Contains("x"));
    }
}
