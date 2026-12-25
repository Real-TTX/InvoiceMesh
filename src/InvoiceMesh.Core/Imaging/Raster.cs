using System.Text;

namespace InvoiceMesh.Core.Imaging;

/// <summary>
/// A picture in memory: gray (one byte a pixel) or colour (three), row after row from the top, without padding. Only what the text recognition and the preview of a page need:
/// making it smaller, turning it, and the simple file format (PNM) that Poppler writes and Tesseract reads.
/// </summary>
public sealed class Raster
{
    public Raster(int width, int height, int channels, byte[]? data = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfNotEqual(channels is 1 or 3, true);
        Width = width;
        Height = height;
        Channels = channels;
        Data = data ?? new byte[checked(width * height * channels)];
        ArgumentOutOfRangeException.ThrowIfLessThan(Data.Length, checked(width * height * channels));
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>1 for gray, 3 for red, green, blue.</summary>
    public int Channels { get; }

    public byte[] Data { get; }

    public int LongSide => Math.Max(Width, Height);

    public ReadOnlySpan<byte> Row(int y) => Data.AsSpan(y * Width * Channels, Width * Channels);

    // ------------------------------------------------------------------------------------------------------------ PNM

    /// <summary>Reads a binary PGM (P5) or PPM (P6) with 8 bits a colour, as <c>pdftoppm</c> writes it.</summary>
    public static Raster ReadPnm(Stream stream)
    {
        var magic = Token(stream);
        var channels = magic switch { "P5" => 1, "P6" => 3, _ => throw new InvalidDataException($"No binary PNM: {magic}.") };
        var width = Number(stream);
        var height = Number(stream);
        if (Number(stream) != 255 || width < 1 || height < 1)
        {
            throw new InvalidDataException("Only PNM files with 8 bits a colour are read.");
        }

        var raster = new Raster(width, height, channels);
        stream.ReadExactly(raster.Data);
        return raster;
    }

    /// <summary>Writes the picture as PGM (gray) or PPM (colour).</summary>
    public void WritePnm(Stream stream)
    {
        stream.Write(Encoding.ASCII.GetBytes($"{(Channels == 1 ? "P5" : "P6")}\n{Width} {Height}\n255\n"));
        stream.Write(Data, 0, Width * Height * Channels);
    }

    private static int Number(Stream stream) => int.TryParse(Token(stream), out var n) ? n : throw new InvalidDataException("The head of the PNM file is damaged.");

    /// <summary>The next word of the head; exactly one white space after it is consumed, so that the pixels follow after the last one.</summary>
    private static string Token(Stream stream)
    {
        var sb = new StringBuilder();
        while (sb.Length < 20)
        {
            var b = stream.ReadByte();
            if (b < 0)
            {
                break;
            }

            if (b == '#')
            {
                while (b is >= 0 and not '\n')
                {
                    b = stream.ReadByte();
                }
            }

            if (char.IsWhiteSpace((char)b))
            {
                if (sb.Length > 0)
                {
                    break;
                }

                continue;
            }

            sb.Append((char)b);
        }

        return sb.ToString();
    }

    // ------------------------------------------------------------------------------------------------------------ size and position

    /// <summary>The picture with its longer side at most this long; a smaller one is returned as it is.</summary>
    public Raster Shrink(int longSide)
    {
        if (LongSide <= longSide)
        {
            return this;
        }

        var scaler = new RasterScaler(Width, Height, longSide, Channels);
        for (var y = 0; y < Height; y++)
        {
            scaler.AddRow(Row(y));
        }

        return scaler.Finish();
    }

    /// <summary>
    /// The picture turned clockwise: by a quarter, a half or three quarters (<paramref name="turn"/>, 0 to 270) and then by a few degrees (<paramref name="tilt"/>). It grows by what the
    /// tilt needs, so nothing is cut off, and the corners are white. The shares of the page (<see cref="Extraction.TextLineBox"/>) are the same at every size: the picture for the
    /// recognition and the smaller one for the screen fit each other.
    /// </summary>
    public Raster Straighten(int turn, double tilt)
    {
        turn = ((turn % 360) + 360) % 360;
        if (turn % 90 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(turn), turn, "A turn is a multiple of 90 degrees.");
        }

        if (Math.Abs(tilt) < 0.01)
        {
            return turn == 0 ? this : Turn(turn / 90);
        }

        var angle = (turn + tilt) * Math.PI / 180;
        var (sin, cos) = Math.SinCos(angle);
        var width = Math.Max(1, (int)Math.Round(Math.Abs(Width * cos) + Math.Abs(Height * sin)));
        var height = Math.Max(1, (int)Math.Round(Math.Abs(Width * sin) + Math.Abs(Height * cos)));
        var result = new Raster(width, height, Channels);
        var (cx, cy, dx, dy) = ((Width - 1) / 2.0, (Height - 1) / 2.0, (width - 1) / 2.0, (height - 1) / 2.0);
        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = 2 }, y =>
        {
            var target = result.Data.AsSpan(y * width * Channels, width * Channels);
            for (var x = 0; x < width; x++)
            {
                // Where the pixel comes from: the point turned back around the middle, between four pixels of the source.
                var sx = ((x - dx) * cos) + ((y - dy) * sin) + cx;
                var sy = (-(x - dx) * sin) + ((y - dy) * cos) + cy;
                var x0 = (int)Math.Floor(sx);
                var y0 = (int)Math.Floor(sy);
                var fx = (int)((sx - x0) * 256);
                var fy = (int)((sy - y0) * 256);
                for (var c = 0; c < Channels; c++)
                {
                    var top = (At(x0, y0, c) * (256 - fx)) + (At(x0 + 1, y0, c) * fx);
                    var bottom = (At(x0, y0 + 1, c) * (256 - fx)) + (At(x0 + 1, y0 + 1, c) * fx);
                    target[(x * Channels) + c] = (byte)(((top * (256 - fy)) + (bottom * fy) + 32768) >> 16);
                }
            }
        });
        return result;
    }

    /// <summary>A colour of a pixel; white outside of the picture.</summary>
    private int At(int x, int y, int channel) => (uint)x < (uint)Width && (uint)y < (uint)Height ? Data[(((y * Width) + x) * Channels) + channel] : 255;

    /// <summary>Quarters of a turn clockwise, pixel by pixel.</summary>
    private Raster Turn(int quarters)
    {
        var result = quarters == 2 ? new Raster(Width, Height, Channels) : new Raster(Height, Width, Channels);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (tx, ty) = quarters switch { 1 => (Height - 1 - y, x), 2 => (Width - 1 - x, Height - 1 - y), _ => (y, Width - 1 - x) };
                Data.AsSpan(((y * Width) + x) * Channels, Channels).CopyTo(result.Data.AsSpan(((ty * result.Width) + tx) * Channels));
            }
        }

        return result;
    }

    /// <summary>The picture mirrored left to right (some orientations of a photo are mirrored).</summary>
    public Raster Mirror()
    {
        var result = new Raster(Width, Height, Channels);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                Data.AsSpan(((y * Width) + x) * Channels, Channels).CopyTo(result.Data.AsSpan(((y * Width) + Width - 1 - x) * Channels));
            }
        }

        return result;
    }

    /// <summary>
    /// The picture as a person sees it, by the orientation a camera or a scanner wrote into the file (1 to 8, the numbers of EXIF and TIFF; 1 is upright).
    /// </summary>
    public Raster Upright(int orientation) => orientation switch
    {
        2 => Mirror(),
        3 => Straighten(180, 0),
        4 => Mirror().Straighten(180, 0),
        5 => Mirror().Straighten(270, 0),
        6 => Straighten(90, 0),
        7 => Mirror().Straighten(90, 0),
        8 => Straighten(270, 0),
        _ => this,
    };
}

