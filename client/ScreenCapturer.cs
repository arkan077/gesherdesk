using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using static GesherDesk.NativeMethods;

namespace GesherDesk;

/// <summary>Captures the primary screen (with the mouse cursor) as a JPEG.</summary>
sealed class ScreenCapturer : IDisposable
{
    readonly ImageCodecInfo _jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
    readonly EncoderParameters _params = new(1);

    public ScreenCapturer(long quality = 50)
    {
        _params.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
    }

    /// <summary>Frames wider than this are scaled down, to keep them small on slow connections.</summary>
    const int MaxWidth = 1600;

    public byte[] CaptureJpeg()
    {
        var bounds = Screen.PrimaryScreen!.Bounds;
        using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            // BitBlt with CAPTUREBLT also copies layered windows: the Start menu, context menus,
            // tooltips and many popups. Without it those never show up on the controller's side,
            // which looks as if clicks do nothing. (Graphics.CopyFromScreen cannot pass CAPTUREBLT
            // together with SRCCOPY: it throws on combined flags.)
            if (!_useBitBlt || !TryBitBlt(g, bounds))
            {
                _useBitBlt = false;   // this machine refuses CAPTUREBLT: use the plain copy from now on
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }
            DrawCursor(g, bounds);
        }

        using var ms = new MemoryStream();
        if (bounds.Width > MaxWidth)
        {
            int h = (int)Math.Round(bounds.Height * (double)MaxWidth / bounds.Width);
            using var small = new Bitmap(MaxWidth, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(bmp, 0, 0, MaxWidth, h);
            }
            small.Save(ms, _jpeg, _params);
        }
        else
        {
            bmp.Save(ms, _jpeg, _params);
        }
        return ms.ToArray();
    }

    bool _useBitBlt = true;

    static bool TryBitBlt(Graphics g, Rectangle bounds)
    {
        var hdcDest = g.GetHdc();
        var hdcScreen = GetDC(IntPtr.Zero);
        try
        {
            return hdcScreen != IntPtr.Zero &&
                   BitBlt(hdcDest, 0, 0, bounds.Width, bounds.Height, hdcScreen, bounds.Left, bounds.Top, SRCCOPY | CAPTUREBLT);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
            g.ReleaseHdc(hdcDest);
        }
    }

    static void DrawCursor(Graphics g, Rectangle bounds)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0) return;
        var hdc = g.GetHdc();
        try
        {
            DrawIconEx(hdc, ci.ptScreenPos.X - bounds.Left, ci.ptScreenPos.Y - bounds.Top, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }
        finally
        {
            g.ReleaseHdc(hdc);
        }
    }

    public void Dispose() => _params.Dispose();
}
