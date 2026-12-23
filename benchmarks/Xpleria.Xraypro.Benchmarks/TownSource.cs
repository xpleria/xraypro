using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>
/// An invented town without end, of which every request gets the part it asks for: rolling ground at 1 m with slopes of
/// about 5 degrees (standard deviation) and 741 buildings per square kilometre, each of three parts with gabled roofs.
/// </summary>
/// <param name="mastTop">Top of a mast 6 m wide in the middle from west to east; 0 means none.</param>
/// <param name="mastNorth">How far north of the middle it stands. It is in the scene wherever it stands.</param>
internal sealed class TownSource(float mastTop = 0, double mastNorth = 0) : ISceneSource
{
    // One building in each square of this side: 741 per square kilometre.
    private const double Lot = 36.736;

    private static readonly TerrainOrigin Origin = new("invented", "1", null);

    public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
        new(new HeightExtent(-28, 28, Math.Max(42, mastTop)));

    public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
        new(new TerrainResult(request.Frame, Terrain(request), Origin, CreditSet.None, []));

    public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
    {
        TerrainGrid terrain = Terrain(request);
        var parts = new SceneParts
        {
            Frame = request.Frame, Terrain = terrain, Credits = CreditSet.None,
            Report = new SceneReport
            {
                Terrain = Origin, BuildingHeights = new HeightShares(0, 0, 0, 0), FilledMarginShare = 0, Seeds = [], Notices = [],
            },
        };
        (int west, int south, int east, int north) = Whole(request, Lot);
        for (int row = south; row < north; row++)
        {
            for (int column = west; column < east; column++)
            {
                AddBuilding(parts, column, row);
            }
        }

        if (mastTop > 0)
        {
            parts.Solids.Add(new Solid
            {
                Outline =
                [
                    new(0, (float)mastNorth), new(6, (float)mastNorth), new(6, (float)mastNorth + 6), new(0, (float)mastNorth + 6),
                ],
                BaseUpMetres = -28,
                TopUpMetres = new Sourced<float>(mastTop, ValueOrigin.Tagged, "invented", "invented", null),
                RoofHeightMetres = new Sourced<float>(0, ValueOrigin.Tagged, "invented", "invented", null),
                Roof = new Sourced<RoofShape>(RoofShape.Flat, ValueOrigin.Tagged, "invented", "invented", null),
            });
        }

        return new ValueTask<Scene>(Scene.Create(parts));
    }

    // The loaded area in whole steps from the frame's origin.
    private static (int West, int South, int East, int North) Whole(SceneRequest request, double step)
    {
        GeoBounds area = request.LoadedArea;
        LocalPoint[] corners = [.. new[]
        {
            new GeoPoint(area.SouthDegrees, area.WestDegrees), new(area.SouthDegrees, area.EastDegrees),
            new(area.NorthDegrees, area.WestDegrees), new(area.NorthDegrees, area.EastDegrees),
        }.Select(point => request.Frame.ToLocal(
            new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)))];
        return (
            (int)Math.Floor(corners.Min(c => c.EastMetres) / step), (int)Math.Floor(corners.Min(c => c.NorthMetres) / step),
            (int)Math.Ceiling(corners.Max(c => c.EastMetres) / step), (int)Math.Ceiling(corners.Max(c => c.NorthMetres) / step));
    }

    private static GroundGrid Terrain(SceneRequest request)
    {
        (int west, int south, int east, int north) = Whole(request, 1);
        var layout = new TerrainLayout(west, south, 1, east - west + 1, north - south + 1);
        var heights = new float[layout.Columns * layout.Rows];
        Parallel.For(0, layout.Rows, row =>
        {
            for (int column = 0; column < layout.Columns; column++)
            {
                heights[(row * layout.Columns) + column] =
                    Ground(west + column, south + row) + (0.1f * (Chance(west + column, south + row, 0) - 0.5f));
            }
        });
        return GroundGrid.Create(layout, heights, new VerticalDatum("invented"));
    }

    private static float Ground(float east, float north) =>
        (12 * MathF.Sin((east / 100) + 0.5f)) + (12 * MathF.Sin(north / 110)) + (3 * MathF.Sin((east + north) / 45));

    private static void AddBuilding(SceneParts parts, int column, int row)
    {
        double east = (column + 0.3 + (0.4 * Chance(column, row, 1))) * Lot;
        double north = (row + 0.3 + (0.4 * Chance(column, row, 2))) * Lot;
        (double sin, double cos) = Math.SinCos(Chance(column, row, 3) * Math.PI);
        float foot = Ground((float)east, (float)north) - 2;
        Add(0, 0, 12, 9, 12 + (4 * Chance(column, row, 4)), 4);
        Add(0, 7, 5, 6, 8, 2);
        Add(14, 0, 6, 3, 5, 0.5f);

        // A part with its middle at a place along and across the building.
        void Add(double along, double across, double length, double width, float height, float roof)
        {
            PlanePoint At(double a, double b) =>
                new((float)(east + (a * cos) - (b * sin)), (float)(north + (a * sin) + (b * cos)));
            ImmutableArray<PlanePoint> outline =
            [
                At(along - (length / 2), across - (width / 2)), At(along + (length / 2), across - (width / 2)),
                At(along + (length / 2), across + (width / 2)), At(along - (length / 2), across + (width / 2)),
            ];
            parts.Solids.Add(new Solid
            {
                Outline = outline,
                BaseUpMetres = foot,
                TopUpMetres = new Sourced<float>(foot + height, ValueOrigin.Tagged, "invented", "invented", null),
                RoofHeightMetres = new Sourced<float>(roof, ValueOrigin.Tagged, "invented", "invented", null),
                Roof = new Sourced<RoofShape>(RoofShape.Gabled, ValueOrigin.Tagged, "invented", "invented", null),
            });
        }
    }

    // A number from 0 to 1 that belongs to a place, whatever is loaded around it.
    private static float Chance(int column, int row, uint use)
    {
        uint x = ((uint)column * 0x9E3779B1u) ^ ((uint)row * 0x85EBCA77u) ^ (use * 0xC2B2AE3Du);
        x = (x ^ (x >> 15)) * 0x2C1B3C6Du;
        x = (x ^ (x >> 12)) * 0x297A2D39u;
        return (x ^ (x >> 15)) / (float)uint.MaxValue;
    }
}
