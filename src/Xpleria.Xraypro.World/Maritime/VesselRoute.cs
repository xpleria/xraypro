using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Ground;

namespace Xpleria.Xraypro.World.Maritime;

// The way of one trip with its times: straight stretches joined by arcs, held as short lines with the heading
// at both ends of each, so that the heading turns evenly while under way.
internal sealed class VesselRoute
{
    private const double RampSeconds = 60;
    private const double TurnRate = 3 * Math.PI / 180;
    private const double CosFiveDegrees = 0.9961946980917455;

    private readonly RoadPlane _plane;
    private readonly Place[] _points;
    private readonly Place[] _courses;
    private readonly double[] _times;
    private readonly double[] _speeds;

    private VesselRoute(RoadPlane plane, Place[] points, Place[] courses, double[] times, double[] speeds)
    {
        (_plane, _points, _courses, _times, _speeds) = (plane, points, courses, times, speeds);
    }

    public long Bytes => 200 + (64L * _points.Length);

    // A vessel that stays where it is, with the course it happens to lie on.
    public static VesselRoute Moored(RoadPlane plane, Place at, double headingRadians) =>
        new(plane, [at], [new Place(Math.Sin(headingRadians), Math.Cos(headingRadians))], [0], []);

    public static VesselRoute Along(WaterNetwork network, List<Place> way, double speed, CancellationToken ct)
    {
        List<Place> corners = Straightened(network, way, ct);
        var points = new List<Place> { corners[0] };
        var courses = new List<Place> { Unit(corners[1] - corners[0]) };
        var times = new List<double> { 0 };
        var speeds = new List<double>();

        void To(Place point, Place course, double at)
        {
            double length = (point - points[^1]).Length;
            if (length < 0.001)
            {
                return;
            }

            points.Add(point);
            courses.Add(course);
            times.Add(times[^1] + (length / at));
            speeds.Add(at);
        }

        for (int i = 1; i + 1 < corners.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            Place corner = corners[i], before = corners[i - 1], after = corners[i + 1];
            Place into = Unit(corner - before), onward = Unit(after - corner);
            double cosine = Math.Clamp(Place.Dot(into, onward), -1, 1);

            // The tangent of half the turn: the length from the corner to where an arc of radius 1 touches.
            double half = Math.Sqrt((1 - cosine) / (1 + cosine));
            if (!(half > 1e-6 && half < 1e3))
            {
                To(corner, onward, speed);
                continue;
            }

            double side = Place.Cross(into, onward) > 0 ? 1 : -1;
            double room = Math.Min((corner - before).Length, (after - corner).Length) / 2;
            double radius = Math.Min(speed / TurnRate, room / half);
            List<(Place Point, Place Course)> arc;
            while (true)
            {
                Place first = corner - (into * (radius * half)), last = corner + (onward * (radius * half));
                Place centre = first + (new Place(-into.North, into.East) * (side * radius));
                arc = [(first, into)];
                Halve(first - centre, last - centre);
                arc.Add((last, onward));

                void Halve(Place from, Place to)
                {
                    if (Place.Dot(from, to) >= CosFiveDegrees * from.Length * to.Length)
                    {
                        return;
                    }

                    Place middle = Unit(from + to) * radius;
                    Halve(from, middle);
                    arc.Add((centre + middle, new Place(-middle.North, middle.East) * (side / radius)));
                    Halve(middle, to);
                }

                // Tighter until it stays clear of the shore; the corner itself keeps the whole clearance.
                if (radius < 1 || arc.Zip(arc.Skip(1)).All(
                        pair => network.Clear(pair.First.Point, pair.Second.Point, WaterNetwork.Clearance / 2)))
                {
                    break;
                }

                radius /= 2;
            }

            To(arc[0].Point, into, speed);
            double slowed = Math.Clamp(TurnRate * radius, speed / 2, speed);
            foreach ((Place point, Place course) in arc.Skip(1))
            {
                To(point, course, slowed);
            }
        }

        To(corners[^1], Unit(corners[^1] - corners[^2]), speed);
        return new VesselRoute(network.Plane, [.. points], [.. courses], [.. times], [.. speeds]);
    }

    // For measuring: each short line with the turn over it and its time at full speed.
    internal IEnumerable<(double Degrees, double Seconds)> Turns() =>
        Enumerable.Range(0, _speeds.Length).Select(i => (
            Math.Abs(double.RadiansToDegrees(Math.Atan2(
                Place.Cross(_courses[i], _courses[i + 1]), Place.Dot(_courses[i], _courses[i + 1])))),
            _times[i + 1] - _times[i]));

    // Where the vessel is so many seconds after the start of its period.
    public TargetState At(double seconds)
    {
        if (_speeds.Length == 0)
        {
            return State(_points[0], default, default, _courses[0]);
        }

        double total = _times[^1], ramp = Math.Min(RampSeconds, total), end = total + ramp;
        (double along, double factor, double rate) =
            seconds >= end ? (total, 0.0, 0.0)
            : seconds < ramp ? (seconds * seconds / (2 * ramp), seconds / ramp, 1 / ramp)
            : seconds > total ? (total - ((end - seconds) * (end - seconds) / (2 * ramp)), (end - seconds) / ramp, -1 / ramp)
            : (seconds - (ramp / 2), 1.0, 0.0);

        int found = Array.BinarySearch(_times, along);
        int i = Math.Clamp(found >= 0 ? found : ~found - 1, 0, _speeds.Length - 1);
        double share = Math.Clamp((along - _times[i]) / (_times[i + 1] - _times[i]), 0, 1);
        Place from = _points[i], to = _points[i + 1];
        Place course = Unit(_courses[i] + ((_courses[i + 1] - _courses[i]) * share));
        double speed = _speeds[i] * factor;

        // Along the course from starting and stopping, across it from turning.
        double turning = Place.Cross(_courses[i], _courses[i + 1]) / (to - from).Length;
        Place across = new(-course.North, course.East);
        return State(
            from + ((to - from) * share),
            course * speed,
            (course * (_speeds[i] * rate)) + (across * (speed * speed * turning)),
            course);
    }

    private TargetState State(Place at, Place velocity, Place acceleration, Place course) => new(
        new GeoPosition(
            (_plane.Centre.Latitude * RoadPoint.Unit) + (at.North / RoadPlane.NorthMetresPerUnit * RoadPoint.Unit),
            RoadPoint.Turned(
                (_plane.Centre.Longitude * RoadPoint.Unit) + (at.East / _plane.EastMetresPerUnit * RoadPoint.Unit)),
            0, VerticalReference.MeanSeaLevel),
        new Velocity(velocity.East, velocity.North, 0),
        new Acceleration(acceleration.East, acceleration.North, 0),
        (double.RadiansToDegrees(Math.Atan2(course.East, course.North)) + 360) % 360);

    private static Place Unit(Place place) => place * (1 / place.Length);

    // Leaves out the corners of the grid: from each one the farthest later one that a clear line reaches.
    private static List<Place> Straightened(WaterNetwork network, List<Place> way, CancellationToken ct)
    {
        var corners = new List<Place> { way[0] };
        for (int from = 0; from < way.Count - 1;)
        {
            ct.ThrowIfCancellationRequested();
            int to = from + 1;
            while (to + 1 < way.Count && network.Clear(way[from], way[to + 1], WaterNetwork.Clearance))
            {
                to++;
            }

            corners.Add(way[to]);
            from = to;
        }

        return corners;
    }
}
