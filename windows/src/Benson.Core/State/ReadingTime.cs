using System.Globalization;
using System.Text;

namespace Benson.Core.State;

/// <summary>
/// How long words stay on the screen: the time to notice them and look over, and then to read them once without hurry.
///
/// People read about 240 words a minute in silence. This counts on 200, because the eyes come from somewhere else on the
/// screen and may go back once.
/// </summary>
public static class ReadingTime
{
    public const double ToNotice = 2.0;
    public const double WordsPerSecond = 200.0 / 60;
    /// <summary>Even a single word needs to be found first.</summary>
    public const double Shortest = 3.0;
    /// <summary>About 600 words. A longer one is moved along faster, and stays while the mouse is on it.</summary>
    public const double Longest = 180.0;

    public static double Seconds(string? text) => Math.Min(Longest, Math.Max(Shortest, ToNotice + Words(text) / WordsPerSecond));

    /// <summary>
    /// Where a text that is too long for its window stands (0 its beginning, 1 its end), <paramref name="elapsed"/> seconds
    /// after it came up. The words being read are kept in the middle, so the beginning and the end both rest for half a window.
    /// </summary>
    public static double Scrolled(double elapsed, double needed, double height, double window)
    {
        if (height <= window || window <= 0) return 0;
        double read = Math.Max(0, elapsed - ToNotice) / Math.Max(1, needed - ToNotice);
        return Math.Clamp((height * read - window / 2) / (height - window), 0, 1);
    }

    /// <summary>
    /// Words, also in Chinese, Japanese, Thai and other languages that are written without spaces. A long one (an address,
    /// a file name) takes as long as the words it could hold.
    /// </summary>
    public static double Words(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        double count = 0;
        bool inWord = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (LettersInAWord(rune.Value) is { } letters)
            {
                count += 1.0 / letters;
                inWord = false;
            }
            else if (Rune.IsLetterOrDigit(rune) || inWord && Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                if (!inWord) count++;
                inWord = true;
            }
            else if (rune.Value is not ('\'' or '\u2019' or '.' or ',' or ':'))
            {
                // "don't", "3.5" and "8:30" are one word. At the end of a sentence a space follows, and that ends it.
                inWord = false;
            }
        }
        return Math.Max(count, text.Length / 8.0);
    }

    /// <summary>About how many letters make a word where no spaces do. Null in all other languages.</summary>
    private static int? LettersInAWord(int letter) => letter switch
    {
        // Thai, Lao, Burmese, Khmer
        >= 0x0E00 and <= 0x0EFF or >= 0x1000 and <= 0x109F or >= 0x1780 and <= 0x17FF => 4,
        // Kana, and the characters of Chinese and Japanese
        >= 0x3041 and <= 0x30FF or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF => 2,
        _ => null
    };
}

/// <summary>
/// A long reply starts at its beginning and moves on at the pace of a reader, who may have no hand on the mouse. It waits
/// while the mouse is on it, and is left alone once the reader has scrolled it.
/// </summary>
public sealed class ReadingScroll
{
    private double _elapsed;
    private double _before;
    private double _setTo;
    private bool _isTheReaders;

    /// <summary>What the whole text takes (<see cref="ReadingTime.Seconds"/>). It grows while more of the reply comes in.</summary>
    public double SecondsToRead { get; set; }

    /// <summary>Another reply: from its beginning.</summary>
    public void Restart()
    {
        _elapsed = _before = _setTo = 0;
        _isTheReaders = false;
    }

    /// <summary>How far down the text goes now. Null when it stays where it is.</summary>
    /// <param name="passed">The seconds that really went by since the last step: a busy computer takes longer for one, and the reader does not wait for it.</param>
    /// <param name="place">How far down it is.</param>
    public double? Step(double passed, double place, double height, double window, bool isHeld)
    {
        double room = height - window;
        if (isHeld || _isTheReaders || window <= 0 || room <= 0) return null;
        // Between the last two places it is only on its way to the newer one.
        if (_elapsed > 1 && (place < _before - 6 || place > _setTo + 6))
        {
            _isTheReaders = true;
            return null;
        }
        _elapsed += passed;
        double down = ReadingTime.Scrolled(_elapsed, SecondsToRead, height, window) * room;
        if (Math.Abs(down - _setTo) < 0.5) return null;
        _before = _setTo;
        _setTo = down;
        return down;
    }
}
