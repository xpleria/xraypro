using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Flight;

namespace Xpleria.Xraypro.World.Air;

// One air target: its identity, its size and the loop it flies for ever.
internal sealed class AirTarget(
    ulong id, TargetSize size, FlightPath path, double speed, double start, double height, double swing, double phase,
    double reach)
{
    // Any fixed moment would do: the loops have no end.
    private static readonly DateTimeOffset Epoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public ulong Id => id;

    public TargetSize Size => size;

    public FlightPath Path => path;

    public double Speed => speed;

    // No position of the loop is farther from the centre of its path.
    public double Reach => reach;

    public TargetState At(DateTimeOffset time)
    {
        double distance = start + (speed * (time - Epoch).TotalSeconds);
        PathPoint at = path.At(distance);
        double turns = distance / path.Length;
        double angle = (2 * Math.PI * (turns - Math.Floor(turns))) + phase;
        double rate = 2 * Math.PI * speed / path.Length;
        (double sin, double cos) = Math.SinCos(at.HeadingDegrees * Math.PI / 180);

        // In a turn the acceleration points to the side the turn goes to.
        double across = speed * speed * at.Curvature;
        return new TargetState(
            new GeoPosition(
                at.Point.LatitudeDegrees, at.Point.LongitudeDegrees, height + (swing * Math.Sin(angle)),
                VerticalReference.MeanSeaLevel),
            new Velocity(speed * sin, speed * cos, swing * rate * Math.Cos(angle)),
            new Acceleration(-across * cos, across * sin, -swing * rate * rate * Math.Sin(angle)),
            at.HeadingDegrees);
    }
}

// The air targets of a world. The Earth is cut into cells; the targets of a cell follow from seed and cell alone.
internal sealed class AirCells
{
    private const string Purpose = "air targets";
    private const double MetresPerDegree = 111_320;
    private const double Gravity = 9.80665;
    private const int Draws = 8;

    private readonly WorldOptions _options;
    private readonly PhiloxKey _key;
    private readonly int _bands;
    private readonly double _bandDegrees;

    public AirCells(WorldOptions options)
    {
        _options = options;
        _key = RandomKeys.ForPurpose(options.Seed, Purpose);
        _bands = Math.Max(1, (int)Math.Round(180 * MetresPerDegree / options.AirCellMetres));
        _bandDegrees = 180.0 / _bands;
    }

    public static SeedUse Seed(ulong seed) => new(Purpose, seed);

    public int Columns(int band)
    {
        double middle = -90 + ((band + 0.5) * _bandDegrees);
        return Math.Max(1, (int)Math.Round(360 * MetresPerDegree * Math.Cos(middle * Math.PI / 180) / _options.AirCellMetres));
    }

    // The farthest any loop goes from its home point.
    public double GreatestReach => Math.Max(
        Math.Max(_options.LocalAirReachMetres, _options.LongAirReachMetres), Radius(_options.MaximumAirSpeed));

    private double Radius(double speed) => speed * speed / (Gravity * Math.Tan(_options.BankAngleDegrees * Math.PI / 180));

    // The cells that can hold a target whose loop comes within a distance of the area, south to north.
    public IEnumerable<(int Band, int Column)> Near(GeoBounds area, double metres)
    {
        double margin = metres / MetresPerDegree * 1.01;
        double south = Math.Max(-90, area.SouthDegrees - margin), north = Math.Min(90, area.NorthDegrees + margin);
        double width = area.EastDegrees >= area.WestDegrees
            ? area.EastDegrees - area.WestDegrees
            : area.EastDegrees + 360 - area.WestDegrees;

        // A circle around a point of latitude p and angular radius r reaches asin(sin r / cos p) east and west.
        double farthest = Math.Max(Math.Abs(area.SouthDegrees), Math.Abs(area.NorthDegrees));
        double spread = Math.Sin(Math.Min(margin, 90) * Math.PI / 180) / Math.Cos(farthest * Math.PI / 180);
        double sideways = margin < 90 && spread < 1 ? Math.Asin(spread) * 180 / Math.PI * 1.01 : 360;

        int first = Math.Clamp((int)Math.Floor((south + 90) / _bandDegrees), 0, _bands - 1);
        int last = Math.Clamp((int)Math.Floor((north + 90) / _bandDegrees), 0, _bands - 1);
        for (int band = first; band <= last; band++)
        {
            int columns = Columns(band);
            double step = 360.0 / columns;
            double west = area.WestDegrees - sideways, span = width + (2 * sideways);
            int from = 0, count = columns;
            if (span < 360)
            {
                double turned = west + 180 - (360 * Math.Floor((west + 180) / 360));
                from = (int)Math.Floor(turned / step);
                count = Math.Min(columns, (int)Math.Floor((turned + span) / step) - from + 1);
            }

            for (int i = 0; i < count; i++)
            {
                yield return (band, (from + i) % columns);
            }
        }
    }

