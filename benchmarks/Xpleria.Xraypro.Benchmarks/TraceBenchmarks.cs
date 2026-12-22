using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>Rays per second. The time shown is the time per ray.</summary>
[SimpleJob(RunStrategy.Monitoring, warmupCount: 3, iterationCount: 10)]
public class TraceBenchmarks
{
    private const int RoundsOnAllCores = 16;

    private IRayScene _scene = null!;
    private Ray[] _rays = null!;
    private RayHit[] _hits = null!;
    private RayQuery _query;

    /// <summary>Side of the imaged square in metres.</summary>
    [Params(1000, 5000)]
    public int Side { get; set; }

    [ParamsAllValues]
    public RayKind Rays { get; set; }

    [GlobalSetup]
    public async Task SetupAsync()
    {
        Town town = Town.Create(Side);
        _scene = await new ProcessorRayTracer().PrepareAsync(town.Geometry, CancellationToken.None);
        _rays = await RaySet.CreateAsync(town, _scene, Rays);
        _hits = new RayHit[_rays.Length];
        _query = Rays == RayKind.Return ? RayQuery.AnyHit : RayQuery.Nearest;

        await OneCore();
        uint triangles = (uint)town.Geometry.Indices.Length / 3;
        HeightField terrain = town.Geometry.Terrain!;
        Console.WriteLine(
            $"// Scene: {triangles} triangles, {(long)terrain.Rows * terrain.Columns} terrain cells; {_rays.Length} rays, "
            + $"{Share(hit => hit.IsMiss)} miss"
            + (_query == RayQuery.Nearest ? $", {Share(hit => hit.PrimitiveId < triangles)} hit a building" : ""));
    }

    [GlobalCleanup]
    public async Task CleanupAsync() => await _scene.DisposeAsync();

    [Benchmark(OperationsPerInvoke = RaySet.Batches * RaySet.BatchSize)]
    public async Task OneCore()
    {
        for (int batch = 0; batch < RaySet.Batches; batch++)
        {
            await TraceAsync(batch, _hits.AsMemory(batch * RaySet.BatchSize, RaySet.BatchSize));
        }
    }

    [Benchmark(OperationsPerInvoke = RoundsOnAllCores * RaySet.Batches * RaySet.BatchSize)]
    public void AllCores() => Parallel.For(
        0,
        RoundsOnAllCores * RaySet.Batches,
        new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
        () => new RayHit[RaySet.BatchSize],
        (i, _, hits) =>
        {
            // The processor version has finished when the call returns.
            TraceAsync(i % RaySet.Batches, hits).GetAwaiter().GetResult();
            return hits;
        },
        _ => { });

    private ValueTask TraceAsync(int batch, Memory<RayHit> hits) => _scene.TraceAsync(
        _rays.AsMemory(batch * RaySet.BatchSize, RaySet.BatchSize), hits, _query, CancellationToken.None);

    private string Share(Func<RayHit, bool> condition) =>
        ((double)_hits.Count(condition) / _hits.Length).ToString("P1", System.Globalization.CultureInfo.InvariantCulture);
}
