using System.Runtime.InteropServices;
using Benson.Core.Models;
using Benson.Core.Watching;
using Benson.Linux.Platform.X11;

namespace Benson.Linux.Platform.Vision;

/// <summary>Where screen pixels come from: XGetImage on X11, the ScreenCast portal on Wayland.</summary>
internal interface IFrameSource : IDisposable
{
    string Name { get; }
    bool IsAvailable { get; }
    /// <summary>Monitor rectangles in Benson's global coordinates, primary first.</summary>
    IReadOnlyList<RectD> Displays();
    /// <summary>Captures a region (clamped to the screen) into a BGRA frame, reusing <paramref name="reuse"/> when it fits.</summary>
    RawFrame? Capture(RectD region, byte[]? reuse = null);
    /// <summary>Why there is no picture of one window by itself here, in words for the model. Null when there is.</summary>
    string? WhyNoWindowPictures => "Wayland gives no program a picture of one window by itself";
    /// <summary>What one window shows, whatever lies over it or beside it.</summary>
    WindowLook LookAt(nuint window) => WindowLook.Hidden("there are no pictures of one window here");
}

/// <summary>X11 capture with XGetImage on the root window (works with and without a compositor).</summary>
internal sealed unsafe class X11FrameSource : IFrameSource
{
    private readonly X11Connection _conn;
    private bool _disposed;

    public X11FrameSource(X11Connection conn)
    {
        _conn = conn;
    }

    public string Name => "X11 (XGetImage)";
    public bool IsAvailable => !_disposed;
    public string? WhyNoWindowPictures => _conn.HasCompositor() ? null : "no compositor is running, and without one X11 keeps no picture of a window by itself";

    public IReadOnlyList<RectD> Displays() => _conn.Monitors().Select(m => m.Bounds).ToList();

    public RawFrame? Capture(RectD region, byte[]? reuse = null)
    {
        if (_disposed) return null;
        var (sw, sh) = _conn.ScreenSize();
        int x = Math.Clamp((int)Math.Floor(region.X), 0, Math.Max(0, sw - 1));
        int y = Math.Clamp((int)Math.Floor(region.Y), 0, Math.Max(0, sh - 1));
        int w = Math.Clamp((int)Math.Ceiling(region.Width), 1, sw - x);
        int h = Math.Clamp((int)Math.Ceiling(region.Height), 1, sh - y);

        IntPtr image;
        lock (_conn.Sync)
        {
            image = Xlib.XGetImage(_conn.Display, _conn.Root, x, y, (uint)w, (uint)h, Xlib.AllPlanes, Xlib.ZPixmap);
        }
        if (image == IntPtr.Zero) return null;
        try
        {
            int stride = w * 4;
            byte[] buffer = reuse is not null && reuse.Length == stride * h ? reuse : new byte[stride * h];
            return CopyPixels((Xlib.XImage*)image, w, h, buffer)
                ? new RawFrame { Bgra = buffer, Width = w, Height = h, Stride = stride, Bounds = new RectD(x, y, w, h) } : null;
        }
        finally
        {
            lock (_conn.Sync) Xlib.DestroyImage(image);
        }
    }

    /// <summary>
    /// The picture that the compositor keeps of a window. The window does not come to the front for that, and does not get the
    /// keyboard.
    /// </summary>
    public WindowLook LookAt(nuint window)
    {
        const string noPicture = "the compositor gives no picture of it";
        if (_disposed) return WindowLook.Hidden(noPicture);
        var desktop = new X11Desktop(_conn);
        if (!desktop.IsViewable(window)) return WindowLook.Hidden("it is minimized, or on another workspace");
        nuint whole = desktop.OutermostOf(window);
        if (_conn.GetWindowFrameRect(window) is not { } seen || _conn.GetWindowRootRect(whole) is not { } around) return WindowLook.Hidden(noPicture);

        // Round what is seen of it there can be a shadow that belongs to the window.
        var part = seen.Intersect(around);
        int w = (int)part.Width, h = (int)part.Height;
        if (w < 1 || h < 1) return WindowLook.Hidden(noPicture);
        IntPtr image = IntPtr.Zero;
        try
        {
            nuint pixmap = 0;
            int border = 0;
            int error = _conn.CheckedCall(() =>
            {
                if (Xlib.XGetGeometry(_conn.Display, whole, out _, out _, out _, out _, out _, out uint edge, out _) != 0) border = (int)edge;
                pixmap = Xlib.XCompositeNameWindowPixmap(_conn.Display, whole);
            });
            if (error != 0 || pixmap == 0) return WindowLook.Hidden(noPicture);
            _conn.CheckedCall(() =>
            {
                image = Xlib.XGetImage(_conn.Display, pixmap, (int)(part.X - around.X) + border, (int)(part.Y - around.Y) + border, (uint)w, (uint)h, Xlib.AllPlanes, Xlib.ZPixmap);
                Xlib.XFreePixmap(_conn.Display, pixmap);
            });
            if (image == IntPtr.Zero) return WindowLook.Hidden(noPicture);
            var picture = new WindowPicture(w, h);
            if (CopyPixels((Xlib.XImage*)image, w, h, picture.Pixels) && !picture.IsOneColour) return new WindowLook(picture);
            picture.Dispose();
            return WindowLook.Hidden(noPicture);
        }
        catch (DllNotFoundException)
        {
            return WindowLook.Hidden("libXcomposite is missing");
        }
        finally
        {
            lock (_conn.Sync) Xlib.DestroyImage(image);
        }
    }

    /// <summary>Takes over the pixels as blue, green, red and 255. False when they are kept in another way than usual.</summary>
    private static bool CopyPixels(Xlib.XImage* image, int w, int h, Span<byte> to)
    {
        if (image->bits_per_pixel != 32 || image->data == IntPtr.Zero) return false;
        int stride = w * 4;
        bool rgbOrder = image->red_mask == 0xff && image->blue_mask == 0xff0000;
        fixed (byte* dst = to)
        {
            byte* src = (byte*)image->data;
            for (int row = 0; row < h; row++)
            {
                byte* s = src + row * image->bytes_per_line;
                byte* d = dst + row * stride;
                if (!rgbOrder)
                {
                    Buffer.MemoryCopy(s, d, stride, stride);
                    for (int i = 3; i < stride; i += 4) d[i] = 255;
                }
                else
                {
                    for (int i = 0; i < stride; i += 4)
                    {
                        d[i] = s[i + 2];
                        d[i + 1] = s[i + 1];
                        d[i + 2] = s[i];
                        d[i + 3] = 255;
                    }
                }
            }
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _conn.Dispose();
    }
}
