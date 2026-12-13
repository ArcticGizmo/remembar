using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Remembar.App;

/// <summary>
/// Dev-build "warpaint" (from hypertree): a Debug build tints its icons pink, so a test copy is never mistaken
/// for the installed one. Everything is gated on <see cref="Active"/>; a Release build is unaffected.
/// </summary>
internal static class DevChrome
{
    public static bool Active =>
#if DEBUG
        true;
#else
        false;
#endif

    public static readonly Color Pink = Color.FromRgb(0xFF, 0x2D, 0x9B);

    /// <summary>TEMPORARY, while the new logo is being tried out: a dev build shows the real icon colours instead of
    /// the pink tint. Set back to true afterwards. (The strip's pink border still marks a dev build.)</summary>
    private static readonly bool TintIcons = false;

    /// <summary>The strip's border on a dev build, so a dev strip and an installed one side by side can be told apart.
    /// Null on a release build (keep the theme's border).</summary>
    public static IBrush? StripBorder => Active ? new SolidColorBrush(Pink) : null;

    private static readonly Uri PngUri = new("avares://remembar/Assets/icon.png");
    private static readonly Uri IcoUri = new("avares://remembar/Assets/icon.ico");
    private static readonly Uri TrayUri = new("avares://remembar/Assets/tray.png");

    /// <summary>A window icon: the tinted PNG on a dev build, the multi-resolution <c>.ico</c> otherwise.</summary>
    public static WindowIcon AppWindowIcon()
    {
        if (!Active || !TintIcons) return new WindowIcon(AssetLoader.Open(IcoUri));
        return new WindowIcon(Tint(new Bitmap(AssetLoader.Open(PngUri)), Pink));
    }

    /// <summary>The tray icon: one 32 px PNG (only ever shrunk by Explorer, so it stays sharp up to 200%;
    /// an <c>.ico</c> frame gets stretched at 125%/175%). Tinted on a dev build.</summary>
    public static WindowIcon TrayIcon()
    {
        var src = new Bitmap(AssetLoader.Open(TrayUri));
        return new WindowIcon(Active && TintIcons ? Tint(src, Pink) : src);
    }

    // Blend every non-transparent pixel toward `target`, keeping its alpha. The decoded PNG is Bgra8888
    // premultiplied, so the target is scaled by alpha to stay in premultiplied space.
    private static Bitmap Tint(Bitmap src, Color target)
    {
        PixelSize size = src.PixelSize;
        int stride = size.Width * 4;
        int len = stride * size.Height;
        var bytes = new byte[len];
        GCHandle handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            src.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), len, stride);
            const double f = 0.6;
            for (int i = 0; i < len; i += 4)
            {
                double a = bytes[i + 3] / 255.0;
                if (a <= 0) continue;
                bytes[i] = (byte)(bytes[i] * (1 - f) + target.B * a * f);
                bytes[i + 1] = (byte)(bytes[i + 1] * (1 - f) + target.G * a * f);
                bytes[i + 2] = (byte)(bytes[i + 2] * (1 - f) + target.R * a * f);
            }
            var wb = new WriteableBitmap(size, src.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (ILockedFramebuffer fb = wb.Lock())
            {
                if (fb.RowBytes == stride)
                    Marshal.Copy(bytes, 0, fb.Address, len);
                else // the framebuffer may be padded: copy a row at a time
                    for (int y = 0; y < size.Height; y++)
                        Marshal.Copy(bytes, y * stride, fb.Address + y * fb.RowBytes, stride);
            }
            return wb;
        }
        finally { handle.Free(); }
    }
}
