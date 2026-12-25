using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Flight;

// Where a flight path is at one distance along it: position, true heading and how it turns.
// The curvature is 1 / radius, positive to the left, 0 on a straight leg.
internal readonly record struct PathPoint(GeoPoint Point, double HeadingDegrees, double Curvature);

// A closed path of straight legs and arcs, laid out in a plane around a centre. The plane keeps distances
// and directions from the centre (azimuthal equidistant), so a leg of 300 km is 300 km from the centre.
internal sealed class FlightPath
{
    // A stretch with one curvature: where it starts, and the direction there (from east, counterclockwise).
    private readonly record struct Stretch(double From, double East, double North, double Direction, double Curvature);

    private const double Ahead = 10;

    private readonly Stretch[] _stretches;

    private FlightPath(GeoPoint centre, Stretch[] stretches, double length)
    {
        Centre = centre;
        _stretches = stretches;
        Length = length;
    }

    public GeoPoint Centre { get; }

    public double Length { get; }

    // The loop through the corners of a polygon, each corner replaced by an arc that touches both legs.
    // Null if a leg is too short for its arcs, or a corner turns back.
    public static FlightPath? Rounded(GeoPoint centre, IReadOnlyList<(double East, double North)> corners, double radius)
    {
        int count = corners.Count;
        var direction = new double[count];
        var leg = new double[count];
        for (int i = 0; i < count; i++)
        {
            (double east, double north) = corners[i];
            (double toEast, double toNorth) = corners[(i + 1) % count];
            direction[i] = Math.Atan2(toNorth - north, toEast - east);
            leg[i] = Math.Sqrt(((toEast - east) * (toEast - east)) + ((toNorth - north) * (toNorth - north)));
        }

        var turn = new double[count];
        var cut = new double[count];
        for (int i = 0; i < count; i++)
        {
            turn[i] = Math.IEEERemainder(direction[i] - direction[(i + count - 1) % count], 2 * Math.PI);
            if (Math.Abs(turn[i]) > Math.PI - 1e-3)
            {
                return null;
            }

            cut[i] = radius * Math.Tan(Math.Abs(turn[i]) / 2);
        }

        var stretches = new List<Stretch>(2 * count);
        double length = 0;
        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            double straight = leg[i] - cut[i] - cut[next];
            if (!(straight >= 0))
            {
                return null;
            }

            (double east, double north) = corners[i];
            (double sin, double cos) = Trigonometry.SinCos(direction[i]);
            stretches.Add(new Stretch(length, east + (cut[i] * cos), north + (cut[i] * sin), direction[i], 0));
            length += straight;

            double arc = radius * Math.Abs(turn[next]);
            stretches.Add(new Stretch(
                length, east + ((leg[i] - cut[next]) * cos), north + ((leg[i] - cut[next]) * sin), direction[i],
                Math.Sign(turn[next]) / radius));
            length += arc;
        }

        return length > 0 ? new FlightPath(centre, [.. stretches], length) : null;
    }

    public static FlightPath Circle(GeoPoint centre, double radius, bool left)
    {
        double curvature = (left ? 1 : -1) / radius;
        return new FlightPath(
            centre,
            [new Stretch(0, radius, 0, left ? Math.PI / 2 : -Math.PI / 2, curvature)],
            2 * Math.PI * radius);
    }

    // Two straight legs and two right-hand half circles; it starts in the middle of the leg flown on the
    // given true heading, to whose right lies the centre.
    public static FlightPath Racetrack(GeoPoint centre, double headingDegrees, double leg, double radius)
    {
        double direction = Math.PI / 2 - (headingDegrees * Math.PI / 180);
        (double sin, double cos) = Trigonometry.SinCos(direction);
        (double East, double North) Place(double along, double left) =>
            ((along * cos) - (left * sin), (along * sin) + (left * cos));

        double half = leg / 2, bend = Math.PI * radius, curvature = -1 / radius;
        (double East, double North) start = Place(0, radius), far = Place(half, radius);
        (double East, double North) back = Place(half, -radius), near = Place(-half, -radius), again = Place(-half, radius);
        Stretch[] stretches =
        [
            new(0, start.East, start.North, direction, 0),
            new(half, far.East, far.North, direction, curvature),
            new(half + bend, back.East, back.North, direction + Math.PI, 0),
            new(half + bend + leg, near.East, near.North, direction + Math.PI, curvature),
            new(half + (2 * bend) + leg, again.East, again.North, direction, 0),
        ];
        return new FlightPath(centre, stretches, (2 * leg) + (2 * bend));
    }

    // The point at a distance along the path, counted around it.
    public PathPoint At(double distance)
    {
        double along = distance - (Math.Floor(distance / Length) * Length);
        int index = _stretches.Length - 1;
        while (index > 0 && _stretches[index].From > along)
        {
            index--;
        }

        (double from, double east, double north, double direction, double curvature) = _stretches[index];
        double run = along - from, heading = direction;
        if (curvature == 0)
        {
            east += run * Math.Cos(direction);
            north += run * Math.Sin(direction);
        }
        else
        {
            heading = direction + (curvature * run);
            east += (Math.Sin(heading) - Math.Sin(direction)) / curvature;
            north -= (Math.Cos(heading) - Math.Cos(direction)) / curvature;
        }

        // North of the plane is true north only at the centre: the heading is read from two points on the Earth.
        GeoPoint here = Geographic(east, north);
        GeoPoint further = Geographic(east + (Ahead * Math.Cos(heading)), north + (Ahead * Math.Sin(heading)));
        return new PathPoint(here, Geodesy.Between(here, further).StartAzimuthDegrees, curvature);
    }

    private GeoPoint Geographic(double east, double north) => Geodesy.From(
        Centre, Math.Atan2(east, north) * 180 / Math.PI, Math.Sqrt((east * east) + (north * north))).Point;
}
