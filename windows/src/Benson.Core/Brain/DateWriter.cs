using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Puts a date or a time into a field whose app is in front: each part by itself and key by key, in whatever order the
/// field has them. The field then says itself what it holds, because some say yes to a value and leave everything as it was.
/// </summary>
internal sealed class DateWriter
{
    private readonly IAccessibilityEngine _app;
    private readonly IInputInjector _input;
    private readonly IWaitClock _clock;
    private readonly AXNodeSnapshot _field;
    private readonly WrittenDate _wanted;
    private readonly IReadOnlyList<DatePart> _likely;
    private readonly string _what, _text;
    /// <summary>The word that the box for the half of the day shows for the wanted one.</summary>
    private string? _halfWord;

    private const string SecureInput = "Paused: secure password field is focused";

    private DateWriter(IAccessibilityEngine app, IInputInjector input, IWaitClock clock, AXNodeSnapshot field, string text, WrittenDate wanted, IReadOnlyList<DatePart> likely, string what) =>
        (_app, _input, _clock, _field, _text, _wanted, _likely, _what) = (app, input, clock, field, text, wanted, likely, what);

    /// <param name="likely">How a day is written where the field is, as far as one can know beforehand.</param>
    public static async Task<ToolExecResult> WriteAsync(IAccessibilityEngine app, IInputInjector input, IWaitClock clock, AXNodeSnapshot field, string text, CancellationToken ct, IReadOnlyList<DatePart>? likely = null)
    {
        string what = TargetResolver.Describe(field.Role, field.Title);
        likely ??= DateField.Order();
        if (WrittenDate.Read(text, likely) is not { } wanted) return new(false, DateField.NotADateDetail(what, text));
        if (app.IsSecureInputEnabled()) return new(false, SecureInput);
        if (app.ReadDate(field) is not { } reading) return new(false, $"{what} is gone");
        if (reading.Problem is { } why) return new(false, why);
        var writer = new DateWriter(app, input, clock, field, text, wanted, likely, what);
        return await writer.IntoBoxesAsync(reading, ct).ConfigureAwait(false);
    }

    /// <summary>The date field among these that has the keyboard, for a date that is typed without saying where.</summary>
    public static AXNodeSnapshot? WithKeyboard(IAccessibilityEngine app, IEnumerable<AXNodeSnapshot> seen) =>
        seen.Where(n => DateField.IsOne(n.Role) && n.CanBeUsed).FirstOrDefault(n => app.ReadDate(n) is { Problem: null } now && (now.HasKeyboard || now.Boxes.Any(b => b.HasKeyboard)));

    /// <summary>Writes a whole date into the date field that has the keyboard. Null when it is none, or no such field has it: then it is a text like any other.</summary>
    public static async Task<ToolExecResult?> TypeAsync(IAccessibilityEngine app, IInputInjector input, string text, CancellationToken ct) =>
        WrittenDate.Read(text, DateField.Order()) is not null && WithKeyboard(app, app.CaptureFrontmostSnapshot().Nodes) is { } field
            ? await WriteAsync(app, input, ScreenWatch.RealTime, field, text, ct).ConfigureAwait(false) : null;

    private ToolExecResult NotADate() => new(false, DateField.NotADateDetail(_what, _text));

    private async Task<bool> WaitsAsync(int atMostMs, Func<bool> done, CancellationToken ct)
    {
        long end = _clock.NowMs + atMostMs;
        while (!done())
        {
            if (_clock.NowMs >= end) return false;
            await _clock.SleepAsync(15, ct).ConfigureAwait(false);
        }
        return true;
    }

    private DateBox? Box(int at) => _app.ReadDate(_field) is { Problem: null } now && at < now.Boxes.Count ? now.Boxes[at] : null;

