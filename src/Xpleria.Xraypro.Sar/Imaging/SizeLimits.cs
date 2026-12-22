using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// The limits for the size of one image. Memory is counted for what is kept while the rays are traced; what building
/// the search structures needs for a moment is not part of it.
/// </summary>
internal sealed class SizeLimits
{
    // Blocks beside those being traced: two that wait and one that is handed over.
    private const int MoreBlocks = 3;

    // A 32-bit value and a state.
    private const int PixelBytes = sizeof(float) + sizeof(byte);

    // A 64-bit sum and whether a lit interval touches the pixel.
    private const int SumBytes = sizeof(long) + sizeof(bool);

    private readonly double _width;
    private readonly double _height;
    private readonly double _spacing;
    private readonly long _rows;
    private readonly long _columns;
    private readonly int _copies;
    private readonly bool _turned;
    private readonly double _reflection;
    private readonly int _batch;
    private readonly long _mostPixels;
    private readonly long _mostBytes;

    /// <param name="placement">The image.</param>
    /// <param name="collected">Whether the image is returned in memory.</param>
    /// <param name="batch">Greatest number of rays in one call of the tracer.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="mostPixels">Limit for the pixels.</param>
    /// <param name="mostBytes">Limit for the memory.</param>
    public SizeLimits(ImagePlacement placement, bool collected, int batch, double reflection, long mostPixels, long mostBytes)
    {
        (_rows, _columns, _spacing) = (placement.Grid.Rows, placement.Grid.Columns, placement.Grid.PixelSpacingMetres);
        (_width, _height) = (_columns * _spacing, _rows * _spacing);
        _turned = placement.IsTurned;

        // A turned picture is made as a whole and then copied into the result.
        _copies = (_turned ? 1 : 0) + (collected ? 1 : 0);
        _batch = batch;
        _reflection = reflection;
        _mostPixels = mostPixels;
        _mostBytes = mostBytes;
    }

    private long MostPixels => _copies > 0 ? Math.Min(_mostPixels, Array.MaxLength) : _mostPixels;

    /// <summary>Refuses an image above a limit. One block at a time is enough to be accepted.</summary>
    /// <param name="scene">Memory of the scene, 0 as long as it is not loaded.</param>
    /// <exception cref="RequestTooLargeException">The image is too large.</exception>
    public void Check(long scene)
    {
        long pixels = _rows * _columns;
        if (pixels > MostPixels)
        {
            throw Refused(scene, MostPixels < _mostPixels
                ? string.Create(CultureInfo.InvariantCulture, $"{pixels} pixels; an image in memory can have {MostPixels}")
                : string.Create(CultureInfo.InvariantCulture, $"{pixels} pixels; MaxPixels allows {MostPixels}"));
        }

        long bytes = Bytes(_rows, _columns, _spacing, scene);
        if (bytes > _mostBytes)
        {
            throw Refused(scene, string.Create(
                CultureInfo.InvariantCulture, $"{bytes} bytes of memory; MaxMemoryBytes allows {_mostBytes}"));
        }
    }

    /// <summary>
    /// How many blocks may be traced at the same time, and the memory that is left then. The result of an image does
    /// not depend on that number, so fewer blocks are better than a refusal.
    /// </summary>
    /// <param name="scene">Memory of the scene, for which <see cref="Check"/> has passed.</param>
    /// <param name="most">Number wished for.</param>
    public (int Threads, long BytesLeft) Share(long scene, int most)
    {
        long left = _mostBytes - Bytes(_rows, _columns, _spacing, scene);
        long each = LineTracer.GreatestBytes(_batch) + BlockBytes(RadarColumns(_rows, _columns));
        int more = (int)Math.Min(most - 1, left / each);
        return (1 + more, left - (more * each));
    }

    private static long BlockBytes(long radarColumns) => BlockRenderer.UsualRows * radarColumns * SumBytes;

    // A line of the radar's grid around a turned picture is at most as long as the picture's diagonal.
    private long RadarColumns(long rows, long columns) =>
        _turned ? (long)Math.Sqrt(((double)rows * rows) + ((double)columns * columns)) + 6 : columns;

    // With one block at a time.
    private long Bytes(long rows, long columns, double spacing, long scene)
    {
        long radarColumns = RadarColumns(rows, columns);
        long held = BlockRenderer.Held(Math.Ceiling(_reflection / 2 / spacing));
        long delivered = BlockRenderer.UsualRows * columns * PixelBytes;
        long turning = _turned ? (BlockRenderer.UsualRows + 1) * radarColumns * PixelBytes : 0;
        return scene + (_copies * rows * columns * PixelBytes) + delivered + turning
            + ((1 + MoreBlocks + held) * BlockBytes(radarColumns)) + LineTracer.GreatestBytes(_batch);
    }

    // Names a pixel size that keeps to both limits, so that nobody is refused again with it. A coarser image never
    // needs a larger scene.
    private RequestTooLargeException Refused(long scene, string reason)
    {
        double high = _spacing;
        while (!Fits(high))
        {
            high *= 2;
            if (high > 2 * Math.Max(_width, _height))
            {
                return new RequestTooLargeException(reason + "; no pixel size is large enough.");
            }
        }

        double low = high / 2;
        for (int i = 0; i < 50; i++)
        {
            double middle = (low + high) / 2;
            (low, high) = Fits(middle) ? (low, middle) : (middle, high);
        }

        // The message shows six decimals, and that number must fit as well.
        double fitting = Math.Ceiling(high * 1e6) / 1e6;
        return new RequestTooLargeException(string.Create(
            CultureInfo.InvariantCulture, $"{reason}; pixels of {fitting:0.######} m or more fit."))
        {
            FittingPixelSpacingMetres = fitting,
        };

        // Each side may get two pixels more, because both ends are rounded outwards.
        bool Fits(double spacing)
        {
            long rows = (long)Math.Ceiling(_height / spacing) + 2;
            long columns = (long)Math.Ceiling(_width / spacing) + 2;
            return rows * columns <= MostPixels && Bytes(rows, columns, spacing, scene) <= _mostBytes;
        }
    }
}
