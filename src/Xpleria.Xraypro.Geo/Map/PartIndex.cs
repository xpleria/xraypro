using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>Building parts by their boxes, so that a building is not tested against every part.</summary>
internal sealed class PartIndex
{
    // More than the distance at which a point still counts as on an edge, in degrees.
    private const double Margin = 2e-7;

    private readonly IReadOnlyList<MapBuilding> _parts;
    private readonly (double West, double East, double South, double North, int Part)[] _boxes;

    internal PartIndex(IReadOnlyList<MapBuilding> parts)
    {
        _parts = parts;
        _boxes = [.. parts.Select((part, i) => Box(part.Area, i)).OrderBy(box => box.West)];
    }

    /// <summary>The parts that lie within the box of the area, in the order given; no other can be inside it.</summary>
    internal IEnumerable<MapBuilding> Near(MapPolygon area)
    {
        (double west, double east, double south, double north, _) = Box(area, 0);
        int low = 0, high = _boxes.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_boxes[middle].West < west - Margin)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var found = new List<int>();
        for (int i = low; i < _boxes.Length && _boxes[i].West <= east + Margin; i++)
        {
            if (_boxes[i].East <= east + Margin && _boxes[i].South >= south - Margin && _boxes[i].North <= north + Margin)
            {
                found.Add(_boxes[i].Part);
            }
        }

        found.Sort();
        return found.Select(i => _parts[i]);
    }

    private static (double West, double East, double South, double North, int Part) Box(MapPolygon area, int part)
    {
        double west = double.MaxValue, east = double.MinValue, south = double.MaxValue, north = double.MinValue;
        foreach (GeoPoint p in area.Outer)
        {
            west = Math.Min(west, p.LongitudeDegrees);
            east = Math.Max(east, p.LongitudeDegrees);
            south = Math.Min(south, p.LatitudeDegrees);
            north = Math.Max(north, p.LatitudeDegrees);
        }

        return (west, east, south, north, part);
    }
}
