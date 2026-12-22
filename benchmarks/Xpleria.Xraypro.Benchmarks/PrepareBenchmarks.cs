using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>Time and memory for the search structures. Both are built on one core.</summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 10, iterationCount: 10)]
public class PrepareBenchmarks
{
    private readonly ProcessorRayTracer _tracer = new();
    private RayGeometry _buildings = null!;
    private RayGeometry _terrain = null!;

    /// <summary>Side of the imaged square in metres.</summary>
    [Params(1000, 5000)]
    public int Side { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        RayGeometry all = Town.Create(Side).Geometry;
        _buildings = new RayGeometry(all.Vertices, all.Indices);
        _terrain = new RayGeometry(default, default, all.Terrain);
        Console.WriteLine($"// Scene: {all.Indices.Length / 3} triangles, {(long)all.Terrain!.Rows * all.Terrain.Columns} terrain cells");
    }

    [Benchmark]
    public async Task<IRayScene> TriangleTree() => await _tracer.PrepareAsync(_buildings, CancellationToken.None);

    [Benchmark]
    public async Task<IRayScene> TerrainPyramid() => await _tracer.PrepareAsync(_terrain, CancellationToken.None);
}
