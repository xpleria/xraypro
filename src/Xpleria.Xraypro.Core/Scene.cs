using System.Collections.Immutable;
using System.Globalization;

namespace Xpleria.Xraypro.Core;

/// <summary>Where a terrain came from.</summary>
/// <param name="SourceId">Source.</param>
/// <param name="DatasetVersion">Edition of the data.</param>
/// <param name="Method">Method of estimation, for example "ground/2", or null.</param>
public sealed record TerrainOrigin(string SourceId, string DatasetVersion, string? Method);

/// <summary>A terrain with its origin.</summary>
/// <param name="Frame">The frame the grid is in; it may differ from the one the request named.</param>
/// <param name="Terrain">Heights.</param>
/// <param name="Origin">Where they came from.</param>
/// <param name="Credits">Credits of the data.</param>
/// <param name="Notices">Limits of the result.</param>
public sealed record TerrainResult(
    LocalFrame Frame, TerrainGrid Terrain, TerrainOrigin Origin, CreditSet Credits, ImmutableArray<Notice> Notices);

/// <summary>How a scene was made.</summary>
public sealed record SceneReport
{
    /// <summary>Origin of the terrain.</summary>
    public required TerrainOrigin Terrain { get; init; }

    /// <summary>Buildings by the origin of their height.</summary>
    public required HeightShares BuildingHeights { get; init; }

    /// <summary>Share of the margin that was filled.</summary>
    public required double FilledMarginShare { get; init; }

    /// <summary>Seeds that had an influence.</summary>
    public required ImmutableArray<SeedUse> Seeds { get; init; }

    /// <summary>Limits of the scene.</summary>
    public required ImmutableArray<Notice> Notices { get; init; }
}

/// <summary>The open, changeable form of a scene, for building one by hand.</summary>
public sealed class SceneParts
{
    /// <summary>Local frame of the geometry.</summary>
    public LocalFrame? Frame { get; set; }

    /// <summary>Terrain.</summary>
    public TerrainGrid? Terrain { get; set; }

    /// <summary>Buildings.</summary>
    public IList<Solid> Solids { get; } = [];

    /// <summary>Bridge decks.</summary>
    public IList<BridgeDeck> Bridges { get; } = [];

    /// <summary>Roads, water and land cover.</summary>
    public IList<SurfacePatch> Surfaces { get; } = [];

    /// <summary>Trees, cars and wind machines.</summary>
    public IList<Prop> Props { get; } = [];

    /// <summary>Credits; <see cref="CreditSet.None"/> for synthetic data.</summary>
    public CreditSet? Credits { get; set; }

    /// <summary>How the scene was made; a hand-built scene may leave it empty.</summary>
    public SceneReport? Report { get; set; }
}

/// <summary>Terrain and the objects on it. Checked once by <see cref="Create"/> and then unchangeable.</summary>
public sealed class Scene
{
    private Scene()
    {
    }

    /// <summary>Local frame of the geometry.</summary>
    public required LocalFrame Frame { get; init; }

    /// <summary>Terrain.</summary>
    public required TerrainGrid Terrain { get; init; }

    /// <summary>Buildings.</summary>
    public required ImmutableArray<Solid> Solids { get; init; }

    /// <summary>Bridge decks.</summary>
    public required ImmutableArray<BridgeDeck> Bridges { get; init; }

    /// <summary>Roads, water and land cover.</summary>
    public required ImmutableArray<SurfacePatch> Surfaces { get; init; }

    /// <summary>Trees, cars and wind machines.</summary>
    public required ImmutableArray<Prop> Props { get; init; }

    /// <summary>Credits of everything in the scene.</summary>
    public required CreditSet Credits { get; init; }

    /// <summary>How the scene was made.</summary>
    public required SceneReport Report { get; init; }

