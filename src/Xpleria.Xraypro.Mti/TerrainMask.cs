using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Mti;

// Whether the terrain lets the radar see a target. Heights are compared above sea level, over an Earth of 4/3
// of its radius for refraction, along a straight line in the plane of the terrain's frame.
internal sealed class TerrainMask
{
    private const double EffectiveRadius = 6_371_000 * 4.0 / 3;

    private readonly LocalFrame _frame;
    private readonly TerrainLayout _layout;
    private readonly ReadOnlyMemory<float> _heights;

    public TerrainMask(TerrainResult terrain)
    {
        _frame = terrain.Frame;
        _layout = terrain.Terrain.Layout;
        _heights = terrain.Terrain.Heights;
    }

    // Set when a line of sight crossed a place without a height, or a target of the sector stands on one.
    public bool HasGaps { get; set; }

    public bool Sees(GeoPosition radar, GeoPosition target, double targetHeightMetres)
    {
        (double east, double north) = Place(radar);
        (double toEast, double toNorth) = Place(target);
        double length = Math.Sqrt(((toEast - east) * (toEast - east)) + ((toNorth - north) * (toNorth - north)));
        double distance = Geodesy.Between(radar.Point, target.Point).DistanceMetres;

        // The line ends at the top of the target; a target whose top is under the ground is hidden.
        double top = target.HeightMetres + targetHeightMetres;
        double under = Height(toEast, toNorth);
        HasGaps |= double.IsNaN(under);
        if (under > top)
        {
            return false;
        }

        var levels = new LineLevels(_frame, east, north, toEast, toNorth);

        // Closer to the target than one spacing the grid cannot tell ground in front of it from ground under it.
        int steps = (int)Math.Ceiling(length / _layout.SpacingMetres);
        for (int i = 1; i < steps && length - (i * _layout.SpacingMetres) >= _layout.SpacingMetres; i++)
        {
            double share = i * _layout.SpacingMetres / length;
            double along = share * distance;
            double line = radar.HeightMetres + (share * (top - radar.HeightMetres))
                - (along * (distance - along) / (2 * EffectiveRadius));
            double ground = levels.AboveSea(share, Up(east + (share * (toEast - east)), north + (share * (toNorth - north))));
            HasGaps |= double.IsNaN(ground);
            if (ground > line)
            {
                return false;
            }
        }

        return true;
    }

    // The height of the ground above sea level at a place; NaN where the grid has none. It records no gap: the
    // place may be outside the sector, where the grid need not reach.
    public double HeightAt(GeoPosition place)
    {
        (double east, double north) = Place(place);
        return Height(east, north);
    }

    private (double East, double North) Place(GeoPosition position)
    {
        LocalPoint point = _frame.ToLocal(
            new GeoPosition(position.LatitudeDegrees, position.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        return (point.EastMetres, point.NorthMetres);
    }

    private double Height(double east, double north)
    {
        double up = Up(east, north);
        return double.IsNaN(up) ? up : _frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;
    }

    // The height of the grid, up from the plane of its frame, between the four corners around a place; NaN, which
    // hides nothing, where there is none.
    private double Up(double east, double north)
    {
        double x = (east - _layout.WestMetres) / _layout.SpacingMetres;
        double y = (north - _layout.SouthMetres) / _layout.SpacingMetres;
        double height = double.NaN;
        if (x >= 0 && y >= 0 && x <= _layout.Columns - 1 && y <= _layout.Rows - 1)
        {
            int column = Math.Min((int)x, _layout.Columns - 2), row = Math.Min((int)y, _layout.Rows - 2);
            ReadOnlySpan<float> heights = _heights.Span;
            int at = (row * _layout.Columns) + column;
            double across = x - column, up = y - row;
            double south = heights[at] + (across * (heights[at + 1] - heights[at]));
            double above = heights[at + _layout.Columns]
                + (across * (heights[at + _layout.Columns + 1] - heights[at + _layout.Columns]));
            height = south + (up * (above - south));
        }

        return height;
    }

    /// <summary>
    /// Heights above sea level along a straight line in the plane of a frame, for ground of any height. The frame gives
    /// them at five places and a curve of the fourth degree between: asking it at every step takes many times as long.
    /// </summary>
    internal readonly struct LineLevels
    {
        // Two heights that enclose most ground. Between them the height above sea level grows evenly with the height
        // above the plane.
        private const double Rise = 4_000;

        private readonly Curve _plane;
        private readonly Curve _growth;

        public LineLevels(LocalFrame frame, double east, double north, double toEast, double toNorth)
        {
            Span<double> plane = stackalloc double[5], growth = stackalloc double[5];
            for (int i = 0; i < 5; i++)
            {
                (double x, double y) = (east + (i / 4.0 * (toEast - east)), north + (i / 4.0 * (toNorth - north)));
                double Above(double up) => frame.ToGeographic(new LocalPoint(x, y, up)).HeightMetres;
                double sea = -Above(0), low = Above(sea);
                growth[i] = (Above(sea + Rise) - low) / Rise;
                plane[i] = low - (growth[i] * sea);
            }

            (_plane, _growth) = (new Curve(plane), new Curve(growth));
        }

        /// <summary>The height above sea level of a point at a share of the line and a height above the plane.</summary>
        public double AboveSea(double share, double up) => _plane.At(4 * share) + (_growth.At(4 * share) * up);

        // Newton's form through values at 0, 1, 2, 3 and 4.
        private readonly struct Curve(ReadOnlySpan<double> f)
        {
            private readonly double _a = f[0];
            private readonly double _b = f[1] - f[0];
            private readonly double _c = (f[2] - (2 * f[1]) + f[0]) / 2;
            private readonly double _d = (f[3] - (3 * f[2]) + (3 * f[1]) - f[0]) / 6;
            private readonly double _e = (f[4] - (4 * f[3]) + (6 * f[2]) - (4 * f[1]) + f[0]) / 24;

            public double At(double x) => _a + (x * (_b + ((x - 1) * (_c + ((x - 2) * (_d + ((x - 3) * _e)))))));
        }
    }
}
