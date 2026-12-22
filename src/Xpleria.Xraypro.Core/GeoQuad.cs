using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xpleria.Xraypro.Core;

/// <summary>A four-sided area on the ground that does not cross itself, within 85 degrees of latitude.</summary>
[JsonConverter(typeof(GeoQuadJsonConverter))]
public sealed class GeoQuad
{
    private readonly LocalFrame _frame;
    private readonly ImmutableArray<(double East, double North)> _plane;

    /// <summary>Creates the area from its corners in order around it, in either direction.</summary>
    /// <exception cref="InvalidRequestException">The corners do not describe such an area.</exception>
    public GeoQuad(GeoPoint first, GeoPoint second, GeoPoint third, GeoPoint fourth)
    {
        Corners = [first, second, third, fourth];
        foreach (GeoPoint corner in Corners)
        {
            corner.Check(nameof(Corners));
            CheckLatitude(corner, nameof(Corners));
        }

        // A tangent plane at the first corner works across the 180 degree meridian.
        _frame = Flat(first);
        _plane = [.. Corners.Select(Project)];
        for (int i = 0; i < 4; i++)
        {
            if (Math.Abs(_plane[i].East - _plane[(i + 1) % 4].East) < 1e-3
                && Math.Abs(_plane[i].North - _plane[(i + 1) % 4].North) < 1e-3)
            {
                throw new InvalidRequestException(nameof(Corners), "four different corners are expected.");
            }
        }

        if (SegmentsMeet(_plane[0], _plane[1], _plane[2], _plane[3])
            || SegmentsMeet(_plane[1], _plane[2], _plane[3], _plane[0]))
        {
            throw new InvalidRequestException(nameof(Corners), "sides that do not cross or touch each other are expected.");
        }

        if (Math.Abs(TwiceArea()) < 1e-3)
        {
            throw new InvalidRequestException(nameof(Corners), "an area that is not empty is expected.");
        }
    }

    /// <summary>The corners in the order they were given.</summary>
    public ImmutableArray<GeoPoint> Corners { get; }

    /// <summary>The centre of the area (of its surface, not the mean of the corners).</summary>
    public GeoPoint Centre
    {
        get
        {
            double east = 0;
            double north = 0;
            double twiceArea = TwiceArea();
            for (int i = 0; i < 4; i++)
            {
                (double East, double North) a = _plane[i];
                (double East, double North) b = _plane[(i + 1) % 4];
                double cross = (a.East * b.North) - (b.East * a.North);
                east += (a.East + b.East) * cross;
                north += (a.North + b.North) * cross;
            }

            GeoPosition centre = _frame.ToGeographic(new LocalPoint(east / (3 * twiceArea), north / (3 * twiceArea), 0));
            return new GeoPoint(centre.LatitudeDegrees, centre.LongitudeDegrees);
        }
    }

    /// <summary>True if the point lies inside the area.</summary>
    public bool Contains(GeoPoint point)
    {
        point.Check(nameof(point));
        // The projection alone would fold the far side of the Earth onto the area.
        if (Local(point).UpMetres < -Wgs84.SemiMajorAxisMetres)
        {
            return false;
        }

        (double east, double north) = Project(point);
        bool inside = false;
        for (int i = 0, j = 3; i < 4; j = i++)
        {
            (double East, double North) a = _plane[i];
            (double East, double North) b = _plane[j];
            if (a.North > north != b.North > north
                && east < ((b.East - a.East) * (north - a.North) / (b.North - a.North)) + a.East)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    internal static void CheckLatitude(GeoPoint point, string field)
    {
        if (Math.Abs(point.LatitudeDegrees) > 85)
        {
            throw new InvalidRequestException(field, "an area within 85 degrees of latitude is expected.");
        }
    }

    internal static LocalFrame Flat(GeoPoint origin, double heightMetres = 0) => new(new GeoPosition(
        origin.LatitudeDegrees, origin.LongitudeDegrees, heightMetres, VerticalReference.MeanSeaLevel));

    private LocalPoint Local(GeoPoint point) => _frame.ToLocal(new GeoPosition(
        point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));

    private (double East, double North) Project(GeoPoint point)
    {
        LocalPoint local = Local(point);
        return (local.EastMetres, local.NorthMetres);
    }

    private double TwiceArea()
    {
        double sum = 0;
        for (int i = 0; i < 4; i++)
        {
            sum += (_plane[i].East * _plane[(i + 1) % 4].North) - (_plane[(i + 1) % 4].East * _plane[i].North);
        }

        return sum;
    }

    private static bool SegmentsMeet(
        (double East, double North) a, (double East, double North) b,
        (double East, double North) c, (double East, double North) d)
    {
        static double Side((double East, double North) p, (double East, double North) q, (double East, double North) r) =>
            ((q.East - p.East) * (r.North - p.North)) - ((q.North - p.North) * (r.East - p.East));

        return Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) <= 0;
    }

    private sealed class GeoQuadJsonConverter : JsonConverter<GeoQuad>
    {
        public override GeoQuad Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            GeoPoint[]? corners = JsonSerializer.Deserialize<GeoPoint[]>(ref reader, options);
            return corners is { Length: 4 }
                ? new GeoQuad(corners[0], corners[1], corners[2], corners[3])
                : throw new JsonException("Four corners are expected.");
        }

        public override void Write(Utf8JsonWriter writer, GeoQuad value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Corners.ToArray(), options);
    }
}
