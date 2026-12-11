using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Svg;

// Generates every raster icon asset from the single source-of-truth SVG (remembar.svg).
//
//   src/Remembar.App/Assets/icon.png   256x256 PNG — window icons and the in-app logo
//   src/Remembar.App/Assets/icon.ico   multi-resolution ICO (16..256) — windows, taskbar + the .exe ApplicationIcon
//   src/Remembar.App/Assets/tray.png   32x32 PNG — the tray icon
//   landing-icon.png                   512x512 PNG — the README header logo
//
// Every size is scaled down from one large render of the SVG (MasterSize), never drawn from the SVG at
// a small size: the SVG renderer's anti-aliasing at 16-32 px leaves ragged, uneven edges, while a
// high-quality downscale of a big render averages them out. The ICO's frames below 256 px are 32bpp BMP
// (ported from shrike): Win32 icon loading and the .exe's embedded <ApplicationIcon> mishandle
// PNG-compressed small frames, which then show low-res or wrong in the taskbar and Explorer.
//
// Re-run after editing remembar.svg:  dotnet run --project tools/IconGen
// (or tools/gen-icons.ps1, which also restores packages.)
// Windows-only: the SVG is rendered through System.Drawing, which only runs on Windows.

// Resolve the repo root from this tool's location so the script works regardless of CWD.
// tools/IconGen/bin/<cfg>/<tfm>/  ->  up four levels lands on tools/IconGen, then up two more = repo root.
string repoRoot = FindRepoRoot(AppContext.BaseDirectory);
string svgPath = Path.Combine(repoRoot, "remembar.svg");
if (!File.Exists(svgPath))
{
    Console.Error.WriteLine($"Source SVG not found: {svgPath}");
    return 1;
}

Console.WriteLine($"Source: {svgPath}");
var doc = SvgDocument.Open(svgPath);

// Inkscape exports width/height in physical units (e.g. "256mm"); the Svg renderer then applies a
// mm->px viewport scale (~3.78x at 96 DPI) on top of our own transform, throwing the artwork off the
// canvas. Pin the document size to its viewBox user units so the viewport maps 1:1 and our crop/scale
// math (all in viewBox units) is the only transform in play. No-op for unitless (px) SVGs like perch's.
if (doc.ViewBox.Width > 0 && doc.ViewBox.Height > 0)
{
    doc.Width = new SvgUnit(SvgUnitType.User, doc.ViewBox.Width);
    doc.Height = new SvgUnit(SvgUnitType.User, doc.ViewBox.Height);
}

// The artwork doesn't necessarily fill its viewBox — there's transparent margin. To make the icon use
// as much of its pixel canvas as possible (it matters most in the tiny tray), we crop to the actual
// drawn content, re-center it in a square, and scale that to fill the frame. PAD keeps a sliver of
// breathing room so anti-aliased edges don't clip.
const float PAD = 0.01f;
var fit = ComputeFit(doc, PAD);
float vbSide = doc.ViewBox.Width > 0 ? doc.ViewBox.Width : fit.Side;
Console.WriteLine($"Fit: content {fit.Box.Width:0.0}x{fit.Box.Height:0.0} cropped from {vbSide:0}x{vbSide:0} viewBox ({vbSide / fit.Side:0.00}x larger)");

// The .ico ships a true frame at each of these sizes so windows and the taskbar can pick an exact match.
int[] icoSizes = { 16, 24, 32, 48, 64, 128, 256 };

// Big enough that every output is a reduction (the largest is the 512 px landing icon).
const int MasterSize = 1024;
using Bitmap master = Render(doc, fit, MasterSize);

string assetsDir = Path.Combine(repoRoot, "src", "Remembar.App", "Assets");
Directory.CreateDirectory(assetsDir);
WritePng(master, Path.Combine(assetsDir, "icon.png"), 256);
// The tray is a PNG, never an .ico frame: Avalonia's tray picks the nearest .ico frame without resizing it,
// so at 125 % and 175 % Explorer would stretch a 16 or 24 px frame. A single 32 px PNG is only ever shrunk,
// which stays crisp up to 200 %.
WritePng(master, Path.Combine(assetsDir, "tray.png"), 32);
WritePng(master, Path.Combine(repoRoot, "landing-icon.png"), 512);
WriteIco(master, Path.Combine(assetsDir, "icon.ico"), icoSizes);

Console.WriteLine("Done.");
return 0;

// Renders the cropped, re-centered content square at the given pixel size with high-quality
// anti-aliasing and a transparent background.
static Bitmap Render(SvgDocument doc, Fit fit, int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    bmp.SetResolution(96, 96);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.Transparent);
    // Map the padded content square (origin .. origin+side) onto the pixel canvas: shift its
    // top-left to 0,0 then scale it up to fill. Prepend order means the translate is applied first.
    float scale = size / fit.Side;
    g.ScaleTransform(scale, scale);
    g.TranslateTransform(-fit.OriginX, -fit.OriginY);
    doc.Draw(g);
    return bmp;
}

// A high-quality reduction of the master render to size x size. TileFlipXY stops the bicubic filter from
// sampling transparent black past the edges, which would darken a border pixel.
static Bitmap Downscale(Bitmap master, int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    bmp.SetResolution(96, 96);
    using var g = Graphics.FromImage(bmp);
    g.CompositingMode = CompositingMode.SourceCopy;
    g.CompositingQuality = CompositingQuality.HighQuality;
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.SmoothingMode = SmoothingMode.HighQuality;
    using var attrs = new ImageAttributes();
    attrs.SetWrapMode(WrapMode.TileFlipXY);
    g.DrawImage(master, new Rectangle(0, 0, size, size), 0, 0, master.Width, master.Height, GraphicsUnit.Pixel, attrs);
    return bmp;
}

