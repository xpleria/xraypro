using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Weather;

/// <summary>Where it rains and how hard.</summary>
public interface IWeatherField
{
    /// <summary>The seed the field comes from; null for a field without one, for example recorded weather.</summary>
    ulong? Seed { get; }

    /// <summary>
    /// Intensity from 0 to 1 on the library's own scale, or <see cref="float.NaN"/> where it is not known.
    /// It is called from several threads at once.
    /// </summary>
    float IntensityAt(in GeoPosition position, DateTimeOffset time);
}

/// <summary>Options of the built-in <see cref="WeatherField"/>.</summary>
public sealed record WeatherFieldOptions
{
    /// <summary>Seed of rain areas and storm cells.</summary>
    public ulong Seed { get; init; }
}

/// <summary>One weather scan. Either the aircraft's identity or the radar's state is given.</summary>
public sealed record WeatherRequest
{
    /// <summary>Identity of the aircraft, found through the platform source.</summary>
    public string? PlatformId { get; init; }

    /// <summary>State of the radar, for use without a platform source.</summary>
    public PlatformState? Radar { get; init; }

    /// <summary>Time of the scan; without it the radar state's time, or now for an identity.</summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>Sector and beam width.</summary>
    public required Scan Scan { get; init; }

    /// <summary>Length of a block along a spoke; without it <see cref="WeatherRadarOptions.BlockLengthMetres"/>.</summary>
    public double? BlockLengthMetres { get; init; }
}

/// <summary>Options of <see cref="WeatherRadar"/>.</summary>
public sealed record WeatherRadarOptions
{
    /// <summary>Block length of a request that names none.</summary>
    public double BlockLengthMetres { get; init; } = 250;

    /// <summary>Spokes of one request, over all rows.</summary>
    public int MaximumSpokes { get; init; } = 3_600;

    /// <summary>Blocks of one request, over all spokes.</summary>
    public int MaximumBlocks { get; init; } = 10_000_000;

    /// <summary>Clock for a request by aircraft identity without a time.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}