    private async Task<ToolExecResult> IntoBoxesAsync(DateReading reading, CancellationToken ct)
    {
        if (reading.Boxes.All(b => !b.IsEnabled)) return new(false, $"{_what} is disabled");
        var layouts = DateField.Layouts(reading.Boxes, _wanted, _likely);
        bool isUntold = reading.Whole is null && !reading.Boxes.Any(b => b.TellsRange);
        if (isUntold && layouts.Count > 0 && layouts[0].Count(p => p != DatePart.Half) > 2)
        {
            if (await TrueOnesAsync(layouts, ct).ConfigureAwait(false) is not { } known) return new(false, DateField.NativeDetail(_what, _wanted, ok: false));
            layouts = known;
        }
        if (layouts.Count == 0) return NotADate();
        WrittenDate? holds = null;
        foreach (var parts in layouts)
        {
            bool isIn = await TypeAllAsync(parts, ct).ConfigureAwait(false);
            if (_app.IsSecureInputEnabled()) return new(false, SecureInput);
            bool isRight() => DateField.Detail(_what, _wanted, holds = HeldNow(parts)).Ok;
            bool isWell = isIn ? await WaitsAsync(DateField.TellsMs, isRight, ct).ConfigureAwait(false) : isRight();
            if (isWell && (layouts.Count == 1 || !await WholeSaysOtherwiseAsync(reading.Whole, ct).ConfigureAwait(false))) break;
            // Without a day there is no order that could be wrong.
            if (_wanted.Day is null || !parts.Contains(DatePart.Day)) break;
        }
        var (ok, detail) = DateField.Detail(_what, _wanted, holds);
        return new(ok, detail);
    }

    /// <summary>
    /// With so few days to choose from that a day looks like a month, the boxes read as whatever they were taken for. The
    /// field as a whole knows better, unless it still tells what was in it before.
    /// </summary>
    private async Task<bool> WholeSaysOtherwiseAsync(string? before, CancellationToken ct)
    {
        string? whole = null;
        bool isRight() => (whole = _app.ReadDate(_field)?.Whole) is { Length: > 0 } says && DateField.Detail(_what, _wanted, WrittenDate.Read(says, _likely)).Ok;
        return before is not null && !await WaitsAsync(DateField.TellsMs, isRight, ct).ConfigureAwait(false) && whole is { Length: > 0 } && whole != before;
    }

    private WrittenDate? HeldNow(IReadOnlyList<DatePart> parts)
    {
        if (_app.ReadDate(_field) is not { Problem: null } now) return null;
        // Chromium can tell an old date for the field as a whole after its boxes have changed.
        if (now.BoxesTell) return DateField.Held(now.Boxes, parts);
        if (now.Whole is { Length: > 0 } whole) return WrittenDate.Read(whole, _likely);
        int? half = DateField.Number(DatePart.Half, _wanted, hasHalf: true);
        // Only its word is known, and nobody asked for a time.
        if (half is null && DateField.Held(now.Boxes, parts, b => b.Text.Length > 0 ? 0 : null) is { Day: not null } either && now.Boxes.Any(b => !b.TellsRange)) return either with { Time = null };
        return DateField.Held(now.Boxes, parts, b => b.Text.Length == 0 || _halfWord is null ? null : b.Text == _halfWord ? half : 1 - half);
    }

    /// <summary>
    /// The layouts that are true for a field whose boxes tell only their text. "05/07/2027" does not say which is the month.
    /// The Home and End keys do, in every language: they give a box the smallest and the largest number that it takes, and
    /// do nothing for a year. Null when a box does not get the keyboard: nobody could tell then what was filled in.
    /// </summary>
    private async Task<IReadOnlyList<IReadOnlyList<DatePart>>?> TrueOnesAsync(IReadOnlyList<IReadOnlyList<DatePart>> layouts, CancellationToken ct)
    {
        bool isFirst = true;
        for (int box = 0; box < layouts[0].Count; box++)
        {
            if (layouts[0][box] == DatePart.Half || (!isFirst && layouts.All(parts => parts[box] == layouts[0][box]))) continue;
            isFirst = false;
            int? old = Box(box)?.Holds;
            if (await KindOfAsync(box, old, layouts, ct).ConfigureAwait(false) is not { } kind) return null;
            List<IReadOnlyList<DatePart>> known = [.. layouts.Where(parts => parts[box] == kind)];
            if (known.Count > 0)
            {
                layouts = known;
                continue;
            }
            // It is not for what was written, and gets back what it held.
            if (old is { } number) await TypeAsync(box, number, DateField.Digits(number, kind), ct).ConfigureAwait(false);
            else if (kind != DatePart.Year) _input.PressKey("backspace");
            return [];
        }
        return layouts;
    }

