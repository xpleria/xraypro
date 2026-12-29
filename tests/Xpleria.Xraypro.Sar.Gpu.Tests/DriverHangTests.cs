using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>A driver that does not come back from a call, at every call that there is.</summary>
public sealed class DriverHangTests
{
    // Longer than anything here takes, so that a wait without an end fails instead of hanging the tests.
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(15);

    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // On a slow machine a scene would read the free memory a second time, and every later call would get another number.
    private static readonly string? Late = Environment.GetEnvironmentVariable("PROBE_LATE_LOG");
    private static readonly Lock LateGate = new();

    // Every image over 5 s with all its steps; of the others only how long they took.
    private static void Tell(int call, List<(long At, string What)> steps, long begin)
    {
        (long At, string What)[] own;
        lock (steps)
        {
            own = [.. steps.Where(step => step.At >= begin)];
        }

        double all = Stopwatch.GetElapsedTime(begin).TotalSeconds;
        if (Late is null)
        {
            return;
        }

        var line = new System.Text.StringBuilder(FormattableString.Invariant($"{Environment.Version.Major} call {call} took {all:F2}"));
        if (all > 5)
        {
            long before = begin;
            foreach ((long at, string what) in own)
            {
                line.Append(FormattableString.Invariant($" | +{Stopwatch.GetElapsedTime(before, at).TotalSeconds:F2} {what}"));
                before = at;
            }

            line.Append(FormattableString.Invariant($" | +{Stopwatch.GetElapsedTime(before).TotalSeconds:F2} test goes on"));
        }

        lock (LateGate)
        {
            File.AppendAllText($"{Late}.{Environment.Version.Major}", line.Append('\n').ToString());
        }
    }

    private static VulkanRayTracer Start(SimulatedDriver driver, TimeSpan limit, Action<string>? step = null) => new(
        new CardSettings
        {
            ProcessorBatch = 0, BatchesAtOnce = 1, TimeLimit = limit, MemoryInterval = Long, StartThread = driver.StartThread,
            Step = step ?? (_ => { }),
        },
        settings => new VulkanCard(driver.Load, null, settings));

