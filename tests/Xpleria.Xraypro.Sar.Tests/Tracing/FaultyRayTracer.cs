using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

/// <summary>Passes everything on to another tracer, but fails from a given batch on.</summary>
internal sealed class FaultyRayTracer(IRayTracer inner, int goodBatches) : IRayTracer
{
    public string Name => "faulty";

    public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
        new Scene(await inner.PrepareAsync(geometry, ct), goodBatches);

    private sealed class Scene(IRayScene inner, int goodBatches) : IRayScene
    {
        private int _batches;

        public int PreferredBatchSize => inner.PreferredBatchSize;

        public long SizeBytes => inner.SizeBytes;

        public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
        {
            await inner.TraceAsync(rays, hits, query, ct);
            if (Interlocked.Increment(ref _batches) > goodBatches)
            {
                throw new RayTracerException("Made to fail by the test.");
            }
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
