using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>An image is given up at any moment of the tracing: the work ends with the call, and nothing stays in memory.</summary>
public sealed class CancelledImageTests
{
    private const int Threads = 4;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly FixedSceneSource Town = SarImagerTests.Fixed(
        (_, _) => 0,
        Enumerable.Range(0, 9).Select(i =>
        {
            (float x, float y) = ((i % 3 * 40) - 45, (i / 3 * 40) - 45);
            return Imaging.LineTracerTests.Box(x, x + 10, y, y + 10, 12);
        }));

    [Fact]
    public async Task CancellingAtAnyMomentEndsTheWorkAndReleasesTheMemory()
    {
        // A whole image first: it tells how many calls there are to choose from, and that the watch sees them end.
        var whole = new Watch(int.MaxValue, null);
        var imager = new SarImager(Town, options: Options, tracer: whole);
        await imager.RenderAsync(SarImagerTests.Request(200), Token);
        Assert.InRange(whole.Calls, 20, int.MaxValue);

        var random = new Random(7);
        for (int i = 0; i < 8; i++)
        {
            int at = random.Next(1, whole.Calls * 9 / 10);
            using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var watch = new Watch(at, source);
            var stopped = new SarImager(Town, options: Options, tracer: watch);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => stopped.RenderAsync(SarImagerTests.Request(200), source.Token));

            // Until the cancelling has taken effect the others go on. After that each thread may have been on its way
            // into one more call.
            int calls = watch.Calls;
            Assert.InRange(watch.CallsWhenCancelled, at, int.MaxValue);
            Assert.InRange(calls, watch.CallsWhenCancelled, watch.CallsWhenCancelled + Threads);
            Assert.Equal(0, watch.Working);
            Assert.True(watch.Disposed, $"cancelled in call {at}: the tracer's scene is still open");

            Assert.True(await watch.ReleasedAsync(), $"cancelled in call {at}: {watch.Alive} of {watch.Seen} are still held");
            Assert.Equal(calls, watch.Calls);
            GC.KeepAlive(stopped);
        }
    }

    private static SarOptions Options => new() { MaxDegreeOfParallelism = Threads };

    /// <summary>Traces like the processor, cancels in one call, and remembers what it saw without keeping it alive.</summary>
    private sealed class Watch(int cancelAt, CancellationTokenSource? source) : IRayTracer
    {
        private readonly ConcurrentBag<WeakReference> _seen = [];
        private int _calls;
        private int _working;

        public int Calls => Volatile.Read(ref _calls);

        public int CallsWhenCancelled { get; private set; }

        public int Working => Volatile.Read(ref _working);

        public int Seen => _seen.Count;

        public int Alive => _seen.Count(seen => seen.IsAlive);

        public bool Disposed { get; private set; }

        public string Name => "watch";

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
        {
            IRayScene scene = await new ProcessorRayTracer().PrepareAsync(geometry, ct);
            _seen.Add(new WeakReference(scene));
            return new Watched(this, scene);
        }

        // A thread that has just ended its work may hold the last arrays for a moment.
        public async Task<bool> ReleasedAsync()
        {
            for (int i = 0; i < 100 && Alive > 0; i++)
            {
                await Task.Delay(50, Token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return Alive == 0;
        }

        private sealed class Watched(Watch owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                Interlocked.Increment(ref owner._working);
                try
                {
                    if (Interlocked.Increment(ref owner._calls) == owner.CancelAt)
                    {
                        owner.Cancel();
                    }

                    owner.Note(rays, hits);
                    await inner.TraceAsync(rays, hits, query, ct);
                }
                finally
                {
                    Interlocked.Decrement(ref owner._working);
                }
            }

            public ValueTask DisposeAsync()
            {
                owner.Disposed = true;
                return inner.DisposeAsync();
            }
        }

        private int CancelAt => cancelAt;

        private void Cancel()
        {
            source!.Cancel();
            CallsWhenCancelled = Calls;
        }

        private void Note(ReadOnlyMemory<Ray> rays, ReadOnlyMemory<RayHit> hits)
        {
            Assert.True(MemoryMarshal.TryGetArray(rays, out ArraySegment<Ray> from));
            Assert.True(MemoryMarshal.TryGetArray(hits, out ArraySegment<RayHit> to));
            _seen.Add(new WeakReference(from.Array));
            _seen.Add(new WeakReference(to.Array));
        }
    }
}
