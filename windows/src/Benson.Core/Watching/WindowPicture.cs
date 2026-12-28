using System.Buffers;
using System.Runtime.InteropServices;

namespace Benson.Core.Watching;

/// <summary>
/// What one window shows at a moment: four bytes for each pixel (blue, green, red and one that says nothing), line after line
/// from the top. They are large and one is taken up to three times a second, so the memory is given back after use.
/// </summary>
public sealed class WindowPicture : IDisposable
{
    /// <summary>A picture that goes to the AI is no larger than one of the whole screen.</summary>
    public const int LongestSideForAI = 1_280;

    private byte[]? _pixels;

    public WindowPicture(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        (Width, Height) = (width, height);
        _pixels = ArrayPool<byte>.Shared.Rent(checked(width * height * 4));
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public Span<byte> Pixels => (_pixels ?? throw new ObjectDisposedException(nameof(WindowPicture))).AsSpan(0, Stride * Height);

    /// <summary>One colour from edge to edge. That is what a system hands over when it has no picture of a window.</summary>
    public bool IsOneColour
    {
        get
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(Pixels);
            return pixels.IndexOfAnyExcept(pixels[0]) < 0;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _pixels, null) is { } pixels) ArrayPool<byte>.Shared.Return(pixels);
    }
}

/// <summary>What came of a look at a window.</summary>
/// <param name="Picture">What it shows. Null when it could not be seen.</param>
/// <param name="Why">Why not, for the log. Null when the window is closed.</param>
public readonly record struct WindowLook(WindowPicture? Picture, string? Why = null)
{
    public static readonly WindowLook Closed = default;
    public static WindowLook Hidden(string why) => new(null, why);
    public bool IsClosed => Picture is null && Why is null;
}
