using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

/// <summary>What every ray tracer must do. A class per tracer derives from this one.</summary>
public abstract class RayTracerContract
{
    private static readonly RayHit Untouched = new(-7, 7, 7, 7);

    protected abstract IRayTracer Tracer { get; }

    /// <summary>A tracer of the same kind whose scenes fail at the first batch.</summary>
    protected abstract IRayTracer FailingTracer { get; }

    [Fact]
    public async Task Miss_has_fixed_values()
    {
        RayHit[] hits = await TestScenes.TraceAsync(
            Tracer, TestScenes.Triangles(TestScenes.Square(10, 0)), [new Ray(new(5, 5, 10), 0, Vector3.UnitZ, 100)]);

        Assert.True(hits[0].IsMiss);
        Assert.Equal(new RayHit(float.PositiveInfinity, RayHit.None, 0, 0), hits[0]);
    }

    [Fact]
    public async Task Scene_without_surfaces_is_never_hit()
    {
        RayHit[] hits = await TestScenes.TraceAsync(
            Tracer, new RayGeometry(default, default), [new Ray(Vector3.Zero, 0, Vector3.UnitX, 100)]);

        Assert.True(hits[0].IsMiss);
    }

    [Fact]
    public async Task Hits_belong_to_rays_and_the_rest_is_not_touched()
    {
        await using IRayScene scene = await Tracer.PrepareAsync(TestScenes.Triangles(TestScenes.Square(10, 0)), TestScenes.Token);
        Ray[] rays = [Down(8, 2, 5), Down(20, 2, 5), Down(2, 8, 7)];
        var hits = new RayHit[5];
        Array.Fill(hits, Untouched);

        await scene.TraceAsync(rays, hits, RayQuery.Nearest, TestScenes.Token);

        Assert.Equal((5f, 0u), (hits[0].Distance, hits[0].PrimitiveId));
        Assert.True(hits[1].IsMiss);
        Assert.Equal((7f, 1u), (hits[2].Distance, hits[2].PrimitiveId));
        Assert.Equal(Untouched, hits[3]);
        Assert.Equal(Untouched, hits[4]);
    }

