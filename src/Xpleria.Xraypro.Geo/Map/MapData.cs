using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>The kinds of map features a request can ask for.</summary>
[Flags]
public enum MapLayers
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Buildings and building parts.</summary>
    Buildings = 1,

    /// <summary>Roads, paths, railways and waterway lines.</summary>
    Roads = 2,

    /// <summary>Bridge outlines.</summary>
    Bridges = 4,

    /// <summary>Water areas and coastlines.</summary>
    Water = 8,

    /// <summary>Land cover and squares.</summary>
    LandCover = 16,

    /// <summary>Car parks.</summary>
    Parking = 32,

    /// <summary>Single trees.</summary>
    Trees = 64,

    /// <summary>Wind turbines and windmills.</summary>
    WindPower = 128,

    /// <summary>Everything.</summary>
    All = 255,
}

/// <summary>A source of map features.</summary>
public interface IMapSource
{
    /// <summary>Who the data come from.</summary>
    SourceDescriptor Descriptor { get; }

    /// <summary>Every feature of the layers that touches the bounds, complete and not cut.</summary>
    ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct);
}

/// <summary>The features of one answer. Tags are already read; nothing raw is left.</summary>
public sealed class MapData
{
    /// <summary>Buildings; a building with parts holds them.</summary>
    public ImmutableArray<MapBuilding> Buildings { get; init; } = [];

    /// <summary>Roads, paths, railways and waterway lines.</summary>
    public ImmutableArray<MapWay> Ways { get; init; } = [];

    /// <summary>Mapped bridge outlines.</summary>
    public ImmutableArray<MapBridgeOutline> BridgeOutlines { get; init; } = [];

    /// <summary>Land cover, squares and car parks.</summary>
    public ImmutableArray<MapArea> Areas { get; init; } = [];

    /// <summary>Water areas, each with its whole outline.</summary>
    public ImmutableArray<WaterBody> Water { get; init; } = [];

    /// <summary>Trees, wind turbines and windmills mapped as points.</summary>
    public ImmutableArray<MapPoint> Points { get; init; } = [];

    /// <summary>Coastline ways, land on the left.</summary>
    public ImmutableArray<ImmutableArray<GeoPoint>> Coastlines { get; init; } = [];

    /// <summary>Credits of the data.</summary>
    public CreditSet Credits { get; init; } = CreditSet.None;

    /// <summary>What was skipped or assumed.</summary>
    public ImmutableArray<Notice> Notices { get; init; } = [];
}

/// <summary>An area: an outer ring and its holes. No ring repeats its first point.</summary>
public sealed class MapPolygon
{
    /// <summary>The outer ring.</summary>
    public required ImmutableArray<GeoPoint> Outer { get; init; }

    /// <summary>Holes in it.</summary>
    public ImmutableArray<ImmutableArray<GeoPoint>> Holes { get; init; } = [];
}

/// <summary>A building or a building part.</summary>
public sealed class MapBuilding
{
    /// <summary>Stable identity, for example "osm:way/123".</summary>
    public required FeatureId Id { get; init; }

    /// <summary>The footprint.</summary>
    public required MapPolygon Area { get; init; }

    /// <summary>The building value, "yes" if none says more; a part without one has the outline's.</summary>
    public string Type { get; init; } = "yes";

    /// <summary>Total height, roof included.</summary>
    public double? HeightMetres { get; init; }

    /// <summary>Height of the underside above the base.</summary>
    public double? MinHeightMetres { get; init; }

    /// <summary>Floors above ground without the roof.</summary>
    public int? Levels { get; init; }

    /// <summary>Floors below ground.</summary>
    public int? UndergroundLevels { get; init; }

    /// <summary>Floors below the underside.</summary>
    public int? MinLevel { get; init; }

    /// <summary>The mapped roof shape, or the nearest supported one.</summary>
    public RoofShape? Roof { get; init; }

    /// <summary>The mapped shape was not supported and Roof is the nearest one.</summary>
    public bool RoofIsApproximated { get; init; }

    /// <summary>Mapped roof height.</summary>
    public double? RoofHeightMetres { get; init; }