    /// <summary>Checks the parts and copies them into a scene.</summary>
    /// <exception cref="InvalidRequestException">A part is missing or impossible.</exception>
    public static Scene Create(SceneParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        LocalFrame frame = parts.Frame ?? throw Missing(nameof(parts.Frame));
        TerrainGrid terrain = parts.Terrain ?? throw Missing(nameof(parts.Terrain));
        CreditSet credits = parts.Credits ?? throw Missing(nameof(parts.Credits));

        ImmutableArray<Solid> solids = [.. parts.Solids.Select(Copy)];
        ImmutableArray<BridgeDeck> bridges = [.. parts.Bridges.Select(Copy)];
        ImmutableArray<SurfacePatch> surfaces = [.. parts.Surfaces.Select(patch => Copy(patch, terrain))];
        ImmutableArray<Prop> props = [.. parts.Props.Select(Checked)];

        if (terrain is SurfaceGrid && solids.Length > 0)
        {
            throw new InvalidRequestException(nameof(parts.Terrain), "buildings need a ground grid, not a surface model.");
        }

        SceneReport report = parts.Report ?? new SceneReport
        {
            Terrain = new TerrainOrigin("hand-built", "1", null),
            BuildingHeights = new HeightShares(0, 0, 0, 0),
            FilledMarginShare = 0,
            Seeds = [],
            Notices = [],
        };
        if (report.Terrain is null || report.BuildingHeights is null || report.Seeds.IsDefault || report.Notices.IsDefault)
        {
            throw Missing(nameof(parts.Report));
        }

        Require.Finite(report.FilledMarginShare, nameof(parts.Report));

        return new Scene
        {
            Frame = frame,
            Terrain = terrain,
            Solids = solids,
            Bridges = bridges,
            Surfaces = surfaces,
            Props = props,
            Credits = credits,
            Report = report with { Seeds = Copy(report.Seeds), Notices = Copy(report.Notices) },
        };
    }

    private static Solid Copy(Solid solid)
    {
        const string Field = nameof(SceneParts.Solids);
        if (solid is null)
        {
            throw Missing(Field);
        }

        Identity(solid.Id, Field);
        ImmutableArray<PlanePoint> outline = Ring(solid.Outline, counterClockwise: true, Field);
        ImmutableArray<ImmutableArray<PlanePoint>> holes = Holes(solid.Holes, Field);

        Require.Finite(solid.BaseUpMetres, Field);
        Number(solid.TopUpMetres, Field);
        Number(solid.RoofHeightMetres, Field);
        Origin(solid.Roof, Field);
        Defined(solid.Roof.Value, Field);
        Require.Finite(solid.RoofDirectionDegrees, Field);
        if (solid.UndersideUpMetres is Sourced<float> underside)
        {
            Number(underside, Field);
            if (underside.Value < solid.BaseUpMetres)
            {
                throw new InvalidRequestException(Field, "an underside at or above the base is expected.");
            }
        }

        float top = solid.TopUpMetres.Value;
        float walls = solid.UndersideUpMetres?.Value ?? solid.BaseUpMetres;
        float roof = solid.RoofHeightMetres.Value;
        if (!(top > walls && top > solid.BaseUpMetres))
        {
            throw new InvalidRequestException(Field, "a top above the underside and the base is expected.");
        }

        if (!(roof >= 0 && roof <= top - walls) || (solid.Roof.Value == RoofShape.Flat && roof > 0))
        {
            string body = solid.UndersideUpMetres is null ? "base" : "underside";
            string name = solid.Id is FeatureId id ? $" of {id.Value}" : string.Empty;
            throw new InvalidRequestException(Field, string.Create(
                CultureInfo.InvariantCulture,
                $"a roof height from 0 to the body's height, 0 for a flat roof, is expected; the {solid.Roof.Value} roof{name} is {roof} m high, the top at {top} m, the {body} at {walls} m."));
        }

        return solid with { Outline = outline, Holes = holes };
    }

    private static BridgeDeck Copy(BridgeDeck bridge)
    {
        const string Field = nameof(SceneParts.Bridges);
        if (bridge is null)
        {
            throw Missing(Field);
        }

        Identity(bridge.Id, Field);
        Defined(bridge.Class, Field);
        Origin(bridge.Sections, Field);
        Number(bridge.ThicknessMetres, Field);
        if (!(bridge.ThicknessMetres.Value > 0))
        {
            throw new InvalidRequestException(Field, "a thickness above 0 is expected.");
        }

        ImmutableArray<DeckSection> sections = bridge.Sections.Value;
        if (sections.IsDefault || sections.Length < 2)
        {
            throw new InvalidRequestException(Field, "at least two cross-sections are expected.");
        }

        foreach (DeckSection section in sections)
        {
            Finite(Field, section.Left.EastMetres, section.Left.NorthMetres,
                section.Right.EastMetres, section.Right.NorthMetres, section.UpMetres);
        }

        return bridge with { Sections = bridge.Sections with { Value = Copy(sections) } };
    }

