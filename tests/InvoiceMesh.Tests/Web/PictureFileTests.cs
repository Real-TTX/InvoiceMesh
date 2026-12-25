using BitMiracle.LibTiff.Classic;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Imaging;
using InvoiceMesh.Services.Processing;
using SkiaSharp;

namespace InvoiceMesh.Tests.Web;

/// <summary>Reading pictures: upright as the camera noted it, all pages of a TIFF, no larger than needed, and a clear word when it does not work.</summary>
public class PictureFileTests
{
    /// <summary>A picture of the given size: white, with a black square in the upper left corner.</summary>
    private static byte[] Picture(SKEncodedImageFormat format, int width = 400, int height = 200, int square = 60)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 0, square, square, new SKPaint { Color = SKColors.Black });
        }

        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>A JPEG with the note of a camera (EXIF) how it was held.</summary>
    private static byte[] Photo(byte orientation)
    {
        var jpeg = Picture(SKEncodedImageFormat.Jpeg);
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM\0*"u8, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, 0, 0, 0, 0];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    /// <summary>In which corner the black square is.</summary>
    private static string Corner(Raster r)
    {
        bool Black(int x, int y) => r.Data[((y * r.Width) + x) * r.Channels] < 60;
        return (Black(20, 20), Black(r.Width - 20, 20), Black(20, r.Height - 20), Black(r.Width - 20, r.Height - 20)) switch
        {
            (true, false, false, false) => "oben links",
            (false, true, false, false) => "oben rechts",
            (false, false, true, false) => "unten links",
            (false, false, false, true) => "unten rechts",
            _ => "?",
        };
    }

    [Theory]
    [InlineData(1, 400, 200, "oben links")]
    [InlineData(3, 400, 200, "unten rechts")]
    [InlineData(6, 200, 400, "oben rechts")]
    [InlineData(8, 200, 400, "unten links")]
    public void A_photo_is_turned_the_way_the_camera_was_held(byte orientation, int width, int height, string corner)
    {
        var bytes = Photo(orientation);
        var gray = PictureFile.Read(bytes, 0, 4000, color: false);
        Assert.Equal((width, height, 1), (gray.Width, gray.Height, gray.Channels));
        Assert.Equal(corner, Corner(gray));
        Assert.Equal(corner, Corner(PictureFile.Read(bytes, 0, 4000, color: true)));
    }

    [Fact]
    public void A_large_picture_is_read_smaller()
    {
        foreach (var format in new[] { SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Png })
        {
            var page = PictureFile.Read(Picture(format, 3000, 2000, 900), 0, 1000, color: false);
            Assert.InRange(page.Width, 995, 1000);
            Assert.InRange(page.Height, 660, 670);
            Assert.Equal("oben links", Corner(page));
        }
    }

    [Fact]
    public void What_is_transparent_lies_on_white_paper()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(50, 50, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(SKColors.Transparent);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Assert.All(PictureFile.Read(png.ToArray(), 0, 4000, color: false).Data, b => Assert.Equal(255, b));
    }

    /// <summary>A TIFF with a page for every orientation: white, with the square in the corner where the rows of the file begin.</summary>
    private static byte[] Pages(params int[] orientations)
    {
        var path = Path.Combine(Path.GetTempPath(), $"im-test-{Guid.NewGuid():N}.tif");
        try
        {
            using (var tiff = Tiff.Open(path, "w"))
            {
                foreach (var orientation in orientations)
                {
                    const int width = 400, height = 200;
                    tiff.SetField(TiffTag.IMAGEWIDTH, width);
                    tiff.SetField(TiffTag.IMAGELENGTH, height);
                    tiff.SetField(TiffTag.BITSPERSAMPLE, 8);
                    tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                    tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISBLACK);
                    tiff.SetField(TiffTag.COMPRESSION, Compression.LZW);
                    tiff.SetField(TiffTag.ROWSPERSTRIP, height);
                    tiff.SetField(TiffTag.ORIENTATION, orientation);
                    for (var y = 0; y < height; y++)
                    {
                        tiff.WriteScanline([.. Enumerable.Range(0, width).Select(x => (byte)(x < 60 && y < 60 ? 0 : 255))], y);
                    }

                    tiff.WriteDirectory();
                }
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Every_page_of_a_TIFF_is_read_upright()
    {
        var bytes = Pages(1, 3, 6);
        var pages = PictureFile.Pages(bytes);
        Assert.Equal([0, 1, 2], pages);
        Assert.Equal(["oben links", "unten rechts", "oben rechts"], pages.Select(p => Corner(PictureFile.Read(bytes, p, 4000, color: false))));
        Assert.Equal((200, 400), (PictureFile.Read(bytes, 2, 4000, color: true).Width, PictureFile.Read(bytes, 2, 4000, color: true).Height));
    }

    [Fact]
    public void Half_a_picture_and_one_that_is_too_large_are_refused_in_words()
    {
        var photo = Picture(SKEncodedImageFormat.Jpeg, 1200, 1600, 700);
        Assert.Contains("beschädigt oder unvollständig", Assert.Throws<UnreadableFileException>(() => PictureFile.Read(photo[..(photo.Length / 2)], 0, 4000, color: false)).Message);

        var png = Picture(SKEncodedImageFormat.Png);
        Assert.Contains("beschädigt oder unvollständig", Assert.Throws<UnreadableFileException>(() => PictureFile.Read(png[..60], 0, 4000, color: false)).Message);

        // The head says 60 000 by 60 000 pixels: it is not even tried.
        byte[] huge = [.. png];
        new byte[] { 0, 0, 0xEA, 0x60, 0, 0, 0xEA, 0x60 }.CopyTo(huge, 16);
        var crc = Crc(huge.AsSpan(12, 17));
        huge[29] = (byte)(crc >> 24);
        huge[30] = (byte)(crc >> 16);
        huge[31] = (byte)(crc >> 8);
        huge[32] = (byte)crc;
        Assert.Contains("zu groß", Assert.Throws<UnreadableFileException>(() => PictureFile.Read(huge, 0, 4000, color: false)).Message);

        Assert.Throws<UnreadableFileException>(() => PictureFile.Pages([.. "II*\0"u8, 200, 0, 0, 0, 1, 2, 3]));
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFF;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) == 1 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    [Fact]
    public void Print_is_shown_as_PNG_and_a_photo_as_JPEG()
    {
        var print = PictureFile.Read(Picture(SKEncodedImageFormat.Png, 1000, 1400), 0, 4000, color: true);
        Assert.Equal("png", PictureFile.Encode(print).Extension);

        var noise = new Raster(1000, 1400, 3);
        new Random(3).NextBytes(noise.Data);
        var (bytes, extension) = PictureFile.Encode(noise);
        Assert.Equal("jpg", extension);
        Assert.Equal((1000, 1400), (PictureFile.Read(bytes, 0, 4000, color: true).Width, PictureFile.Read(bytes, 0, 4000, color: true).Height));
    }
}
