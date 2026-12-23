using System.Collections.Concurrent;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// The way from the frame to a source's X, Y and height, exact at fixed nodes and linear between
/// them (page 35). A grid whose corners lie more than
/// half a block apart converts every place exactly. Nodes count from the frame's origin, so a place gets the same answer whatever
/// area is built. A block of nodes that misses the exact way by too much is not used.
/// </summary>
internal sealed class NodeGrid(LocalFrame frame, SourcePlane plane, double spacingMetres = 0)
{
    internal const double GroundMetres = 64;
    internal const double LevelMetres = 1000;

    // Below the 0.5 mm of page 35: the error at the middle of a block, in height plus sideways,
    // which is what a slope of 45 degrees turns into height.
    private const double ToleranceMetres = 0.45e-3;

    // By band, the blocks between two rows of nodes, so that a band can be let go as a whole.
    private readonly ConcurrentDictionary<long, ConcurrentDictionary<(long East, long Level), Block>> _bands = new();
    private long _held;
    private long _most;

    // A block costs nine conversions and a corner three, so with fewer than about four corners in a block the
    // nodes cost more than they save.
    private readonly bool _exact = spacingMetres > GroundMetres / 2;

    /// <summary>How many blocks are held now.</summary>
    internal long Held => Interlocked.Read(ref _held);

    /// <summary>The most blocks that were held at once.</summary>
    internal long Most => Interlocked.Read(ref _most);

    /// <summary>The band of blocks in which a place lies.</summary>
    internal static long BandOf(double north) => (long)Math.Floor(north / GroundMetres);

    /// <summary>Lets the blocks of a band go. One that is asked for again is made again, with the same values.</summary>
    internal void Release(long band)
    {
        if (_bands.TryRemove(band, out var blocks))
        {
            Interlocked.Add(ref _held, -blocks.Count);
        }
    }

    /// <summary>The way for places above one point of the frame's plane. One per thread.</summary>
    internal Column Above(double east, double north, ref Block? last) => new(this, east, north, ref last);

    /// <summary>The source's X and Y and the height, converted exactly.</summary>
    internal (double X, double Y, double Height) Exact(double east, double north, double up)
    {
        GeoPosition place = frame.ToGeographic(new LocalPoint(east, north, up));
        (double x, double y) = plane.ToSource(place.Point);
        return (x, y, place.HeightMetres);
    }

    private Block Find(long east, long north, long level, Block? last) =>
        last is not null && last.East == east && last.North == north && last.Level == level
            ? last
            : FindInBand(east, north, level);

    private Block FindInBand(long east, long north, long level)
    {
        ConcurrentDictionary<(long, long), Block> band = _bands.GetOrAdd(north, static _ => new());
        if (band.TryGetValue((east, level), out Block? known))
        {
            return known;
        }

        Block made = Make((east, north, level));
        if (!band.TryAdd((east, level), made))
        {
            return band[(east, level)];
        }

        long held = Interlocked.Increment(ref _held), most;
        while (held > (most = Interlocked.Read(ref _most)) && Interlocked.CompareExchange(ref _most, held, most) != most)
        {
        }

        return made;
    }

    private Block Make((long East, long North, long Level) key)
    {
        var x = new double[8];
        var y = new double[8];
        var height = new double[8];
        for (int i = 0; i < 8; i++)
        {
            (x[i], y[i], height[i]) = Exact(
                (key.East + (i & 1)) * GroundMetres,
                (key.North + ((i >> 1) & 1)) * GroundMetres,
                (key.Level + (i >> 2)) * LevelMetres);
            x[i] = plane.Near(x[i], x[0]);
        }

        (double cx, double cy, double ch) = Exact(
            (key.East + 0.5) * GroundMetres, (key.North + 0.5) * GroundMetres, (key.Level + 0.5) * LevelMetres);
        (double mx, double my) = plane.MetresPerUnit(cy);
        double dx = (x.Average() - plane.Near(cx, x[0])) * mx, dy = (y.Average() - cy) * my;
        double miss = Math.Abs(height.Average() - ch) + Math.Sqrt((dx * dx) + (dy * dy));
        return new Block(key.East, key.North, key.Level, x, y, height, miss <= ToleranceMetres);
    }

    /// <summary>Eight exact nodes; bit 0 of an index is east, bit 1 north, bit 2 up.</summary>
    internal sealed record Block(
        long East, long North, long Level, double[] X, double[] Y, double[] Height, bool Usable);

    internal struct Column
    {
        private readonly NodeGrid _grid;
        private readonly double _east;
        private readonly double _north;
        private readonly long _blockEast;
        private readonly long _blockNorth;
        private readonly double _alongEast;
        private readonly double _alongNorth;
        private Block? _block;

        internal Column(NodeGrid grid, double east, double north, ref Block? last)
        {
            _grid = grid;
            _east = east;
            _north = north;
            double e = east / GroundMetres, n = north / GroundMetres;
            double be = Math.Floor(e), bn = Math.Floor(n);
            (_blockEast, _blockNorth, _alongEast, _alongNorth) = ((long)be, (long)bn, e - be, n - bn);

            if (grid._exact)
            {
                return;
            }

            // Most heights lie in the lowest level above the frame's plane.
            _block = last = grid.Find(_blockEast, _blockNorth, 0, last);
        }

        /// <summary>X, Y and height of the place this far up.</summary>
        internal (double X, double Y, double Height) At(double up)
        {
            if (_grid._exact)
            {
                return _grid.Exact(_east, _north, up);
            }

            double u = up / LevelMetres;
            double level = Math.Floor(u);
            _block = _grid.Find(_blockEast, _blockNorth, (long)level, _block);
            if (!_block.Usable)
            {
                return _grid.Exact(_east, _north, up);
            }

            double along = u - level;
            return (Value(_block.X, along), Value(_block.Y, along), Value(_block.Height, along));
        }

        private readonly double Value(double[] nodes, double alongUp)
        {
            double south = nodes[0] + ((nodes[1] - nodes[0]) * _alongEast);
            double north = nodes[2] + ((nodes[3] - nodes[2]) * _alongEast);
            double low = south + ((north - south) * _alongNorth);
            south = nodes[4] + ((nodes[5] - nodes[4]) * _alongEast);
            north = nodes[6] + ((nodes[7] - nodes[6]) * _alongEast);
            return low + ((south + ((north - south) * _alongNorth) - low) * alongUp);
        }
    }
}
