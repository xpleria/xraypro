using System.Collections.Immutable;

namespace Xpleria.Xraypro.Core;

/// <summary>Where a terrain came from.</summary>
/// <param name="SourceId">Source.</param>
/// <param name="DatasetVersion">Edition of the data.</param>
/// <param name="Method">Method of estimation, for example "ground/1", or null.</param>
public sealed record TerrainOrigin(string SourceId, string DatasetVersion, string? Method);

/// <summary>A terrain with its origin.</summary>
/// <param name="Terrain">Heights.</param>
/// <param name="Origin">Where they came from.</param>
/// <param name="Credits">Credits of the data.</param>
/// <param name="Notices">Limits of the result.</param>
public sealed record TerrainResult(
    TerrainGrid Terrain, TerrainOrigin Origin, CreditSet Credits, ImmutableArray<Notice> Notices);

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

        if (parts.Solids.Any(solid => solid is null || string.IsNullOrEmpty(solid.Id.Value)))
        {
            throw new InvalidRequestException(nameof(parts.Solids), "solids with an identity are expected.");
        }

        // Ties between surfaces depend on the order.
        ImmutableArray<Solid> solids = [.. parts.Solids.OrderBy(solid => solid.Id.Value, StringComparer.Ordinal)];
        for (int i = 1; i < solids.Length; i++)
        {
            if (solids[i].Id == solids[i - 1].Id)
            {
                throw new InvalidRequestException(nameof(parts.Solids), $"an identity is used twice: {solids[i].Id.Value}.");
            }
        }
        ImmutableArray<BridgeDeck> bridges = [.. parts.Bridges];
        ImmutableArray<SurfacePatch> surfaces = [.. parts.Surfaces];
        ImmutableArray<Prop> props = [.. parts.Props];

        if (terrain is SurfaceGrid && solids.Length > 0)
        {
            throw new InvalidRequestException(nameof(parts.Terrain), "buildings need a ground grid, not a surface model.");
        }

        foreach (Solid solid in solids)
        {
            const string Field = nameof(parts.Solids);
            Outline(solid.Outline, Field);
            Holes(solid.Holes, Field);
            Winding(solid.Outline, counterClockwise: true, Field);
            foreach (ImmutableArray<PlanePoint> hole in solid.Holes)
            {
                Winding(hole, counterClockwise: false, Field);
            }

            Finite(Field, solid.BaseHeightMetres, solid.UndersideHeightMetres,
                solid.TopHeightMetres.Value, solid.RoofHeightMetres);
            Origin(solid.TopHeightMetres, Field);
            Origin(solid.Roof, Field);
        }

        foreach (BridgeDeck bridge in bridges)
        {
            const string Field = nameof(parts.Bridges);
            ArgumentNullException.ThrowIfNull(bridge, Field);
            Outline(bridge.Outline, Field);
            if (bridge.DeckHeights.IsDefault || bridge.DeckHeights.Length != bridge.Outline.Length)
            {
                throw new InvalidRequestException(Field, "one deck height for each point of the outline is expected.");
            }

            Finite(Field, [.. bridge.DeckHeights, bridge.ThicknessMetres.Value]);
            Origin(bridge.ThicknessMetres, Field);
        }

        foreach (SurfacePatch patch in surfaces)
        {
            const string Field = nameof(parts.Surfaces);
            ArgumentNullException.ThrowIfNull(patch, Field);
            Outline(patch.Outline, Field);
            Holes(patch.Holes, Field);
            Finite(Field, patch.MeanObjectHeightMetres ?? 0);
        }

        foreach (Prop prop in props)
        {
            const string Field = nameof(parts.Props);
            ArgumentNullException.ThrowIfNull(prop, Field);
            prop.Position.Check(Field);
            Require.Finite(prop.HeightMetres, Field);
            Require.Finite(prop.WidthMetres, Field);
            Require.Finite(prop.OrientationDegrees, Field);
            Require.Finite(prop.BaseHeightMetres, Field);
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
            Report = report,
        };
    }

    private static void Winding(ImmutableArray<PlanePoint> ring, bool counterClockwise, string field)
    {
        if (ring[0] == ring[^1])
        {
            throw new InvalidRequestException(field, "an outline that does not repeat its first point is expected.");
        }

        double twiceArea = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            PlanePoint a = ring[i];
            PlanePoint b = ring[(i + 1) % ring.Length];
            twiceArea += ((double)a.EastMetres * b.NorthMetres) - ((double)b.EastMetres * a.NorthMetres);
        }

        if (counterClockwise ? !(twiceArea > 0) : !(twiceArea < 0))
        {
            throw new InvalidRequestException(field, "a counter-clockwise outline with clockwise holes is expected.");
        }
    }

    private static void Origin<T>(Sourced<T> value, string field)
    {
        if (value.Method is null || value.SourceId is null)
        {
            throw new InvalidRequestException(field, "a method and a source are expected for a value with an origin.");
        }

        Require.Finite(value.StandardError, field);
    }

    private static InvalidRequestException Missing(string field) => new(field, "a value is expected.");

    private static void Outline(ImmutableArray<PlanePoint> outline, string field)
    {
        if (outline.IsDefault || outline.Length < 3)
        {
            throw new InvalidRequestException(field, "an outline of at least three points is expected.");
        }

        foreach (PlanePoint point in outline)
        {
            Finite(field, point.EastMetres, point.NorthMetres);
        }
    }

    private static void Holes(ImmutableArray<ImmutableArray<PlanePoint>> holes, string field)
    {
        if (holes.IsDefault)
        {
            throw new InvalidRequestException(field, "a list of holes is expected, which may be empty.");
        }

        foreach (ImmutableArray<PlanePoint> hole in holes)
        {
            Outline(hole, field);
        }
    }

    private static void Finite(string field, params ReadOnlySpan<float> values)
    {
        foreach (float value in values)
        {
            Require.Finite(value, field);
        }
    }
}
