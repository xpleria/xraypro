using System.Collections.Immutable;

namespace Xpleria.Xraypro.Core;

/// <summary>Where a value comes from.</summary>
public enum ValueOrigin
{
    /// <summary>Stated in the map.</summary>
    Tagged,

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

/// <summary>Material of a surface. It holds no radar values.</summary>
public enum SurfaceClass : byte
{
    /// <summary>Ground of which the map says nothing.</summary>
    UnknownGround,

    /// <summary>Soil.</summary>
    Soil,

    /// <summary>Vegetation.</summary>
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
}

/// <summary>Form of a roof.</summary>
public enum RoofShape
{
    /// <summary>Flat.</summary>
    Flat,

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

/// <summary>A building or a part of one. Heights are above mean sea level.</summary>
/// <param name="Id">Identity, unique within a scene.</param>
/// <param name="Outline">Footprint, counter-clockwise, the first point not repeated at the end.</param>
/// <param name="Holes">Courtyards, clockwise.</param>
/// <param name="BaseHeightMetres">Ground height it stands on.</param>
/// <param name="UndersideHeightMetres">Where the walls begin; the base unless the part is raised.</param>
/// <param name="TopHeightMetres">Highest point, roof included, with its origin.</param>
/// <param name="Roof">Form of the roof, with its origin.</param>
/// <param name="RoofHeightMetres">Part of the height that is roof.</param>
public sealed record Solid(
    FeatureId Id,
    ImmutableArray<PlanePoint> Outline,
    ImmutableArray<ImmutableArray<PlanePoint>> Holes,
    float BaseHeightMetres,
    float UndersideHeightMetres,
    Sourced<float> TopHeightMetres,
    Sourced<RoofShape> Roof,
    float RoofHeightMetres);

/// <summary>The deck of a bridge.</summary>
/// <param name="Outline">Outline of the deck.</param>
/// <param name="DeckHeights">Height of the deck's top at each point of the outline.</param>
/// <param name="ThicknessMetres">Thickness, with its origin.</param>
/// <param name="DeckHeightOrigin">Where the deck heights come from.</param>
public sealed record BridgeDeck(
    ImmutableArray<PlanePoint> Outline,
    ImmutableArray<float> DeckHeights,
    Sourced<float> ThicknessMetres,
    ValueOrigin DeckHeightOrigin);

/// <summary>An area of one material on the terrain. Later patches of the scene win.</summary>
/// <param name="Class">Material.</param>
/// <param name="Outline">Outline.</param>
/// <param name="Holes">Parts left out.</param>
/// <param name="MeanObjectHeightMetres">Mean height above ground of a merged built-up area.</param>
public sealed record SurfacePatch(
    SurfaceClass Class,
    ImmutableArray<PlanePoint> Outline,
    ImmutableArray<ImmutableArray<PlanePoint>> Holes,
    float? MeanObjectHeightMetres = null);

/// <summary>A standing object. A prop source gives no base height; the scene source sets it.</summary>
/// <param name="Kind">Kind.</param>
/// <param name="Position">Place on the ground.</param>
/// <param name="HeightMetres">Height above the ground.</param>
/// <param name="WidthMetres">Width.</param>
/// <param name="OrientationDegrees">Direction from true north.</param>
/// <param name="BaseHeightMetres">Ground height above mean sea level.</param>
public sealed record Prop(
    PropKind Kind,
    GeoPoint Position,
    double HeightMetres,
    double WidthMetres,
    double OrientationDegrees,
    double? BaseHeightMetres = null);
