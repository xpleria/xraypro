using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Ppi;

/// <summary>
/// The walk along one line of sight: outward over terrain and objects, with the steepest angle seen so far.
/// </summary>
/// <remarks>
/// A piece of surface shows as much area to the beam as the elevation angle it fills, times its distance from the
/// radar. So the walk only adds up by how much the steepest angle grows. That sum does not depend on the steps, and
/// the angle between beam and surface is part of it, also on a slope that falls sideways.
/// </remarks>
internal sealed class SightWalk
{
    // For refraction the Earth's radius counts 4/3: level ground falls away from the beam by d^2 / 2R * 3/4. The
    // frame's heights hold the whole fall, so a quarter is given back.
    private const double GivenBack = 1 / (8 * 6_371_000.0);

    private readonly TerrainLayout _layout;
    private readonly ReadOnlyMemory<float> _heights;
    private readonly SurfaceMap _surface;
    private readonly double[] _strength;
    private readonly double _radar;
    private readonly double _step;
    private readonly double _lowest;
    private readonly double _highest;
    private readonly double _start;
    private readonly double _length;
    private readonly double _clearance;

    /// <summary>Prepares the walks of one scan. The radar is above the origin of the scene's frame.</summary>
    public SightWalk(
        TerrainGrid terrain, SurfaceMap surface, double[] strength, double radarUp, double step, Sector sector, double length)
    {
        _layout = terrain.Layout;
        _heights = terrain.Heights;
        _surface = surface;
        _strength = strength;
        _radar = radarUp;
        _step = step;
        _lowest = (sector.CentreElevationDegrees - (sector.ElevationOpeningDegrees / 2)) * Math.PI / 180;
        _highest = (sector.CentreElevationDegrees + (sector.ElevationOpeningDegrees / 2)) * Math.PI / 180;
        _start = sector.MinimumRangeMetres;
        _length = length;
        (double ground, _) = Ground(0, 0);
        Below = double.IsNaN(ground) ? double.NaN : surface.At(0, 0).Height(ground);
        _clearance = double.IsNaN(Below) ? 1 : Math.Max(1, radarUp - Below);
    }

    /// <summary>The highest place straight below the radar; NaN if it is not known.</summary>
    public double Below { get; }

    /// <summary>
    /// Walks out over the ground and adds what it finds within a slant range to the blocks. The ground below a high
    /// radar can lie beyond that range while something tall farther out lies within it, so the way over the ground
    /// ends the walk, and each echo is cut by its own range.
    /// </summary>
    /// <param name="azimuth">Direction, radians from north.</param>
    /// <param name="farthest">Slant range at which the echoes end; nothing within it is farther away over the ground.</param>
    /// <param name="region">Distance in the frame's plane at which the region ends.</param>
    /// <param name="sums">The blocks.</param>
    public void Walk(double azimuth, double farthest, double region, BlockSums sums)
    {
        (double sin, double cos) = Trigonometry.SinCos(azimuth);
        double steepest = double.NegativeInfinity, angle = -Math.PI / 2;
        double distance = 0, reached = 0, level = double.IsNaN(Below) ? 0 : Below;
        (double ground, bool inside) = Ground(0, 0);
        SurfaceMap.Spot spot = _surface.At(0, 0);
        while (distance < farthest)
        {
            // Short steps close to the radar, where the angle changes fast.
            double next = distance + Math.Min(_step, 0.05 * (distance + _clearance));
            if (distance < region && next > region)
            {
                next = region;
            }

            double east = next * sin, north = next * cos;
            (double nextGround, bool nextInside) = Ground(east, north);
            SurfaceMap.Spot nextSpot = _surface.At(east, north);
            if (!double.IsNaN(nextGround))
            {
                level = nextGround;
            }

            double range = Range(next, level);
            if (range > reached)
            {
                double to = Math.Min(range, farthest);
                if (next > region || !inside || !nextInside)
                {
                    Weigh(sums.Outside, reached, to);
                }
                else if (double.IsNaN(ground) || double.IsNaN(nextGround))
                {
                    Weigh(sums.Unseen, reached, to);
                }

                reached = range;
            }

            if (next <= region && !double.IsNaN(ground) && !double.IsNaN(nextGround))
            {
                // What stands on the two places changes half way between them.
                double middle = (distance + next) / 2, between = (ground + nextGround) / 2;
                double near = spot.Height(between), far = nextSpot.Height(between);
                Face(distance, spot.Height(ground), middle, near, spot.Upper, true);
                if (far > near)
                {
                    Face(middle, near, middle, far, nextSpot.Side, true);
                }

                Face(middle, far, next, nextSpot.Height(nextGround), nextSpot.Upper, true);

                // A deck is seen, but what lies behind it is seen below it.
                if (spot.Deck is not null && nextSpot.Deck is SurfaceClass deck)
                {
                    Face(distance, spot.DeckUp, next, nextSpot.DeckUp, deck, false);
                }
            }

            (distance, ground, inside, spot) = (next, nextGround, nextInside, nextSpot);
        }

        // The part of a surface between two places that rises above everything before it.
        void Face(double from, double low, double to, double high, SurfaceClass material, bool hides)
        {
            double rise = (high + (GivenBack * to * to) - _radar) / to;
            if (!(rise > steepest))
            {
                return;
            }

            double end = Math.Atan(rise), begin = Angle(from, low);
            double seen = Math.Max(begin, angle);
            if (hides)
            {
                (steepest, angle) = (rise, end);
            }

            double bottom = Math.Max(seen, _lowest), top = Math.Min(end, _highest);
            if (!(top > bottom))
            {
                return;
            }

            double first = Range(from, low), span = Range(to, high) - first;
            double whole = end - begin;
            double a = (bottom - begin) / whole, b = (top - begin) / whole;
            double at = from + ((a + b) / 2 * (to - from));
            Spread(
                sums.Echo, first + (a * span), first + (b * span), farthest, _strength[(int)material] * at * (top - bottom));
        }
    }

