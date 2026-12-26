using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Roofs, bridges, standing objects and the material of the ground.</summary>
public sealed class SceneShapeTests
{
    private static readonly LocalFrame Frame = new(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));

    private static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);

    // 10 m high, of which 4 m are roof.
    private static Solid House(RoofShape shape, double? direction, PlanePoint[] outline, params PlanePoint[][] holes) => new()
    {
        Outline = [.. outline],
        Holes = [.. holes.Select(hole => (System.Collections.Immutable.ImmutableArray<PlanePoint>)[.. hole])],
        BaseUpMetres = -1,
        TopUpMetres = From(10f),
        Roof = From(shape),
        RoofHeightMetres = From(4f),
        RoofDirectionDegrees = direction,
    };

    private static PlanePoint[] Box(float west, float east, float south, float north) =>
        [new(west, south), new(east, south), new(east, north), new(west, north)];

    private static SceneMesh Mesh(Action<SceneParts> fill, double classSpacing = 0.5)
    {
        var parts = new SceneParts
        {
            Frame = Frame,
            Terrain = GroundGrid.Create(new TerrainLayout(-100, -100, 10, 21, 21), new float[21 * 21], new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        fill(parts);
        return SceneMesh.Create(Scene.Create(parts), classSpacing, TestContext.Current.CancellationToken);
    }

    private static async Task<(RayHit Hit, Vector3 At)[]> Look(SceneMesh mesh, params (Vector3 From, Vector3 To)[] looks)
    {
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, CancellationToken.None);
        Ray[] rays = [.. looks.Select(look => new Ray(look.From, 0, Vector3.Normalize(look.To - look.From), 1000))];
        var hits = new RayHit[rays.Length];
        await scene.TraceAsync(rays, hits, RayQuery.Nearest, CancellationToken.None);
        return [.. hits.Select((hit, i) => (hit, hit.IsMiss ? default : rays[i].Origin + (hit.Distance * rays[i].Direction)))];
    }

    private static async Task<float[]> Heights(SceneMesh mesh, params (float East, float North)[] places) =>
        [.. (await Look(mesh, [.. places.Select(p => (new Vector3(p.East, p.North, 200), new Vector3(p.East, p.North, 0)))]))
            .Select(look => look.At.Z)];

    // 10 m from west to east, 20 m from south to north, so the slopes fall west and east. Worked out by hand.
    [Theory]
    [InlineData(RoofShape.Gabled, null, 10, 8, 8, 10, 8)]
    [InlineData(RoofShape.Hipped, null, 10, 8, 8, 8, 8)]
    [InlineData(RoofShape.Pyramidal, null, 10, 8, 8, 7, 7)]
    [InlineData(RoofShape.Skillion, null, 8, 9, 7, 8, 9)]
    [InlineData(RoofShape.Skillion, 270.0, 8, 7, 9, 8, 7)]
    [InlineData(RoofShape.Skillion, 0.0, 8, 8, 8, 9.5, 9.5)]
    [InlineData(RoofShape.Gabled, 0.0, 10, 10, 10, 7, 7)]
    [InlineData(RoofShape.Hipped, 180.0, 10, 8, 8, 7, 7)]
    public async Task RoofsHaveTheHeightsOfTheirForm(
        RoofShape shape, double? direction, double middle, double west, double east, double south, double southWest)
    {
        SceneMesh mesh = Mesh(parts => parts.Solids.Add(House(shape, direction, Box(0, 10, 0, 20))));
        float[] found = await Heights(mesh, (5, 10), (2.5f, 10), (7.5f, 10), (5, 2.5f), (2.5f, 2.5f));
        double[] expected = [middle, west, east, south, southWest];
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], found[i], 3);
        }
    }

    [Theory]
    [InlineData(float.Epsilon)]
    [InlineData(1e-15f)]
    [InlineData(4e-7f)]
    public async Task ARoofTooLowToTellFromAFlatOneIsFlat(float rise)
    {
        foreach (RoofShape shape in new[] { RoofShape.Gabled, RoofShape.Hipped, RoofShape.Pyramidal, RoofShape.Skillion })
        {
            Solid house = House(shape, null, Box(0, 10, 0, 20)) with { RoofHeightMetres = From(rise) };
            SceneMesh mesh = Mesh(parts => parts.Solids.Add(house));
            float[] found = await Heights(mesh, (5, 10), (1, 1), (9, 19));
            Assert.All(found, height => Assert.Equal(10, height, 4));
            Assert.Null(RoofForm.Of(house, Triangulation.Divide(house.Outline, [], "", "", TestContext.Current.CancellationToken)));
        }

        // A millimetre is a roof.
        Solid low = House(RoofShape.Gabled, null, Box(0, 10, 0, 20)) with { RoofHeightMetres = From(0.001f) };
        Assert.NotNull(RoofForm.Of(low, Triangulation.Divide(low.Outline, [], "", "", TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task TheRidgeFollowsATurnedBuilding()
    {
        // The same house turned by 30 degrees clockwise.
        (double sine, double cosine) = Math.SinCos(30 * Math.PI / 180);
        PlanePoint On(double across, double along) =>
            new((float)((across * cosine) + (along * sine)), (float)((along * cosine) - (across * sine)));
        SceneMesh mesh = Mesh(parts => parts.Solids.Add(
            House(RoofShape.Gabled, null, [On(0, 0), On(10, 0), On(10, 20), On(0, 20)])));
        PlanePoint[] places = [On(5, 1), On(5, 19), On(2.5, 5), On(7.5, 15)];
        float[] found = await Heights(mesh, [.. places.Select(p => (p.EastMetres, p.NorthMetres))]);
        Assert.Equal([10, 10, 8, 8], found.Select(height => Math.Round(height, 2)));
    }

    // Facing east and west, turned a little either way as another scene's frame would turn it.
    [Theory]
    [InlineData(10, 20)]
    [InlineData(12, 12)]
    public void ATurnedFrameKeepsTheSideToWhichARoofFalls(double wide, double deep)
    {
        double[] heights = [.. new[] { -0.03, 0, 0.03 }.Select(degrees =>
        {
            (double sine, double cosine) = Math.SinCos(degrees * Math.PI / 180);
            PlanePoint On(double east, double north) =>
                new((float)((east * cosine) + (north * sine)), (float)((north * cosine) - (east * sine)));
            Solid solid = House(RoofShape.Skillion, null, [On(0, 0), On(wide, 0), On(wide, deep), On(0, deep)]);
            return RoofForm.Of(solid, Triangulation.Divide(solid.Outline, [], "", "", TestContext.Current.CancellationToken))!.Height(new PlanPoint(1, deep / 2));
        })];
        Assert.InRange(heights.Max() - heights.Min(), 0, 0.02);
    }

    [Fact]
    public async Task ARoofOnAnAngledHouseReachesTheStatedTop()
    {
        // The middle of the enclosing square, (10, 10), lies outside the house. Its highest point is (10, 6), at 0.6 of
        // the rise, so every height above the eaves at 6 m is divided by 0.6.
        PlanePoint[] angled = [new(0, 0), new(20, 0), new(20, 6), new(6, 6), new(6, 20), new(0, 20)];
        SceneMesh mesh = Mesh(parts => parts.Solids.Add(House(RoofShape.Pyramidal, null, angled)));
        Assert.Equal(10, mesh.HighestMetres, 3);
        float[] found = await Heights(mesh, (10, 5.99f), (5, 3), (15, 3), (3, 15), (10, 1.5f));
        double[] expected = [9.993, 8, 8, 8, 7];
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], found[i], 2);
        }
    }

    [Fact]
    public async Task NoRoofLeavesAGapOnAnyOutline()
    {
        var random = new Random(3);
        RoofShape[] shapes = [RoofShape.Gabled, RoofShape.Hipped, RoofShape.Pyramidal, RoofShape.Skillion];
        for (int run = 0; run < 200; run++)
        {
            // A star with a courtyard; its rays from the centre meet the outline once.
            int count = random.Next(3, 14);
            double[] radius = [.. Enumerable.Range(0, count).Select(_ => 8 + (20 * random.NextDouble()))];
            PlanePoint On(double angle, double r) => new((float)(r * Math.Cos(angle)), (float)(r * Math.Sin(angle)));
            Solid solid = House(
                shapes[run % 4], run % 3 == 0 ? random.Next(360) : null,
                [.. Enumerable.Range(0, count).Select(i => On(2 * Math.PI * i / count, radius[i]))],
                [.. Enumerable.Range(0, 4).Select(i => On(-Math.PI * i / 2, 1))]);
            SceneMesh mesh = Mesh(parts => parts.Solids.Add(solid));
            RoofForm roof = RoofForm.Of(
                solid, Triangulation.Divide(solid.Outline, [.. solid.Holes.Select(hole => (IReadOnlyList<PlanePoint>)hole)], "", "",
                TestContext.Current.CancellationToken))!;
            PlanePoint origin = solid.Outline[0];

            // Straight down onto the roof, and from all sides to a point inside the walls.
            var looks = new List<(Vector3 From, Vector3 To)>();
            for (int k = 0; k < 300; k++)
            {
                double angle = 2 * Math.PI * random.NextDouble();
                PlanePoint inside = On(angle, 1.05 + (1.9 * random.NextDouble()));
                var target = new Vector3(inside.EastMetres, inside.NorthMetres, 5);
                looks.Add((target with { Z = 200 }, target));
                double away = 2 * Math.PI * random.NextDouble();
                looks.Add((new Vector3((float)(80 * Math.Cos(away)), (float)(80 * Math.Sin(away)), 60 * random.NextSingle()), target));
            }

            (RayHit Hit, Vector3 At)[] found = await Look(mesh, [.. looks]);
            for (int k = 0; k < found.Length; k++)
            {
                Assert.True(!found[k].Hit.IsMiss && mesh.FaceOf(found[k].Hit.PrimitiveId) >= 0, $"run {run}, ray {k}");
                float way = Vector3.Distance(looks[k].From, looks[k].To);
                Assert.True(found[k].Hit.Distance < way, $"run {run}, ray {k} went through");
                if (k % 2 == 0)
                {
                    PlanPoint at = RoofForm.Relative(new PlanePoint(looks[k].To.X, looks[k].To.Y), origin);
                    Assert.InRange(found[k].At.Z - roof.Height(at), -0.002, 0.002);
                }
            }

            Assert.All(mesh.Geometry.Vertices.ToArray(), vertex => Assert.InRange(vertex.Z, -1.001f, 10.001f));
            Assert.Equal(10, mesh.HighestMetres, 3);
        }
    }

    [Fact]
    public async Task ABridgeCarriesItsHeightsAndIsOpenBelow()
    {
        // From south to north, 8 m wide, rising from 5 to 7 m, then level with a bend to the east.
        var deck = new BridgeDeck
        {
            Sections = From<System.Collections.Immutable.ImmutableArray<DeckSection>>(
            [
                new(new(-4, 0), new(4, 0), 5), new(new(-4, 20), new(4, 20), 7), new(new(16, 40), new(24, 40), 7),
            ]),
            ThicknessMetres = From(1f),
            Class = SurfaceClass.Asphalt,
        };
        SceneMesh mesh = Mesh(parts => parts.Bridges.Add(deck));
        Assert.Equal([5.5, 6, 7, 7, 0], (await Heights(mesh, (0, 5), (3, 10), (0, 20), (10, 30), (10, 5))).Select(h => Math.Round(h, 3)));

        (RayHit Hit, Vector3 At)[] looks = await Look(
            mesh,
            (new(0, 10, 1), new(0, 10, 50)),       // from below
            (new(-50, 10, 3), new(50, 10, 3)),     // through under the deck
            (new(-50, 10, 5.5f), new(50, 10, 5.5f)), // onto the left side
            (new(50, 10, 5.5f), new(-50, 10, 5.5f)), // onto the right side
            (new(0, -50, 4.5f), new(0, 50, 4.5f)), // onto the first end
            (new(20, 90, 6.5f), new(20, 0, 6.5f))); // onto the last end
        Assert.Equal(5, looks[0].At.Z, 3);
        Assert.True(looks[1].Hit.IsMiss);
        Assert.Equal(-4, looks[2].At.X, 3);
        Assert.Equal(4, looks[3].At.X, 3);
        Assert.Equal(0, looks[4].At.Y, 3);
        Assert.Equal(40, looks[5].At.Y, 3);

        // The top has the material of the way, everything else is concrete.
        SurfaceClass Material(RayHit hit) => mesh.ClassOf(hit.PrimitiveId, 0, 0);
        Assert.Equal(SurfaceClass.Asphalt, Material((await Look(mesh, (new(0, 10, 50), new(0, 10, 0))))[0].Hit));
        Assert.All(looks.Where(look => !look.Hit.IsMiss), look => Assert.Equal(SurfaceClass.Concrete, Material(look.Hit)));

        // Every normal points away from the deck.
        Vector3[] outward = [-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitX, -Vector3.UnitY, Vector3.UnitY];
        foreach ((RayHit hit, Vector3 side) in looks.Where(look => !look.Hit.IsMiss).Select(look => look.Hit).Zip(outward))
        {
            Assert.True(Vector3.Dot(mesh.NormalOf(hit.PrimitiveId), side) > 0.9);
        }
    }

    [Theory]
    [InlineData(PropKind.Tree, 6, 5, 12)]
    [InlineData(PropKind.Car, 4.5, 1.8, 1.5)]
    [InlineData(PropKind.WindTurbine, 10, 80, 140)]
    [InlineData(PropKind.Windmill, 8, 8, 15)]
    public void ObjectsStandAtTheirPlaceWithTheirSize(PropKind kind, double length, double width, double height)
    {
        // 3 km east and 2 km north of the origin, where the ground lies 1 m below the frame's plane.
        GeoPosition place = Frame.ToGeographic(new LocalPoint(3000, 2000, -1));
        Prop Facing(double degrees) => new()
        {
            Kind = kind,
            Position = place.Point,
            BaseHeightMetres = place.HeightMetres,
            LengthMetres = length,
            WidthMetres = width,
            HeightMetres = height,
            SizeOrigin = ValueOrigin.Estimated,
            OrientationDegrees = degrees,
        };

        foreach (double degrees in new[] { 0.0, 90 })
        {
            Vector3[] vertices = Mesh(parts => parts.Props.Add(Facing(degrees))).Geometry.Vertices.ToArray();
            double Size(Func<Vector3, float> along) => vertices.Max(along) - vertices.Min(along);
            double ahead = degrees == 0 ? Size(v => v.Y) : Size(v => v.X);
            double across = degrees == 0 ? Size(v => v.X) : Size(v => v.Y);
            Assert.Equal(-1 + height, vertices.Max(v => v.Z), 1);
            Assert.InRange(vertices.Min(v => v.Z), -1 - (0.25 * Math.Max(length, width)) - 0.01, -1);

            // Three blades at 120 degrees span 0.87 of the circle, the sails stand a little in front.
            bool blades = kind is PropKind.WindTurbine or PropKind.Windmill;
            Assert.InRange(ahead, length - 0.02, length + (blades ? 0.13 : 0.02));
            Assert.InRange(across, kind == PropKind.WindTurbine ? 69 : width - 0.02, kind == PropKind.Windmill ? 13.6 : width + 0.02);
            Assert.InRange(vertices.Average(v => v.X), 2985, 3015);
            Assert.InRange(vertices.Average(v => v.Y), 1985, 2015);
        }
    }

    [Fact]
    public void ClosedObjectsHaveNormalsPointingOutwards()
    {
        GeoPoint place = new(50, 9);
        foreach (PropKind kind in new[] { PropKind.Tree, PropKind.Car })
        {
            SceneMesh mesh = Mesh(parts => parts.Props.Add(new Prop
            {
                Kind = kind, Position = place, BaseHeightMetres = 0, LengthMetres = 4, WidthMetres = 3, HeightMetres = 2,
                SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 25,
            }));
            ReadOnlySpan<Vector3> vertices = mesh.Geometry.Vertices.Span;
            for (int i = 0; i < vertices.Length; i += 3)
            {
                Vector3 centre = (vertices[i] + vertices[i + 1] + vertices[i + 2]) / 3;
                Vector3 normal = mesh.NormalOf((uint)i / 3);
                Assert.Equal(1, normal.Length(), 4);
                Assert.Equal(kind == PropKind.Tree ? SurfaceClass.Tree : SurfaceClass.Metal, mesh.ClassOf((uint)i / 3, 0, 0));
                Vector3 outward = normal.Z > 0.99f ? Vector3.UnitZ : centre with { Z = 0 };
                Assert.True(Vector3.Dot(normal, outward) > 0, $"{kind}, triangle {i / 3}");
            }
        }
    }

    private static SurfacePatch Patch(SurfaceClass material, PlanePoint[] outline, params PlanePoint[][] holes) => new()
    {
        Class = material,
        Outline = [.. outline],
        Holes = [.. holes.Select(hole => (System.Collections.Immutable.ImmutableArray<PlanePoint>)[.. hole])],
        OutlineOrigin = ValueOrigin.Tagged,
    };

    [Theory]
    [InlineData("building")]
    [InlineData("bridge")]
    [InlineData("object")]
    [InlineData("patch")]
    public void EachPartOfTheWorkCanBeCancelled(string part)
    {
        var parts = new SceneParts
        {
            Frame = Frame,
            Terrain = GroundGrid.Create(new TerrainLayout(-100, -100, 10, 21, 21), new float[21 * 21], new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        switch (part)
        {
            case "building":
                parts.Solids.Add(House(RoofShape.Gabled, null, Box(0, 10, 0, 20)));
                break;
            case "bridge":
                parts.Bridges.Add(new BridgeDeck
                {
                    Sections = From<System.Collections.Immutable.ImmutableArray<DeckSection>>(
                        [new(new(-4, 0), new(4, 0), 5), new(new(-4, 20), new(4, 20), 7)]),
                    ThicknessMetres = From(1f),
                    Class = SurfaceClass.Asphalt,
                });
                break;
            case "object":
                parts.Props.Add(new Prop
                {
                    Kind = PropKind.WindTurbine, Position = new GeoPoint(50, 9), BaseHeightMetres = 0, LengthMetres = 10,
                    WidthMetres = 80, HeightMetres = 140, SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = 0,
                });
                break;
            default:
                parts.Surfaces.Add(Patch(SurfaceClass.Water, Box(0, 10, 0, 20)));
                break;
        }

        Scene scene = Scene.Create(parts);
        Assert.NotNull(SceneMesh.Create(scene, 0.5, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => SceneMesh.Create(scene, 0.5, new CancellationToken(true)));
    }

    [Fact]
    public void TheLastPatchWinsAndHolesStayOpen()
    {
        SceneMesh mesh = Mesh(parts =>
        {
            parts.Surfaces.Add(Patch(SurfaceClass.Vegetation, Box(-50, 50, -50, 50), [.. Box(20, 30, 20, 30).AsEnumerable().Reverse()]));
            parts.Surfaces.Add(Patch(SurfaceClass.Water, Box(-10, 0, -10, 10)));
            parts.Surfaces.Add(Patch(SurfaceClass.Asphalt, Box(0, 4, -200, 200)));
        });
        uint ground = (uint)mesh.Geometry.Indices.Length / 3;
        SurfaceClass At(double east, double north) => mesh.ClassOf(ground, east, north);
        Assert.Equal(SurfaceClass.Vegetation, At(-49.9, -49.9));
        Assert.Equal(SurfaceClass.UnknownGround, At(-50.1, 0));
        Assert.Equal(SurfaceClass.UnknownGround, At(25, 25));
        Assert.Equal(SurfaceClass.Vegetation, At(19.9, 25));
        Assert.Equal(SurfaceClass.Water, At(-0.1, 0));
        Assert.Equal(SurfaceClass.Asphalt, At(0.1, 0));
        Assert.Equal(SurfaceClass.Asphalt, At(3.9, 99));
        Assert.Equal(SurfaceClass.Vegetation, At(4.1, 0));
        Assert.Equal(SurfaceClass.UnknownGround, At(100, 100));
    }

    [Fact]
    public void PatchesThatShareASideLeaveNoCellAndShareNone()
    {
        // A triangle fan around a point, drawn twice: once in order, once in reverse.
        var random = new Random(8);
        PlanePoint[] rim = [.. Enumerable.Range(0, 7).Select(i =>
            new PlanePoint((float)(60 * Math.Cos(0.9 * i)), (float)(60 * Math.Sin(0.9 * i))))];
        rim[^1] = new PlanePoint(60 * MathF.Cos(6), 60 * MathF.Sin(6));
        var middle = new PlanePoint(3.3f, -7.7f);
        SurfaceClass[] classes =
        [
            SurfaceClass.Soil, SurfaceClass.Vegetation, SurfaceClass.Water, SurfaceClass.Asphalt, SurfaceClass.Concrete,
            SurfaceClass.Roof, SurfaceClass.Metal,
        ];
        SurfacePatch[] fan = [.. classes.Select((material, i) =>
            Patch(material, [middle, rim[i], rim[(i + 1) % rim.Length]]))];
        SceneMesh forward = Mesh(parts => { foreach (SurfacePatch patch in fan) { parts.Surfaces.Add(patch); } }, 0.7);
        SceneMesh backward = Mesh(parts => { foreach (SurfacePatch patch in fan.AsEnumerable().Reverse()) { parts.Surfaces.Add(patch); } }, 0.7);
        for (int i = 0; i < 20000; i++)
        {
            double angle = 2 * Math.PI * random.NextDouble(), radius = 43 * random.NextDouble();
            (double east, double north) = (radius * Math.Cos(angle), radius * Math.Sin(angle));
            SurfaceClass found = forward.ClassOf(0, east, north);
            Assert.NotEqual(SurfaceClass.UnknownGround, found);
            Assert.Equal(found, backward.ClassOf(0, east, north));
        }
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.7)]
    [InlineData(3)]
    public void TheMaterialOfAPlaceDoesNotDependOnTheExtentOfTheScene(double spacing)
    {
        // The same two patches in two scenes whose terrain starts and ends elsewhere, as in neighbouring images.
        SceneMesh Around(double west, double south, int columns, int rows) => Mesh(
            parts =>
            {
                parts.Terrain = GroundGrid.Create(
                    new TerrainLayout(west, south, 10, columns, rows), new float[columns * rows], new VerticalDatum("test"));
                parts.Surfaces.Add(Patch(SurfaceClass.Vegetation, [new(-41.3f, -38.2f), new(37.7f, -22.9f), new(12.1f, 44.6f)]));
                parts.Surfaces.Add(Patch(SurfaceClass.Asphalt, [new(-50, -3), new(50, 8), new(50, 12), new(-50, 1)]));
            },
            spacing);
        SceneMesh one = Around(-100, -100, 21, 21);
        SceneMesh other = Around(-60, -70, 14, 15);
        var random = new Random(5);
        for (int i = 0; i < 50000; i++)
        {
            double east = -55 + (110 * random.NextDouble());
            double north = -55 + (110 * random.NextDouble());
            Assert.Equal(one.ClassOf(0, east, north), other.ClassOf(0, east, north));
        }
    }

    [Fact]
    public void ACrossingPatchIsRefusedByName()
    {
        SurfacePatch bow = Patch(SurfaceClass.Water, [new(0, 0), new(4, 0), new(1, 3), new(3, 3)]) with { Id = new FeatureId("osm:way/9") };
        var refusal = Assert.Throws<InvalidRequestException>(() => Mesh(parts => parts.Surfaces.Add(bow)));
        Assert.Equal("Surfaces", refusal.Field);
        Assert.Contains("osm:way/9", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARoadIsDarkerInTheImageAtItsPlace()
    {
        SceneMesh mesh = Mesh(parts => parts.Surfaces.Add(Patch(SurfaceClass.Asphalt, Box(10, 14, -90, 90))));
        (RowSums sums, LineTracer tracer) = await LineTracerTests.Render(mesh, LineTracerTests.Frame with { Columns = 200 });
        Assert.Equal(240L * (LineTracerTests.Frame with { Columns = 200 }).RaysPerLine, tracer.Rays);
        double ground = sums.Value(60, 100);
        int[] dark = [.. Enumerable.Range(0, sums.Columns).Where(column => sums.Value(60, column) < 0.6 * ground)];
        Assert.InRange(dark[0], 139, 141);
        Assert.InRange(dark[^1], 146, 148);
        Assert.Equal(dark.Length - 1, dark[^1] - dark[0]);
    }

    [Theory]
    [InlineData(PropKind.Car, 4.5, 1.8, 1.5)]
    [InlineData(PropKind.Tree, 6, 5, 12)]
    [InlineData(PropKind.Windmill, 8, 8, 15)]
    [InlineData(PropKind.WindTurbine, 10, 80, 140)]
    public void ObjectsOnASteepSlopeLeaveNoGapBelowThem(PropKind kind, double length, double width, double height)
    {
        // 150 % towards the east, in cells of 10 m.
        const int Corners = 21;
        float[] heights = [.. Enumerable.Range(0, Corners * Corners).Select(i => 1.5f * (((i % Corners) * 10) - 100))];
        foreach (double degrees in new[] { 0.0, 90, 30 })
        {
            var parts = new SceneParts
            {
                Frame = Frame, Credits = CreditSet.None,
                Terrain = GroundGrid.Create(new TerrainLayout(-100, -100, 10, Corners, Corners), heights, new VerticalDatum("test")),
            };
            parts.Props.Add(new Prop
            {
                Kind = kind, Position = new GeoPoint(50, 9), BaseHeightMetres = 0, LengthMetres = length, WidthMetres = width,
                HeightMetres = height, SizeOrigin = ValueOrigin.Estimated, OrientationDegrees = degrees,
            });
            Vector3[] vertices = SceneMesh.Create(Scene.Create(parts), 0.5, TestContext.Current.CancellationToken).Geometry.Vertices.ToArray();

            // The lowest corners are the foot, and none of them is above the ground.
            float lowest = vertices.Min(v => v.Z);
            Vector3[] foot = [.. vertices.Where(v => v.Z < lowest + 0.01f)];
            Assert.True(foot.Length >= 8);
            Assert.All(foot, v => Assert.True(v.Z <= (1.5f * v.X) + 0.01f, $"{v} is above the ground"));
            Assert.Equal(height, vertices.Max(v => v.Z), 1);
        }
    }
}