    private async Task<DatePart?> KindOfAsync(int box, int? old, IReadOnlyList<IReadOnlyList<DatePart>> layouts, CancellationToken ct)
    {
        if (old > 99) return DatePart.Year;
        if (!await BringAsync(box, ct).ConfigureAwait(false)) return null;
        _input.PressKey("home");
        await WaitsAsync(DateField.TakesMs, () => Box(box)?.Holds is 0 or 1, ct).ConfigureAwait(false);
        _input.PressKey("end");
        await WaitsAsync(DateField.TakesMs, () => Box(box)?.Holds is > 1, ct).ConfigureAwait(false);
        return Box(box)?.Holds switch
        {
            // The hour ends there as well where the day has two halves.
            12 => layouts[0].Contains(DatePart.Half) && !layouts.Any(parts => parts[box] == DatePart.Month) ? DatePart.Hour : DatePart.Month,
            >= 28 and <= 31 => DatePart.Day,
            23 => DatePart.Hour,
            59 => DatePart.Minute,
            _ => DatePart.Year
        };
    }

    private async Task<bool> TypeAllAsync(IReadOnlyList<DatePart> parts, CancellationToken ct)
    {
        bool hasHalf = parts.Contains(DatePart.Half);
        // The half of the day comes last, because an hour that is typed can change it.
        foreach (int at in Enumerable.Range(0, parts.Count).OrderBy(i => parts[i] == DatePart.Half))
        {
            // One that cannot be changed holds the only number it takes.
            if (DateField.Number(parts[at], _wanted, hasHalf) is not { } number || Box(at) is { IsEnabled: false }) continue;
            bool isIn = parts[at] == DatePart.Half ? await ChooseHalfAsync(at, number, ct).ConfigureAwait(false) : await TypeAsync(at, number, DateField.Digits(number, parts[at]), ct).ConfigureAwait(false);
            if (!isIn) return false;
        }
        return true;
    }

    private Task<bool> BringAsync(int box, CancellationToken ct)
    {
        _app.FocusDate(_field, box);
        return WaitsAsync(DateField.KeyboardMs, () => Box(box)?.HasKeyboard == true, ct);
    }

    /// <summary>A box can lose a digit that comes while it is getting the keyboard, so it is asked, and typed into once more.</summary>
    private async Task<bool> TypeAsync(int box, int number, string digits, CancellationToken ct)
    {
        // The number alone would not show then that the keys have arrived.
        if (Box(box)?.Holds == number) return true;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!await BringAsync(box, ct).ConfigureAwait(false) || _app.IsSecureInputEnabled()) continue;
            // What has arrived of the first try would count as the beginning of the second.
            if (attempt > 0) _input.PressKey("backspace");
            foreach (char digit in digits) await _input.TypeByKeysAsync(digit.ToString(), ct).ConfigureAwait(false);
            if (await WaitsAsync(DateField.TakesMs, () => Box(box)?.Holds == number, ct).ConfigureAwait(false)) return true;
        }
        // In some languages the months are words, and digits do nothing there.
        return Box(box) is { TellsRange: true } now && DateBox.Digits(now.Text) is null && now.Max - now.Min < 12 && now.Min <= number && number <= now.Max && await StepAsync(box, number, ct).ConfigureAwait(false);
    }

    /// <summary>The up arrow goes from one to the next, and from the last to the first.</summary>
    private async Task<bool> StepAsync(int box, int number, CancellationToken ct)
    {
        if (!await BringAsync(box, ct).ConfigureAwait(false)) return false;
        for (int i = 0; i < 13 && Box(box)?.Holds is var before && before != number; i++)
        {
            _input.PressKey("up");
            await WaitsAsync(DateField.TakesMs, () => Box(box)?.Holds != before, ct).ConfigureAwait(false);
        }
        return Box(box)?.Holds == number;
    }

    /// <summary>"AM" and "PM" have other names in other languages.</summary>
    private async Task<bool> ChooseHalfAsync(int box, int half, CancellationToken ct)
    {
        if (Box(box) is { TellsRange: true } told) return await StepAsync(box, (int)told.Min!.Value + half, ct).ConfigureAwait(false);
        // The A and P keys choose in every language, but only the word is told. The other half is chosen first, to know which word is which.
        if (!await BringAsync(box, ct).ConfigureAwait(false)) return false;
        string? old = Box(box)?.Text;
        await _input.TypeByKeysAsync(half == 0 ? "p" : "a", ct).ConfigureAwait(false);
        await WaitsAsync(DateField.TakesMs, () => Box(box)?.Text is { Length: > 0 } now && now != old, ct).ConfigureAwait(false);
        string? other = Box(box)?.Text;
        await _input.TypeByKeysAsync(half == 0 ? "a" : "p", ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(other) || !await WaitsAsync(DateField.TakesMs, () => Box(box)?.Text is { Length: > 0 } now && now != other, ct).ConfigureAwait(false)) return false;
        _halfWord = Box(box)?.Text;
        return true;
    }
}