    // Without refraction: the few metres it adds to the way do not matter.
    private double Range(double distance, double up) =>
        Math.Sqrt((distance * distance) + ((up - _radar) * (up - _radar)));

    private double Angle(double distance, double up) =>
        Math.Atan2(up + (GivenBack * distance * distance) - _radar, distance);

    // Shares an amount evenly over a stretch of range. The last step of a walk reaches beyond its end: that part is
    // left out, because the area of the last block ends there too.
    private void Spread(double[] blocks, double from, double to, double limit, double amount)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from >= limit)
        {
            return;
        }

        if (to > limit)
        {
            amount *= (limit - from) / (to - from);
            to = limit;
        }

        double first = Math.Floor((from - _start) / _length), last = Math.Floor((to - _start) / _length);
        if (first == last)
        {
            if (first >= 0 && first < blocks.Length)
            {
                blocks[(int)first] += amount;
            }

            return;
        }

        for (int i = (int)Math.Max(first, 0); i <= Math.Min(last, blocks.Length - 1); i++)
        {
            double begin = _start + (i * _length);
            double part = Math.Min(to, begin + _length) - Math.Max(from, begin);
            blocks[i] += amount * Math.Max(part, 0) / (to - from);
        }
    }

    /// <summary>Adds the area of a stretch of range to the blocks, as half the difference of the squares.</summary>
    public void Weigh(double[] blocks, double from, double to)
    {
        for (int i = (int)Math.Clamp(Math.Floor((from - _start) / _length), 0, blocks.Length); i < blocks.Length; i++)
        {
            double begin = _start + (i * _length);
            if (begin >= to)
            {
                break;
            }

            double low = Math.Max(from, begin), high = Math.Min(to, begin + _length);
            blocks[i] += high > low ? ((high - low) * (high + low)) / 2 : 0;
        }
    }

    // The height of the ground, up in the frame, between the four corners around a place; NaN without data.
    private (double Up, bool Inside) Ground(double east, double north)
    {
        double x = (east - _layout.WestMetres) / _layout.SpacingMetres;
        double y = (north - _layout.SouthMetres) / _layout.SpacingMetres;
        if (!(x >= 0 && y >= 0 && x <= _layout.Columns - 1 && y <= _layout.Rows - 1))
        {
            return (double.NaN, false);
        }

        int column = Math.Min((int)x, _layout.Columns - 2), row = Math.Min((int)y, _layout.Rows - 2);
        ReadOnlySpan<float> heights = _heights.Span;
        int at = (row * _layout.Columns) + column;
        double across = x - column, up = y - row;
        double south = heights[at] + (across * ((double)heights[at + 1] - heights[at]));
        double above = heights[at + _layout.Columns]
            + (across * ((double)heights[at + _layout.Columns + 1] - heights[at + _layout.Columns]));
        return (south + (up * (above - south)), true);
    }

    /// <summary>The sums of one spoke, over its walks.</summary>
    internal sealed class BlockSums(int blocks)
    {
        /// <summary>Strength x distance x angle.</summary>
        public double[] Echo { get; } = new double[blocks];

        /// <summary>Area outside the region or the terrain.</summary>
        public double[] Outside { get; } = new double[blocks];

        /// <summary>Area where the terrain has no height.</summary>
        public double[] Unseen { get; } = new double[blocks];
    }
}
