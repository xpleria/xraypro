using System.Collections.Immutable;

namespace Xpleria.Xraypro.Core;

/// <summary>Where a value comes from.</summary>
public enum ValueOrigin
{
    /// <summary>Stated in the map.</summary>
    Tagged = 1,

    /// <summary>Measured by a survey.</summary>
    Surveyed,

    /// <summary>Calculated from a floor count.</summary>
    DerivedFromLevels,

    /// <summary>Assumed by a rule.</summary>
    Estimated,
}

/// <summary>A value together with where it comes from.</summary>
/// <param name="Value">The value.</param>
/// <param name="Origin">Kind of origin.</param>
/// <param name="Method">Method or rule that gave it.</param>
/// <param name="SourceId">Source of the data.</param>
/// <param name="StandardError">Expected error in the unit of the value, if known.</param>
public readonly record struct Sourced<T>(
    T Value, ValueOrigin Origin, string Method, string SourceId, double? StandardError);

/// <summary>Buildings counted by the origin of their height.</summary>
/// <param name="Tagged">Stated in the map.</param>
/// <param name="Surveyed">Measured by a survey.</param>
/// <param name="FromLevels">From a floor count.</param>
/// <param name="Estimated">Assumed by a rule.</param>
public sealed record HeightShares(int Tagged, int Surveyed, int FromLevels, int Estimated);

/// <summary>The exact vertical datum of heights, for example "DHHN2016".</summary>
/// <param name="Name">Name of the datum.</param>
public sealed record VerticalDatum(string Name);

/// <summary>Whether heights are of the ground or of whatever stands on it. 0 is refused.</summary>
public enum ElevationKind
{
    /// <summary>Bare ground.</summary>
    Ground = 1,

    /// <summary>Surface with objects.</summary>
    Surface = 2,
}

/// <summary>What happens where only a surface model exists.</summary>
public enum SurfaceModelPolicy
{
    /// <summary>Remove object heights and add buildings on the estimate.</summary>
    EstimateGround = 1,

    /// <summary>Fail.</summary>
    Refuse = 2,

    /// <summary>Use the surface as it is and add no buildings.</summary>
    UseWithoutObjects = 3,
}

/// <summary>How buildings, roads and small objects arrive in a scene. 0 is refused.</summary>
public enum SceneObjects
{
    /// <summary>Each building, road, tree and car by itself.</summary>
    Single = 1,

    /// <summary>
    /// Built-up areas with one assumed height instead of buildings; no roads, tracks, railways, bridges, trees or cars.
    /// Water, land cover and wind machines stay. For wide areas. Where the ground is estimated from a
    /// surface model, that estimate still reads the buildings.
    /// </summary>
    AsAreas = 2,
}

/// <summary>Material of a surface. It holds no radar values.</summary>
public enum SurfaceClass : byte
{
    /// <summary>Ground of which the map says nothing.</summary>
    UnknownGround,

    /// <summary>Soil.</summary>
    Soil,

    /// <summary>Grass and other low growth, also the ground of a wood whose trees stand in the scene.</summary>
    Vegetation,

    /// <summary>Water.</summary>
    Water,

    /// <summary>Asphalt.</summary>
    Asphalt,

    /// <summary>Concrete.</summary>
    Concrete,

    /// <summary>Roofing.</summary>
    Roof,

    /// <summary>Metal.</summary>
    Metal,

    /// <summary>A built-up area whose single objects are merged.</summary>
    BuiltUp,

    /// <summary>Trees, and a wood whose trees are not in the scene one by one.</summary>
    Tree,
}

/// <summary>Form of a roof.</summary>
public enum RoofShape
{
    /// <summary>Flat.</summary>
    Flat = 1,

    /// <summary>Two slopes and two gables.</summary>
    Gabled,

    /// <summary>Four slopes with a ridge.</summary>
    Hipped,

    /// <summary>Slopes that meet in one point.</summary>
    Pyramidal,

    /// <summary>One slope.</summary>
    Skillion,
}

/// <summary>Kind of a standing object. 0 is refused.</summary>
public enum PropKind
{
    /// <summary>A tree.</summary>
    Tree = 1,

    /// <summary>A parked car.</summary>
    Car = 2,

    /// <summary>A wind turbine.</summary>
    WindTurbine = 3,

    /// <summary>A windmill.</summary>
    Windmill = 4,
}

/// <summary>A point of an outline in the scene's local frame.</summary>
/// <param name="EastMetres">East of the origin.</param>
/// <param name="NorthMetres">North of the origin.</param>
public readonly record struct PlanePoint(float EastMetres, float NorthMetres);

