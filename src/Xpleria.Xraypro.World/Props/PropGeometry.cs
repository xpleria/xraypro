using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Props;

// Metres east and north of one place, on a flat plane that is good for a few kilometres.
internal readonly record struct Near(double Latitude, double Longitude, double MetresEast)
{
    public static Near Of(GeoPoint point) => new(
        point.LatitudeDegrees, point.LongitudeDegrees, PropCells.MetresPerDegreeEast(point.LatitudeDegrees));

    public (double X, double Y) To(GeoPoint point) => (
        Math.IEEERemainder(point.LongitudeDegrees - Longitude, 360) * MetresEast,
        (point.LatitudeDegrees - Latitude) * PropCells.MetresPerDegree);

    public GeoPoint At(double x, double y) => new(
        Latitude + (y / PropCells.MetresPerDegree), PropCells.Normalize(Longitude + (x / MetresEast)));

    public bool Inside(ImmutableArray<GeoPoint> ring)
    {
        bool inside = false;
        (double x, double y) = To(ring[^1]);
        foreach (GeoPoint point in ring)
        {
            (double nextX, double nextY) = To(point);
            if ((y > 0) != (nextY > 0) && x - (y * (nextX - x) / (nextY - y)) > 0)
            {
                inside = !inside;
            }

            (x, y) = (nextX, nextY);
        }

        return inside;
    }

    public bool Inside(MapPolygon polygon)
    {
        Near self = this;
        return Inside(polygon.Outer) && !polygon.Holes.Any(self.Inside);
    }

    // Distance to a line; a closed ring also has the side from its last point to its first.
    public double Distance(ImmutableArray<GeoPoint> line, bool closed)
    {
        double best = double.PositiveInfinity;
        (double x, double y) = To(line[closed ? ^1 : 0]);
        foreach (GeoPoint point in line)
        {
            (double nextX, double nextY) = To(point);
            double dx = nextX - x, dy = nextY - y, length = (dx * dx) + (dy * dy);
            double along = length > 0 ? Math.Clamp(-((x * dx) + (y * dy)) / length, 0, 1) : 0;
            double px = x + (along * dx), py = y + (along * dy);
            best = Math.Min(best, Math.Sqrt((px * px) + (py * py)));
            (x, y) = (nextX, nextY);
        }

        return best;
    }

    // Inside the polygon, or closer to its edge than the clearance.
    public bool Meets(MapPolygon polygon, double clearance)
    {
        Near self = this;
        return Inside(polygon) || Distance(polygon.Outer, true) < clearance
            || polygon.Holes.Any(hole => self.Distance(hole, true) < clearance);
    }
}
