namespace InvoiceMesh.Core.Imaging;

/// <summary>How the lines of a page lie: how many degrees it has to be turned clockwise to be straight, how clear that is, and whether the text runs from top to bottom.</summary>
/// <param name="Degrees">0 when the page is straight, or when it does not show lines clearly enough.</param>
/// <param name="IsSideways">The lines run from top to bottom: the page lies on its side (or shows little text).</param>
/// <param name="IsBlank">There is next to nothing on the page: the empty back of a sheet.</param>
public sealed record Tilt(double Degrees, bool IsSideways, bool IsBlank)
{
    /// <summary>Only a tilt of a scanner or of a hand is measured. What lies further off is not guessed at.</summary>
    public const double Max = 12;

    private const int Size = 1100;

    /// <summary>
    /// Measures the tilt of a page. The lower edges of everything dark are thrown onto one side of the page at many angles: at the right one the lines of the text fall on top of each other, so
    /// the picture has high peaks and empty gaps. The same with the right edges finds the lines of a page that lies on its side.
    /// </summary>
    public static Tilt Measure(Raster page)
    {
        var gray = ToGray(page).Shrink(Size);
        var (below, beside) = Edges(gray);
        if (below.Count + beside.Count < 200)
        {
            return new Tilt(0, false, IsBlank: true);
        }

        var rows = Best(below, gray);
        var columns = Best([.. beside.Select(p => (p.Y, -p.X))], gray);
        var sideways = columns.Clarity > rows.Clarity * 1.25;
        var best = sideways ? columns : rows;

        // Under a third of a degree a line of an A4 page moves by less than the height of a letter: recognised as it is, without a blur.
        return new Tilt(best.Clarity >= 1.35 && Math.Abs(best.Degrees) is >= 0.3 and < Max ? Math.Round(best.Degrees, 2) : 0, sideways, IsBlank: false);
    }

    private static Raster ToGray(Raster raster)
    {
        if (raster.Channels == 1)
        {
            return raster;
        }

        var gray = new Raster(raster.Width, raster.Height, 1);
        for (var i = 0; i < gray.Data.Length; i++)
        {
            gray.Data[i] = (byte)(((raster.Data[i * 3] * 77) + (raster.Data[(i * 3) + 1] * 150) + (raster.Data[(i * 3) + 2] * 29)) >> 8);
        }

        return gray;
    }

    /// <summary>
    /// The pixels where something dark ends, downwards and to the right. Dark is what is clearly darker than its neighbourhood, so a shadow on a photo is not.
    /// </summary>
    private static (List<(int X, int Y)> Below, List<(int X, int Y)> Beside) Edges(Raster gray)
    {
        var (w, h) = (gray.Width, gray.Height);
        var sums = new long[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            long line = 0;
            for (var x = 0; x < w; x++)
            {
                line += gray.Data[(y * w) + x];
                sums[((y + 1) * (w + 1)) + x + 1] = sums[(y * (w + 1)) + x + 1] + line;
            }
        }

        var reach = Math.Max(8, Math.Max(w, h) / 40);
        var dark = new bool[w * h];
        for (var y = 0; y < h; y++)
        {
            var (y0, y1) = (Math.Max(0, y - reach), Math.Min(h, y + reach + 1));
            for (var x = 0; x < w; x++)
            {
                var (x0, x1) = (Math.Max(0, x - reach), Math.Min(w, x + reach + 1));
                var sum = sums[(y1 * (w + 1)) + x1] - sums[(y0 * (w + 1)) + x1] - sums[(y1 * (w + 1)) + x0] + sums[(y0 * (w + 1)) + x0];
                var mean = sum / (double)((y1 - y0) * (x1 - x0));
                var value = gray.Data[(y * w) + x];
                dark[(y * w) + x] = value < mean * 0.82 && mean - value > 14;
            }
        }

        var below = new List<(int, int)>();
        var beside = new List<(int, int)>();
        for (var y = 0; y < h - 1; y++)
        {
            for (var x = 0; x < w - 1; x++)
            {
                if (!dark[(y * w) + x])
                {
                    continue;
                }

                if (!dark[((y + 1) * w) + x])
                {
                    below.Add((x, y));
                }

                if (!dark[(y * w) + x + 1])
                {
                    beside.Add((x, y));
                }
            }
        }

        return (below, beside);
    }

    /// <summary>The angle at which the points lie in rows, and how much clearer it is there than at the angles in general (1: not at all).</summary>
    private static (double Degrees, double Clarity) Best(List<(int X, int Y)> points, Raster gray)
    {
        if (points.Count < 50)
        {
            return (0, 0);
        }

        var step = Math.Max(1, points.Count / 60_000);
        var size = (gray.Width + gray.Height) * 2;
        var bins = new int[(2 * size) + 1];
        double Score(double degrees)
        {
            Array.Clear(bins);
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            for (var i = 0; i < points.Count; i += step)
            {
                bins[(int)Math.Round((points[i].X * sin) + (points[i].Y * cos)) + size]++;
            }

            return bins.Sum(b => (double)b * b);
        }

        var scores = new List<(double Degrees, double Score)>();
        for (var d = -Max; d <= Max + 0.01; d += 0.5)
        {
            scores.Add((d, Score(d)));
        }

        var general = scores.Select(s => s.Score).Order().ElementAt(scores.Count / 2);
        var best = scores.MaxBy(s => s.Score);
        foreach (var width in (double[])[0.25, 0.125, 0.0625])
        {
            foreach (var d in (double[])[best.Degrees - width, best.Degrees + width])
            {
                if (Score(d) is var score && score > best.Score)
                {
                    best = (d, score);
                }
            }
        }

        return (best.Degrees, best.Score / general);
    }
}