/// <summary>The stable identity of a map object, for example "osm:way/123".</summary>
/// <param name="Value">The text; ordered by ordinal comparison.</param>
public readonly record struct FeatureId(string Value);

/// <summary>
/// A building or a part of one. Heights are up in the scene's frame, not above sea level.
/// </summary>
public sealed record Solid
{
    /// <summary>Identity of the map object; may be missing in a hand-built scene.</summary>
    public FeatureId? Id { get; init; }

    /// <summary>
    /// Footprint, counter-clockwise, the first point not repeated at the end. An outline that crosses
    /// itself is not refused here: the scene source repairs or drops it, triangulation refuses it.
    /// </summary>
    public required ImmutableArray<PlanePoint> Outline { get; init; }

    /// <summary>Courtyards, clockwise.</summary>
    public ImmutableArray<ImmutableArray<PlanePoint>> Holes { get; init; } = [];

    /// <summary>Lowest ground under the building.</summary>
    public required float BaseUpMetres { get; init; }

    /// <summary>Where the walls of a raised part begin; null means at the base.</summary>
    public Sourced<float>? UndersideUpMetres { get; init; }

    /// <summary>Highest point, roof included.</summary>
    public required Sourced<float> TopUpMetres { get; init; }

    /// <summary>Form of the roof.</summary>
    public required Sourced<RoofShape> Roof { get; init; }

    /// <summary>Part of the height that is roof.</summary>
    public required Sourced<float> RoofHeightMetres { get; init; }

    /// <summary>Which way the roof falls or runs; null means by rule.</summary>
    public double? RoofDirectionDegrees { get; init; }
}

/// <summary>One cross-section of a bridge deck.</summary>
/// <param name="Left">Left edge, seen along the course.</param>
/// <param name="Right">Right edge.</param>
/// <param name="UpMetres">Height of the deck's top, up in the scene's frame.</param>
public readonly record struct DeckSection(PlanePoint Left, PlanePoint Right, float UpMetres);

/// <summary>The deck of a bridge, as a row of cross-sections.</summary>
public sealed record BridgeDeck
{
    /// <summary>Identity of the map object; may be missing in a hand-built scene.</summary>
    public FeatureId? Id { get; init; }

    /// <summary>At least two sections along the course.</summary>
    public required Sourced<ImmutableArray<DeckSection>> Sections { get; init; }

    /// <summary>Thickness of the deck.</summary>
    public required Sourced<float> ThicknessMetres { get; init; }

    /// <summary>Material of the top; sides and underside are concrete.</summary>
    public required SurfaceClass Class { get; init; }
}

/// <summary>An area of one material on the terrain. Later patches of the scene win.</summary>
public sealed record SurfacePatch
{
    /// <summary>Identity of the map object; may be missing in a hand-built scene.</summary>
    public FeatureId? Id { get; init; }

    /// <summary>Material.</summary>
    public required SurfaceClass Class { get; init; }

    /// <summary>
    /// Outline, counter-clockwise, the first point not repeated at the end. An outline that crosses
    /// itself is not refused here: the scene source repairs or drops it, triangulation refuses it.
    /// </summary>
    public required ImmutableArray<PlanePoint> Outline { get; init; }

    /// <summary>Parts left out, clockwise.</summary>
    public ImmutableArray<ImmutableArray<PlanePoint>> Holes { get; init; } = [];

    /// <summary>Where the outline comes from; estimated if a width was assumed.</summary>
    public required ValueOrigin OutlineOrigin { get; init; }

    /// <summary>
    /// Mean height of the objects of a built-up area, and of no other class. On a surface model, which holds the
    /// objects already, it is null.
    /// </summary>
    public float? MeanObjectHeightMetres { get; init; }
}

/// <summary>A standing object. A prop source gives no base height; the scene source sets it.</summary>
public sealed record Prop
{
    /// <summary>Kind.</summary>
    public required PropKind Kind { get; init; }

    /// <summary>Place on the ground.</summary>
    public required GeoPoint Position { get; init; }

    /// <summary>Size along the orientation.</summary>
    public required double LengthMetres { get; init; }

    /// <summary>Size across it.</summary>
    public required double WidthMetres { get; init; }

    /// <summary>Height above the ground.</summary>
    public required double HeightMetres { get; init; }

    /// <summary>Where the sizes come from; estimated if any of the three is.</summary>
    public required ValueOrigin SizeOrigin { get; init; }

    /// <summary>Direction from true north.</summary>
    public required double OrientationDegrees { get; init; }

    /// <summary>Ground height above mean sea level.</summary>
    public double? BaseHeightMetres { get; init; }
}
