using System.Collections.Concurrent;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// The way from the frame to a source's X, Y and height, exact at fixed nodes and linear between
/// them (page 35). Nodes count from the frame's origin, so a place gets the same answer whatever
/// area is built. A block of nodes that misses the exact way by too much is not used.
/// </summary>
internal sealed class NodeGrid(LocalFrame frame, SourcePlane plane, double spacingMetres = 0)
{
    internal const double GroundMetres = 64;
    internal const double LevelMetres = 1000;

    // Below the 0.5 mm of page 35: the error at the middle of a block, in height plus sideways,
    // which is what a slope of 45 degrees turns into height.
    private const double ToleranceMetres = 0.45e-3;

    private readonly ConcurrentDictionary<(long East, long North, long Level), Block> _blocks = new();

    // Corners this far apart lie in a block each: keeping the blocks would fill the dictionary with entries
    // that nobody asks for again. The caller's block is then filled anew instead.
    private readonly bool _shared = spacingMetres < GroundMetres;

    /// <summary>
    /// The way for places above one point of the frame's plane. One per thread. The last block belongs to
    /// this grid and to one column at a time.
    /// </summary>
    internal Column Above(double east, double north, ref Block? last) => new(this, east, north, ref last);

    /// <summary>The source's X and Y and the height, converted exactly.</summary>
    internal (double X, double Y, double Height) Exact(double east, double north, double up)
    {
        GeoPosition place = frame.ToGeographic(new LocalPoint(east, north, up));
        (double x, double y) = plane.ToSource(place.Point);
        return (x, y, place.HeightMetres);
    }

    private Block Find(long east, long north, long level, Block? last)
    {
        if (last is not null && last.East == east && last.North == north && last.Level == level)
        {
            return last;
        }

        return _shared
            ? _blocks.GetOrAdd((east, north, level), static (key, grid) => grid.Make(key, new Block()), this)
            : Make((east, north, level), last ?? new Block());
    }

    private Block Make((long East, long North, long Level) key, Block block)
    {
        double[] x = block.X, y = block.Y, height = block.Height;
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
        (block.East, block.North, block.Level, block.Usable) = (key.East, key.North, key.Level, miss <= ToleranceMetres);
        return block;
    }

    /// <summary>Eight exact nodes; bit 0 of an index is east, bit 1 north, bit 2 up.</summary>
    internal sealed class Block
    {
        public long East, North, Level;
        public bool Usable;

        public double[] X { get; } = new double[8];

        public double[] Y { get; } = new double[8];

        public double[] Height { get; } = new double[8];
    }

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

            // Most heights lie in the lowest level above the frame's plane.
            _block = last = grid.Find(_blockEast, _blockNorth, 0, last);
        }

        /// <summary>X, Y and height of the place this far up.</summary>
        internal (double X, double Y, double Height) At(double up)
        {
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
