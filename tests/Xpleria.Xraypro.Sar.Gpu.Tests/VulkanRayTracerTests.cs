using System.Numerics;
using Microsoft.Extensions.DependencyInjection;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>The contract with everything above the card, on machines without one.</summary>
public sealed class SimulatedCardContractTests : RayTracerContract
{
    protected override IRayTracer Tracer { get; } = Start(new SimulatedCard());

    protected override IRayTracer FailingTracer
    {
        get
        {
            var card = new SimulatedCard();
            card.WhenTracing = () => card.Fail(CardFailure.Lost);
            return Start(card);
        }
    }

    private static VulkanRayTracer Start(SimulatedCard card) => new(new CardSettings { ProcessorBatch = 0 }, _ => card);
}

/// <summary>Turns, failures, cancelling and disposal of the tracer, with a simulated card.</summary>
public sealed class VulkanRayTracerTests
{
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    // Longer than anything here takes, so that a test which hangs fails.
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly SimulatedCard _card = new();

    // After a loss the tracer starts another one.
    private readonly SimulatedCard _second = new();
    private int _starts;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private VulkanRayTracer Start(CardSettings? settings = null) => new(
        settings ?? new CardSettings { ProcessorBatch = 0 }, _ => _starts++ == 0 ? _card : _second);

    private static Task TraceAsync(IRayScene scene, int rays = 10, CancellationToken? ct = null) => Task.Run(async () =>
    {
        var hits = new RayHit[rays];
        await scene.TraceAsync(
            Enumerable.Repeat(new Ray(new(8, 2, 5), 0, -Vector3.UnitZ, 100), rays).ToArray(), hits, RayQuery.Nearest, ct ?? Token);
        Assert.All(hits, hit => Assert.Equal(5, hit.Distance));
    }, CancellationToken.None);

    private void AssertReleased()
    {
        Assert.Empty(_card.Faults);
        Assert.Equal(0, _card.LiveScenes);
        Assert.True(_card.IsDisposed);
    }

    [Fact]
    public async Task Without_a_card_only_preparing_fails_and_names_the_reason()
    {
        await using var tracer = new VulkanRayTracer(new CardSettings(), _ => throw new RayTracerException("No card here."));
        Assert.Equal(("vulkan/1", null, "No card here."), (tracer.Name, tracer.DeviceName, tracer.UnavailableReason));
        var failure = await Assert.ThrowsAsync<RayTracerException>(async () => await tracer.PrepareAsync(Square, Token));
        Assert.Equal("No card here.", failure.Message);
    }

    [Fact]
    public async Task Public_constructor_does_not_throw_on_any_machine()
    {
        TestCard.RequireDriver();
        await using var tracer = new VulkanRayTracer(new VulkanRayTracerOptions { DeviceName = "no card has this name" });
        Assert.Null(tracer.DeviceName);
        Assert.True(tracer.UnavailableReason is not null, $"Given up in: {string.Join("; ", tracer.Hangs)}");
        TestContext.Current.TestOutputHelper?.WriteLine(tracer.UnavailableReason);
        await Assert.ThrowsAsync<RayTracerException>(async () => await tracer.PrepareAsync(Square, Token));
    }

    [Fact]
    public async Task Small_batches_stay_on_the_processor_and_large_ones_are_split()
    {
        await using (VulkanRayTracer tracer = Start(new CardSettings()))
        {
            await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
            await TraceAsync(scene, 1024);
            Assert.Empty(_card.Batches);
            await TraceAsync(scene, 1025);
            await TraceAsync(scene, 32_769);
            Assert.Equal([1025, 32_768, 1], _card.Batches);
        }

        AssertReleased();
    }

    [Fact]
    public async Task Many_threads_share_the_turns()
    {
        await using (VulkanRayTracer tracer = Start(new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 3 }))
        {
            // The first call stays until a second one is inside, so that two at once do not depend on luck.
            int calls = 0;
            using var two = new ManualResetEventSlim();
            _card.WhenTracing = () =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    two.Set();
                }

