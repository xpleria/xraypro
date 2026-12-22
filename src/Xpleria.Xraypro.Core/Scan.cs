namespace Xpleria.Xraypro.Core;

/// <summary>A sector as centre and opening, with a slant range interval. A plain value without a promise.</summary>
/// <param name="CentreAzimuthDegrees">Centre, clockwise from true north.</param>
/// <param name="AzimuthOpeningDegrees">Whole opening, above 0 to 360.</param>
/// <param name="CentreElevationDegrees">Centre, up from the horizontal.</param>
/// <param name="ElevationOpeningDegrees">Whole opening in elevation.</param>
/// <param name="MinimumRangeMetres">Nearest slant range.</param>
/// <param name="MaximumRangeMetres">Farthest slant range.</param>
public readonly record struct Sector(
    double CentreAzimuthDegrees, double AzimuthOpeningDegrees,
    double CentreElevationDegrees, double ElevationOpeningDegrees,
    double MinimumRangeMetres, double MaximumRangeMetres);

/// <summary>A checked sector and the width of a single beam.</summary>
public sealed class Scan
{
    private Scan(Sector sector, double beamWidthDegrees)
    {
        Sector = sector;
        BeamWidthDegrees = beamWidthDegrees;
        SpokeCount = beamWidthDegrees >= sector.AzimuthOpeningDegrees
            ? 1
            : (int)Math.Ceiling(Math.Min((sector.AzimuthOpeningDegrees / beamWidthDegrees) - 1e-9, int.MaxValue));
    }

    /// <summary>The sector.</summary>
    public Sector Sector { get; }

    /// <summary>Opening of one spoke.</summary>
    public double BeamWidthDegrees { get; }

    /// <summary>Spokes side by side: sector angle divided by beam width, rounded up.</summary>
    public int SpokeCount { get; }

    /// <summary>Step from one spoke's centre to the next.</summary>
    public double SpokeSpacingDegrees => Sector.AzimuthOpeningDegrees / SpokeCount;

    /// <summary>
    /// Centre of a spoke. The centres divide the sector evenly; in a full circle the first one
    /// is the centre direction.
    /// </summary>
    public double SpokeAzimuthDegrees(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, SpokeCount);
        double first = Sector.AzimuthOpeningDegrees >= 360
            ? Sector.CentreAzimuthDegrees
            : Sector.CentreAzimuthDegrees - (Sector.AzimuthOpeningDegrees / 2) + (SpokeSpacingDegrees / 2);
        return Angles.NormalizeAzimuth(first + (index * SpokeSpacingDegrees));
    }

    /// <summary>Checks every value and creates the scan.</summary>
    /// <exception cref="InvalidRequestException">A value is impossible.</exception>
    public static Scan Create(Sector sector, double beamWidthDegrees)
    {
        Require.Finite(sector.CentreAzimuthDegrees, nameof(Sector.CentreAzimuthDegrees));
        CheckOpening(sector.AzimuthOpeningDegrees, nameof(Sector.AzimuthOpeningDegrees));
        CheckElevation(sector.CentreElevationDegrees, sector.ElevationOpeningDegrees,
            nameof(Sector.CentreElevationDegrees), nameof(Sector.ElevationOpeningDegrees));
        if (!(sector.MinimumRangeMetres >= 0 && double.IsFinite(sector.MinimumRangeMetres)))
        {
            throw new InvalidRequestException(nameof(Sector.MinimumRangeMetres), "a range of 0 or more is expected.");
        }

        Require.Positive(sector.MaximumRangeMetres, nameof(Sector.MaximumRangeMetres));
        if (sector.MinimumRangeMetres >= sector.MaximumRangeMetres)
        {
            throw new InvalidRequestException(nameof(Sector.MinimumRangeMetres), "a range below the farthest is expected.");
        }

        CheckOpening(beamWidthDegrees, "BeamWidthDegrees");
        return new Scan(
            sector with { CentreAzimuthDegrees = Angles.NormalizeAzimuth(sector.CentreAzimuthDegrees) },
            beamWidthDegrees);
    }

    internal static void CheckOpening(double degrees, string field)
    {
        if (!(degrees > 0 && degrees <= 360))
        {
            throw new InvalidRequestException(field, "an angle above 0 and up to 360 degrees is expected.");
        }
    }

    internal static void CheckElevation(double centre, double opening, string centreField, string openingField)
    {
        Require.Finite(centre, centreField);
        Require.Positive(opening, openingField);
        if (centre - (opening / 2) < -90 || centre + (opening / 2) > 90)
        {
            throw new InvalidRequestException(
                centreField, "lower and upper edge of the sector from -90 to 90 degrees are expected.");
        }
    }
}
