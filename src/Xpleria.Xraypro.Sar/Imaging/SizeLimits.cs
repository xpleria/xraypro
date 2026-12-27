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

    // For rounding: the rays of a coarser image are calculated from those of this one.
    private const double RayReserve = 1.01;

    // A 32-bit value and a state.
    private const int PixelBytes = sizeof(float) + sizeof(byte);

    // A 64-bit sum and whether a lit interval touches the pixel.
    private const int SumBytes = sizeof(long) + sizeof(bool);

    // The first ray of a line and the one after its last, and its greatest height.
    private const int LineBytes = (2 * sizeof(int)) + sizeof(double);

    private readonly double _width;
    private readonly double _height;
    private readonly double _spacing;
    private readonly long _rows;
    private readonly long _columns;
    private readonly bool _collected;
    private readonly double? _resolution;
    private readonly bool _speckle;
    private readonly int _looks;
    private readonly bool _turned;
    private readonly double _reflection;
    private readonly int _batch;
    private readonly long _mostPixels;
    private readonly long _mostBytes;
    private readonly long _mostRays;

    /// <param name="placement">The image.</param>
    /// <param name="collected">Whether the image is returned in memory.</param>
    /// <param name="resolution">Resolution in metres; null means a fixed number of pixels.</param>
    /// <param name="speckle">Whether the image has speckle.</param>
    /// <param name="looks">Number of looks.</param>
    /// <param name="batch">Greatest number of rays in one call of the tracer.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="mostPixels">Limit for the pixels.</param>
    /// <param name="mostBytes">Limit for the memory.</param>
    /// <param name="mostRays">Limit for the rays.</param>
    public SizeLimits(
        ImagePlacement placement, bool collected, double? resolution, bool speckle, int looks, int batch, double reflection,
        long mostPixels, long mostBytes, long mostRays = long.MaxValue)
    {
        (_rows, _columns, _spacing) = (placement.Grid.Rows, placement.Grid.Columns, placement.Grid.PixelSpacingMetres);
        (_width, _height) = (_columns * _spacing, _rows * _spacing);
        _turned = placement.IsTurned;
        (_collected, _resolution, _speckle, _looks) = (collected, resolution, speckle, looks);
        _batch = batch;
        _reflection = reflection;
        _mostPixels = mostPixels;
        _mostBytes = mostBytes;
        _mostRays = mostRays;
    }

    /// <summary>Pixels of the image.</summary>
    public long Pixels => _rows * _columns;

    /// <summary>Memory that is kept for the image without its scene, with one block at a time.</summary>
    public long LeastBytes => Bytes(_rows, _columns, _spacing, 0);

    /// <summary>Refuses an image above a limit. One block at a time is enough to be accepted.</summary>
    /// <param name="scene">Memory of the scene, 0 as long as it is not loaded.</param>
    /// <param name="later">
    /// What will be added at most. It is no reason to refuse, but the pixel size that a refusal names leaves room for it.
    /// </param>
    /// <param name="rays">Rays expected, 0 if they are not known.</param>
    /// <param name="coarser">
    /// Rays that a coarser image must be calculated from, if they are more: large pixels can need more rays for each.
    /// </param>
    /// <exception cref="RequestTooLargeException">The image is too large.</exception>
    public void Check(long scene, long later = 0, long rays = 0, long coarser = 0)
    {
        coarser = Math.Max(rays, coarser);
        long pixels = _rows * _columns;
        if (pixels > _mostPixels)
        {
            throw Refused(scene, later, coarser, string.Create(
                CultureInfo.InvariantCulture, $"{pixels} pixels; MaxPixels allows {_mostPixels}"));
        }

        long whole = WholePixels(_rows, _columns, _spacing);
        if (whole > Array.MaxLength)
        {
            throw Refused(scene, later, coarser, string.Create(
                CultureInfo.InvariantCulture,
                $"{whole} pixels{(_turned ? " with the border of the filter" : "")}; an image in memory can have {Array.MaxLength}"));
        }

        long bytes = Bytes(_rows, _columns, _spacing, scene);
        if (bytes > _mostBytes)
        {
            throw Refused(scene, later, coarser, string.Create(
                CultureInfo.InvariantCulture, $"{bytes} bytes of memory; MaxMemoryBytes allows {_mostBytes}"));
        }

        if (rays > _mostRays)
        {
            throw Refused(scene, later, coarser, string.Create(
                CultureInfo.InvariantCulture, $"about {rays} rays; MaxRays allows {_mostRays}"));
        }
    }

    /// <summary>Whether the image keeps to all limits, as far as they are known without its scene.</summary>
    public bool Within(long rays) => Pixels <= _mostPixels && WholePixels(_rows, _columns, _spacing) <= Array.MaxLength
        && LeastBytes <= _mostBytes && rays <= _mostRays;

    /// <summary>A pixel size that keeps to all limits; null if there is none.</summary>
    /// <param name="scene">Memory of the scene.</param>
    /// <param name="rays">Rays expected with the size of now.</param>
    public double? Fitting(long scene, long rays)
    {
        double high = _spacing;
        while (!Fits(high))
        {
            high *= 2;
            if (high > 2 * Math.Max(_width, _height))
            {
                return null;
            }
        }

        double low = high / 2;
        for (int i = 0; i < 50; i++)
        {
            double middle = (low + high) / 2;
            (low, high) = Fits(middle) ? (low, middle) : (middle, high);
        }

        // The message shows six decimals, and that number must fit as well.
        return Math.Ceiling(high * 1e6) / 1e6;

        // Each side may get two pixels more, because both ends are rounded outwards.
        bool Fits(double spacing)
        {
            long rows = (long)Math.Ceiling(_height / spacing) + 2;
            long columns = (long)Math.Ceiling(_width / spacing) + 2;
            return rows * columns <= _mostPixels && WholePixels(rows, columns, spacing) <= Array.MaxLength
                && Bytes(rows, columns, spacing, scene) <= _mostBytes
                && rays * RayReserve * Side(_height, spacing) * Side(_width, spacing) <= _mostRays;
        }

        // How much shorter a side gets, in pixels. The filter's border and the ends keep their number of pixels.
        double Side(double metres, double spacing)
        {
            double ends = (2 * ImageFinish.Border(ResolutionPixels(_spacing))) + 8;
            return ((metres / spacing) + ends) / ((metres / _spacing) + ends);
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
        double pixels = ResolutionPixels(_spacing);
        long around = 2L * ImageFinish.Border(pixels);
        long each = LineTracer.GreatestBytes(_batch) + BlockBytes(RadarColumns(_rows + around, _columns + around))
            + ImageFinish.ThreadBytes(_columns, pixels, _speckle, _looks);
        int more = (int)Math.Min(most - 1, left / each);
        return (1 + more, left - (more * each));
    }

    /// <summary>
    /// Memory that is left beside a scene with one block at a time. It does not depend on the number of threads.
    /// </summary>
    public long Left(long scene) => Math.Max(0, _mostBytes - Bytes(_rows, _columns, _spacing, scene));

    private static long BlockBytes(long radarColumns) => BlockRenderer.UsualRows * radarColumns * SumBytes;

    // A line of the radar's grid around a turned picture is at most as long as the picture's diagonal.
    private long RadarColumns(long rows, long columns) =>
        _turned ? (long)Math.Sqrt(((double)rows * rows) + ((double)columns * columns)) + 6 : columns;

    // An image coarser than its resolution would be refused, so a coarser pixel makes the resolution coarser as well.
    private double ResolutionPixels(double spacing) => _resolution switch
    {
        null => ImageFinish.UsualResolution,
        0 => 0,
        double metres => Math.Max(1, metres / spacing),
    };

    // Pixels of the greatest picture that is held as a whole, in one array. The filter needs a wider picture than the
    // image; a turned one is made as a whole first, and an image in memory then takes its place.
    private long WholePixels(long rows, long columns, double spacing)
    {
        long around = 2L * ImageFinish.Border(ResolutionPixels(spacing));
        return _turned ? (rows + around) * (columns + around) : _collected ? rows * columns : 0;
    }

    // With one block at a time.
    private long Bytes(long rows, long columns, double spacing, long scene)
    {
        double pixels = ResolutionPixels(spacing);
        long around = 2L * ImageFinish.Border(pixels);
        long radarColumns = RadarColumns(rows + around, columns + around);
        double reflected = Math.Ceiling(_reflection / 2 / spacing);
        long held = BlockRenderer.Held(reflected);

        // Its rows are at most as many as a line of the radar's grid can be long.
        double lines = ImageFrame.Density * ((_turned ? radarColumns : rows + around) + (2 * reflected));
        long delivered = BlockRenderer.UsualRows * columns * PixelBytes;
        long turning = _turned ? (BlockRenderer.UsualRows + 1) * radarColumns * PixelBytes : 0;
        return scene + (WholePixels(rows, columns, spacing) * PixelBytes) + (long)(lines * LineBytes) + delivered + turning
            + ImageFinish.HeldBytes(columns, pixels, _speckle, _looks) + ImageFinish.ThreadBytes(columns, pixels, _speckle, _looks)
            + ((1 + MoreBlocks + held) * BlockBytes(radarColumns)) + LineTracer.GreatestBytes(_batch);
    }

    // Names a pixel size that keeps to all limits, so that nobody is refused again with it. A coarser image never
    // needs a larger scene.
    private RequestTooLargeException Refused(long scene, long later, long rays, string reason)
    {
        // The greatest size may be more than is needed, so it alone does not rule out every pixel size.
        if ((Fitting(scene + later, rays) ?? Fitting(scene, rays)) is not double fitting)
        {
            return new RequestTooLargeException(reason + "; no pixel size is large enough.");
        }

        string coarser = _resolution > 0 && fitting > _resolution ? ", with a resolution no finer than that" : "";
        return new RequestTooLargeException(string.Create(
            CultureInfo.InvariantCulture, $"{reason}; pixels of {fitting:0.######} m or more fit{coarser}."))
        {
            FittingPixelSpacingMetres = fitting,
        };
    }
}
