namespace Xpleria.Xraypro.Core;

/// <summary>A place on the WGS 84 ellipsoid, without a height.</summary>
/// <param name="LatitudeDegrees">Latitude, -90 to 90.</param>
/// <param name="LongitudeDegrees">Longitude; any finite number, brought into -180 to 180 where computed.</param>
public readonly record struct GeoPoint(double LatitudeDegrees, double LongitudeDegrees)
{
    internal void Check(string field)
    {
        if (!(LatitudeDegrees >= -90 && LatitudeDegrees <= 90) || !double.IsFinite(LongitudeDegrees))
        {
            throw new InvalidRequestException(field, "a latitude from -90 to 90 and a finite longitude are expected.");
        }
    }
}

/// <summary>What a height is measured from.</summary>
public enum VerticalReference
{
    /// <summary>The WGS 84 ellipsoid.</summary>
    Ellipsoid = 1,

    /// <summary>Mean sea level, in the datum of the scene.</summary>
    MeanSeaLevel = 2,
}

/// <summary>A place with a height.</summary>
/// <param name="LatitudeDegrees">Latitude, -90 to 90.</param>
/// <param name="LongitudeDegrees">Longitude.</param>
/// <param name="HeightMetres">Height above <paramref name="Reference"/>.</param>
/// <param name="Reference">What the height is measured from.</param>
public readonly record struct GeoPosition(
    double LatitudeDegrees, double LongitudeDegrees,
    double HeightMetres, VerticalReference Reference)
{
    /// <summary>The place without the height.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GeoPoint Point => new(LatitudeDegrees, LongitudeDegrees);

    internal void Check(string field)
    {
        new GeoPoint(LatitudeDegrees, LongitudeDegrees).Check(field);
        if (!double.IsFinite(HeightMetres))
        {
            throw new InvalidRequestException(field, "a finite height is expected.");
        }

        if (Reference != VerticalReference.MeanSeaLevel)
        {
            throw new InvalidRequestException(
                field, "a height above mean sea level is expected; the application converts an ellipsoidal height first.");
        }
    }
}
