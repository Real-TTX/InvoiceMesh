using BitMiracle.LibTiff.Classic;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Imaging;
using SkiaSharp;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// Reads PNG, JPEG and TIFF files into a <see cref="Raster"/>, upright (as the camera or the scanner noted it in the file) and no larger than asked for, and writes the pages for the
/// screen. A photo is made smaller while it is read, so its size on the disk or in pixels is not what it costs in memory.
/// </summary>
/// <remarks>Only the reader process (<see cref="ReaderHost"/>) calls this: a hostile picture then ends that process, not the application.</remarks>
internal static class PictureFile
{
    /// <summary>What is read row by row may be this large: a scan of A2 at 600 dpi.</summary>
    private const long MaxPixels = 250_000_000;

    /// <summary>Some pictures (PNG, progressive decoding, TIFF) are only read as a whole: four bytes for every pixel.</summary>
    private const long MaxWholePixels = 70_000_000;

    /// <summary>A TIFF is a chain of pages; a damaged one can lead back to its start.</summary>
    private const int MaxTiffPages = 2000;

    private static UnreadableFileException TooLarge => new("Das Bild ist zu groß. Speichere es kleiner, zum Beispiel mit 300 dpi, und lade es noch einmal hoch.");

    static PictureFile() => Tiff.SetErrorHandler(new Silent());

    private static bool IsTiff(byte[] bytes) => bytes.Length > 4 && (bytes[0], bytes[1]) is ((byte)'I', (byte)'I') or ((byte)'M', (byte)'M');

    /// <summary>The pages of the file: the directories of a TIFF (without the small previews some programs put beside a page), one for any other picture.</summary>
    public static List<int> Pages(byte[] bytes)
    {
        if (!IsTiff(bytes))
        {
            return [0];
        }

        using var tiff = OpenTiff(bytes);
        var pages = new List<int>();
        var seen = new HashSet<long>();
        var index = 0;
        do
        {
            if (((tiff.GetField(TiffTag.SUBFILETYPE)?[0].ToInt() ?? 0) & (int)FileType.REDUCEDIMAGE) == 0)
            {
                pages.Add(index);
            }
        }
        while (++index < MaxTiffPages && seen.Add(tiff.CurrentDirOffset()) && tiff.ReadDirectory());

        return pages.Count == 0 ? [0] : pages;
    }

    /// <summary>One page, upright, with its longer side at most <paramref name="longSide"/> pixels.</summary>
    /// <param name="page">An entry of <see cref="Pages"/>.</param>
    public static Raster Read(byte[] bytes, int page, int longSide, bool color)
    {
        var (raster, orientation) = IsTiff(bytes) ? ReadTiff(bytes, page, longSide, color) : ReadPicture(bytes, longSide, color);
        return raster.Upright(orientation);
    }

    // ------------------------------------------------------------------------------------------------------------ PNG, JPEG

    private static (Raster Raster, int Orientation) ReadPicture(byte[] bytes, int longSide, bool color)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw Damaged("The picture could not be opened.");
        var size = codec.Info.Size;
        if ((long)size.Width * size.Height > MaxPixels)
        {
            throw TooLarge;
        }

