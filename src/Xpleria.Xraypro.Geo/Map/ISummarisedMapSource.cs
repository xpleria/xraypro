using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>A map source that knows what bounds on the heights of an area need, without reading objects.</summary>
internal interface ISummarisedMapSource : IMapSource
{
    ValueTask<AreaSummary> GetSummaryAsync(GeoBounds area, CancellationToken ct);
}

/// <summary>Upper bounds on what stands in an area, and the ground beyond it that its water and decks depend on.</summary>
internal sealed record AreaSummary(
    double ObjectHeightMetres, int BridgeLayers, double PhysicalHeightMetres, double MappedDeckHeightMetres,
    IReadOnlyList<GeoBounds> GroundBlocks)
{
    // Whether there is sea in the area: the ground there lies at 0 of the elevation datum.
    public bool Sea { get; init; }
}