    [Fact]
    public async Task Too_little_room_for_hits_is_refused_before_the_start()
    {
        await using IRayScene scene = await Tracer.PrepareAsync(TestScenes.Triangles(TestScenes.Square(10, 0)), TestScenes.Token);
        var hits = new RayHit[1];
        hits[0] = Untouched;

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await scene.TraceAsync(new[] { Down(8, 2, 5), Down(8, 2, 5) }, hits, RayQuery.Nearest, TestScenes.Token));
        Assert.Equal(Untouched, hits[0]);
    }

    [Fact]
    public async Task Both_limits_are_exclusive()
    {
        Vector3 origin = new(8, 2, 5);
        RayHit[] hits = await TestScenes.TraceAsync(Tracer, TestScenes.Triangles(TestScenes.Square(10, 0)),
        [
            new Ray(origin, 5, -Vector3.UnitZ, 100),
            new Ray(origin, 0, -Vector3.UnitZ, 5),
            new Ray(origin, MathF.BitDecrement(5), -Vector3.UnitZ, MathF.BitIncrement(5)),
            new Ray(new(8, 2, 0), 0, -Vector3.UnitZ, 100),
        ]);

        Assert.True(hits[0].IsMiss);
        Assert.True(hits[1].IsMiss);
        Assert.Equal(5, hits[2].Distance);
        Assert.True(hits[3].IsMiss);
    }

    [Fact]
    public async Task Triangles_and_terrain_are_hit_from_both_sides()
    {
        var geometry = new RayGeometry(
            TestScenes.Square(10, 20), new uint[] { 0, 1, 2, 3, 4, 5 }, TestScenes.Terrain(1, 1, 10, (_, _) => 0));
        RayHit[] hits = await TestScenes.TraceAsync(Tracer, geometry,
        [
            Down(8, 2, 25), new Ray(new(8, 2, 15), 0, Vector3.UnitZ, 100), Down(8, 2, 5), new Ray(new(8, 2, -5), 0, Vector3.UnitZ, 19),
        ]);

        Assert.All(hits, hit => Assert.Equal(5, hit.Distance));
        Assert.Equal([0u, 0u, 2u, 2u], hits.Select(hit => hit.PrimitiveId));
    }

    [Fact]
    public async Task Weights_belong_to_the_second_and_third_corner()
    {
        Vector3 a = new(0, 0, 0), b = new(10, 0, 2), c = new(1, 10, 5);
        Vector3 target = a + 0.2f * (b - a) + 0.5f * (c - a);

        RayHit[] hits = await TestScenes.TraceAsync(
            Tracer, TestScenes.Triangles(a, b, c), [TestScenes.Towards(new(-3, 4, 50), target)]);

        Assert.Equal(0.2f, hits[0].U, 1e-5f);
        Assert.Equal(0.5f, hits[0].V, 1e-5f);
    }

    [Fact]
    public async Task Terrain_is_numbered_row_by_row_after_the_triangles()
    {
        const int Rows = 3, Columns = 5;
        HeightField field = TestScenes.Terrain(Rows, Columns, 2, (row, column) => 0.3f * row * column, new(100, 200));
        var geometry = new RayGeometry(TestScenes.Square(1, 0), new uint[] { 0, 1, 2, 3, 4, 5 }, field);
        Vector3[] corners = TestScenes.TerrainCorners(field);
        var rays = new Ray[2 * Rows * Columns];
        for (int i = 0; i < rays.Length; i++)
        {
            Vector3 point = 0.5f * corners[3 * i] + 0.2f * corners[3 * i + 1] + 0.3f * corners[3 * i + 2];
            rays[i] = new Ray(point + 50 * Vector3.UnitZ, 0, -Vector3.UnitZ, 100);
        }

        RayHit[] hits = await TestScenes.TraceAsync(Tracer, geometry, rays);

        for (int i = 0; i < hits.Length; i++)
        {
            Assert.Equal((uint)(2 + i), hits[i].PrimitiveId);
            Assert.Equal(50, hits[i].Distance, 1e-3f);
            Assert.Equal(0.2f, hits[i].U, 1e-3f);
            Assert.Equal(0.3f, hits[i].V, 1e-3f);
        }
    }

    [Fact]
    public async Task Terrain_diagonal_runs_from_south_west_to_north_east()
    {
        // Only the south-east corner is high, so the ground is flat north-west of the diagonal.
        HeightField field = TestScenes.Terrain(1, 1, 10, (row, column) => row == 0 && column == 1 ? 10 : 0);

        RayHit[] hits = await TestScenes.TraceAsync(
            Tracer, new RayGeometry(default, default, field), [Down(9, 1, 20), Down(1, 9, 20), Down(4, 6, 20)]);

        Assert.Equal((0u, 12f), (hits[0].PrimitiveId, MathF.Round(hits[0].Distance, 3)));
        Assert.Equal((1u, 20f), (hits[1].PrimitiveId, hits[1].Distance));
        Assert.Equal((1u, 20f), (hits[2].PrimitiveId, hits[2].Distance));
    }

    [Fact]
    public async Task Terrain_cell_with_a_corner_without_data_is_not_hit()
    {
        HeightField field = TestScenes.Terrain(4, 4, 1, (row, column) => row == 2 && column == 2 ? float.NaN : 0);
        Ray[] rays = [.. from row in Enumerable.Range(0, 4) from column in Enumerable.Range(0, 4) select Down(column + 0.3f, row + 0.6f, 5)];

        RayHit[] hits = await TestScenes.TraceAsync(Tracer, new RayGeometry(default, default, field), rays);

        for (int i = 0; i < hits.Length; i++)
        {
            Assert.Equal((i / 4 is 1 or 2) && (i % 4 is 1 or 2), hits[i].IsMiss);
        }
    }

    [Fact]
    public async Task AnyHit_agrees_with_Nearest_on_hit_or_miss()
    {
        (RayGeometry geometry, Ray[] rays) = Mixed(seed: 5);

        RayHit[] nearest = await TestScenes.TraceAsync(Tracer, geometry, rays);
        RayHit[] any = await TestScenes.TraceAsync(Tracer, geometry, rays, RayQuery.AnyHit);

        Assert.Equal(nearest.Select(hit => hit.IsMiss), any.Select(hit => hit.IsMiss));
        Assert.InRange(nearest.Count(hit => hit.IsMiss), rays.Length / 20, rays.Length * 19 / 20);
    }

    [Fact]
    public async Task Any_batch_size_gives_the_same_hits()
    {
        (RayGeometry geometry, Ray[] rays) = Mixed(seed: 6);
        await using IRayScene scene = await Tracer.PrepareAsync(geometry, TestScenes.Token);
        var whole = new RayHit[rays.Length];
        await scene.TraceAsync(rays, whole, RayQuery.Nearest, TestScenes.Token);
        await scene.TraceAsync(default, default, RayQuery.Nearest, TestScenes.Token);

        var parts = new RayHit[rays.Length];
        for (int start = 0, size = 1; start < rays.Length; start += size, size = 2 * size + 1)
        {
            int length = Math.Min(size, rays.Length - start);
            await scene.TraceAsync(rays.AsMemory(start, length), parts.AsMemory(start, length), RayQuery.Nearest, TestScenes.Token);
        }

        Assert.True(scene.PreferredBatchSize > 0);
        Assert.Equal(whole, parts);
    }

    [Fact]
    public async Task Calls_at_the_same_time_give_the_same_hits_as_one_after_another()
    {
        (RayGeometry geometry, Ray[] rays) = Mixed(seed: 7);
        await using IRayScene scene = await Tracer.PrepareAsync(geometry, TestScenes.Token);
        var expected = new RayHit[rays.Length];
        await scene.TraceAsync(rays, expected, RayQuery.Nearest, TestScenes.Token);

        RayHit[][] results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(async () =>
        {
            var hits = new RayHit[rays.Length];
            await scene.TraceAsync(rays, hits, RayQuery.Nearest, TestScenes.Token);
            return hits;
        })));

        Assert.All(results, hits => Assert.Equal(expected, hits));
    }

    [Fact]
    public async Task Cancelled_calls_throw_and_the_scene_stays_usable()
    {
        (RayGeometry geometry, Ray[] rays) = Mixed(seed: 8);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Tracer.PrepareAsync(geometry, cancelled.Token));

        await using IRayScene scene = await Tracer.PrepareAsync(geometry, TestScenes.Token);
        var hits = new RayHit[rays.Length];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await scene.TraceAsync(rays, hits, RayQuery.Nearest, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await scene.TraceAsync(default, default, RayQuery.Nearest, cancelled.Token));
        await scene.TraceAsync(rays, hits, RayQuery.Nearest, TestScenes.Token);
        Assert.Contains(hits, hit => !hit.IsMiss);
    }

    [Fact]
    public async Task Memory_is_not_touched_after_a_call_was_cancelled_while_running()
    {
        (RayGeometry geometry, Ray[] few) = Mixed(seed: 9);
        Ray[] rays = [.. Enumerable.Repeat(few, 500).SelectMany(part => part)];
        await using IRayScene scene = await Tracer.PrepareAsync(geometry, TestScenes.Token);
        var hits = new RayHit[rays.Length];

        // On a busy machine a call may end before it is cancelled. That shows nothing, so another one is started.
        bool cancelled = false;
        for (int attempt = 0; attempt < 50 && !cancelled; attempt++)
        {
            Array.Clear(hits);
            using var source = new CancellationTokenSource();
            Task call = Task.Run(async () => await scene.TraceAsync(rays, hits, RayQuery.Nearest, source.Token), TestScenes.Token);
            CancelOnceRunning(call, hits, source);
            try
            {
                await call;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
        }

        Assert.True(cancelled, "No call was cancelled while it was running.");
        Array.Fill(hits, Untouched);
        await Task.Delay(50, TestScenes.Token);
        Assert.All(hits, hit => Assert.Equal(Untouched, hit));
    }

    // Waits on this thread: one from the pool might not be free before the call has ended.
    private static void CancelOnceRunning(Task call, RayHit[] hits, CancellationTokenSource source)
    {
        var wait = default(SpinWait);
        while (!call.IsCompleted
            && Volatile.Read(ref System.Runtime.CompilerServices.Unsafe.As<RayHit, int>(ref hits[0])) == 0)
        {
            wait.SpinOnce(sleep1Threshold: -1);
        }

        source.Cancel();
    }

    [Fact]
    public async Task Disposal_waits_for_running_calls_and_refuses_new_ones()
    {
        (RayGeometry geometry, Ray[] few) = Mixed(seed: 10);
        Ray[] rays = [.. Enumerable.Repeat(few, 200).SelectMany(part => part)];
        IRayScene scene = await Tracer.PrepareAsync(geometry, TestScenes.Token);
        var expected = new RayHit[few.Length];
        await scene.TraceAsync(few, expected, RayQuery.Nearest, TestScenes.Token);
        var hits = new RayHit[rays.Length];
        Task call = Task.Run(async () => await scene.TraceAsync(rays, hits, RayQuery.Nearest, CancellationToken.None), TestScenes.Token);
        while (Volatile.Read(ref System.Runtime.CompilerServices.Unsafe.As<RayHit, int>(ref hits[0])) == 0)
        {
            await Task.Yield();
        }

        await scene.DisposeAsync();

        // The running call was finished, not cancelled: its last hits are there already.
        Assert.Equal(expected, hits[^few.Length..]);
        await call;
        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await scene.TraceAsync(few, expected, RayQuery.Nearest, TestScenes.Token));
        await scene.DisposeAsync();
    }

    [Fact]
    public async Task Failed_call_throws_RayTracerException_and_leaves_the_memory_alone_afterwards()
    {
        (RayGeometry geometry, Ray[] rays) = Mixed(seed: 11);
        await using IRayScene scene = await FailingTracer.PrepareAsync(geometry, TestScenes.Token);
        var hits = new RayHit[rays.Length];

        await Assert.ThrowsAsync<RayTracerException>(async () => await scene.TraceAsync(rays, hits, RayQuery.Nearest, TestScenes.Token));

        Array.Fill(hits, Untouched);
        await Task.Delay(50, TestScenes.Token);
        Assert.All(hits, hit => Assert.Equal(Untouched, hit));
    }

    private static Ray Down(float east, float north, float height) => new(new(east, north, height), 0, -Vector3.UnitZ, 100);

    /// <summary>Triangles above rolling terrain, and rays of which some hit neither.</summary>
    private static (RayGeometry Geometry, Ray[] Rays) Mixed(int seed)
    {
        var random = new Random(seed);
        Vector3[] corners = [.. Enumerable.Range(0, 200).SelectMany(_ =>
        {
            Vector3 centre = TestScenes.Point(random, 40);
            return new[] { centre, centre + TestScenes.Point(random, 8), centre + TestScenes.Point(random, 8) };
        })];
        HeightField field = TestScenes.Terrain(
            37, 50, 2, (row, column) => 5 * MathF.Sin(row * 0.4f) * MathF.Cos(column * 0.3f) - 20, new(-50, -37));
        RayGeometry triangles = TestScenes.Triangles(corners);
        Ray[] rays = [.. Enumerable.Range(0, 2000).Select(_ =>
            new Ray(TestScenes.Point(random, 60), 0, TestScenes.Direction(random), 200))];
        return (new RayGeometry(triangles.Vertices, triangles.Indices, field), rays);
    }
}
