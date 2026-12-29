using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>
/// Throwaway measurement: the same slow card start in many tracers, once as the first start on threads of their own, once as
/// a start after a loss. The only difference is who waits for it. Meanwhile other work asks for the pool.
/// </summary>
public sealed class PoolHoldTests
{
    private const int Tracers = 32;
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Slow_starts_leave_the_pool_alone(bool again)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var gate = new ManualResetEventSlim();
        using var allBegun = new CountdownEvent(Tracers);
        long asked = 0;
        double lastBegun = 0;
        var settings = new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 1, TimeLimit = TimeSpan.FromMinutes(2) };

        SimulatedCard SlowStart()
        {
            lock (allBegun)
            {
                lastBegun = Stopwatch.GetElapsedTime(asked).TotalSeconds;
                allBegun.Signal();
            }

            gate.Wait(token);
            return new SimulatedCard { Limit = 10_000 };
        }

        // For the starts after a loss: every tracer has a card, and loses it.
        var tracers = new List<VulkanRayTracer>();
        for (int i = 0; again && i < Tracers; i++)
        {
            SimulatedCard? first = null;
            var tracer = new VulkanRayTracer(settings, _ => first is null ? first = new SimulatedCard { Limit = 10_000 } : SlowStart());
            IRayScene scene = await tracer.PrepareAsync(Square, token);
            first!.WhenTracing = () => first.Fail(CardFailure.Lost);
            await Assert.ThrowsAsync<RayTracerException>(async () => await scene.TraceAsync(
                new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, token));
            await scene.DisposeAsync();
            tracers.Add(tracer);
        }

        // The measurement itself needs no thread of the pool.
        var result = new TaskCompletionSource<(double Slowest, int Threads, bool All)>(TaskCreationOptions.RunContinuationsAsynchronously);
        asked = Stopwatch.GetTimestamp();
        Task<VulkanRayTracer>[] firstStarts = again ? [] : [.. Enumerable.Range(0, Tracers).Select(_ => Task.Factory.StartNew(
            () => new VulkanRayTracer(settings, _ => SlowStart()), token, TaskCreationOptions.LongRunning, TaskScheduler.Default))];
        Task<IRayScene>[] images = [.. tracers.Select(tracer => tracer.PrepareAsync(Square, token).AsTask())];
        new Thread(() =>
        {
            double slowest = 0;
            int most = 0;
            bool all = false;
            var answers = new List<ManualResetEventSlim>();
            while (!all && Stopwatch.GetElapsedTime(asked).TotalSeconds < 30)
            {
                var began = new ManualResetEventSlim();
                answers.Add(began);
                long queued = Stopwatch.GetTimestamp();
                ThreadPool.UnsafeQueueUserWorkItem(_ => began.Set(), null);
                began.Wait(TimeSpan.FromSeconds(30));
                slowest = Math.Max(slowest, Stopwatch.GetElapsedTime(queued).TotalSeconds);
                most = Math.Max(most, ThreadPool.ThreadCount);
                all = allBegun.Wait(50);
            }

            gate.Set();
            result.SetResult((slowest, most, all));
        }) { IsBackground = true }.Start();

        (double slowest, int threads, bool all) = await result.Task;
        tracers.AddRange(await Task.WhenAll(firstStarts));
        foreach (IRayScene scene in await Task.WhenAll(images))
        {
            await scene.DisposeAsync();
        }

        foreach (VulkanRayTracer tracer in tracers)
        {
            await tracer.DisposeAsync();
        }

        ThreadPool.GetMinThreads(out int least, out _);
        string line = string.Create(CultureInfo.InvariantCulture,
            $".NET {Environment.Version}, {(again ? "start after a loss" : "first start, own threads")}: {Tracers} slow starts, all begun: {all}, "
            + $"the last after {lastBegun:F2} s; other work waited up to {slowest:F2} s for the pool; pool at least {least}, at most {threads} threads");
        if (Environment.GetEnvironmentVariable("POOL_LOG") is { Length: > 0 } log)
        {
            await File.AppendAllTextAsync(log, line + "\n", token);
        }

        Assert.True(slowest < 0.5, line);
    }
}
