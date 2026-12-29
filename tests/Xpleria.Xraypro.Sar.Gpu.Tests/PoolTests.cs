using System.Diagnostics;
using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Not beside other tests, because they use threads of the same pool.</summary>
[CollectionDefinition(nameof(PoolTests), DisableParallelization = true)]
public sealed class PoolTestsAlone;

/// <summary>The application keeps the threads of its pool, however slowly cards start.</summary>
[Collection(nameof(PoolTests))]
public sealed class PoolTests
{
    private const int Tracers = 32;
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    // Longer than all that is measured, or the starts would end before that.
    private static readonly TimeSpan Held = TimeSpan.FromSeconds(90);
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Slow_starts_after_a_loss_hold_no_threads_of_the_pool()
    {
        using var goOn = new ManualResetEventSlim();
        using var allBegun = new CountdownEvent(Tracers);
        var settings = new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 1, TimeLimit = TimeSpan.FromMinutes(2) };
        var tracers = new List<VulkanRayTracer>();
        for (int i = 0; i < Tracers; i++)
        {
            SimulatedCard? first = null;
            var tracer = new VulkanRayTracer(settings, _ =>
            {
                if (first is null)
                {
                    return first = new SimulatedCard();
                }

                allBegun.Signal();
                goOn.Wait(Held);
                return new SimulatedCard();
            });
            await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
            first!.WhenTracing = () => first.Fail(CardFailure.Lost);
            await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
            tracers.Add(tracer);
        }

        // Measured by a thread of its own. This test holds none of the pool meanwhile.
        int before = Working();
        var result = new TaskCompletionSource<(bool All, int Held)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<IRayScene>[] images = [.. tracers.Select(tracer => tracer.PrepareAsync(Square, Token).AsTask())];
        new Thread(() =>
        {
            bool all = allBegun.Wait(TimeSpan.FromSeconds(60));

            // The threads of the pool that have only started others may need a moment to end.
            long start = Stopwatch.GetTimestamp();
            int held = Working() - before;
            while (held > 2 && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(20);
                held = Math.Min(held, Working() - before);
            }

            goOn.Set();
            result.SetResult((all, held));
        }) { IsBackground = true }.Start();

        (bool all, int held) = await result.Task;
        foreach (IRayScene scene in await Task.WhenAll(images).WaitAsync(Long, Token))
        {
            await scene.DisposeAsync();
        }

        foreach (VulkanRayTracer tracer in tracers)
        {
            await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
        }

        Assert.True(all, "Not every start has begun.");
        Assert.True(held <= 2, $"{Tracers} slow starts hold {held} threads of the pool.");
    }

    // Threads of the pool that are busy with a piece of work, also if they only wait in it.
    private static int Working()
    {
        ThreadPool.GetMaxThreads(out int most, out _);
        ThreadPool.GetAvailableThreads(out int free, out _);
        return most - free;
    }

    private static async Task TraceAsync(IRayScene scene) => await scene.TraceAsync(
        new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, Token);
}
