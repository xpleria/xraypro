using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

public sealed class SceneMeshTests
{
    private static readonly PlanePoint[] Square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];
    private static readonly PlanePoint[] Yard = [new(3, 3), new(3, 7), new(7, 7), new(7, 3)];

    private static PlanePoint[] Divide(PlanePoint[] outline, params PlanePoint[][] holes) =>
        Triangulation.Divide(outline, holes, "Solids", "osm:way/1", TestContext.Current.CancellationToken);

    // Two sides from south to north with many points each, so that every side is compared with all others. The two sides
    // that cross lie farthest east and are compared last.
    private static PlanePoint[] LadderWithACrossingAtItsEnd(int points)
    {
        float top = points * 0.01f;
        return
        [
            .. Enumerable.Range(0, points).Select(i => new PlanePoint(1, i * 0.01f)),
            new(2, top + 1), new(3, top + 3), new(2, top + 3), new(3, top + 1), new(4, top + 1), new(4, top + 9), new(0, top + 9),
            .. Enumerable.Range(0, points).Select(i => new PlanePoint(0, (points - 1 - i) * 0.01f)),
        ];
    }

    // A circle with a notch, and a hole that touches both ends of the notch. No sides cross, but the hole's side from one end
    // to the other lies outside, and it is looked at last.
    private static (PlanePoint[] Outline, PlanePoint[] Hole) HoleAcrossANotchAtItsEnd(int points)
    {
        static PlanePoint On(double radius, double angle) => new((float)(radius * Math.Cos(angle)), (float)(radius * Math.Sin(angle)));
        IEnumerable<double> angles = Enumerable.Range(0, points).Select(i => 0.2 + (((2 * Math.PI) - 0.4) * i / (points - 1)));
        PlanePoint[] ends = [On(100, -0.1), On(100, 0.1)];
        return ([.. angles.Select(angle => On(100, angle)), ends[0], On(80, 0), ends[1]],
            [.. angles.Reverse().Select(angle => On(50, angle)), ends[1], ends[0]]);
    }

    // Each outline has a fault that is found last, after about 30 times as much work as fits into the time before the
    // cancelling. Work that goes on after it ends with the refusal of the outline instead. A slow computer changes nothing.
    [Theory]
    [InlineData("ground")]
    [InlineData("building")]
    [InlineData("hole")]
    public async Task CheckingALongOutlineCanBeCancelled(string kind)
    {
        // Without cancelling the fault is found.
        Assert.Throws<InvalidRequestException>(() => SceneMesh.Create(Long(kind, 100), 0.5, TestContext.Current.CancellationToken));

        Scene scene = Long(kind, 40_000);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Task.Run(() => SceneMesh.Create(scene, 0.5, stop.Token), CancellationToken.None));
    }

    private static Scene Long(string kind, int points)
    {
        Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-200, -200, 400, 2, 2), new float[4], new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        (PlanePoint[] outline, PlanePoint[] hole) = kind == "hole"
            ? HoleAcrossANotchAtItsEnd(points)
            : (LadderWithACrossingAtItsEnd(points), []);
        if (kind == "ground")
        {
            parts.Surfaces.Add(new SurfacePatch { Class = SurfaceClass.Asphalt, Outline = [.. outline], OutlineOrigin = ValueOrigin.Estimated });
        }
        else
        {
            parts.Solids.Add(new Solid
            {
                Outline = [.. outline], Holes = kind == "hole" ? [[.. hole]] : [], BaseUpMetres = -1,
                TopUpMetres = From(10f), Roof = From(RoofShape.Flat), RoofHeightMetres = From(0f),
            });
        }

        return Scene.Create(parts);
    }

    private static double Covered(PlanePoint[] corners) =>
        corners.Chunk(3).Sum(triangle => Triangulation.Area(triangle));

    private static bool Inside(ReadOnlySpan<PlanePoint> ring, double east, double north)
    {
        bool inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            (PlanePoint a, PlanePoint b) = (ring[i], ring[j]);
            if (a.NorthMetres > north != b.NorthMetres > north
                && east < (((double)b.EastMetres - a.EastMetres) * (north - a.NorthMetres) / ((double)b.NorthMetres - a.NorthMetres)) + a.EastMetres)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    [Fact]
    public void TrianglesCoverTheOutlineOnceAndLeaveTheHoleOpen()
    {
        var random = new Random(5);
        for (int run = 0; run < 300; run++)
        {
            // A star around a centre up to 14 km from the origin, with a hole that keeps clear of its sides.
            double e = (random.NextDouble() - 0.5) * 20000, n = (random.NextDouble() - 0.5) * 20000;
            int count = random.Next(3, 40);
            PlanePoint On(double angle, double radius) =>
                new((float)(e + (radius * Math.Cos(angle))), (float)(n + (radius * Math.Sin(angle))));
            PlanePoint[] outline = [.. Enumerable.Range(0, count).Select(i =>
                On(2 * Math.PI * i / count, 10 + (30 * random.NextDouble())))];
            PlanePoint[] hole = [.. Enumerable.Range(0, 5).Select(i => On(-2 * Math.PI * i / 5, 2))];

            PlanePoint[] corners = Divide(outline, hole);

            Assert.All(corners.Chunk(3), triangle => Assert.True(Triangulation.Area(triangle) >= 0));
            Assert.Equal(Triangulation.Area(outline) + Triangulation.Area(hole), Covered(corners), 2);
            for (int k = 0; k < 40; k++)
            {
                double x = e + ((random.NextDouble() - 0.5) * 80), y = n + ((random.NextDouble() - 0.5) * 80);
                int found = corners.Chunk(3).Count(triangle => Inside(triangle, x, y));
                Assert.Equal(Inside(outline, x, y) && !Inside(hole, x, y) ? 1 : 0, found);
            }
        }
    }

    [Fact]
    public void OutlinesThatCrossOrHolesOutsideAreRefusedByName()
    {
        PlanePoint[] bow = [new(0, 0), new(4, 0), new(1, 3), new(3, 3)];
        PlanePoint[] bowThroughAPoint = [new(0, 0), new(5, 5), new(10, 5), new(5, 5), new(5, 9), new(0, 9)];
        PlanePoint[] twice = [.. Square, .. Square];
        PlanePoint[] Moved(float east) => [.. Yard.Select(p => p with { EastMetres = p.EastMetres + east })];
        PlanePoint[] smaller = [new(4, 4), new(4, 6), new(6, 6), new(6, 4)];

        foreach (Action action in new Action[]
        {
            () => Divide(bow),
            () => Divide(twice),
            () => Divide(Square, Moved(5)),
            () => Divide(Square, Moved(20)),
            () => Divide(Square, Yard, smaller),
        })
        {
            var refusal = Assert.Throws<InvalidRequestException>(action);
            Assert.Equal("Solids", refusal.Field);
            Assert.Contains("osm:way/1", refusal.Message, StringComparison.Ordinal);
        }

        // Sides that only touch are no crossing.
        Assert.Equal(Triangulation.Area(bowThroughAPoint), Covered(Divide(bowThroughAPoint)), 3);
    }

    [Fact]
    public void AnyOutlineEndsInTrianglesOrARefusal()
    {
        var random = new Random(9);
        int refused = 0;
        int divided = 0;
        for (int run = 0; run < 5000; run++)
        {
            // Whole numbers make coincident points and overlapping sides common.
            PlanePoint[] ring = [.. Enumerable.Range(0, random.Next(3, 9)).Select(_ =>
                new PlanePoint(random.Next(6), random.Next(6)))];
            if (Triangulation.Area(ring) < 0)
            {
                Array.Reverse(ring);
            }

            try
            {
                Assert.Equal(Triangulation.Area(ring), Covered(Divide(ring)), 1);
                divided++;
            }
            catch (InvalidRequestException)
            {
                refused++;
            }
        }

        Assert.True(refused > 500 && divided > 500, $"{refused} refused, {divided} divided");
    }

    private static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);

    private static Scene Town(params Solid[] solids) => Town(parts =>
    {
        foreach (Solid solid in solids)
        {
            parts.Solids.Add(solid);
        }
    });

    private static Scene Town(Action<SceneParts> fill)
    {
        float[] ground = new float[21 * 21];
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-50, -50, 5, 21, 21), ground, new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        fill(parts);
        return Scene.Create(parts);
    }

    private static Solid Block(PlanePoint[] outline, params PlanePoint[][] holes) => new()
    {
        Id = new FeatureId("osm:way/7"),
        Outline = [.. outline],
        Holes = [.. holes.Select(hole => (System.Collections.Immutable.ImmutableArray<PlanePoint>)[.. hole])],
        BaseUpMetres = -1,
        TopUpMetres = From(20f),
        Roof = From(RoofShape.Flat),
        RoofHeightMetres = From(0f),
    };

    private static async Task<(RayHit Hit, Face? Face)> Look(SceneMesh mesh, Vector3 from, Vector3 to)
    {
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, CancellationToken.None);
        var hits = new RayHit[1];
        Ray[] rays = [new(from, 0, Vector3.Normalize(to - from), 1000)];
        await scene.TraceAsync(rays, hits, RayQuery.Nearest, CancellationToken.None);
        int face = hits[0].IsMiss ? -1 : mesh.FaceOf(hits[0].PrimitiveId);
        return (hits[0], face < 0 ? null : mesh.Faces[face]);
    }

    [Fact]
    public async Task RaysMeetRoofYardAndWallsWithTheirNormals()
    {
        SceneMesh mesh = SceneMesh.Create(Town(Block(Square, Yard)), 1, TestContext.Current.CancellationToken);

        (RayHit roof, Face? onRoof) = await Look(mesh, new(1, 1, 100), new(1, 1, 0));
        Assert.Equal(80, roof.Distance, 3);
        Assert.Equal(new Face(SurfaceClass.Roof, Vector3.UnitZ), onRoof);

        (RayHit yard, Face? inYard) = await Look(mesh, new(5, 5, 100), new(5, 5, 0));
        Assert.Equal(100, yard.Distance, 3);
        Assert.Null(inYard);

        // From outside each side, and from inside the yard: the normal always points to the viewer.
        var inside = new Vector3(5, 5, 10);
        foreach (Vector3 side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY })
        {
            (RayHit outer, Face? wall) = await Look(mesh, inside + (30 * side), inside);
            Assert.Equal(25, outer.Distance, 3);
            Assert.Equal(new Face(SurfaceClass.Concrete, side), wall);

            (RayHit inner, Face? yardWall) = await Look(mesh, inside, inside + (30 * side));
            Assert.Equal(2, inner.Distance, 3);
            Assert.Equal(new Face(SurfaceClass.Concrete, -side), yardWall);
        }
    }

    [Fact]
    public async Task ARaisedPartIsClosedFromBelow()
    {
        Solid raised = Block(Square) with { UndersideUpMetres = From(8f) };
        SceneMesh mesh = SceneMesh.Create(Town(raised), 1, TestContext.Current.CancellationToken);
        (RayHit hit, Face? face) = await Look(mesh, new(5, 5, 1), new(5, 5, 50));
        Assert.Equal(7, hit.Distance, 3);
        Assert.Equal(new Face(SurfaceClass.Concrete, -Vector3.UnitZ), face);
        Assert.True((await Look(mesh, new(-20, 5, 4), new(30, 5, 4))).Hit.IsMiss);
    }

    [Fact]
    public void TheRefusalNamesTheObjectOrItsPlace()
    {
        PlanePoint[] bow = [new(0, 0), new(4, 0), new(1, 3), new(3, 3)];
        Solid broken = Block(bow);
        Assert.Contains("osm:way/7", Assert.Throws<InvalidRequestException>(
            () => SceneMesh.Create(Town(Block(Square), broken), 1, TestContext.Current.CancellationToken)).Message, StringComparison.Ordinal);
        Assert.Contains("entry 1 of the list", Assert.Throws<InvalidRequestException>(
            () => SceneMesh.Create(Town(Block(Square), broken with { Id = null }), 1, TestContext.Current.CancellationToken)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASmallHoleOutsideItsOutlineIsRefused()
    {
        // 5 x 5 cm: too small for the comparison of the areas.
        PlanePoint[] Small(float east, float north) =>
            [new(east, north), new(east, north + 0.05f), new(east + 0.05f, north + 0.05f), new(east + 0.05f, north)];
        Assert.NotEmpty(Divide(Square, Small(5, 5)));
        Assert.NotEmpty(Divide(Square, Yard, Small(1, 1)));
        Assert.Throws<InvalidRequestException>(() => Divide(Square, Small(12, 5)));
        Assert.Throws<InvalidRequestException>(() => Divide(Square, Yard, Small(5, 5)));

        // A hole in a notch of the outline, so between its corners but not inside.
        PlanePoint[] notched = [new(0, 0), new(5, 0.1f), new(5.1f, 0), new(10, 0), new(10, 10), new(0, 10), new(-1, 5)];
        PlanePoint[] shallow = [new(0, 0), new(5, 0.1f), new(10, 0), new(10, 10), new(0, 10)];
        Assert.NotEmpty(Divide(notched));
        PlanePoint[] inNotch = [new(4.9f, 0.01f), new(5, 0.05f), new(5.1f, 0.01f)];
        Assert.Throws<InvalidRequestException>(() => Divide(shallow, inNotch));

        // Holes with two corners exactly on a side: half of each lies beyond it.
        PlanePoint[] Across(float east) =>
            [new(east, 4), new(east - 0.05f, 4.05f), new(east, 4.1f), new(east + 0.05f, 4.05f)];
        Assert.NotEmpty(Divide(Square, Across(5)));
        Assert.Throws<InvalidRequestException>(() => Divide(Square, Across(0)));
        Assert.Throws<InvalidRequestException>(() => Divide(Square, Across(10)));
        Assert.Throws<InvalidRequestException>(() => Divide(Square, Yard, Across(3)));
        Assert.Throws<InvalidRequestException>(() => Divide(Square, Yard, Across(7)));

        // All corners on the outline or inside, but one side runs across a notch.
        PlanePoint[] nick = [new(0, 0), new(5, 0), new(5.05f, 0.05f), new(5.1f, 0), new(10, 0), new(10, 10), new(0, 10)];
        PlanePoint[] acrossNick = [new(5, 0), new(5.05f, 1), new(5.1f, 0)];
        Assert.Throws<InvalidRequestException>(() => Divide(nick, acrossNick));

        // A hole that only touches its outline is good.
        PlanePoint[] touching = [new(0, 4), new(0, 6), new(2, 5)];
        Assert.NotEmpty(Divide(Square, touching));
    }

    [Fact]
    public void BridgesAndObjectsBeyondAnySceneAreRefusedByName()
    {
        foreach (float far in new[] { 3e6f, 1e38f })
        {
            Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);
            Scene bridge = Town(parts => parts.Bridges.Add(new BridgeDeck
            {
                Sections = From<System.Collections.Immutable.ImmutableArray<DeckSection>>(
                    [new(new(-4, 0), new(4, 0), 5), new(new(-4, far), new(4, far), 7)]),
                ThicknessMetres = From(1f),
                Class = SurfaceClass.Asphalt,
            }));
            Scene thing = Town(parts => parts.Props.Add(new Prop
            {
                Kind = PropKind.Car, Position = new GeoPoint(50, 9), BaseHeightMetres = 0, LengthMetres = far,
                WidthMetres = 2, HeightMetres = 2, SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 0,
            }));
            foreach (Scene scene in new[] { bridge, thing })
            {
                var refusal = Assert.Throws<InvalidRequestException>(
                    () => SceneMesh.Create(scene, 1, TestContext.Current.CancellationToken));
                Assert.Contains("entry 0 of the list", refusal.Message, StringComparison.Ordinal);
                Assert.Contains("1000 km", refusal.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void CoordinatesBeyondAnySceneAreRefusedByName()
    {
        foreach (float far in new[] { 3e6f, 1e38f, float.NaN })
        {
            var refusal = Assert.Throws<InvalidRequestException>(() => Divide([new(0, 0), new(far, 0), new(0, 10)]));
            Assert.Contains("osm:way/1", refusal.Message, StringComparison.Ordinal);
            Assert.Contains("1000 km", refusal.Message, StringComparison.Ordinal);
        }
    }
}
