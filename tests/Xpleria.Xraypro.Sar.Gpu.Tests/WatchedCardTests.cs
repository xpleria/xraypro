using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Moments that the tests with a hanging driver meet only by luck.</summary>
public sealed class WatchedCardTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CardGeometry Geometry() => new(TestScenes.Triangles(TestScenes.Square(10, 0)));

    [Fact]
    public void Work_that_was_given_up_before_its_thread_came_is_not_begun()
    {
        Exception? told = null;
        var call = new CardCall(null, hasTurn: false, exception => told = exception);
        Assert.False(call.TryGiveUp(Long));
        Assert.True(call.TryGiveUp(TimeSpan.Zero));
        Assert.False(call.TryGiveUp(TimeSpan.Zero));
        call.Tell();
        Assert.Contains("waiting for a thread", Assert.IsType<TimeoutException>(told?.InnerException).Message);
        Assert.Throws<RayTracerException>(() => call.Do<int>(() => throw new InvalidOperationException("begun")));
        Assert.False(call.TryEnd());
    }

    [Fact]
    public void Thread_that_comes_back_too_late_gets_into_no_further_call()
    {
        var call = new CardCall(null, hasTurn: false, _ => { });
        int calls = 0;
        Assert.Throws<RayTracerException>(() => call.Do(() =>
        {
            CardCall.Note("first", 1);
            calls++;
            Assert.True(call.TryGiveUp(TimeSpan.Zero));
            CardCall.Note("second", 2);
            return calls++;
        }));
        Assert.Equal(1, calls);
        Assert.StartsWith("first, line 1", call.ToString());
        Assert.False(call.TryEnd());
    }

    [Fact]
    public void Work_that_has_ended_is_not_given_up()
    {
        var call = new CardCall(null, hasTurn: false, _ => { });
        Assert.Equal(7, call.Do(() => 7));
        Assert.True(call.TryEnd());
        Assert.False(call.TryGiveUp(TimeSpan.Zero));
    }

    [Fact]
    public async Task Card_that_is_being_closed_waits_for_running_work_and_takes_no_more()
    {
        using var goOn = new ManualResetEventSlim();
        using var started = new SemaphoreSlim(0);
        var inner = new SimulatedCard();
        var card = new WatchedCard(new CardSettings(), _ => inner);
        inner.WhenSending = _ =>
        {
            started.Release();
            goOn.Wait(Long);
        };
        Task<WatchedScene> sending = card.SendAsync(Geometry(), Token);
        Assert.True(await started.WaitAsync(Long, Token));
        Task closing = Task.Factory.StartNew(card.Close, Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // Work is refused from the moment on in which the closing has begun.
        for (int i = 0; i < 1000 && await Record.ExceptionAsync(() => card.ReadLimitAsync(0)) is null; i++)
        {
            await Task.Delay(5, Token);
        }

        var refusal = await Assert.ThrowsAsync<RayTracerException>(() => card.ReadLimitAsync(0));
        Assert.Equal("The graphics card is being closed.", refusal.Message);
        Assert.False(closing.IsCompleted);
        Assert.False(inner.IsDisposed);
        goOn.Set();
        await sending.WaitAsync(Long, Token);
        await closing.WaitAsync(Long, Token);
        Assert.True(inner.IsDisposed);
    }

    // Checks the simulated driver itself: it must tell the scene that is being worked on from another one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Release_during_a_batch_is_a_fault_only_for_the_scene_of_the_batch(bool isOwn)
    {
        using var driver = new SimulatedDriver();
        using var goOn = new ManualResetEventSlim();
        using var waits = new ManualResetEventSlim();
        var card = new VulkanCard(driver.Load, null, new CardSettings { BatchesAtOnce = 1 });
        ICardScene scene = card.Send(Geometry(), Token), other = card.Send(Geometry(), Token);
        driver.WhenWaiting = () =>
        {
            waits.Set();
            goOn.Wait(Long);
            return Silk.NET.Vulkan.Result.Success;
        };
        Task batch = Task.Factory.StartNew(
            () => card.Trace(scene, new RayBatch(new Ray[100], new RayHit[100]), any: false),
            Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(waits.Wait(Long, Token));
        Assert.Empty(driver.Faults);
        (isOwn ? scene : other).Dispose();

        // Two trees, their buffer, its memory and the semaphore.
        Assert.Equal(isOwn ? 5 : 0, driver.Faults.Count(fault => fault.EndsWith("while the card may still use it", StringComparison.Ordinal)));
        goOn.Set();
        await batch.WaitAsync(Long, Token);
        (isOwn ? other : scene).Dispose();
        card.Dispose();
        Assert.Equal(0, driver.Live);
    }

    [Fact]
    public async Task Hang_while_work_is_handed_over_keeps_no_other_thread()
    {
        using var driver = new SimulatedDriver();
        var card = new VulkanCard(driver.Load, null, new CardSettings { BatchesAtOnce = 4 });
        ICardScene scene = card.Send(Geometry(), Token);
        int calls = 0;
        driver.WhenSubmitting = () =>
        {
            Interlocked.Increment(ref calls);
            driver.GoOn.Wait(Long);
            return Silk.NET.Vulkan.Result.Success;
        };

        // The simulated card has two queues, so two of the four hang in the driver and two wait for them.
        Task[] batches = [.. Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
            () => card.Trace(scene, new RayBatch(new Ray[100], new RayHit[100]), any: false),
            Token, TaskCreationOptions.LongRunning, TaskScheduler.Default))];
        for (int i = 0; i < 1000 && Volatile.Read(ref calls) < 2; i++)
        {
            await Task.Delay(5, Token);
        }

        await Task.Delay(50, Token);
        Assert.Equal(2, calls);
        card.GiveUp();
        for (int i = 0; i < 1000 && batches.Count(batch => batch.IsCompleted) < 2; i++)
        {
            await Task.Delay(5, Token);
        }

        Assert.Equal(2, batches.Count(batch => batch.IsFaulted));
        driver.GoOn.Set();
        await Assert.ThrowsAsync<RayTracerException>(() => Task.WhenAll(batches).WaitAsync(Long, Token));
        Assert.Equal(2, calls);
    }
}