/// <summary>
/// Makes a picture smaller while it is being read, row by row: a photo of 35 megapixels needs the memory of the small picture and one row, not its own. Every pixel counts with the
/// share of its area, so thin strokes stay visible.
/// </summary>
public sealed class RasterScaler
{
    private readonly int _sourceWidth;
    private readonly int _sourceHeight;
    private readonly Raster _target;
    private readonly float[] _row;
    private readonly float[] _next;
    private readonly (int Index, float First)[] _columns;
    private readonly double _scaleY;
    private readonly bool _copy;
    private int _y;
    private int _targetY;

    /// <param name="longSide">The longest side the result may have; a smaller source keeps its size.</param>
    public RasterScaler(int sourceWidth, int sourceHeight, int longSide, int channels)
    {
        _sourceWidth = sourceWidth;
        _sourceHeight = sourceHeight;
        var scale = Math.Min(1.0, longSide / (double)Math.Max(sourceWidth, sourceHeight));
        _target = new Raster(Math.Max(1, (int)Math.Round(sourceWidth * scale)), Math.Max(1, (int)Math.Round(sourceHeight * scale)), channels);
        _copy = _target.Width == sourceWidth && _target.Height == sourceHeight;
        _scaleY = _target.Height / (double)sourceHeight;
        _row = new float[_target.Width * channels];
        _next = new float[_target.Width * channels];
        var scaleX = _target.Width / (double)sourceWidth;
        _columns = new (int, float)[sourceWidth];
        for (var x = 0; x < sourceWidth; x++)
        {
            _columns[x] = Share(x, scaleX, _target.Width);
        }
    }

