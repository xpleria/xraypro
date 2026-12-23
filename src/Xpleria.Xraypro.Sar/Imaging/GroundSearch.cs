using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Finds the place on the ground that lies in a direction at a distance from the radar.</summary>
internal sealed class GroundSearch
{
    private const double GoodEnough = 0.01;
    private const double SmallestStep = 0.001;
    private const double GreatestError = 0.1;

    private readonly LocalFrame _frame;
    private readonly TerrainLayout _layout;
    private readonly ReadOnlyMemory<float> _heights;
    private readonly GeoPosition _radar;
    private readonly LocalPoint _radarPoint;
    private readonly double _azimuth;
    private readonly double _range;

    private GroundSearch(TerrainResult terrain, GeoPosition radar, double azimuth, double range)
    {
        _frame = terrain.Frame;
        _layout = terrain.Terrain.Layout;
        _heights = terrain.Terrain.Heights;
        _radar = radar;
        _radarPoint = _frame.ToLocal(radar);
        _azimuth = azimuth;
        _range = range;
    }

    /// <summary>A place on the ground.</summary>
    /// <param name="Point">The place.</param>
    /// <param name="HeightMetres">Height of the ground there, above mean sea level.</param>
    /// <param name="Solutions">How many places have the distance; this one is the nearest on the ground.</param>
    public readonly record struct Result(GeoPoint Point, double HeightMetres, int Solutions)
    {
        /// <summary>What has to be said if there are several.</summary>
        public Notice? Ambiguity => Solutions < 2 ? null : new Notice(
            "sar.range-ambiguous",
            string.Create(CultureInfo.InvariantCulture, $"{Solutions} places are at this distance from the radar; the image shows the nearest."));
    }

    /// <summary>Searches along a direction.</summary>
    /// <param name="terrain">The ground.</param>
    /// <param name="radar">The radar.</param>
    /// <param name="azimuthDegrees">Direction at the radar from true north.</param>
    /// <param name="slantRange">Distance from the radar.</param>
    /// <exception cref="InvalidRequestException">No ground with data has this distance.</exception>
    public static Result Find(TerrainResult terrain, GeoPosition radar, double azimuthDegrees, double slantRange) =>
        new GroundSearch(terrain, radar, azimuthDegrees, slantRange).Find();