static void WritePng(Bitmap master, string path, int size)
{
    using var bmp = Downscale(master, size);
    bmp.Save(path, ImageFormat.Png);
    Console.WriteLine($"  {Path.GetFileName(path)}  {size}x{size}");
}

// Writes an ICO with uncompressed 32bpp BMP (DIB) frames below 256 px and a PNG frame at 256 (ported from
// shrike). Small frames must be BMP: Win32 icon loading and the .NET <ApplicationIcon> PE embedding
// mishandle PNG-compressed small frames, which then render low-res in the taskbar and Explorer.
static void WriteIco(Bitmap master, string path, int[] sizes)
{
    var frames = new List<byte[]>();
    foreach (var size in sizes)
    {
        using var bmp = Downscale(master, size);
        if (size >= 256)
        {
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png); // a 256 px BMP frame would be 256 KB on its own
            frames.Add(ms.ToArray());
        }
        else
        {
            frames.Add(BuildBmpFrame(bmp, size));
        }
    }

    using var fs = File.Create(path);
    using var w = new BinaryWriter(fs);

    // ICONDIR header
    w.Write((ushort)0);             // reserved
    w.Write((ushort)1);             // type = icon
    w.Write((ushort)sizes.Length);  // image count

    // Each ICONDIRENTRY is 16 bytes; image data follows the full directory.
    int offset = 6 + sizes.Length * 16;
    for (int i = 0; i < sizes.Length; i++)
    {
        int size = sizes[i];
        w.Write((byte)(size >= 256 ? 0 : size)); // width  (0 = 256)
        w.Write((byte)(size >= 256 ? 0 : size)); // height (0 = 256)
        w.Write((byte)0);                        // palette count
        w.Write((byte)0);                        // reserved
        w.Write((ushort)1);                      // colour planes
        w.Write((ushort)32);                     // bits per pixel
        w.Write(frames[i].Length);               // bytes of image data
        w.Write(offset);                         // offset of image data
        offset += frames[i].Length;
    }

    foreach (var frame in frames)
        w.Write(frame);

    Console.WriteLine($"  {Path.GetFileName(path)}  [{string.Join(", ", sizes)}]  (BMP < 256, PNG 256)");
}

// A 32bpp BGRA DIB frame for an ICO: a BITMAPINFOHEADER with doubled height (colour rows plus mask rows),
// bottom-up colour rows, then a zeroed 1bpp AND mask (transparency comes from the alpha channel).
static byte[] BuildBmpFrame(Bitmap bmp, int size)
{
    var locked = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    int stride = locked.Stride;
    var pixels = new byte[stride * size];
    Marshal.Copy(locked.Scan0, pixels, 0, pixels.Length);
    bmp.UnlockBits(locked);

    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write(40);          // biSize
    w.Write(size);        // biWidth
    w.Write(size * 2);    // biHeight (colour rows + mask rows)
    w.Write((ushort)1);   // biPlanes
    w.Write((ushort)32);  // biBitCount
    w.Write(0);           // biCompression = BI_RGB
    w.Write(0);           // biSizeImage
    w.Write(0); w.Write(0); w.Write(0); w.Write(0); // x/y pels-per-metre, clrUsed, clrImportant

    for (int y = size - 1; y >= 0; y--) // bottom-up; Format32bppArgb rows are already BGRA
        w.Write(pixels, y * stride, size * 4);

    var maskRow = new byte[((size + 31) / 32) * 4]; // 1bpp AND mask, rows padded to 4 bytes, all zero
    for (int y = 0; y < size; y++)
        w.Write(maskRow, 0, maskRow.Length);

    return ms.ToArray();
}

// Walks up from the tool's binary location to the directory that holds remembar.svg.
static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(start);
    while (dir != null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "remembar.svg")))
            return dir.FullName;
        dir = dir.Parent;
    }
    // Fall back to four-up from bin/<cfg>/<tfm> if the marker walk fails.
    return Path.GetFullPath(Path.Combine(start, "..", "..", "..", "..", ".."));
}

// Computes the square crop that tightly frames the SVG's drawn content (so the raster uses the
// whole canvas instead of inheriting the viewBox's transparent margin). The square is the larger
// content dimension, centered on the content, grown by `pad` on every side.
static Fit ComputeFit(SvgDocument doc, float pad)
{
    var box = doc.Bounds;
    if (box.Width <= 0 || box.Height <= 0)
    {
        // No measurable content — fall back to the viewBox (or a unit square) so we never divide by zero.
        float w = doc.ViewBox.Width > 0 ? doc.ViewBox.Width : 1f;
        float h = doc.ViewBox.Height > 0 ? doc.ViewBox.Height : 1f;
        box = new RectangleF(0, 0, w, h);
    }
    float side = Math.Max(box.Width, box.Height);
    side += side * pad * 2f;
    float cx = box.X + box.Width / 2f;
    float cy = box.Y + box.Height / 2f;
    return new Fit(box, side, cx - side / 2f, cy - side / 2f);
}

// The crop geometry: the content's own bounds, the side of the padded square that frames it, and
// that square's top-left corner in SVG user units.
readonly record struct Fit(RectangleF Box, float Side, float OriginX, float OriginY);