    private static SurfacePatch Copy(SurfacePatch patch, TerrainGrid terrain)
    {
        const string Field = nameof(SceneParts.Surfaces);
        if (patch is null)
        {
            throw Missing(Field);
        }

        Identity(patch.Id, Field);
        Defined(patch.Class, Field);
        Defined(patch.OutlineOrigin, Field);
        ImmutableArray<PlanePoint> outline = Ring(patch.Outline, counterClockwise: true, Field);
        ImmutableArray<ImmutableArray<PlanePoint>> holes = Holes(patch.Holes, Field);

        Require.Finite(patch.MeanObjectHeightMetres, Field);
        if (patch.MeanObjectHeightMetres.HasValue && terrain is SurfaceGrid)
        {
            throw new InvalidRequestException(Field, "a surface model holds the objects already; no mean object height.");
        }

        if (patch.MeanObjectHeightMetres.HasValue != (patch.Class == SurfaceClass.BuiltUp && terrain is GroundGrid)
            || patch.MeanObjectHeightMetres < 0)
        {
            throw new InvalidRequestException(Field, "a mean object height is expected for a built-up area on ground and for no other.");
        }

        return patch with { Outline = outline, Holes = holes };
    }

    private static Prop Checked(Prop prop)
    {
        const string Field = nameof(SceneParts.Props);
        if (prop is null)
        {
            throw Missing(Field);
        }

        Defined(prop.Kind, Field);
        Defined(prop.SizeOrigin, Field);
        prop.Position.Check(Field);
        Require.Positive(prop.LengthMetres, Field);
        Require.Positive(prop.WidthMetres, Field);
        Require.Positive(prop.HeightMetres, Field);
        Require.Finite(prop.OrientationDegrees, Field);
        Require.Finite(Require.Given(prop.BaseHeightMetres, Field), Field);
        return prop;
    }

    private static ImmutableArray<T> Copy<T>(ImmutableArray<T> items) => ImmutableArray.Create(items.AsSpan());

    private static void Identity(FeatureId? id, string field)
    {
        if (id is FeatureId given && string.IsNullOrEmpty(given.Value))
        {
            throw new InvalidRequestException(field, "an identity with a text, or none, is expected.");
        }
    }

    private static void Defined<T>(T value, string field)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new InvalidRequestException(field, $"a defined {typeof(T).Name} is expected.");
        }
    }

    private static void Number(Sourced<float> value, string field)
    {
        Origin(value, field);
        Require.Finite(value.Value, field);
    }

    private static void Origin<T>(Sourced<T> value, string field)
    {
        Defined(value.Origin, field);
        if (value.Method is null || value.SourceId is null)
        {
            throw new InvalidRequestException(field, "a method and a source are expected for a value with an origin.");
        }

        Require.Finite(value.StandardError, field);
    }

    private static InvalidRequestException Missing(string field) => new(field, "a value is expected.");

    private static ImmutableArray<PlanePoint> Ring(ImmutableArray<PlanePoint> outline, bool counterClockwise, string field)
    {
        if (outline.IsDefault || outline.Length < 3)
        {
            throw new InvalidRequestException(field, "an outline of at least three points is expected.");
        }

        foreach (PlanePoint point in outline)
        {
            Finite(field, point.EastMetres, point.NorthMetres);
        }

        if (outline[0] == outline[^1])
        {
            throw new InvalidRequestException(field, "an outline that does not repeat its first point is expected.");
        }

        double twiceArea = 0;
        for (int i = 0; i < outline.Length; i++)
        {
            PlanePoint a = outline[i];
            PlanePoint b = outline[(i + 1) % outline.Length];
            twiceArea += ((double)a.EastMetres * b.NorthMetres) - ((double)b.EastMetres * a.NorthMetres);
        }

        if (counterClockwise ? !(twiceArea > 0) : !(twiceArea < 0))
        {
            throw new InvalidRequestException(field, "a counter-clockwise outline with clockwise holes is expected.");
        }

        return Copy(outline);
    }

    private static ImmutableArray<ImmutableArray<PlanePoint>> Holes(
        ImmutableArray<ImmutableArray<PlanePoint>> holes, string field)
    {
        if (holes.IsDefault)
        {
            throw new InvalidRequestException(field, "a list of holes is expected, which may be empty.");
        }

        return [.. holes.Select(hole => Ring(hole, counterClockwise: false, field))];
    }

    private static void Finite(string field, params ReadOnlySpan<float> values)
    {
        foreach (float value in values)
        {
            Require.Finite(value, field);
        }
    }
}