                Assert.True(two.Wait(TimeSpan.FromSeconds(10)), "The tracer lets only one call through.");
                Thread.Sleep(1);
            };
            await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            {
                await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
                await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => TraceAsync(scene)));
            }))).WaitAsync(Long, Token);
        }

        Assert.Equal(16 * 8, _card.Batches.Count);
        Assert.InRange(_card.MostBatchesAtOnce, 2, 3);
        AssertReleased();
    }

    [Fact]
    public async Task Waiting_for_a_turn_can_be_cancelled()
    {
        using var started = new SemaphoreSlim(0);
        using var goOn = new ManualResetEventSlim();
        _card.WhenTracing = () =>
        {
            started.Release();
            Assert.True(goOn.Wait(Long, Token));
        };
        await using (VulkanRayTracer tracer = Start(new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 1 }))
        {
            await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
            Task first = TraceAsync(scene);
            Assert.True(await started.WaitAsync(Long, Token));
            using var stop = new CancellationTokenSource();
            Task second = TraceAsync(scene, ct: stop.Token);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Long, Token));
            Assert.False(first.IsCompleted);

            // The turn that was never taken is not given back either: the next batch gets one.
            goOn.Set();
            await first.WaitAsync(Long, Token);
            await TraceAsync(scene).WaitAsync(Long, Token);
        }

        Assert.Equal(1, _card.MostBatchesAtOnce);
        AssertReleased();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preparing_can_be_cancelled_while_it_sends_or_waits_to_send(bool cancelTheOneWaiting)
    {
        using var started = new SemaphoreSlim(0);
        using var goOn = new ManualResetEventSlim();
        _card.WhenSending = ct =>
        {
            started.Release();
            Assert.Equal(cancelTheOneWaiting ? 0 : 1, WaitHandle.WaitAny([goOn.WaitHandle, ct.WaitHandle], Long));
        };
        await using (VulkanRayTracer tracer = Start())
        {
            using var stop = new CancellationTokenSource();
            Task<IRayScene> first = tracer.PrepareAsync(Square, cancelTheOneWaiting ? Token : stop.Token).AsTask();
            Assert.True(await started.WaitAsync(Long, Token));
            if (cancelTheOneWaiting)
            {
                Task<IRayScene> second = tracer.PrepareAsync(Square, stop.Token).AsTask();
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Long, Token));
                goOn.Set();
                await (await first.WaitAsync(Long, Token)).DisposeAsync();
            }
            else
            {
                await stop.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Long, Token));
            }

            _card.WhenSending = _ => { };
            await using IRayScene next = await tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token);
            await TraceAsync(next);
        }

        AssertReleased();
    }

    [Fact]
    public async Task Scene_that_the_card_refuses_is_reported_and_leaves_nothing_behind()
    {
        await using (VulkanRayTracer tracer = Start())
        {
            _card.WhenSending = _ => throw new RayTracerException("Too large.");
            var failure = await Assert.ThrowsAsync<RayTracerException>(async () => await tracer.PrepareAsync(Square, Token));
            Assert.Equal("Too large.", failure.Message);
            Assert.Null(tracer.UnavailableReason);
            _card.WhenSending = _ => { };
            await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
            await TraceAsync(scene);
        }

        AssertReleased();
    }

    [Fact]
    public async Task Lost_card_fails_every_scene_and_is_released_after_the_last_one()
    {
        VulkanRayTracer tracer = Start();
        IRayScene first = await tracer.PrepareAsync(Square, Token), second = await tracer.PrepareAsync(Square, Token);
        _card.WhenTracing = () => _card.Fail(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(first));
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(second));
        Assert.Null(tracer.UnavailableReason);

        await first.DisposeAsync();
        Assert.False(_card.IsDisposed);
        await second.DisposeAsync();
        await _card.Closed.WaitAsync(Long, Token);
        AssertReleased();
        Assert.Equal(1, _starts);
        await tracer.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposal_waits_for_the_scenes_in_use_and_refuses_new_ones(bool synchronously)
    {
        using var started = new SemaphoreSlim(0);
        using var goOn = new ManualResetEventSlim();
        VulkanRayTracer tracer = Start();
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        _card.WhenTracing = () =>
        {
            started.Release();
            Assert.True(goOn.Wait(Long, Token));
        };
        Task call = TraceAsync(scene);
        Assert.True(await started.WaitAsync(Long, Token));

        // Twice at the same time.
        Task[] ends = [.. Enumerable.Range(0, 2).Select(_ => Task.Factory.StartNew(
            () => synchronously ? Run(tracer.Dispose) : tracer.DisposeAsync().AsTask(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap())];
        while (true)
        {
            // Refused as soon as the disposal has begun.
            try
            {
                await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }

        Task released = scene.DisposeAsync().AsTask();
        await Task.Delay(50, Token);
        Assert.DoesNotContain(ends.Append(released), end => end.IsCompleted);
        Assert.False(_card.IsDisposed);

        goOn.Set();
        await Task.WhenAll([.. ends, released, call]).WaitAsync(Long, Token);
        AssertReleased();
        await tracer.DisposeAsync();

        static Task Run(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Disposal_ends_although_the_card_does_not_answer()
    {
        VulkanRayTracer tracer = Start();
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        using var started = new SemaphoreSlim(0);
        using var goOn = new ManualResetEventSlim();
        _card.WhenTracing = () =>
        {
            started.Release();
            Assert.True(goOn.Wait(Long, Token));
            _card.Fail(CardFailure.Silent);
        };
        Task call = TraceAsync(scene);
        Assert.True(await started.WaitAsync(Long, Token));
        Task end = tracer.DisposeAsync().AsTask(), released = scene.DisposeAsync().AsTask();
        goOn.Set();
        await Assert.ThrowsAsync<RayTracerException>(() => call.WaitAsync(Long, Token));
        await Task.WhenAll(end, released).WaitAsync(Long, Token);
        Assert.Empty(_card.Faults);
        Assert.Equal("The tracer has been disposed.", tracer.UnavailableReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposal_does_not_wait_for_the_scenes_of_a_card_that_does_not_answer(bool failsBefore)
    {
        VulkanRayTracer tracer = Start();
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        _card.WhenTracing = () => _card.Fail(CardFailure.Silent);
        Task end = failsBefore ? Task.CompletedTask : tracer.DisposeAsync().AsTask();
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        if (failsBefore)
        {
            end = tracer.DisposeAsync().AsTask();
        }

        await end.WaitAsync(Long, Token);
        await scene.DisposeAsync().AsTask().WaitAsync(Long, Token);
        Assert.Empty(_card.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposal_waits_for_running_calls_even_if_the_card_does_not_answer(bool sending)
    {
        using var started = new SemaphoreSlim(0);
        using var goOn = new ManualResetEventSlim();
        VulkanRayTracer tracer = Start(new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 2 });
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        void Stall()
        {
            started.Release();
            Assert.True(goOn.Wait(Long, Token));
        }

        _card.WhenSending = _ => Stall();
        _card.WhenTracing = Stall;
        var hits = new RayHit[10];
        Array.Fill(hits, new RayHit(42, 42, 42, 42));
        Task Batch() => scene.TraceAsync(
            Enumerable.Repeat(new Ray(new(8, 2, 5), 0, -Vector3.UnitZ, 100), hits.Length).ToArray(), hits, RayQuery.Nearest, Token).AsTask();
        Task stalled = sending ? tracer.PrepareAsync(Square, Token).AsTask() : Batch();
        Assert.True(await started.WaitAsync(Long, Token));

        _card.WhenTracing = () => _card.Fail(CardFailure.Silent);
        await Assert.ThrowsAsync<RayTracerException>(() => Batch().WaitAsync(Long, Token));
        Task end = tracer.DisposeAsync().AsTask();

        // Calls that come now are refused and change nothing.
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene).WaitAsync(Long, Token));
        await Task.Delay(50, Token);
        Assert.False(end.IsCompleted);

        // The scene is still held. What was under way is answered now, but no answer of this card counts any more.
        goOn.Set();
        await end.WaitAsync(Long, Token);
        await Assert.ThrowsAsync<RayTracerException>(() => stalled.WaitAsync(Long, Token));
        Assert.All(hits, hit => Assert.Equal(42, hit.Distance));
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene).WaitAsync(Long, Token));
        await scene.DisposeAsync().AsTask().WaitAsync(Long, Token);
        Assert.Empty(_card.Faults);
    }

    [Fact]
    public async Task Only_calls_that_the_tracer_has_let_in_are_reported_as_ended()
    {
        int running = 0, started = 0, released = 0;
        IRayScene own = await new ProcessorRayTracer().PrepareAsync(Square, Token);
        bool Admit()
        {
            started++;
            if (_card.Failure != CardFailure.None)
            {
                return false;
            }

            running++;
            return true;
        }

        var settings = new CardSettings();
        var card = new WatchedCard(settings, _ => _card);
        var scene = new VulkanRayScene(
            card, null, own, settings, Admit, () => running--, () => Assert.Fail("The card has not answered."), () => released++);
        await TraceAsync(scene);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TraceAsync(scene, ct: new CancellationToken(true)));
        Assert.Equal((2, 0), (started, running));

        Assert.Throws<RayTracerException>(() => _card.Fail(CardFailure.Silent));
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        Assert.Equal((3, 0), (started, running));

        // A refused call does not keep the scene from being released either.
        await scene.DisposeAsync().AsTask().WaitAsync(Long, Token);
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task Scene_is_not_handed_out_if_the_card_failed_while_it_was_prepared()
    {
        VulkanRayTracer tracer = Start();
        _card.WhenSending = _ => Assert.Throws<RayTracerException>(() => _card.Fail(CardFailure.Lost));
        await Assert.ThrowsAsync<RayTracerException>(async () => await tracer.PrepareAsync(Square, Token));
        await _card.Closed.WaitAsync(Long, Token);
        AssertReleased();
        await tracer.DisposeAsync();
    }

    public static TheoryData<Ray> InvalidRays => new(
        new Ray(new(float.NaN, 0, 5), 0, -Vector3.UnitZ, 100),
        new Ray(new(0, float.PositiveInfinity, 5), 0, -Vector3.UnitZ, 100),
        new Ray(new(0, 0, float.NaN), 0, -Vector3.UnitZ, 100),
        new Ray(new(0, 0, 5), 0, default, 100),
        new Ray(new(0, 0, 5), 0, new(0, 0, -1.001f), 100),
        new Ray(new(0, 0, 5), 0, new(0, float.NaN, -1), 100),
        new Ray(new(0, 0, 5), -1, -Vector3.UnitZ, 100),
        new Ray(new(0, 0, 5), float.PositiveInfinity, -Vector3.UnitZ, 100),
        new Ray(new(0, 0, 5), 0, -Vector3.UnitZ, float.PositiveInfinity),
        new Ray(new(0, 0, 5), 0, -Vector3.UnitZ, float.NaN));

    // In every build, checked or not.
    [Theory]
    [MemberData(nameof(InvalidRays), DisableDiscoveryEnumeration = true)]
    public async Task Invalid_ray_does_not_reach_the_card(Ray invalid)
    {
        int batches = 0;
        _card.WhenTracing = () => batches++;
        await using VulkanRayTracer tracer = Start();
        await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
        Ray[] rays = [.. Enumerable.Repeat(new Ray(new(0, 0, 5), 0, -Vector3.UnitZ, 100), 3)];
        await scene.TraceAsync(rays, new RayHit[3], RayQuery.Nearest, Token);
        Assert.Equal(1, batches);
        rays[^1] = invalid;
        var refused = await Assert.ThrowsAsync<RayTracerException>(
            async () => await scene.TraceAsync(rays, new RayHit[3], RayQuery.Nearest, Token));
        Assert.Equal("An invalid ray was not sent to the graphics card.", refused.Message);
        Assert.Equal($"Not a valid ray: {invalid}.", Assert.IsType<ArgumentException>(refused.InnerException).Message);
        Assert.Equal((1, CardFailure.None), (batches, _card.Failure));
    }

    [Fact]
    public async Task Only_the_part_with_the_invalid_ray_is_not_sent()
    {
        await using VulkanRayTracer tracer = Start();
        await using IRayScene scene = await tracer.PrepareAsync(Square, Token);
        var rays = new Ray[CardSettings.GreatestBatch + 2];
        Array.Fill(rays, new Ray(new(0, 0, 5), 0, -Vector3.UnitZ, 100));
        rays[^1] = new Ray(new(0, 0, 5), 0, -Vector3.UnitZ, float.NaN);
        await Assert.ThrowsAsync<RayTracerException>(
            async () => await scene.TraceAsync(rays, new RayHit[rays.Length], RayQuery.Nearest, Token));
        Assert.Equal([CardSettings.GreatestBatch], _card.Batches);
        Assert.Equal(CardFailure.None, _card.Failure);

        // The scene can still be used.
        await scene.TraceAsync(rays.AsMemory(0, 2), new RayHit[2], RayQuery.Nearest, Token);
        Assert.Equal(2, _card.Batches.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Service_container_releases_the_card(bool synchronously)
    {
        // The lines of the design page "Use in a backend".
        VulkanRayTracer card = Start();
        var services = new ServiceCollection();
        services.AddSingleton<IRayTracer>(_ => card);
        ServiceProvider provider = services.BuildServiceProvider();
        await using (IRayScene scene = await provider.GetRequiredService<IRayTracer>().PrepareAsync(Square, Token))
        {
            await TraceAsync(scene);
        }

        if (synchronously)
        {
            provider.Dispose();
        }
        else
        {
            await provider.DisposeAsync();
        }

        AssertReleased();
    }
}