    /// <summary>Mapped roof angle.</summary>
    public double? RoofAngleDegrees { get; init; }

    /// <summary>Mapped floors in the roof.</summary>
    public double? RoofLevels { get; init; }

    /// <summary>Azimuth towards which the roof falls.</summary>
    public double? RoofDirectionDegrees { get; init; }

    /// <summary>Its parts; if there are any, they are drawn and the outline is not.</summary>
    public ImmutableArray<MapBuilding> Parts { get; init; } = [];
}

/// <summary>What a way is.</summary>
public enum MapWayKind
{
    /// <summary>A road or path.</summary>
    Road = 1,

    /// <summary>A railway track.</summary>
    Railway,

    /// <summary>A tram track.</summary>
    Tram,

    /// <summary>A stream, river or canal drawn as a line.</summary>
    Waterway,
}

/// <summary>A road, path, track or waterway line.</summary>
public sealed class MapWay
{
    /// <summary>Stable identity.</summary>
    public required FeatureId Id { get; init; }

    /// <summary>What it is.</summary>
    public required MapWayKind Kind { get; init; }

    /// <summary>The highway, railway or waterway value.</summary>
    public required string Class { get; init; }

    /// <summary>The line; ways that meet share a point exactly.</summary>
    public required ImmutableArray<GeoPoint> Line { get; init; }

    /// <summary>Mapped width.</summary>
    public double? WidthMetres { get; init; }

    /// <summary>Mapped lane count.</summary>
    public int? Lanes { get; init; }

    /// <summary>Runs on a bridge.</summary>
    public bool Bridge { get; init; }

    /// <summary>Runs in a tunnel.</summary>
    public bool Tunnel { get; init; }

    /// <summary>The layer; 1 for a bridge and 0 otherwise if none is mapped.</summary>
    public int Layer { get; init; }

    /// <summary>The real clearance over this way, from maxheight:physical.</summary>
    public double? MaxPhysicalHeightMetres { get; init; }
}

/// <summary>A mapped bridge outline.</summary>
public sealed class MapBridgeOutline
{
    /// <summary>Stable identity.</summary>
    public required FeatureId Id { get; init; }

    /// <summary>The outline.</summary>
    public required MapPolygon Area { get; init; }

    /// <summary>Mapped height of the top of the deck.</summary>
    public double? HeightMetres { get; init; }

    /// <summary>Mapped layer.</summary>
    public int? Layer { get; init; }
}

/// <summary>What an area is, in the order in which later ones lie over earlier ones.</summary>
public enum MapAreaKind
{
    /// <summary>Land cover.</summary>
    LandCover = 1,

    /// <summary>A square.</summary>
    Square,

    /// <summary>A car park.</summary>
    Parking,
}

/// <summary>Land cover, a square or a car park.</summary>
public sealed class MapArea
{
    /// <summary>Stable identity.</summary>
    public required FeatureId Id { get; init; }

    /// <summary>What it is.</summary>
    public required MapAreaKind Kind { get; init; }

    /// <summary>Its surface.</summary>
    public required SurfaceClass Class { get; init; }

    /// <summary>Its outline.</summary>
    public required MapPolygon Area { get; init; }
}

/// <summary>What a point is.</summary>
public enum MapPointKind
{
    /// <summary>A single tree.</summary>
    Tree = 1,

    /// <summary>A wind turbine.</summary>
    WindTurbine,

    /// <summary>A windmill.</summary>
    Windmill,
}

/// <summary>A tree, wind turbine or windmill mapped as a point.</summary>
public sealed class MapPoint
{
    /// <summary>Stable identity.</summary>
    public required FeatureId Id { get; init; }

    /// <summary>What it is.</summary>
    public required MapPointKind Kind { get; init; }

    /// <summary>Where it is.</summary>
    public required GeoPoint Position { get; init; }

    /// <summary>Mapped height; for a turbine the highest point of the rotor.</summary>
    public double? HeightMetres { get; init; }

    /// <summary>Mapped hub height.</summary>
    public double? HubHeightMetres { get; init; }

    /// <summary>Mapped rotor diameter.</summary>
    public double? RotorDiameterMetres { get; init; }
}
