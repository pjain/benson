using Benson.Core.State;
using System.Globalization;

namespace Benson.Core.Brain;

/// <summary>
/// Spending limits for paid cloud models; local models report $0 and never count. Same rules as the macOS app.
/// <list type="bullet">
/// <item>Per command, automatic and with no setting: once one command has cost <see cref="FirstCommandCheckpointUsd"/>,
/// Benson pauses and asks whether to keep going (the normal confirmation card and voice), and asks again each time
/// that command's cost doubles.</item>
/// <item>Daily: one setting, the daily limit. The default is far above normal use but stops a runaway loop the same
/// day. When today's spend reaches it, Benson pauses before the next model call and asks for as much again, for today
/// only. A no, or no answer, stops it.</item>
/// </list>
/// </summary>
public static class SpendingGuard
{
    public const double FirstCommandCheckpointUsd = 0.25;
    public const double DefaultDailyLimitUsd = 5.0;

    /// <summary>The choices offered for the daily limit.</summary>
    public static readonly double[] DailyLimitChoicesUsd = [1, 2, 5, 10, 20, 50, 100];

    public enum DecisionKind
    {
        Proceed,
        /// <summary>The command has cost <see cref="Decision.SpentUsd"/> so far: ask before the next model call.</summary>
        AskToContinue,
        /// <summary>Today's spend reached today's limit: ask before the next model call, and stop on a no.</summary>
        StopForDailyLimit
    }

    public readonly record struct Decision(DecisionKind Kind, double SpentUsd = 0, double LimitUsd = 0);

    /// <summary>Checked before each model call of a command.</summary>
    public static Decision Evaluate(double commandSpendUsd, double nextCheckpointUsd, double todaySpendUsd, double dailyLimitUsd)
    {
        if (IsOverDailyLimit(todaySpendUsd, dailyLimitUsd))
            return new Decision(DecisionKind.StopForDailyLimit, LimitUsd: dailyLimitUsd);
        if (commandSpendUsd >= nextCheckpointUsd)
            return new Decision(DecisionKind.AskToContinue, SpentUsd: commandSpendUsd);
        return new Decision(DecisionKind.Proceed);
    }

    public static bool IsOverDailyLimit(double todaySpendUsd, double dailyLimitUsd) =>
        dailyLimitUsd > 0 && todaySpendUsd >= dailyLimitUsd;

    /// <summary>After "keep going", the next question comes when the command's cost has doubled.</summary>
    public static double NextCheckpoint(double checkpointUsd, double spentUsd) =>
        Math.Max(Math.Max(checkpointUsd, spentUsd), FirstCommandCheckpointUsd) * 2;

    /// <summary>A saved limit, or the default when the value is not usable.</summary>
    public static double SanitizedDailyLimit(double raw) =>
        double.IsFinite(raw) && raw > 0 ? Math.Min(raw, 10_000) : DefaultDailyLimitUsd;

    public static string FormatUsd(double usd)
    {
        double value = Math.Max(0, usd);
        return value >= 10 && Math.Round(value) == value
            ? string.Format(CultureInfo.InvariantCulture, "${0:F0}", value)
            : string.Format(CultureInfo.InvariantCulture, "${0:F2}", value);
    }

    public static string CheckpointQuestion(double spentUsd) => $"This has cost {FormatUsd(spentUsd)} so far. Keep going?";

    public static string CheckpointSpokenPrompt(double spentUsd) => $"{CheckpointQuestion(spentUsd)} Say allow or deny.";

    public static string CheckpointReason => $"{AssistantName.Current} asks again each time this command's cost doubles.";

    public static string StoppedAtCheckpointReply(double spentUsd) => $"Stopped. This command cost {FormatUsd(spentUsd)}.";

    public const string DailyLimitReason = "This is for today only. The limit itself is in Settings.";

    public static string DailyLimitQuestion(double limitUsd, double moreUsd) =>
        $"Today's spending limit of {FormatUsd(limitUsd)} is reached. Allow {FormatUsd(moreUsd)} more today?";

    public static string DailyLimitSpokenPrompt(double limitUsd, double moreUsd) =>
        $"{DailyLimitQuestion(limitUsd, moreUsd)} Say allow or deny.";

    /// <summary>How much to add to today's limit so that <paramref name="moreUsd"/> can really be spent. Someone who
    /// lowers the limit in the middle of the day can be far past it already.</summary>
    public static double AmountToAllow(double moreUsd, double todaySpendUsd, double limitTodayUsd) =>
        moreUsd + Math.Max(0, todaySpendUsd - limitTodayUsd);

    /// <summary>What the person allowed on top of the daily limit; it counts only on the day they allowed it.</summary>
    public static double ExtraOn(string day, string? allowedDay, double extraUsd) =>
        day == allowedDay && double.IsFinite(extraUsd) ? Math.Max(0, extraUsd) : 0;

    public static string DailyLimitReply(double limitUsd) =>
        $"{AssistantName.Current} stopped: today's spending limit of {FormatUsd(limitUsd)} is reached. To raise it, change Daily spending limit in Settings.";
}
