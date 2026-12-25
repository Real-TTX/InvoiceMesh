using InvoiceMesh.Core.Imaging;

namespace InvoiceMesh.Tests.Core;

/// <summary>Turning, straightening and shrinking a page, without a program or a library.</summary>
public class ImagingTests
{
    /// <summary>A small picture whose pixels are all different: 1 2 3 / 4 5 6.</summary>
    private static Raster Numbers() => new(3, 2, 1, [1, 2, 3, 4, 5, 6]);

    private static string Rows(Raster r) => string.Join(" / ", Enumerable.Range(0, r.Height).Select(y => string.Join(' ', r.Row(y).ToArray())));

    [Theory]
    [InlineData(1, "1 2 3 / 4 5 6")]
    [InlineData(2, "3 2 1 / 6 5 4")]
    [InlineData(3, "6 5 4 / 3 2 1")]
    [InlineData(4, "4 5 6 / 1 2 3")]
    [InlineData(5, "1 4 / 2 5 / 3 6")]
    [InlineData(6, "4 1 / 5 2 / 6 3")]
    [InlineData(7, "6 3 / 5 2 / 4 1")]
    [InlineData(8, "3 6 / 2 5 / 1 4")]
    public void The_orientation_a_camera_noted_is_applied(int orientation, string expected) => Assert.Equal(expected, Rows(Numbers().Upright(orientation)));

    [Fact]
    public void A_picture_survives_the_way_through_the_simple_file_format()
    {
        var color = new Raster(2, 1, 3, [10, 13, 32, 200, 9, 0]);
        using var file = new MemoryStream();
        color.WritePnm(file);
        file.Position = 0;
        var read = Raster.ReadPnm(file);
        Assert.Equal((2, 1, 3), (read.Width, read.Height, read.Channels));
        Assert.Equal(color.Data, read.Data);
        Assert.Throws<InvalidDataException>(() => Raster.ReadPnm(new MemoryStream("no picture"u8.ToArray())));
    }

    [Fact]
    public void A_smaller_picture_has_the_mean_of_its_pixels()
    {
        var page = new Raster(4, 4, 1, [0, 100, 200, 200, 100, 200, 200, 200, 50, 50, 0, 0, 50, 50, 0, 0]);
        Assert.Equal("100 200 / 50 0", Rows(page.Shrink(2)));
        Assert.Same(page, page.Shrink(4));
        // A thin black line in a large white page does not disappear.
        var line = new Raster(1000, 1000, 1, Enumerable.Range(0, 1_000_000).Select(i => (byte)(i / 1000 == 500 ? 0 : 255)).ToArray());
        Assert.InRange(line.Shrink(300).Row(150)[100], 100, 200);
    }

    /// <summary>A page with lines of "words": black bars with gaps, as print looks from afar. The letters have different heights above the line and one height below.</summary>
    private static Raster Page(int width = 1240, int height = 1754)
    {
        var page = new Raster(width, height, 1);
        Array.Fill(page.Data, (byte)255);
        var random = new Random(7);
        for (var line = 0; line < 30; line++)
        {
            var bottom = 200 + (line * 45);
            for (var x = 150; x < width - 200 - random.Next(300);)
            {
                for (var letters = random.Next(3, 9); letters > 0; letters--, x += 12)
                {
                    var top = bottom - random.Next(12, 20);
                    for (var y = top; y < bottom; y++)
                    {
                        page.Data.AsSpan((y * width) + x, 7).Clear();
                    }
                }

                x += 14;
            }
        }

        return page;
    }

    [Fact]
    public void The_tilt_of_a_scan_is_measured_and_taken_back()
    {
        var page = Page();
        Assert.Equal(new Tilt(0, false, false), Tilt.Measure(page));
        foreach (var degrees in new[] { -4.0, -1.0, 2.5, 7.0 })
        {
            var tilted = page.Straighten(0, degrees);
            var measured = Tilt.Measure(tilted);
            Assert.False(measured.IsSideways);
            Assert.InRange(measured.Degrees, -degrees - 0.15, -degrees + 0.15);
            Assert.InRange(Math.Abs(Tilt.Measure(tilted.Straighten(0, measured.Degrees)).Degrees), 0, 0.3);
        }
    }

    [Fact]
    public void A_page_on_its_side_and_an_empty_page_are_told_apart()
    {
        Assert.True(Tilt.Measure(Page().Straighten(90, 0)).IsSideways);
        Assert.True(Tilt.Measure(Page().Straighten(270, 1.5)).IsSideways);
        Assert.True(Tilt.Measure(new Raster(800, 1100, 1, Enumerable.Repeat((byte)250, 880_000).ToArray())).IsBlank);
    }

    [Fact]
    public void Straightening_keeps_everything_on_the_page_and_the_shares_at_every_size()
    {
        var page = new Raster(200, 100, 1);
        Array.Fill(page.Data, (byte)255);
        page.Data[0] = 0; // the corner
        var large = page.Straighten(0, 5);
        Assert.True(large.Width > 200 && large.Height > 100);
        Assert.Contains(large.Data, b => b < 200);

        // The recognition works on the large picture, the screen shows a small one: the same place has the same share.
        var (a, b) = (Page().Straighten(90, 3), Page().Shrink(600).Straighten(90, 3));
        Assert.InRange((double)a.Width / a.Height - ((double)b.Width / b.Height), -0.005, 0.005);
    }
}
