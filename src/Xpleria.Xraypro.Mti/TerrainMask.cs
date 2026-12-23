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

    // The grid's heights count from the flat plane of the frame. Level ground at sea level lies below that
    // plane by about the square of the distance over twice the Earth's radius, which differs between east and
    // north: both are taken from the frame itself.
    private const double Probe = 100_000;
    private readonly double _eastBend;
    private readonly double _northBend;

    public TerrainMask(TerrainResult terrain)
    {
        _frame = terrain.Frame;
        _layout = terrain.Terrain.Layout;
        _heights = terrain.Terrain.Heights;
        double plane = _frame.Origin.HeightMetres;
        _eastBend = (_frame.ToGeographic(new LocalPoint(Probe, 0, 0)).HeightMetres - plane) / (Probe * Probe);
        _northBend = (_frame.ToGeographic(new LocalPoint(0, Probe, 0)).HeightMetres - plane) / (Probe * Probe);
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
        if (Ground(toEast, toNorth) > top)
        {
            return false;
        }

        // Closer to the target than one spacing the grid cannot tell ground in front of it from ground under it.
        int steps = (int)Math.Ceiling(length / _layout.SpacingMetres);
        for (int i = 1; i < steps && length - (i * _layout.SpacingMetres) >= _layout.SpacingMetres; i++)
        {
            double share = i * _layout.SpacingMetres / length;
            double along = share * distance;
            double line = radar.HeightMetres + (share * (top - radar.HeightMetres))
                - (along * (distance - along) / (2 * EffectiveRadius));
            if (Ground(east + (share * (toEast - east)), north + (share * (toNorth - north))) > line)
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

    // The height above sea level between the four corners around a place; NaN, which hides nothing, where there is
    // none.
    private double Ground(double east, double north)
    {
        double height = Height(east, north);
        HasGaps |= double.IsNaN(height);
        return height;
    }

    private double Height(double east, double north)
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

        return height + _frame.Origin.HeightMetres + (_eastBend * east * east) + (_northBend * north * north);
    }
}
