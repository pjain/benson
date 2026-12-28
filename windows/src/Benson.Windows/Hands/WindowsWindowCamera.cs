using Benson.Core.Watching;
using Benson.Windows.Native;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace Benson.Windows.Hands;

/// <summary>
/// Pictures of one window by itself, the way Windows keeps them to put the screen together: whatever lies over it or beside it
/// is not in them. The window does not come to the front for that, and does not get the keyboard.
/// </summary>
internal static class WindowsWindowCamera
{
    private const string NoPicture = "Windows gives no picture of it";

    internal static WindowLook LookAt(IntPtr window)
    {
        try
        {
            if (!Win32.IsWindow(window)) return WindowLook.Closed;
            if (!Win32.IsWindowVisible(window)) return WindowLook.Hidden("its app has put it away");
            if (Win32.IsIconic(window)) return WindowLook.Hidden("it is minimized");
            // An app that hangs would hold up the picture too.
            if (Win32.IsHungAppWindow(window)) return WindowLook.Hidden("its app does not answer");
            if (Win32.GetWindowDisplayAffinity(window, out uint affinity) && affinity != Win32.WDA_NONE) return WindowLook.Hidden("it keeps itself out of pictures");
            if (!Win32.GetWindowRect(window, out var whole) || whole.Width <= 0 || whole.Height <= 0 || !Win32.TryGetVisibleWindowBounds(window, out var seen))
                return Win32.IsWindow(window) ? WindowLook.Hidden(NoPicture) : WindowLook.Closed;

            using var drawn = new Drawing.Bitmap(whole.Width, whole.Height, Imaging.PixelFormat.Format32bppRgb);
            using (var canvas = Drawing.Graphics.FromImage(drawn))
            {
                IntPtr target = canvas.GetHdc();
                bool isDrawn;
                try { isDrawn = Win32.PrintWindow(window, target, Win32.PW_RENDERFULLCONTENT); }
                finally { canvas.ReleaseHdc(target); }
                if (!isDrawn) return WindowLook.Hidden(NoPicture);
            }

            // Around what is seen of a window lies a border that is not, and it is drawn too.
            var part = Drawing.Rectangle.Intersect(
                new(seen.Left - whole.Left, seen.Top - whole.Top, seen.Width, seen.Height), new(0, 0, whole.Width, whole.Height));
            if (part.Width < 1 || part.Height < 1) return WindowLook.Hidden(NoPicture);
            var picture = new WindowPicture(part.Width, part.Height);
            Copy(drawn, part, picture);
            if (!picture.IsOneColour) return new WindowLook(picture);
            picture.Dispose();
            return WindowLook.Hidden(NoPicture);
        }
        catch (Exception ex)
        {
            return WindowLook.Hidden($"{NoPicture} ({ex.GetType().Name})");
        }
    }

    private static unsafe void Copy(Drawing.Bitmap from, Drawing.Rectangle part, WindowPicture to)
    {
        var data = from.LockBits(part, Imaging.ImageLockMode.ReadOnly, Imaging.PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < to.Height; y++)
                new ReadOnlySpan<byte>((byte*)data.Scan0 + (long)y * data.Stride, to.Stride).CopyTo(to.Pixels[(y * to.Stride)..]);
        }
        finally
        {
            from.UnlockBits(data);
        }
    }
}