    public IEnumerable<AirTarget> Targets(int band, int column)
    {
        int columns = Columns(band);
        double step = 360.0 / columns, south = -90 + (band * _bandDegrees);
        double middle = south + (_bandDegrees / 2);
        double area = _bandDegrees * MetresPerDegree * step * MetresPerDegree * Math.Cos(middle * Math.PI / 180) / 1e6;
        PhiloxKey cell = RandomKeys.Derive(_key, new PhiloxBlock((uint)band, (uint)column, 0, 0));
        PhiloxKey counting = RandomKeys.Derive(cell, default);
        int count = (int)Math.Floor(
            (_options.AirTargetsPerSquareKilometre * area) + Unit(Philox.Generate(counting, default).Word0));

        for (int i = 0; i < count; i++)
        {
            PhiloxKey key = RandomKeys.Derive(cell, new PhiloxBlock((uint)i + 1, 0, 0, 0));
            yield return Target(key, south, (column * step) - 180, step);
        }
    }

    private AirTarget Target(PhiloxKey key, double south, double west, double step)
    {
        PhiloxBlock Draw(uint block, uint draw = 0) => Philox.Generate(key, new PhiloxBlock(block, draw, 0, 0));
        static double Between(double low, double high, uint word) => low + ((high - low) * Unit(word));

        PhiloxBlock identity = Draw(0), where = Draw(1), how = Draw(2);
        var home = new GeoPoint(
            Between(south, south + _bandDegrees, where.Word0),
            Between(west, west + step, where.Word1));
        double speed = Between(_options.MinimumAirSpeed, _options.MaximumAirSpeed, how.Word0);
        bool distant = Unit(how.Word1) < _options.LongLoopShare;
        double reach = distant ? _options.LongAirReachMetres : _options.LocalAirReachMetres;
        double radius = Radius(speed);

        FlightPath? path = null;
        for (uint attempt = 0; attempt < Draws && path is null; attempt++)
        {
            PhiloxBlock shape = Draw(3, attempt * 16);
            int corners = 4 + (int)(shape.Word0 % 5);
            bool clockwise = (shape.Word1 & 1) == 0;
            var points = new (double East, double North)[corners];
            for (int c = 0; c < corners; c++)
            {
                PhiloxBlock corner = Draw(4, (attempt * 16) + (uint)c);

                // One corner in each slice of the circle, so that the order of bearings is the order of drawing
                // and no two neighbours are half a turn apart.
                double bearing = 2 * Math.PI * (c + (0.8 * Unit(corner.Word0))) / corners;
                double distance = Between(0.5 * reach, reach, corner.Word1);
                points[clockwise ? c : corners - 1 - c] = (distance * Math.Sin(bearing), distance * Math.Cos(bearing));
            }

            path = FlightPath.Rounded(home, points, radius);
        }

        path ??= FlightPath.Circle(home, radius, (how.Word2 & 1) == 0);

        PhiloxBlock climb = Draw(5);
        double length = Between(8, 70, identity.Word2);
        return new AirTarget(
            ((ulong)identity.Word0 << 32) | identity.Word1,
            new TargetSize(length, length * Between(0.8, 1.1, identity.Word3), length * 0.25),
            path,
            speed,
            Unit(how.Word3) * path.Length,
            Between(_options.MinimumAirHeightMetres, _options.MaximumAirHeightMetres, climb.Word0),
            _options.AirHeightSwingMetres * Unit(climb.Word1),
            2 * Math.PI * Unit(climb.Word2),
            Math.Max(reach, radius));
    }

    private static double Unit(uint word) => word / 4_294_967_296.0;
}
