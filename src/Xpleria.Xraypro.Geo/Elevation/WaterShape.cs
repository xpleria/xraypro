using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>A water body in the X and Y of one source, with its edges sorted into bands of Y.</summary>
internal sealed class WaterShape
{
    private const int MaximumBands = 4096;

    private readonly List<(double X1, double Y1, double X2, double Y2)> _edges = [];
    private readonly List<int>[] _bands;
    private readonly double _bandHeight;
    private readonly SourcePlane _plane;

    internal WaterShape(WaterBody body, SourcePlane plane)
    {
        Body = body;
        _plane = plane;
        double reference = body.Outline[0].LongitudeDegrees;
        foreach (var ring in body.Islands.Prepend(body.Outline))
        {
            (double X, double Y)[] points = [.. ring.Select(point => plane.ToSource(point with
            {
                // Degrees must not jump at the 180 degree meridian.
                LongitudeDegrees = reference + Math.IEEERemainder(point.LongitudeDegrees - reference, 360),
            }))];
            for (int i = 0; i < points.Length; i++)
            {
                (double x1, double y1) = points[i];
                (double x2, double y2) = points[(i + 1) % points.Length];
                _edges.Add((x1, y1, x2, y2));
            }
        }

        West = _edges.Min(edge => edge.X1);
        East = _edges.Max(edge => edge.X1);
        South = _edges.Min(edge => edge.Y1);
        North = _edges.Max(edge => edge.Y1);
        int count = Math.Clamp(_edges.Count / 4, 1, MaximumBands);
        _bandHeight = Math.Max(North - South, double.Epsilon) / count;
        _bands = new List<int>[count];
        for (int band = 0; band < count; band++)
        {
            _bands[band] = [];
        }

        for (int i = 0; i < _edges.Count; i++)
        {
            int last = Band(Math.Max(_edges[i].Y1, _edges[i].Y2));
            for (int band = Band(Math.Min(_edges[i].Y1, _edges[i].Y2)); band <= last; band++)
            {
                _bands[band].Add(i);
            }
        }
    }

    internal WaterBody Body { get; }

    // What the shape and its body hold, roughly.
    internal long Bytes => 200 + (_edges.Count * (32L + 16)) + (_bands.Length * 56L) + (_bands.Sum(band => band.Count) * 4L);

    internal double West { get; }

    internal double South { get; }

    internal double East { get; }

    internal double North { get; }

    internal IEnumerable<(double X1, double Y1, double X2, double Y2)> Edges => _edges;

    /// <summary>True on the water; islands are land.</summary>
    internal bool Contains(double x, double y)
    {
        x = _plane.Near(x, (West + East) / 2);

        if (y < South || y > North || x < West || x > East)
        {
            return false;
        }

        bool inside = false;
        foreach (int i in _bands[Band(y)])
        {
            (double x1, double y1, double x2, double y2) = _edges[i];
            if ((y1 > y) != (y2 > y) && x < x1 + ((y - y1) / (y2 - y1) * (x2 - x1)))
            {
                inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>True if the whole outline of the other body lies on this water or on its shore.</summary>
    internal bool Holds(WaterShape other)
    {
        // Parts of a lake are often mapped along the same ways; half a metre is the same shore.
        double tolerance = Math.Abs(East) <= 360 ? 5e-6 : 0.5;
        if (other.West < West - tolerance || other.East > East + tolerance
            || other.South < South - tolerance || other.North > North + tolerance)
        {
            return false;
        }

        return other._edges.All(edge =>
        {
            for (int k = 0; k < 4; k++)
            {
                double x = edge.X1 + ((edge.X2 - edge.X1) * k / 4), y = edge.Y1 + ((edge.Y2 - edge.Y1) * k / 4);
                if (!Contains(x, y) && !OnShore(x, y, tolerance))
                {
                    return false;
                }
            }

            return true;
        });
    }

    private bool OnShore(double x, double y, double tolerance)
    {
        for (int band = Band(y - tolerance); band <= Band(y + tolerance); band++)
        {
            foreach (int i in _bands[band])
            {
                (double x1, double y1, double x2, double y2) = _edges[i];
                double dx = x2 - x1, dy = y2 - y1, square = (dx * dx) + (dy * dy);
                double t = square > 0 ? Math.Clamp((((x - x1) * dx) + ((y - y1) * dy)) / square, 0, 1) : 0;
                double ex = x - x1 - (t * dx), ey = y - y1 - (t * dy);
                if ((ex * ex) + (ey * ey) <= tolerance * tolerance)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Limited before the conversion as well: .NET 8 turns a number that is too large for an int into the smallest one.
    private int Band(double y) =>
        Math.Clamp((int)Math.Min((y - South) / _bandHeight, _bands.Length - 1), 0, _bands.Length - 1);
}
