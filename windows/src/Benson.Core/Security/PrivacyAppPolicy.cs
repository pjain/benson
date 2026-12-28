using System.Diagnostics;

namespace Benson.Core.Security;

/// <summary>
/// Shared Privacy Shield app-matching policy used across UI Automation, ScreenVision, OCR, and SafetyGate.
/// Covers Windows and Linux security/credential prompts, own process, and password managers, private
/// messengers, keyrings and crypto wallets. The lists come from <c>resources/Shared/privacy-apps.json</c>
/// (see <see cref="PrivacyAppList"/>), the same file the macOS app loads.
/// </summary>
public static class PrivacyAppPolicy
{
    /// <summary>Windows and Linux security prompts that are never read or driven, even with Privacy Shield off.</summary>
    public static readonly string[] SystemSecurityProcessNames = [.. PrivacyAppList.Active.SystemPrompts];

    /// <summary>The Privacy Shield list: shared entries plus the Windows and Linux sections.</summary>
    public static readonly string[] SensitiveProcessOrBundlePrefixes = [.. PrivacyAppList.Active.SensitiveApps];

    private static readonly int SelfPid = Environment.ProcessId;
    private static readonly string SelfProcessName = ResolveSelfProcessName();

    private static string ResolveSelfProcessName()
    {
        try
        {
            return Process.GetCurrentProcess().ProcessName.Trim().ToLowerInvariant();
        }
        catch
        {
            return "benson";
        }
    }

    /// <summary>
    /// The name to compare: lowercase, without its path, ".exe" and the invisible characters some apps put in it. The name
    /// of WhatsApp starts with a left-to-right mark, and was taken for an app that sends no messages.
    /// </summary>
    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var s = SafetyGate.StripFormatChars(name).Trim();
        int lastSep = s.LastIndexOfAny(['/', '\\']);
        if (lastSep >= 0) s = s[(lastSep + 1)..];
        s = Path.GetFileName(s).Trim().ToLowerInvariant();
        if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s[..^4];
        return s;
    }

    public static bool IsSystemSecurityOrSelf(string? processOrBundleId, int? pid = null)
    {
        if (pid is > 0 && pid.Value == SelfPid) return true;
        var low = NormalizeProcessName(processOrBundleId);
        if (string.IsNullOrEmpty(low)) return false;
        if (IsOwnName(low)) return true;
        if (low is "com.apple.securityagent" or "com.apple.localauthentication.uiagent" or "com.apple.coreservicesuiagent" or "com.apple.keychainaccess")
            return true;
        return SystemSecurityProcessNames.Contains(low, StringComparer.Ordinal);
    }

    /// <summary>Benson itself, and surely no window of the system: where the process is known, its name on the window does not count.</summary>
    public static bool IsSelf(string? appName, string? processOrBundleId, int? pid = null)
    {
        if (pid is > 0 && pid.Value == SelfPid) return true;
        var process = NormalizeProcessName(processOrBundleId);
        return IsOwnName(process.Length > 0 ? process : NormalizeProcessName(appName));
    }

    private static bool IsOwnName(string low) =>
        low is "benson" or "benson.windows" or "com.kenveroworks.benson" or "com.jarvis.desktop" ||
        low == SelfProcessName && SelfProcessName.Contains("benson", StringComparison.Ordinal);

    private static bool MatchesPolicyToken(string candidate, string prefix) =>
        candidate == prefix ||
        candidate.StartsWith(prefix + ".", StringComparison.Ordinal) ||
        candidate.StartsWith(prefix + "-", StringComparison.Ordinal) ||
        candidate.StartsWith(prefix + " ", StringComparison.Ordinal);

    public static bool IsPrivacyBlocked(string? appName, string? processOrBundleId, IReadOnlySet<string> userExcludedApps)
    {
        var nameLow = NormalizeProcessName(appName);
        var bidLow = NormalizeProcessName(processOrBundleId);
        bool hasName = !string.IsNullOrEmpty(nameLow);
        bool hasBid = !string.IsNullOrEmpty(bidLow);
        if (!hasName && !hasBid) return false;

        if (userExcludedApps is { Count: > 0 })
        {
            foreach (var rawBlocked in userExcludedApps)
            {
                var blocked = NormalizeProcessName(rawBlocked);
                if (string.IsNullOrEmpty(blocked)) continue;
                if ((hasName && MatchesPolicyToken(nameLow, blocked)) ||
                    (hasBid && MatchesPolicyToken(bidLow, blocked)))
                    return true;
            }
        }

        foreach (var prefix in SensitiveProcessOrBundlePrefixes)
        {
            if ((hasName && MatchesPolicyToken(nameLow, prefix)) ||
                (hasBid && MatchesPolicyToken(bidLow, prefix)))
                return true;
        }

        // A browser whose front tab shows a bank, payment or password manager site (or a site the user hides) is
        // hidden like an app for as long as it shows it.
        return SensitiveSiteGuard.Shared.IsHiding(appName, processOrBundleId);
    }

    /// <summary>The Hidden apps and sites list as a set of lowercase entries (apps and site hosts alike).</summary>
    public static HashSet<string> ParseExcludedAppNames(string? csv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csv)) return set;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(trimmed)) set.Add(trimmed);
        }
        return set;
    }
}
