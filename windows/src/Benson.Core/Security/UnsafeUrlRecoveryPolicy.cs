using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// <c>open_url</c> with something that is no http or https address is a mistake in one step. The block itself is
/// unchanged: the address never opens and is never rewritten. The model hears what to do instead, and the task goes on.
/// The same rule as on the Mac.
/// </summary>
public static class UnsafeUrlRecoveryPolicy
{
    public const string CorrectiveNote =
        "BLOCKED open_url: only https URLs can be opened. Use open_app with the app's name to open an app, or the site's https:// address to open a website. The blocked URL was not opened.";

    public static bool IsSchemeOnlyBlock(SafetyRisk risk, string op) =>
        risk.HardBlocked && op == "open_url" && risk.Reason == SafetyGate.NonHttpSchemeBlockReason;
}
