using System.Numerics;
using System.Runtime.Intrinsics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

/// <summary>The contract, and what the processor version promises beyond it.</summary>
public sealed class ProcessorRayTracerTests : RayTracerContract
{
    protected override IRayTracer Tracer { get; } = new ProcessorRayTracer();

    // The processor version has no way to fail while tracing, so the failure is put around it.
    protected override IRayTracer FailingTracer => new FaultyRayTracer(Tracer, goodBatches: 0);

    [Fact]
    public void Lack_of_memory_while_preparing_is_a_failure_of_the_tracer()
    {
        Assert.Throws<RayTracerException>(() => ProcessorRayTracer.ReportLackOfMemory<int>(() => throw new OutOfMemoryException()));
        Assert.Throws<InvalidOperationException>(() => ProcessorRayTracer.ReportLackOfMemory<int>(() => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Disposed_scene_lets_go_of_the_geometry()
    {
        (IRayScene scene, WeakReference terrain) = await PrepareTerrainAsync();
        GC.Collect();
        Assert.True(terrain.IsAlive);

        await scene.DisposeAsync();
        GC.Collect();
        Assert.False(terrain.IsAlive);
        GC.KeepAlive(scene);
    }

    [Fact]
    public async Task Triangles_whose_centres_almost_coincide_can_be_hit()
    {
        // The number of bins divided by this distance is more than a float can hold.
        var corners = new List<Vector3>();
        for (int i = 0; i < 40; i++)
        {
            float x = i * 1e-39f;
            corners.AddRange([new(x - 1, -1, -i), new(x + 1, -1, -i), new(x, 2, -i)]);
        }

        uint[] indices = [.. Enumerable.Range(0, corners.Count).Select(i => (uint)i)];
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using IRayScene scene = await Tracer.PrepareAsync(new RayGeometry(corners.ToArray(), indices), ct);
        var hits = new RayHit[1];
        await scene.TraceAsync(new[] { new Ray(new Vector3(0, 0, 10), 0, -Vector3.UnitZ, 100) }, hits, RayQuery.Nearest, ct);

        Assert.Equal(0u, hits[0].PrimitiveId);
        Assert.Equal(10, hits[0].Distance);
    }

    [Theory]
    [InlineData(1, 40, 10)]
    [InlineData(2, 3000, 2)]
    [InlineData(3, 3000, 30)]
    public async Task Tree_gives_exactly_the_hits_of_testing_every_triangle(int seed, int triangles, float size)
    {
        var random = new Random(seed);
        var corners = new Vector3[3 * triangles];
        for (int i = 0; i < triangles; i++)
        {
            // Every fifth triangle repeats an earlier one, so that there are ties.
            if (i % 5 == 4)
            {
                corners.AsSpan(3 * random.Next(i), 3).CopyTo(corners.AsSpan(3 * i, 3));
                continue;
            }

            Vector3 centre = TestScenes.Point(random, 100);
            for (int corner = 0; corner < 3; corner++)
            {
                // Whole numbers make many corners, edges and planes coincide.
                Vector3 place = centre + TestScenes.Point(random, size);
                corners[3 * i + corner] = new Vector3(MathF.Round(place.X), MathF.Round(place.Y), MathF.Round(place.Z));
            }
        }

        Ray[] rays = RaysAtAndAroundCorners(random, corners, 4000);
        await CompareWithEveryTriangle(TestScenes.Triangles(corners), corners, rays);
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(7, 12, 0)]
    [InlineData(33, 20, 0)]
    [InlineData(33, 20, 9000)]
    public async Task Terrain_gives_exactly_the_hits_of_its_triangles(int rows, int columns, float offset)
    {
        var random = new Random(rows * 100 + columns);
        HeightField field = TestScenes.Terrain(
            rows, columns, 1.5f, (_, _) => random.Next(12) == 0 ? float.NaN : random.NextSingle() * 6, new(offset, -offset));
        Vector3[] corners = TestScenes.TerrainCorners(field);

        // A cell without data is no triangle at all.
        for (int cell = 0; cell < corners.Length; cell += 6)
        {
            if (corners.AsSpan(cell, 6).ToArray().Any(corner => float.IsNaN(corner.Z)))
            {
                corners.AsSpan(cell, 6).Clear();
            }
        }

        Vector3[] targets = [.. corners.Where(corner => corner != Vector3.Zero).DefaultIfEmpty(new Vector3(offset, -offset, 3))];
        Ray[] rays = RaysAtAndAroundCorners(random, targets, 4000);
        await CompareWithEveryTriangle(new RayGeometry(default, default, field), corners, rays);
    }

    [Fact]
    public async Task Distances_agree_with_a_plain_test_in_double_precision()
    {
        var random = new Random(4);
        Vector3[] corners = [.. Enumerable.Range(0, 300).SelectMany(_ =>
        {
            Vector3 centre = TestScenes.Point(random, 100);
            return new[] { centre, centre + TestScenes.Point(random, 30), centre + TestScenes.Point(random, 30) };
        })];
        Ray[] rays = [.. Enumerable.Range(0, 5000).Select(_ =>
            new Ray(TestScenes.Point(random, 150), 0, TestScenes.Direction(random), 1000))];

        RayHit[] hits = await TestScenes.TraceAsync(Tracer, TestScenes.Triangles(corners), rays);

        int compared = 0;
        for (int i = 0; i < rays.Length; i++)
        {
            (double distance, int triangle, bool clear) = PlainSearch(rays[i], corners);
            if (!clear)
            {
                continue;
            }

            compared++;
            Assert.Equal(triangle < 0 ? RayHit.None : (uint)triangle, hits[i].PrimitiveId);
            if (triangle >= 0)
            {
                Assert.Equal(distance, hits[i].Distance, 0.01);
            }
        }

        Assert.InRange(compared, 4500, 5000);
        Assert.InRange(hits.Count(hit => !hit.IsMiss), 1000, 4900);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12_000)]
    public async Task No_ray_passes_through_a_shared_edge_or_corner(float offset)
    {
        // A closed surface with irregular corners; every ray starts inside and must hit it.
        const int Rings = 24, Sectors = 40;
        var random = new Random(12);
        Vector3 centre = new(offset, -offset, offset / 100);
        var points = new Vector3[Rings + 1, Sectors];
        for (int ring = 0; ring <= Rings; ring++)
        {
            for (int sector = 0; sector < Sectors; sector++)
            {
                float polar = MathF.PI * ring / Rings, azimuth = 2 * MathF.PI * sector / Sectors;
                float radius = ring is 0 or Rings ? 50 : 45 + 10 * random.NextSingle();
                points[ring, sector] = ring is 0 or Rings
                    ? centre + new Vector3(0, 0, ring == 0 ? radius : -radius)
                    : centre + radius * new Vector3(MathF.Sin(polar) * MathF.Cos(azimuth), MathF.Sin(polar) * MathF.Sin(azimuth), MathF.Cos(polar));
            }
        }

        var corners = new List<Vector3>();
        for (int ring = 0; ring < Rings; ring++)
        {
            for (int sector = 0; sector < Sectors; sector++)
            {
                int next = (sector + 1) % Sectors;
                corners.AddRange([points[ring, sector], points[ring + 1, sector], points[ring + 1, next]]);
                corners.AddRange([points[ring, sector], points[ring + 1, next], points[ring, next]]);
            }
        }

        var rays = new List<Ray>();
        for (int i = 0; i < corners.Count; i += 3)
        {
            Vector3 origin = centre + TestScenes.Point(random, 10);
            rays.Add(TestScenes.Towards(origin, corners[i]));
            rays.Add(TestScenes.Towards(origin, Vector3.Lerp(corners[i], corners[i + 1], random.NextSingle())));
            rays.Add(TestScenes.Towards(origin, Vector3.Lerp(corners[i + 1], corners[i + 2], random.NextSingle())));
            rays.Add(TestScenes.Towards(origin, Vector3.Lerp(corners[i + 2], corners[i], random.NextSingle())));
        }

        RayHit[] hits = await TestScenes.TraceAsync(Tracer, TestScenes.Triangles([.. corners]), [.. rays]);

        Assert.All(hits, hit => Assert.False(hit.IsMiss));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12_000)]
    public async Task No_ray_passes_through_the_lines_of_the_terrain_grid(float offset)
    {
        var random = new Random(13);
        HeightField field = TestScenes.Terrain(40, 40, 1, (_, _) => random.NextSingle() * 3, new(offset, offset));
        var rays = new List<Ray>();
        for (int i = 0; i < 8000; i++)
        {
            // Straight down on corners, lines and diagonals, and along the grid at a slant.
            int row = random.Next(1, 40), column = random.Next(1, 40);
            float part = i % 4 == 0 ? 0 : random.Next(1, 8) / 8f;
            var target = new Vector3(offset + column + (i % 4 is 1 or 3 ? part : 0), offset + row + (i % 4 is 2 or 3 ? part : 0), 0);
            Vector3 direction = (i / 4 % 3) switch
            {
                0 => -Vector3.UnitZ,
                1 => Vector3.Normalize(new(0, 0.5f, -1)),
                _ => Vector3.Normalize(new(-0.5f, 0, -1)),
            };
            rays.Add(new Ray(target - 4 * direction, 0, direction, 100));
        }

        // A ray that enters from the side could pass below the edge of the terrain, so it must start and end above the grid.
        bool IsAboveGrid(Vector3 point) =>
            point.X >= offset && point.X <= offset + 40 && point.Y >= offset && point.Y <= offset + 40;
        Ray[] inside = [.. rays.Where(ray =>
            ray.Origin.Z > 3.1f && IsAboveGrid(ray.Origin) && IsAboveGrid(ray.Origin + 6 * ray.Direction))];
        RayHit[] hits = await TestScenes.TraceAsync(Tracer, new RayGeometry(default, default, field), inside);

        Assert.InRange(inside.Length, 6000, 8000);
        Assert.All(hits, hit => Assert.False(hit.IsMiss));
    }

    [Fact]
    public async Task Object_wins_over_the_terrain_it_touches()
    {
        var geometry = new RayGeometry(
            TestScenes.Square(10, 0), new uint[] { 0, 1, 2, 3, 4, 5 }, TestScenes.Terrain(5, 5, 2, (_, _) => 0));

        RayHit[] hits = await TestScenes.TraceAsync(Tracer, geometry, [new Ray(new(7, 3, 9), 0, -Vector3.UnitZ, 100)]);

        Assert.Equal((9f, 0u), (hits[0].Distance, hits[0].PrimitiveId));
    }

    [Fact]
    public async Task What_stands_far_away_does_not_change_which_of_two_surfaces_is_hit()
    {
        // The second triangle is 7 mm in front of the first, which is long and very thin, so its distance is uncertain.
        Vector3[] near =
        [
            new(100, -971.730712890625f, -962.8761596679688f), new(100, 43.102542877197266f, 460.45245361328125f),
            new(100, 139.25991821289062f, 595.3154296875f),
            new(99.995f, -1, 399), new(99.995f, 1, 399), new(99.995f, 0, 402),
        ];
        Ray[] rays = [new Ray(new(0, 0, 500), 0, new(0.7071067690849304f, 0, -0.7071067690849304f), 1000)];

        RayHit[] alone = await TestScenes.TraceAsync(Tracer, TestScenes.Triangles(near), rays);
        RayHit[] withMore = await TestScenes.TraceAsync(Tracer, TestScenes.Triangles([.. near, .. FarAway]), rays);

        Assert.Equal(1u, alone[0].PrimitiveId);
        Assert.Equal(alone, withMore);
    }

    [Theory]
    [InlineData(4, 100)]
    [InlineData(5, 1)]
    public async Task What_stands_far_away_does_not_change_a_bit_of_any_hit(int seed, float size)
    {
        var random = new Random(seed);
        var corners = new Vector3[3 * 2000];
        for (int i = 0; i < corners.Length; i += 3)
        {
            // Two corners lie close together, so the triangles are thin.
            Vector3 first = TestScenes.Point(random, 100);
            Vector3 second = first + TestScenes.Point(random, size);
            (corners[i], corners[i + 1], corners[i + 2]) = (first, second, second + TestScenes.Point(random, 0.001f * size));
        }

        Ray[] rays = RaysAtAndAroundCorners(random, corners, 4000);
        RayHit[] alone = await TestScenes.TraceAsync(Tracer, TestScenes.Triangles(corners), rays);
        Assert.Contains(alone, hit => !hit.IsMiss);
        Vector3[] all = [.. corners, .. FarAway];
        Assert.Equal(alone, await TestScenes.TraceAsync(Tracer, TestScenes.Triangles(all), rays));

        // The boxes of the tree must hold the box of each triangle, or the tree would lose hits.
        await CompareWithEveryTriangle(TestScenes.Triangles(corners), corners, rays);
        await CompareWithEveryTriangle(TestScenes.Triangles(all), all, rays);
    }

    private static Vector3[] FarAway => [new(14000, 14000, 14000), new(14001, 14000, 14000), new(14000, 14001, 14000)];

    [Fact]
    public async Task Triangles_that_all_lie_in_one_place_are_searched()
    {
        Vector3[] corners = [.. Enumerable.Repeat(TestScenes.Square(10, 0)[..3], 5000).SelectMany(triangle => triangle)];

        RayHit[] hits = await TestScenes.TraceAsync(
            Tracer, TestScenes.Triangles(corners), [new Ray(new(7, 3, 9), 0, -Vector3.UnitZ, 100)]);

        Assert.Equal((9f, 0u), (hits[0].Distance, hits[0].PrimitiveId));
    }

    [Fact]
    public async Task Shadow_of_a_box_has_the_known_length()
    {
        // Radar 3,000 m high; the far edge of a 20 m high box is 10,000 m away: 20 x 10,000 / 2,980 = 67.114 m.
        Vector3 radar = new(0, 0, 3000);
        Vector3 a = new(10_000, -10, 0), b = new(10_000, 10, 0), up = new(0, 0, 20);
        RayGeometry wall = TestScenes.Triangles(a, b, b + up, a, b + up, a + up);
        Ray[] rays = [.. Enumerable.Range(1, 10_000).Select(i =>
        {
            Vector3 ground = new(10_000 + i / 100f, 0, 0);
            return TestScenes.Towards(ground, radar, maximum: 200);
        })];

        RayHit[] hits = await TestScenes.TraceAsync(Tracer, wall, rays, RayQuery.AnyHit);

        Assert.Equal(67.114, hits.Count(hit => !hit.IsMiss) / 100.0, 0.02);
        Assert.True(hits.SkipWhile(hit => !hit.IsMiss).All(hit => hit.IsMiss));
    }

    // A method of its own, so that no local variable of the test holds the terrain.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async Task<(IRayScene Scene, WeakReference Terrain)> PrepareTerrainAsync()
    {
        HeightField field = TestScenes.Terrain(4, 4, 1, (_, _) => 0);
        return (await Tracer.PrepareAsync(new RayGeometry(default, default, field), TestScenes.Token), new WeakReference(field));
    }

    private static Ray[] RaysAtAndAroundCorners(Random random, Vector3[] corners, int count)
    {
        var rays = new Ray[count];
        for (int i = 0; i < count; i++)
        {
            int triangle = 3 * random.Next(corners.Length / 3);
            Vector3 target = (i % 4) switch
            {
                0 => corners[triangle],
                1 => Vector3.Lerp(corners[triangle], corners[Math.Min(triangle + 1, corners.Length - 1)], random.NextSingle()),
                _ => corners[triangle] + TestScenes.Point(random, 5),
            };

            // Every third ray runs along an axis, where a component of the direction is exactly 0.
            Vector3 direction = i % 3 != 0 ? TestScenes.Direction(random) : (i / 3 % 6) switch
            {
                0 => Vector3.UnitX,
                1 => -Vector3.UnitX,
                2 => Vector3.UnitY,
                3 => -Vector3.UnitY,
                4 => Vector3.UnitZ,
                _ => -Vector3.UnitZ,
            };
            float start = MathF.Round(200 * random.NextSingle());
            rays[i] = new Ray(target - start * direction, 0, direction, i % 7 == 0 ? start : 500);
        }

        return rays;
    }

    private async Task CompareWithEveryTriangle(RayGeometry geometry, Vector3[] corners, Ray[] rays)
    {
        RayHit[] nearest = await TestScenes.TraceAsync(Tracer, geometry, rays);
        RayHit[] any = await TestScenes.TraceAsync(Tracer, geometry, rays, RayQuery.AnyHit);
        float extent = geometry.Terrain is { } terrain
            ? new HeightPyramid(terrain, 0, TestScenes.Token).Extent
            : new TriangleTree(geometry, TestScenes.Token).Extent;

        var expected = new RayHit[rays.Length];
        for (int i = 0; i < rays.Length; i++)
        {
            var ray = new TracedRay(rays[i], extent);
            for (int corner = 0; corner < corners.Length; corner += 3)
            {
                ray.Test(corners[corner].AsVector128(), corners[corner + 1].AsVector128(), corners[corner + 2].AsVector128(), (uint)corner / 3);
            }

            expected[i] = ray.Result;
        }

        Assert.Equal(expected, nearest);
        Assert.Equal(expected.Select(hit => hit.IsMiss), any.Select(hit => hit.IsMiss));
        Assert.Contains(expected, hit => !hit.IsMiss);
        Assert.Contains(expected, hit => hit.IsMiss);
    }

    /// <summary>The test of Moeller and Trumbore. It is not clear if an edge or a second surface is close.</summary>
    private static (double Distance, int Triangle, bool Clear) PlainSearch(Ray ray, Vector3[] corners)
    {
        const double Margin = 1e-4;
        double best = ray.MaximumDistance, second = ray.MaximumDistance;
        int triangle = -1;
        bool clear = true;
        double[] origin = [ray.Origin.X, ray.Origin.Y, ray.Origin.Z];
        double[] direction = [ray.Direction.X, ray.Direction.Y, ray.Direction.Z];
        for (int i = 0; i < corners.Length; i += 3)
        {
            double[] first = Minus(corners[i + 1], corners[i]), other = Minus(corners[i + 2], corners[i]);
            double[] start = [origin[0] - corners[i].X, origin[1] - corners[i].Y, origin[2] - corners[i].Z];
            double[] p = Cross(direction, other), q = Cross(start, first);
            double determinant = Dot(first, p);
            double u = Dot(start, p) / determinant, v = Dot(direction, q) / determinant, distance = Dot(other, q) / determinant;
            double inside = Math.Min(Math.Min(u, v), 1 - u - v);
            if (!(inside > -Margin) || distance < -0.01)
            {
                continue;
            }

            clear &= inside > Margin && distance > 0.01;
            if (distance < best)
            {
                (second, best, triangle) = (best, distance, i / 3);
            }
            else
            {
                second = Math.Min(second, distance);
            }
        }

        return (best, triangle, clear && (triangle < 0 || second - best > 0.02));
    }

    private static double[] Minus(Vector3 a, Vector3 b) => [(double)a.X - b.X, (double)a.Y - b.Y, (double)a.Z - b.Z];

    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
