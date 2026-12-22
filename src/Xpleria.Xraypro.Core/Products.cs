using System.Collections.Immutable;

namespace Xpleria.Xraypro.Core;

/// <summary>Every result of a product.</summary>
public interface IRadarProduct
{
    /// <summary>What is needed to judge the result and to make it again.</summary>
    ProductInfo Info { get; }
}

/// <summary>What every result carries.</summary>
public sealed record ProductInfo
{
    /// <summary>Simulated time of the product.</summary>
    public required DateTimeOffset Time { get; init; }

    /// <summary>Seeds that had an influence.</summary>
    public required IReadOnlyList<SeedUse> Seeds { get; init; }

    /// <summary>Version of the library.</summary>
    public required string LibraryVersion { get; init; }

    /// <summary>The radar, if the product has one.</summary>
    public required PlatformState? Radar { get; init; }

    /// <summary>Datum of the terrain used, if any.</summary>
    public string? VerticalDatum { get; init; }

    /// <summary>Buildings by the origin of their height.</summary>
    public HeightShares? BuildingHeights { get; init; }

    /// <summary>Everything that went into the product; <see cref="CreditSet.None"/> for synthetic input.</summary>
    public required CreditSet Credits { get; init; }

    /// <summary>Rules and tables with their version, for example "height/1".</summary>
    public required IReadOnlyList<string> Profiles { get; init; }

    /// <summary>Limits of the result.</summary>
    public required IReadOnlyList<Notice> Notices { get; init; }
}

/// <summary>Whether a block holds a measurement.</summary>
public enum BlockState : byte
{
    /// <summary>Measured; 0 means nothing there.</summary>
    Valid,

    /// <summary>Not measured.</summary>
    NotObserved,

    /// <summary>Outside the region.</summary>
    OutsideCoverage,
}

/// <summary>What the values of spokes mean.</summary>
public enum SpokeQuantity
{
    /// <summary>Weather.</summary>
    PrecipitationIntensity = 1,

    /// <summary>PPI.</summary>
    EchoIntensity,
}

/// <summary>Values along one beam.</summary>
public sealed record Spoke
{
    /// <summary>Centre azimuth.</summary>
    public required double AzimuthDegrees { get; init; }

    /// <summary>Centre elevation.</summary>
    public required double ElevationDegrees { get; init; }

    /// <summary>Width of the beam.</summary>
    public required double AzimuthOpeningDegrees { get; init; }

    /// <summary>Height of the beam.</summary>
    public required double ElevationOpeningDegrees { get; init; }

    /// <summary>Near edge of the first block, slant range.</summary>
    public required double StartRangeMetres { get; init; }

    /// <summary>Length of a block.</summary>
    public required double BlockLengthMetres { get; init; }

    /// <summary>Values from 0 to 1023.</summary>
    public required ReadOnlyMemory<ushort> Blocks { get; init; }

    /// <summary>State of each block; null means every block is valid.</summary>
    public ReadOnlyMemory<BlockState>? States { get; init; }
}

/// <summary>The spokes of one scan.</summary>
public sealed record SpokeSet : IRadarProduct
{
    /// <summary>What the values mean.</summary>
    public required SpokeQuantity Quantity { get; init; }

    /// <summary>Opening of the whole sector.</summary>
    public required double SectorAngleDegrees { get; init; }

    /// <summary>Opening of one spoke.</summary>
    public required double BeamWidthDegrees { get; init; }

    /// <summary>Step from one spoke to the next.</summary>
    public required double SpokeSpacingDegrees { get; init; }

    /// <summary>The spokes.</summary>
    public required ImmutableArray<Spoke> Spokes { get; init; }

    /// <inheritdoc/>
    public required ProductInfo Info { get; init; }
}