    // On a thread of its own, because a call that never ends must not take the test with it.
    private static Task<T> Apart<T>(Func<Task<T>> work) => Task.Factory.StartNew(
        work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    // Without blocking a thread of the pool: with many tests at once there would be none left for the images.
    private static async Task WaitAsync(ManualResetEventSlim signal)
    {
        long start = Stopwatch.GetTimestamp();
        while (!signal.IsSet)
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < Long, "The driver did not get that far.");
            await Task.Delay(5, Token);
        }
    }

    private static async Task<int> MakeImageAsync(VulkanRayTracer tracer, CancellationToken ct, Action<string>? step = null)
    {
        step?.Invoke("test: own thread begins the image");
        await using (IRayScene scene = await tracer.PrepareAsync(Square, ct))
        {
            step?.Invoke("image: prepared");
            await scene.TraceAsync(new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, ct);
            step?.Invoke("image: traced");
        }

        step?.Invoke("image: scene released");
        return 0;
    }

    // Calls until the card is started, until the image is finished, and until everything is released.
    private static async Task<(int Started, int Traced, int All)> CountAsync()
    {
        using var driver = new SimulatedDriver();
        VulkanRayTracer tracer = Start(driver, Long);
        int started = driver.Met, traced;
        await using (IRayScene scene = await tracer.PrepareAsync(Square, Token))
        {
            await scene.TraceAsync(new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, Token);
            traced = driver.Met;
        }

        await tracer.DisposeAsync();
        Assert.Equal(0, driver.Live);
        return (started, traced, driver.Met);
    }

    private static async Task ForEachCallAsync(int first, int last, Func<int, Task> test)
    {
        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(
            Enumerable.Range(first, last - first + 1), new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = Token },
            async (call, _) =>
            {
                try
                {
                    await test(call);
                }
                catch (Exception exception)
                {
                    failures.Add($"call {call}: {exception.GetType().Name} {exception.Message.ReplaceLineEndings(" ")}");
                }
            });
        Assert.True(failures.IsEmpty, $"{failures.Count} of {last - first + 1}: {string.Join("; ", failures.Order())}");
    }

    [Fact]
    public async Task No_image_waits_longer_than_the_limit_wherever_the_driver_hangs()
    {
        (int started, int traced, int all) = await CountAsync();
        Assert.InRange(started, 40, traced);
        await ForEachCallAsync(1, all, async call =>
        {
            // Not disposed after a failure: a thread may still use its memory.
            var driver = new SimulatedDriver { HangAt = call };
            try
            {
                VulkanRayTracer? running = null;
                var steps = new List<(long At, string What)>();
                void Step(string what)
                {
                    lock (steps)
                    {
                        steps.Add((Stopwatch.GetTimestamp(), what));
                    }
                }

                string State() => FormattableString.Invariant(
                    $"{driver.Met} calls, slowest thread {driver.SlowestStart:F1} s, hangs [{string.Join("; ", running?.Hangs ?? [])}]");
                VulkanRayTracer tracer = await Apart(() => Task.FromResult(Start(driver, TimeSpan.FromSeconds(1), Step))).WithinAsync(Long, State);
                running = tracer;
                long begin = Stopwatch.GetTimestamp();
                Exception? failure = await Record.ExceptionAsync(() => Apart(() => MakeImageAsync(tracer, Token, Step)).WithinAsync(Long, State));
                Tell(call, steps, begin);

                // A card that hung at its start is given up before the image comes, which then starts another one. While the
                // scene is released the image is finished already.
                if (call > started && call <= traced)
                {
                    Assert.Equal(CardFailure.Silent.Message(), Assert.IsType<RayTracerException>(failure).Message);
                }
                else
                {
                    Assert.Null(failure);
                }

                await Apart(async () =>
                {
                    await tracer.DisposeAsync();
                    return 0;
                }).WithinAsync(Long, State);
                Assert.True(driver.Hangs.IsSet);

                // The hang names itself, and what the card holds counts against the next one.
                Assert.Matches(@"^\.?\w+, line [1-9]\d*, for \d", Assert.Single(tracer.Hangs));
                Assert.True(tracer.FailedBytes >= (long)driver.Taken, $"{tracer.FailedBytes} of {driver.Taken} bytes count.");
                Assert.True(call <= started || call > traced || tracer.FailedBytes > 0);

                // The driver comes back after all. Nobody may touch the card any more.
                int before = driver.Met, live = driver.Live;
                driver.GoOn.Set();
                await WaitAsync(driver.HasReturned);
                await Task.Delay(50, Token);

                // Silk.NET looks a function up before its first call, and asks for a list in two calls.
                Assert.InRange(driver.Met - before, 0, 2);
                Assert.InRange(driver.Live, live - 1, live + 1);
                Assert.True(tracer.FailedBytes >= (long)driver.Taken);
            }
            finally
            {
                driver.GoOn.Set();
            }

            driver.Dispose();
        });
    }

    [Fact]
    public async Task An_image_can_be_cancelled_wherever_the_driver_hangs()
    {
        (int started, int traced, _) = await CountAsync();
        var limit = TimeSpan.FromMinutes(5);
        await ForEachCallAsync(started + 1, traced, async call =>
        {
            var driver = new SimulatedDriver { HangAt = call, LongestWait = limit };
            VulkanRayTracer tracer = await Apart(() => Task.FromResult(Start(driver, limit)));
            using var stop = new CancellationTokenSource();
            Task image = Apart(() => MakeImageAsync(tracer, stop.Token));
            try
            {
                await WaitAsync(driver.Hangs);
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.WaitAsync(TimeSpan.FromSeconds(5), Token));
            }
            finally
            {
                driver.GoOn.Set();
            }

            // The driver was only slow: the card goes on, and what the cancelled image left behind is released.
            await MakeImageAsync(tracer, Token).WaitAsync(Long, Token);
            await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
            Assert.Empty(driver.Faults);
            Assert.Equal(0, driver.Live);
            driver.Dispose();
        });
    }
}