        // A JPEG can leave out detail while it is unpacked (in eighths); the rest is done row by row.
        for (var eighths = 1; eighths < 8; eighths++)
        {
            var smaller = codec.GetScaledDimensions(eighths / 8f);
            if (Math.Max(smaller.Width, smaller.Height) >= longSide)
            {
                size = smaller;
                break;
            }
        }

        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
        var channels = color ? 3 : 1;
        var scaler = new RasterScaler(size.Width, size.Height, longSide, channels);
        var target = new byte[size.Width * channels];
        var rows = 0;
        if (codec.StartScanlineDecode(info) == SKCodecResult.Success)
        {
            using var row = new SKBitmap(info.WithSize(size.Width, 1));
            for (; rows < size.Height && codec.GetScanlines(row.GetPixels(), 1, row.RowBytes) == 1; rows++)
            {
                Convert(row.GetPixelSpan(), target, color);
                scaler.AddRow(target);
            }
        }
        else
        {
            if ((long)size.Width * size.Height > MaxWholePixels)
            {
                throw TooLarge;
            }

            using var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is SKCodecResult.Success)
            {
                for (; rows < size.Height; rows++)
                {
                    Convert(bitmap.GetPixelSpan().Slice(rows * bitmap.RowBytes, info.RowBytes), target, color);
                    scaler.AddRow(target);
                }
            }
        }

        // The end of a transfer that broke off is missing: better to say so than to read the upper half of an invoice.
        return rows < size.Height * 0.98 ? throw Damaged($"Only {rows} of {size.Height} rows could be decoded.") : (scaler.Finish(), (int)codec.EncodedOrigin);
    }

    /// <summary>One row of RGBA into gray or colour; what is transparent lies on white paper.</summary>
    private static void Convert(ReadOnlySpan<byte> rgba, Span<byte> target, bool color)
    {
        var at = 0;
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            int r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];
            if (a != 255)
            {
                r = ((r * a) + (255 * (255 - a))) / 255;
                g = ((g * a) + (255 * (255 - a))) / 255;
                b = ((b * a) + (255 * (255 - a))) / 255;
            }

            if (color)
            {
                target[at++] = (byte)r;
                target[at++] = (byte)g;
                target[at++] = (byte)b;
            }
            else
            {
                target[at++] = (byte)(((r * 77) + (g * 150) + (b * 29)) >> 8);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ TIFF

    private static Tiff OpenTiff(byte[] bytes) => Tiff.ClientOpen("in", "r", new MemoryStream(bytes, writable: false), new TiffStream()) ?? throw Damaged("The TIFF could not be opened.");

    private static (Raster Raster, int Orientation) ReadTiff(byte[] bytes, int page, int longSide, bool color)
    {
        using var tiff = OpenTiff(bytes);
        for (var i = 0; i < page; i++)
        {
            if (!tiff.ReadDirectory())
            {
                throw Damaged($"The TIFF has no page {page + 1}.");
            }
        }

        var width = tiff.GetField(TiffTag.IMAGEWIDTH)?[0].ToInt() ?? 0;
        var height = tiff.GetField(TiffTag.IMAGELENGTH)?[0].ToInt() ?? 0;
        if (width < 1 || height < 1)
        {
            throw Damaged("The TIFF page has no size.");
        }

        if ((long)width * height > MaxWholePixels)
        {
            throw TooLarge;
        }

        var orientation = tiff.GetField(TiffTag.ORIENTATION)?[0].ToInt() is >= 1 and <= 8 and var o ? o : 1;
        var pixels = new int[width * height];
        if (!tiff.ReadRGBAImageOriented(width, height, pixels, (Orientation)orientation, stopOnError: true))
        {
            throw Damaged("The TIFF page could not be decoded.");
        }

        // A fax has twice as many points across as down: its rows are repeated, or everything on it would be half as high.
        var across = tiff.GetField(TiffTag.XRESOLUTION)?[0].ToDouble() ?? 0;
        var down = tiff.GetField(TiffTag.YRESOLUTION)?[0].ToDouble() ?? 0;
        var repeat = across > 0 && down > 0 ? (int)Math.Clamp(Math.Round(across / down), 1, 3) : 1;
        var channels = color ? 3 : 1;
        var scaler = new RasterScaler(width, height * repeat, longSide, channels);
        var row = new byte[width * channels];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = pixels[(y * width) + x];
                int r = Tiff.GetR(p), g = Tiff.GetG(p), b = Tiff.GetB(p);
                if (color)
                {
                    row[x * 3] = (byte)r;
                    row[(x * 3) + 1] = (byte)g;
                    row[(x * 3) + 2] = (byte)b;
                }
                else
                {
                    row[x] = (byte)(((r * 77) + (g * 150) + (b * 29)) >> 8);
                }
            }

            for (var i = 0; i < repeat; i++)
            {
                scaler.AddRow(row);
            }
        }

        return (scaler.Finish(), orientation);
    }

    private static UnreadableFileException Damaged(string detail) => new("Das Bild ist beschädigt oder unvollständig. Lade es noch einmal hoch.", detail);

    /// <summary>The library writes its remarks to the console otherwise, where the reader process writes its answers.</summary>
    private sealed class Silent : TiffErrorHandler
    {
        public override void ErrorHandler(Tiff tif, string method, string format, params object[] args)
        {
        }

        public override void ErrorHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
        {
        }

        public override void WarningHandler(Tiff tif, string method, string format, params object[] args)
        {
        }

        public override void WarningHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
        {
        }
    }

    // ------------------------------------------------------------------------------------------------------------ writing

    /// <summary>The picture for the browser: PNG where that is small (print on white paper stays sharp), JPEG for a photo or a scan.</summary>
    public static (byte[] Bytes, string Extension) Encode(Raster raster)
    {
        var info = new SKImageInfo(raster.Width, raster.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        var pixels = bitmap.GetPixelSpan();
        var at = 0;
        for (var i = 0; i < raster.Width * raster.Height; i++)
        {
            if (raster.Channels == 1)
            {
                pixels[at] = pixels[at + 1] = pixels[at + 2] = raster.Data[i];
            }
            else
            {
                pixels[at] = raster.Data[i * 3];
                pixels[at + 1] = raster.Data[(i * 3) + 1];
                pixels[at + 2] = raster.Data[(i * 3) + 2];
            }

            pixels[at + 3] = 255;
            at += 4;
        }

        using var map = bitmap.PeekPixels();
        using var jpeg = map.Encode(SKEncodedImageFormat.Jpeg, 82) ?? throw new InvalidDataException("The page could not be written as an image.");
        using var png = map.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("The page could not be written as an image.");
        return png.Size <= Math.Max(300_000, jpeg.Size) ? (png.ToArray(), "png") : (jpeg.ToArray(), "jpg");
    }
}