    /// <summary>In which pixel of the target one of the source begins, and which part of its area is in there (the rest is in the next one).</summary>
    private static (int Index, float First) Share(int position, double scale, int size)
    {
        var from = position * scale;
        var to = (position + 1) * scale;
        var index = Math.Min(size - 1, (int)from);
        return (index, index == size - 1 ? (float)scale : (float)(Math.Min(index + 1, to) - from));
    }

    /// <summary>The next row of the source, in the channels of the result.</summary>
    public void AddRow(ReadOnlySpan<byte> row)
    {
        if (_y >= _sourceHeight)
        {
            return;
        }

        var channels = _target.Channels;
        if (_copy)
        {
            row[..(_sourceWidth * channels)].CopyTo(_target.Data.AsSpan(_y++ * _sourceWidth * channels));
            return;
        }

        var (index, first) = Share(_y, _scaleY, _target.Height);
        if (index != _targetY)
        {
            Write();
        }

        var second = (float)_scaleY - first;
        var scaleX = _target.Width / (float)_sourceWidth;
        for (var x = 0; x < _sourceWidth; x++)
        {
            var (column, share) = _columns[x];
            var rest = scaleX - share;
            for (var c = 0; c < channels; c++)
            {
                float value = row[(x * channels) + c];
                var at = (column * channels) + c;
                _row[at] += value * share * first;
                _next[at] += value * share * second;
                if (rest > 1e-6f && column + 1 < _target.Width)
                {
                    _row[at + channels] += value * rest * first;
                    _next[at + channels] += value * rest * second;
                }
            }
        }

        _y++;
    }

    private void Write()
    {
        var target = _target.Data.AsSpan(_targetY * _target.Width * _target.Channels, _row.Length);
        for (var i = 0; i < _row.Length; i++)
        {
            target[i] = (byte)Math.Clamp(_row[i] + 0.5f, 0, 255);
        }

        _next.AsSpan().CopyTo(_row);
        _next.AsSpan().Clear();
        _targetY++;
    }

    /// <summary>The finished picture. Rows that never came stay black.</summary>
    public Raster Finish()
    {
        if (!_copy && _targetY < _target.Height)
        {
            Write();
        }

        return _target;
    }
}
