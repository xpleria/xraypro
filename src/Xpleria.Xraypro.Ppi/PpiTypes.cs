using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Ppi;

/// <summary>One PPI scan. Either the aircraft's identity or the radar's state is given.</summary>
public sealed record PpiRequest
{
    /// <summary>Identity of the aircraft, found through the platform source.</summary>
    public string? PlatformId { get; init; }

    /// <summary>State of the radar, for use without a platform source.</summary>
    public PlatformState? Radar { get; init; }

    /// <summary>Time of the scan; without it the radar state's time, or now for an identity.</summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>
    /// Sector and beam width. The beam width applies sideways only; in elevation one beam covers the whole
    /// opening of the sector. <see cref="TallBeam"/> makes the usual one.
    /// </summary>
    public required Scan Scan { get; init; }

    /// <summary>Length of a block along a spoke; without it <see cref="PpiOptions.BlockLengthMetres"/>.</summary>
    public double? BlockLengthMetres { get; init; }

    /// <summary>A scan whose beam reaches from straight down to 10 degrees above the horizontal.</summary>
    /// <exception cref="InvalidRequestException">A value is impossible.</exception>
    public static Scan TallBeam(
        double centreAzimuthDegrees, double azimuthOpeningDegrees, double beamWidthDegrees,
        double minimumRangeMetres, double maximumRangeMetres) =>
        Scan.Create(
            new Sector(centreAzimuthDegrees, azimuthOpeningDegrees, -40, 100, minimumRangeMetres, maximumRangeMetres),
            beamWidthDegrees);
}

/// <summary>Options of <see cref="PpiRadar"/>.</summary>
public sealed record PpiOptions
{
    /// <summary>Block length of a request that names none.</summary>
    public double BlockLengthMetres { get; init; } = 50;

    /// <summary>
    /// From this block length on a surface model is used as it is, and buildings arrive as built-up areas with one
    /// assumed height. Below it the ground is estimated, and each building and road is loaded.
    /// </summary>
    public double WideBlockLengthMetres { get; init; } = 30;

    /// <summary>Lines of sight side by side in one beam; 1 to 64.</summary>
    public int WalksPerSpoke { get; init; } = 4;

    /// <summary>Spokes of one request.</summary>
    public int MaximumSpokes { get; init; } = 3_600;

    /// <summary>Blocks of one request, over all spokes.</summary>
    public int MaximumBlocks { get; init; } = 10_000_000;

    /// <summary>Greatest slant range of a request.</summary>
    public double MaximumRangeMetres { get; init; } = 1_000_000;

    /// <summary>How strongly each kind of surface echoes.</summary>
    public IEchoStrength Strength { get; init; } = new EchoStrength();

    /// <summary>Clock for a request by aircraft identity without a time.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>How strongly surfaces echo. It is asked once for each class and scan.</summary>
public interface IEchoStrength
{
    /// <summary>Name and version; it is stated in the product.</summary>
    string Name { get; }

    /// <summary>
    /// Echo of a surface that faces the radar, 0 or more. The angle between beam and surface is applied by the radar.
    /// </summary>
    double Of(SurfaceClass material);
}

/// <summary>Invented strengths. They set an order, they are not measured.</summary>
public sealed class EchoStrength : IEchoStrength
{
    /// <inheritdoc/>
    public string Name => "ppi/1";

    /// <inheritdoc/>
    public double Of(SurfaceClass material) => material switch
    {
        SurfaceClass.Water => 0.003,
        SurfaceClass.Asphalt => 0.03,
        SurfaceClass.Soil => 0.1,
        SurfaceClass.Vegetation => 0.15,
        SurfaceClass.Tree => 0.3,
        SurfaceClass.Concrete => 0.7,
        SurfaceClass.Roof => 0.8,
        SurfaceClass.BuiltUp => 1,
        SurfaceClass.Metal => 1.5,
        _ => 0.1,
    };
}
