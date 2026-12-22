namespace Xpleria.Xraypro.Core;

/// <summary>What a given direction counts from. There is no default; 0 is refused.</summary>
public enum DirectionReference
{
    /// <summary>Clockwise from true north.</summary>
    TrueNorth = 1,

    /// <summary>Clockwise from the nose of the aircraft.</summary>
    AircraftNose = 2,
}

/// <summary>Where the radar is, how it moves and, for an aircraft of a source, which region it sees.</summary>
/// <remarks>The speeds are along east, north and up at <paramref name="Position"/>.</remarks>
/// <param name="Position">Position, height above mean sea level.</param>
/// <param name="Velocity">Velocity; null if not known.</param>
/// <param name="HeadingDegrees">Direction of the nose from true north; null if not known.</param>
/// <param name="Time">When this holds.</param>
public sealed record PlatformState(
    GeoPosition Position,
    Velocity? Velocity,
    double? HeadingDegrees,
    DateTimeOffset Time)
{
    /// <summary>Identity of the aircraft, if a platform source gave the state.</summary>
    public string? PlatformId { get; init; }

    /// <summary>Radius of the region on the ground around the point below the aircraft; null without a region.</summary>
    public double? RegionRadiusMetres { get; init; }

    /// <summary>Speed over ground; null if the velocity is not known.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? GroundSpeedMetresPerSecond => Velocity is Velocity v
        ? Math.Sqrt((v.EastMetresPerSecond * v.EastMetresPerSecond) + (v.NorthMetresPerSecond * v.NorthMetresPerSecond))
        : null;

    /// <summary>True if the point lies in the region, by its distance on the ground, or if there is no region.</summary>
    public bool IsInRegion(GeoPoint point) =>
        RegionRadiusMetres is not double radius || GroundDistanceMetres(point) <= radius;

    internal GeoPoint Below => Position.Point;

    internal double GroundDistanceMetres(GeoPoint point) => Geodesy.Between(Below, point).DistanceMetres;

    internal void Check(string field)
    {
        Position.Check(field);
        Require.Finite(Velocity?.EastMetresPerSecond, field);
        Require.Finite(Velocity?.NorthMetresPerSecond, field);
        Require.Finite(Velocity?.UpMetresPerSecond, field);
        Require.Finite(HeadingDegrees, field);
        if (RegionRadiusMetres is double radius && !(radius > 0 && double.IsFinite(radius)))
        {
            throw new InvalidRequestException(field, "a region radius above 0 is expected.");
        }
    }
}

/// <summary>Inputs of a scan (moving targets, weather, PPI). A missing value is null.</summary>
public sealed record ScanInputs
{
    /// <summary>Direction to the centre of the sector.</summary>
    public double? CentreDirectionDegrees { get; init; }

    /// <summary>What the direction counts from.</summary>
    public DirectionReference? DirectionReference { get; init; }

    /// <summary>Opening of the whole sector.</summary>
    public double? SectorAngleDegrees { get; init; }

    /// <summary>Width of the single radar beam.</summary>
    public double? SectorBeamWidthDegrees { get; init; }

    /// <summary>Elevation of the centre, up from the horizontal.</summary>
    public double? CentreElevationDegrees { get; init; }

    /// <summary>Opening in elevation.</summary>
    public double? ElevationOpeningDegrees { get; init; }

    /// <summary>Nearest slant range.</summary>
    public double? MinimumRangeMetres { get; init; }

    /// <summary>Farthest slant range.</summary>
    public double? MaximumRangeMetres { get; init; }
}

/// <summary>What a product takes for the elevation if the request says nothing.</summary>
/// <param name="CentreElevationDegrees">Elevation of the centre.</param>
/// <param name="ElevationOpeningDegrees">Opening; null means the beam width, one row.</param>
public sealed record ScanDefaults(double CentreElevationDegrees, double? ElevationOpeningDegrees);

/// <summary>Inputs of a radar image. A missing value is null.</summary>
public sealed record SarInputs
{
    /// <summary>Area as four corners.</summary>
    public GeoQuad? Polygon { get; init; }

    /// <summary>Centre of the image.</summary>
    public GeoPoint? CentrePoint { get; init; }

    /// <summary>Direction of the upper edge of the picture from true north.</summary>
    public double? OrientationDegrees { get; init; }

    /// <summary>Distance from the radar to the centre of the swath.</summary>
    public double? SlantRangeMetres { get; init; }

    /// <summary>Extent on the ground to the right of the picture.</summary>
    public double? SwathWidthMetres { get; init; }

    /// <summary>Direction to the centre of the area.</summary>
    public double? CentreDirectionDegrees { get; init; }

    /// <summary>What the direction counts from.</summary>
    public DirectionReference? DirectionReference { get; init; }

    /// <summary>Extent upwards in the picture; by default equal to the swath width.</summary>
    public double? AlongTrackLengthMetres { get; init; }
}

internal static class Require
{
    public static void Finite(double? value, string field)
    {
        if (value is double number && !double.IsFinite(number))
        {
            throw new InvalidRequestException(field, "a finite number is expected.");
        }
    }

    public static double Given(double? value, string field) =>
        value ?? throw new InvalidRequestException(field, "a value is expected.");

    public static double Positive(double value, string field) =>
        value > 0 && double.IsFinite(value)
            ? value
            : throw new InvalidRequestException(field, "a number above 0 is expected.");
}