    /// <summary>Height of the ground at a place above mean sea level; NaN without data.</summary>
    public static double HeightAt(TerrainResult terrain, GeoPoint place)
    {
        (GeoPosition ground, LocalPoint point) = new GroundSearch(
            terrain, new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel), 0, 0).Ground(place);
        return double.IsNaN(point.UpMetres) ? double.NaN : ground.HeightMetres;
    }

    /// <summary>
    /// Distance on the ground at which level ground of a height has the slant range; 0 if all of it is farther away.
    /// </summary>
    public static double OnLevel(GeoPosition radar, double azimuth, double range, double height)
    {
        double radius = Geodesy.RadiusOfCurvatureMetres(radar.Point, azimuth);
        double above = radar.HeightMetres - height;
        double squared = ((range * range) - (above * above)) / (4 * (radius + radar.HeightMetres) * (radius + height));
        return 2 * radius * Math.Asin(Math.Sqrt(Math.Clamp(squared, 0, 1)));
    }

    private Result Find()
    {
        double lowest = double.PositiveInfinity;
        double highest = double.NegativeInfinity;
        foreach (float height in _heights.Span)
        {
            // Comparisons with NaN, a height without data, are false.
            lowest = height < lowest ? height : lowest;
            highest = height > highest ? height : highest;
        }

        if (lowest > highest)
        {
            throw Refused("the terrain has no data there.");
        }

        // The frame's plane rises above the curved Earth, so a height above the sea is greater by up to this.
        double east = Math.Max(Math.Abs(_layout.WestMetres), Math.Abs(_layout.WestMetres + (_layout.Columns * _layout.SpacingMetres)));
        double north = Math.Max(Math.Abs(_layout.SouthMetres), Math.Abs(_layout.SouthMetres + (_layout.Rows * _layout.SpacingMetres)));
        highest += ((east * east) + (north * north)) / (2 * 6_300_000.0);

        if (_range < _radar.HeightMetres - highest)
        {
            throw Refused(string.Create(
                CultureInfo.InvariantCulture,
                $"no ground has this distance; the radar is {_radar.HeightMetres - highest:0.0} m above the highest."));
        }

        // On the lowest ground the distance is reached first, on the highest last.
        double from = Math.Max(0, OnLevel(lowest) - _layout.SpacingMetres);
        double to = OnLevel(Math.Min(highest, _radar.HeightMetres)) + _layout.SpacingMetres;
        int steps = (int)Math.Min(10_000_000, Math.Ceiling((to - from) / _layout.SpacingMetres));

        int solutions = 0;
        bool gap = false;
        double best = double.NaN;
        (double At, double Error) near = (0, double.NaN);
        (double At, double Error) first = default;
        (double At, double Error) second = default;
        for (int i = 0; i <= steps; i++)
        {
            double at = from + ((to - from) * i / steps);
            double error = Error(at);
            if (double.IsNaN(error))
            {
                gap = true;
                continue;
            }

            if (!(Math.Abs(best) <= Math.Abs(error)))
            {
                best = error;
            }

            if (!double.IsNaN(near.Error) && near.Error <= 0 != error <= 0)
            {
                if (solutions == 0)
                {
                    if (gap)
                    {
                        throw Refused("the ground there has no data.");
                    }

                    (first, second) = (near, (at, error));
                }

                solutions++;
            }

            near = (at, error);
            gap = false;
        }

        if (solutions == 0)
        {
            throw Refused(double.IsNaN(best)
                ? "the ground there has no data."
                : string.Create(CultureInfo.InvariantCulture, $"no ground has this distance; {_range + best:0.0} m is reached."));
        }

        while (Math.Min(Math.Abs(first.Error), Math.Abs(second.Error)) >= GoodEnough && second.At - first.At >= SmallestStep)
        {
            double at = (first.At + second.At) / 2;
            double error = Error(at);
            if (double.IsNaN(error))
            {
                throw Refused("the ground there has no data.");
            }

            if (error <= 0 == first.Error <= 0)
            {
                first = (at, error);
            }
            else
            {
                second = (at, error);
            }
        }

        (double place, double left) = Math.Abs(first.Error) <= Math.Abs(second.Error) ? first : second;
        if (Math.Abs(left) > GreatestError)
        {
            throw Refused(string.Create(CultureInfo.InvariantCulture, $"the ground jumps there; {_range + left:0.0} m is reached."));
        }

        (GeoPosition ground, _) = Ground(place);
        return new Result(ground.Point, ground.HeightMetres, solutions);
    }

    // Distance from the radar minus the one looked for; NaN where the ground has no data.
    private double Error(double distance)
    {
        (_, LocalPoint point) = Ground(distance);
        double east = point.EastMetres - _radarPoint.EastMetres;
        double north = point.NorthMetres - _radarPoint.NorthMetres;
        double up = point.UpMetres - _radarPoint.UpMetres;
        return Math.Sqrt((east * east) + (north * north) + (up * up)) - _range;
    }

    // The ground at a distance from the point below the radar.
    private (GeoPosition Position, LocalPoint Point) Ground(double distance) =>
        Ground(Geodesy.From(_radar.Point, _azimuth, distance).Point);

    private (GeoPosition Position, LocalPoint Point) Ground(GeoPoint place)
    {
        var position = new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel);
        LocalPoint point = default;

        // A height moves the place in the frame a little, because its vertical is not quite parallel to the frame's.
        for (int i = 0; i < 3; i++)
        {
            point = _frame.ToLocal(position);
            point = point with { UpMetres = HeightAt(point.EastMetres, point.NorthMetres) };
            if (double.IsNaN(point.UpMetres))
            {
                break;
            }

            position = position with { HeightMetres = _frame.ToGeographic(point).HeightMetres };
        }

        return (position, point);
    }

    // The same two triangles for each cell as the ray tracer has.
    private double HeightAt(double east, double north)
    {
        double column = (east - _layout.WestMetres) / _layout.SpacingMetres;
        double row = (north - _layout.SouthMetres) / _layout.SpacingMetres;
        if (!(column >= 0 && row >= 0 && column <= _layout.Columns - 1 && row <= _layout.Rows - 1))
        {
            return double.NaN;
        }

        int c = Math.Min((int)column, _layout.Columns - 2);
        int r = Math.Min((int)row, _layout.Rows - 2);
        (double x, double y) = (column - c, row - r);
        ReadOnlySpan<float> heights = _heights.Span;
        int at = (r * _layout.Columns) + c;
        (double southWest, double southEast) = (heights[at], heights[at + 1]);
        (double northWest, double northEast) = (heights[at + _layout.Columns], heights[at + _layout.Columns + 1]);
        double height = x >= y
            ? southWest + (x * (southEast - southWest)) + (y * (northEast - southEast))
            : southWest + (y * (northWest - southWest)) + (x * (northEast - northWest));

        // A cell with one corner without data has none at all.
        return double.IsNaN(southEast + northWest) ? double.NaN : height;
    }

    private double OnLevel(double height) => OnLevel(_radar, _azimuth, _range, height);

    private static InvalidRequestException Refused(string reason) => new(nameof(SarInputs.SlantRangeMetres), reason);
}
