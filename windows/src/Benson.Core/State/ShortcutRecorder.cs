using Benson.Core.Abstractions;
using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// Waits for the keys that the user presses for one of Benson's shortcuts. No shortcut does anything meanwhile. For the
/// Settings of both apps, on the thread of the window.
/// </summary>
/// <param name="onWindow">Runs something on the thread of the window.</param>
public sealed class ShortcutRecorder(AppState state, Action<Action> onWindow)
{
    private ShortcutUse? _noteFor;
    private string? _note;

    /// <summary>What sees the keys. Null in tests, and where Benson has no hold of the keyboard.</summary>
    public IInputInjector? Input { get; init; }

    /// <summary>The shortcut that waits for its keys.</summary>
    public ShortcutUse? Recording { get; private set; }
    /// <summary>The keys come from Benson's own hold on the keyboard, and the window has nothing to pass on.</summary>
    public bool HearsKeysItself { get; private set; }
    public event Action? Changed;

    /// <summary>What stands under a shortcut: why the keys that were pressed cannot be used, or what to know about its keys.</summary>
    public (string? Text, bool IsProblem) NoteFor(ShortcutUse use) =>
        _noteFor == use && _note is not null ? (_note, true) : (state.KeysFor(use)?.Warning, false);

    /// <summary>What stands on the button.</summary>
    public string ButtonText(ShortcutUse use) => Recording == use ? "Press the keys\u2026" : state.KeysFor(use)?.Name ?? "None";

    /// <summary>A press on the button: it waits for keys, or stops waiting.</summary>
    public void Toggle(ShortcutUse use)
    {
        bool wasOn = Recording == use;
        Stop();
        if (wasOn) return;
        (_noteFor, _note) = (null, null);
        Recording = use;
        HearsKeysItself = Input?.ChooseKeys(keys => onWindow(() => Pressed(keys))) == true;
        Changed?.Invoke();
    }

    /// <summary>Also when the window is left: in another one the keys are for that one.</summary>
    public void Stop()
    {
        if (Recording is null) return;
        Recording = null;
        HearsKeysItself = false;
        Input?.ChooseKeys(null);
        Changed?.Invoke();
    }

    public void Pressed(KeyCombo keys)
    {
        if (Recording is not { } use) return;
        // Esc alone leaves it as it was.
        if (keys is { Modifiers: KeyModifiers.None, Key: "Esc" } || Choose(use, keys)) Stop();
    }

    /// <summary>False when these keys cannot be used: the note says why, and the ones before stay.</summary>
    public bool Choose(ShortcutUse use, KeyCombo keys)
    {
        string? problem = keys.ProblemFor(use, state.Shortcuts, combo => Input?.IsFree(combo) != false);
        if (problem is null) Set(use, keys);
        else (_noteFor, _note) = (use, problem);
        Changed?.Invoke();
        return problem is null;
    }

    /// <summary>Null: no key for this.</summary>
    public void Set(ShortcutUse use, KeyCombo? keys)
    {
        (_noteFor, _note) = (null, null);
        state.SetKeys(use, keys);
        Changed?.Invoke();
    }
}
