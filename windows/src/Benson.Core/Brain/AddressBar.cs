using Benson.Core.Abstractions;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// A browser finishes an address while it is being typed, from what the user visited before, and Enter then opens that:
/// "x.com" went to a post seen last week. Benson takes the added part away, so what it typed is what opens.
/// </summary>
internal static class AddressBar
{
    private const int Looks = 8, EveryMs = 30, AfterMs = 40;

    /// <summary>The browser's addition stands selected behind the typed words, up to the end of the field.</summary>
    internal static bool HasAddition(AddressField field, string typed)
    {
        if (field.SelectedAtEnd.Length == 0 || field.SelectedAtEnd.Length >= field.Value.Length) return false;
        string own = field.Value[..^field.SelectedAtEnd.Length];
        typed = typed.Trim();
        // Some browsers leave out "https://" while it is typed.
        return typed.Length > 0 && (typed.EndsWith(own, StringComparison.OrdinalIgnoreCase) || own.EndsWith(typed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Waits for the typed words to arrive in the address bar in front and takes away what the browser added. Nothing
    /// happens in any other field.
    /// </summary>
    internal static async Task KeepOnlyAsync(IAccessibilityEngine ax, IInputInjector input, string typed, CancellationToken ct)
    {
        for (int look = 0; look < Looks; look++)
        {
            if (ax.ReadAddressBar() is not { } field) return;
            if (HasAddition(field, typed))
            {
                input.PressKey("delete");
                await Task.Delay(AfterMs, ct).ConfigureAwait(false);
                return;
            }
            // It comes with the last letter or a moment after it.
            if (look >= 3 && field.Value.EndsWith(typed.Trim(), StringComparison.OrdinalIgnoreCase)) return;
            await Task.Delay(EveryMs, ct).ConfigureAwait(false);
        }
    }
}
