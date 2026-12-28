using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>
/// What a screen reader says about Benson. The bar and its cards never have the keyboard, so nothing on them is read out
/// by itself.
/// </summary>
public static class ScreenReaderWords
{
    /// <summary>Null when there is nothing to say: a long task goes back and forth between thinking and acting.</summary>
    public static string? For(JarvisPhase from, JarvisPhase to) => to switch
    {
        JarvisPhase.Listening => $"{AssistantName.Current} is listening",
        JarvisPhase.Thinking => from == JarvisPhase.Acting ? null : $"{AssistantName.Current} is thinking",
        JarvisPhase.Acting => from is JarvisPhase.Thinking or JarvisPhase.Listening or JarvisPhase.Sleeping ? $"{AssistantName.Current} is working" : null,
        JarvisPhase.Error => $"{AssistantName.Current} hit a problem",
        JarvisPhase.Sleeping => from is JarvisPhase.Acting or JarvisPhase.Thinking ? $"{AssistantName.Current} is done" : null,
        // The card says itself what it asks.
        _ => null
    };

    public static string For(PendingConfirmation question) => $"{AssistantName.Current} needs confirmation: {ConfirmCopy.For(question).Title}";
}
