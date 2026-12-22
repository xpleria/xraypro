using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>The lowest and highest height of an elevation source in an area, in metres above sea level.</summary>
public sealed record ElevationExtent(double LowestMetres, double HighestMetres);

/// <summary>An elevation source that knows its extremes without loading the area.</summary>
public interface IElevationExtentSource : IElevationSource
{
    /// <summary>Bounds that may be too wide, never too narrow; null where the source has no data.</summary>
    ValueTask<ElevationExtent?> GetExtentAsync(GeoBounds bounds, CancellationToken ct);
}
