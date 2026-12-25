using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Material of the ground, for any size of terrain and pixel.</summary>
public sealed class ClassGridTests
{
    private static PlanePoint[] Box(float west, float east, float south, float north) =>
        [new(west, south), new(east, south), new(east, north), new(west, north)];

    private static SurfacePatch Patch(SurfaceClass material, PlanePoint[] outline, params PlanePoint[][] holes) => new()
    {
        Class = material,
        Outline = [.. outline],
        Holes = [.. holes.Select(hole => (System.Collections.Immutable.ImmutableArray<PlanePoint>)[.. hole])],
        OutlineOrigin = ValueOrigin.Tagged,
    };

    // Level ground with two corners on each side.
    private static ClassGrid Grid(double west, double south, double side, double spacing, params SurfacePatch[] patches)
    {
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(west, south, side, 2, 2), new float[4], new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        foreach (SurfacePatch patch in patches)
        {
            parts.Surfaces.Add(patch);
        }

        return ClassGrid.Create(Scene.Create(parts), spacing, TestContext.Current.CancellationToken)!;
    }

    // A ring around a place whose corners lie at random distances, so it never crosses itself.
    private static PlanePoint[] Star(Random random, double east, double north, double least, double most, int corners) =>
        [.. Enumerable.Range(0, corners).Select(i =>
        {
            double radius = least + ((most - least) * random.NextDouble());
            (double sine, double cosine) = Math.SinCos(2 * Math.PI * i / corners);
            return new PlanePoint((float)(east + (radius * cosine)), (float)(north + (radius * sine)));
        })];

    [Theory]
    [InlineData(0.37)]
    [InlineData(0.7)]
    [InlineData(3)]
    public void EveryCellHasTheLastPatchThatCoversItsCentre(double spacing)
    {
        var random = new Random(17);
        var patches = new List<SurfacePatch>();
        for (int i = 0; i < 24; i++)
        {
            (double east, double north) = ((180 * random.NextDouble()) - 90, (180 * random.NextDouble()) - 90);
            var material = (SurfaceClass)(1 + (i % 6));
            patches.Add(i % 4 == 3
                ? Patch(material, Box((float)east, (float)east + 45, (float)north, (float)north + 3))
                : Patch(
                    material, Star(random, east, north, 15, 60, 5 + (4 * i)),
                    [.. Star(random, east, north, 2, 12, 7).AsEnumerable().Reverse()]));
        }

        ClassGrid grid = Grid(-100.3, -97.1, 201, spacing, [.. patches]);
        int cells = 0;
        for (int row = (int)Math.Ceiling(-97.1 / spacing); (row + 1) * spacing < 103.9; row++)
        {
            for (int column = (int)Math.Ceiling(-100.3 / spacing); (column + 1) * spacing < 100.7; column++)
            {
                (double east, double north) = ((column + 0.5) * spacing, (row + 0.5) * spacing);
                SurfacePatch? last = patches.FindLast(
                    patch => Holds(patch.Outline, east, north) && !patch.Holes.Any(hole => Holds(hole, east, north)));
                if (grid.At(east, north) != (last?.Class ?? SurfaceClass.UnknownGround))
                {
                    Assert.Fail($"row {row}, column {column}: {grid.At(east, north)} instead of {last?.Class}");
                }

                cells++;
            }
        }

        Assert.True(cells > 4000);

        static bool Holds(IReadOnlyList<PlanePoint> ring, double east, double north)
        {
            bool inside = false;
            for (int i = 0; i < ring.Count; i++)
            {
                (PlanePoint a, PlanePoint b) = (ring[i], ring[(i + 1) % ring.Count]);
                inside ^= a.NorthMetres > north != b.NorthMetres > north
                    && a.EastMetres + ((north - a.NorthMetres) / ((double)b.NorthMetres - a.NorthMetres)
                        * ((double)b.EastMetres - a.EastMetres)) < east;
            }

            return inside;
        }
    }

