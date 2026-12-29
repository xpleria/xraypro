using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>The start of a new card after a loss, which has a thread of its own.</summary>
public sealed class NewStartTests : IDisposable
{
    private const string Own = "Xraypro graphics card start";
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    private readonly ConcurrentQueue<Thread> _threads = new();
    private readonly ConcurrentQueue<SimulatedCard> _cards = new();

    // Holds the system before it starts the thread, or the driver inside the start.
    private readonly ManualResetEventSlim _system = new(true);
    private readonly ManualResetEventSlim _driver = new(true);
    private readonly SemaphoreSlim _isHeld = new(0);
    private volatile string? _refused;
    private volatile Exception? _failure;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _system.Set();
        _driver.Set();
    }

    private int Starts => _threads.Count(thread => thread.Name == Own);

    private void StartThread(Thread thread)
    {
        if (thread.Name == _refused)
        {
            throw new InsufficientMemoryException();
        }

        _threads.Enqueue(thread);
        if (thread.Name == Own && !_system.IsSet)
        {
            _isHeld.Release();
            _system.Wait(Long);
        }

        thread.UnsafeStart();
    }

    private SimulatedCard StartCard()
    {
        if (!_driver.IsSet)
        {
            _isHeld.Release();
            _driver.Wait(Long);
        }

        if (_failure is { } failure)
        {
            throw failure;
        }

        var card = new SimulatedCard();
        _cards.Enqueue(card);
        return card;
    }

    // A tracer whose first card is lost and closed. The next start is held if that is asked for.
    private async Task<VulkanRayTracer> LoseAsync(bool? holdsDriver = null)
    {
        var settings = new CardSettings { ProcessorBatch = 0, TimeLimit = TimeSpan.FromSeconds(60), StartThread = StartThread };
        var tracer = new VulkanRayTracer(settings, _ => StartCard());
        SimulatedCard card = Assert.Single(_cards);
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        card.WhenTracing = () => card.Fail(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        await scene.DisposeAsync();
        await card.Closed.WaitAsync(Long, Token);
        if (holdsDriver is { } driver)
        {
            (driver ? _driver : _system).Reset();
        }

        return tracer;
    }

    private void GoOn()
    {
        _system.Set();
        _driver.Set();
    }

    private static async Task TraceAsync(IRayScene scene) => await scene.TraceAsync(
        new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, Token);

    // Everything is closed, and no thread that was started for the cards is left.
    private async Task AssertNothingIsLeftAsync(VulkanRayTracer tracer)
    {
        await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
        Assert.All(_cards, card => Assert.True(card.IsDisposed));
        Assert.All(_cards, card => Assert.Equal((0, 0), (card.LiveScenes, card.Faults.Count)));
        long start = Stopwatch.GetTimestamp();
        while (_threads.Any(thread => thread.IsAlive))
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < Long, "Threads are left.");
            await Task.Delay(5, Token);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Many_images_wait_for_one_start_and_each_can_be_cancelled(bool holdsDriver)
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver);
        using var stop = new CancellationTokenSource();

        // The one that asks for the start is among those that are cancelled.
        Task<IRayScene> first = tracer.PrepareAsync(Square, stop.Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        Task<IRayScene>[] cancelled = [first, .. Enumerable.Range(0, 20).Select(_ => tracer.PrepareAsync(Square, stop.Token).AsTask())];
        Task<IRayScene>[] others = [.. Enumerable.Range(0, 20).Select(_ => tracer.PrepareAsync(Square, Token).AsTask())];
        await stop.CancelAsync();
        foreach (Task<IRayScene> image in cancelled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.WaitAsync(Long, Token));
        }

        // Nothing has let the start go on, so this can only be the cancellation.
        Assert.All(others, image => Assert.False(image.IsCompleted));
        Assert.Equal((1, 1), (Starts, _cards.Count));

        GoOn();
        foreach (IRayScene scene in await Task.WhenAll(others).WaitAsync(Long, Token))
        {
            await TraceAsync(scene);
            await scene.DisposeAsync();
        }

        Assert.Equal((1, 2), (Starts, _cards.Count));
        await AssertNothingIsLeftAsync(tracer);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Start_for_which_nobody_waits_any_more_ends_cleanly(bool holdsDriver, bool isUsedAgain)
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver);
        using var stop = new CancellationTokenSource();
        Task<IRayScene> only = tracer.PrepareAsync(Square, stop.Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only.WaitAsync(Long, Token));

        if (isUsedAgain)
        {
            Task<IRayScene> next = tracer.PrepareAsync(Square, Token).AsTask();
            GoOn();
            await using IRayScene scene = await next.WaitAsync(Long, Token);
            await TraceAsync(scene);
        }

        GoOn();
        await AssertNothingIsLeftAsync(tracer);
        Assert.Equal((1, 2), (Starts, _cards.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task End_of_the_tracer_waits_for_the_start_and_closes_the_card(bool holdsDriver)
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver);
        Task<IRayScene> image = tracer.PrepareAsync(Square, Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        Task end = tracer.DisposeAsync().AsTask();
        await Task.Delay(50, Token);
        Assert.False(end.IsCompleted);

        GoOn();
        await end.WaitAsync(Long, Token);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => image.WaitAsync(Long, Token));
        await AssertNothingIsLeftAsync(tracer);
        Assert.Equal(2, _cards.Count);
    }

    // Once the thread for the start itself, once the first thread of the new card.
    [Theory]
    [InlineData(Own)]
    [InlineData("Xraypro graphics card")]
    public async Task Refused_thread_is_told_to_the_images_and_not_counted(string refused)
    {
        VulkanRayTracer tracer = await LoseAsync();
        _refused = refused;
        for (int i = 0; i < 4; i++)
        {
            var failure = await Assert.ThrowsAsync<RayTracerException>(
                () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
            Assert.Equal("The system has no thread for the graphics card.", failure.Message);
            Assert.Null(tracer.UnavailableReason);
        }

        _refused = null;
        await using (IRayScene scene = await tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token))
        {
            await TraceAsync(scene);
        }

        await AssertNothingIsLeftAsync(tracer);
    }

    // Without a catch on that thread the process would end.
    [Fact]
    public async Task Unexpected_failure_of_the_start_reaches_the_image_and_is_counted()
    {
        VulkanRayTracer tracer = await LoseAsync();
        _failure = new InvalidOperationException("Not expected.");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
        Assert.Equal("Not expected.", failure.Message);
        Assert.NotNull(tracer.UnavailableReason);
        await AssertNothingIsLeftAsync(tracer);
    }
}