    [Fact]
    public void BuildingItLeavesLittleBehind()
    {
        // 2,500 small patches on 1 x 1 km. The copy of the patches in the scene is counted as well.
        var random = new Random(5);
        SurfacePatch[] patches = [.. Enumerable.Range(0, 2500).Select(i => Patch(
            (SurfaceClass)(1 + (i % 6)), Star(random, (i % 50 * 20) - 490, (i / 50 * 20) - 490, 3, 12, 8)))];
        _ = Grid(-500, -500, 1000, 0.5, patches[..10]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = Grid(-500, -500, 1000, 0.5);
        long scene = GC.GetAllocatedBytesForCurrentThread();
        ClassGrid grid = Grid(-500, -500, 1000, 0.5, patches);
        long built = GC.GetAllocatedBytesForCurrentThread() - scene;
        TestContext.Current.TestOutputHelper!.WriteLine($"{built} bytes for a grid of {grid.SizeBytes}, {scene - before} without patches");
        Assert.InRange(built, grid.SizeBytes, 4 * grid.SizeBytes);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(100)]
    public void ASideThroughCentresGivesTheCellToOnePatch(double side)
    {
        // Cells of 1 m, so centres lie at halves. A patch has the centres on its west and south side, not those on the
        // others. The smaller terrain is a single tile.
        ClassGrid grid = Grid(
            -side / 2, -side / 2, side, 1,
            Patch(SurfaceClass.Water, Box(-2.5f, 0.5f, -1.5f, 1.5f)),
            Patch(SurfaceClass.Asphalt, Box(0.5f, 2.5f, -1.5f, 1.5f)),
            Patch(SurfaceClass.UnknownGround, Box(1.5f, 2.5f, 0.5f, 1.5f)));
        for (int row = -4; row < 4; row++)
        {
            for (int column = -4; column < 4; column++)
            {
                SurfaceClass expected = row is < -2 or > 0 || column is < -3 or > 1 || (row, column) == (0, 1)
                    ? SurfaceClass.UnknownGround
                    : column < 0 ? SurfaceClass.Water : SurfaceClass.Asphalt;
                Assert.True(expected == grid.At(column + 0.5, row + 0.5), $"row {row}, column {column}");
            }
        }
    }

    [Fact]
    public void BeyondTheEdgeTheNearestCellCounts()
    {
        ClassGrid whole = Grid(-50, -50, 100, 1, Patch(SurfaceClass.Water, Box(-60, 60, -60, 60)));
        Assert.Equal(SurfaceClass.Water, whole.At(0, 0));
        Assert.Equal(SurfaceClass.Water, whole.At(1e9, -1e9));
        ClassGrid half = Grid(-50, -50, 100, 1, Patch(SurfaceClass.Water, Box(-60, 0, -60, 60)));
        Assert.Equal(SurfaceClass.Water, half.At(-1e9, 1e9));
        Assert.Equal(SurfaceClass.UnknownGround, half.At(1e9, 1e9));
    }

    [Theory]
    [InlineData(1001, 0.02158)]
    [InlineData(5000, 0.01)]
    [InlineData(2e6, 0.01)]
    [InlineData(1e12, 0.01)]
    public void NoTerrainIsTooWide(double side, double spacing)
    {
        // Water far beyond the terrain, a square of asphalt and a hole of soil in the middle.
        ClassGrid grid = Grid(
            -side / 2, -side / 2, side, spacing,
            Patch(SurfaceClass.Water, Box(-1e13f, 1e13f, -1e13f, 1e13f)),
            Patch(SurfaceClass.Asphalt, Box(-40, 40, -40, 40), [.. Box(-10, 10, -10, 10).AsEnumerable().Reverse()]),
            Patch(SurfaceClass.Soil, Box(-10, 10, -10, 10)));
        double inside = spacing / 2;
        foreach (int sign in new[] { -1, 1 })
        {
            Assert.Equal(SurfaceClass.Soil, grid.At(sign * (10 - inside), 0));
            Assert.Equal(SurfaceClass.Soil, grid.At(0, sign * (10 - inside)));
            Assert.Equal(SurfaceClass.Asphalt, grid.At(sign * (10 + spacing + inside), 0));
            Assert.Equal(SurfaceClass.Asphalt, grid.At(0, sign * (40 - spacing - inside)));
            Assert.Equal(SurfaceClass.Water, grid.At(sign * (40 + spacing + inside), 0));
            Assert.Equal(SurfaceClass.Water, grid.At(sign * side * 0.49, side * 0.49));
        }

        // The memory follows the 400 m of outlines: 40,000 cells of 1 cm, each with a tile's width of 16 beside it.
        Assert.InRange(grid.SizeBytes, 1, 5_000_000);
    }
}
