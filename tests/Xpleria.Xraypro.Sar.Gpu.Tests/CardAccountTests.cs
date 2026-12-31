using System.Diagnostics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Who gets memory of the card, when, and who is refused.</summary>
public sealed class CardAccountTests
{
    private const string NoRoom = "The graphics card has not enough memory for the scene.";

    // Longer than anything here takes, so that a test which hangs fails.
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly SimulatedCard _card = new() { Limit = 1000 };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private CardAccount Open(TimeSpan? patience = null, long? most = null) =>
        Open(_card, new CardSettings { Patience = patience ?? Long, MaxMemoryBytes = most });

    private static CardAccount Open(SimulatedCard card, CardSettings settings) => new(new WatchedCard(settings, _ => card), settings);

    private static Task<CardAccount.Reservation> Reserve(CardAccount account, long bytes, CancellationToken? ct = null) =>
        account.ReserveAsync(new CardNeed(bytes), ct ?? Token);

    [Fact]
    public async Task Many_images_at_the_same_moment_never_take_more_than_there_is()
    {
        CardAccount account = Open();
        int building = 0, mostBuilding = 0;
        long most = 0;
        var gate = new Lock();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(async () =>
        {
            using CardAccount.Reservation place = await Reserve(account, 300 + (i % 7 * 100));
            Look(1);
            await Task.Delay(1, Token);
            Look(-1);
            place.Keep(100);
            await Task.Delay(5, Token);
            Look(0);
        }))).WaitAsync(Long, Token);

        Assert.Equal((0, 1), (account.Held, mostBuilding));
        Assert.InRange(most, 500, 1000);

        void Look(int change)
        {
            lock (gate)
            {
                building += change;
                (mostBuilding, most) = (Math.Max(mostBuilding, building), Math.Max(most, account.Held));
            }
        }
    }

    [Fact]
    public async Task A_small_scene_does_not_overtake_a_large_one()
    {
        CardAccount account = Open();
        CardAccount.Reservation first = await Reserve(account, 500);
        first.Keep(500);
        Task<CardAccount.Reservation> large = Reserve(account, 900), small = Reserve(account, 100);
        await Task.Delay(300, Token);
        Assert.False(large.IsCompleted || small.IsCompleted);

        first.Dispose();
        using CardAccount.Reservation second = await large.WaitAsync(Long, Token);
        Assert.Equal(900, account.Held);
        Assert.False(small.IsCompleted);

        // Its turn comes when the one before has been built.
        second.Keep(200);
        using CardAccount.Reservation third = await small.WaitAsync(Long, Token);
        Assert.Equal(300, account.Held);
    }

    [Fact]
    public async Task Whoever_is_cancelled_while_waiting_holds_up_nobody()
    {
        CardAccount account = Open();
        CardAccount.Reservation first = await Reserve(account, 500);
        first.Keep(500);
        using var stop = new CancellationTokenSource();
        Task<CardAccount.Reservation> large = Reserve(account, 900, stop.Token), small = Reserve(account, 100);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => large.WaitAsync(Long, Token));
        (await small.WaitAsync(Long, Token)).Dispose();
        first.Dispose();
        Assert.Equal(0, account.Held);
    }

    // The memory becomes free after the cancellation, but before whoever waits has noticed that.
    [Fact]
    public async Task Memory_granted_after_a_cancellation_goes_back()
    {
        // It does not look for itself meanwhile, or it could notice the cancellation before the memory is there.
        long begun = Stopwatch.GetTimestamp();
        CardAccount account = Open(_card, new CardSettings { Patience = Long * 4, MemoryInterval = Long * 4 });
        CardAccount.Reservation first = await Reserve(account, 500);
        first.Keep(500);
        using var stop = new CancellationTokenSource();
        Task<CardAccount.Reservation> late = Reserve(account, 900, stop.Token);

        // The last one to be registered is called first, so the one who waits does not know yet. If the wait ends in here,
        // the memory was granted.
        bool isGranted = false;
        await using CancellationTokenRegistration before = stop.Token.Register(() =>
        {
            first.Dispose();
            isGranted = ((IAsyncResult)late).AsyncWaitHandle.WaitOne(Long);
        });
        await stop.CancelAsync();
        Assert.True(isGranted);
        Assert.True(Stopwatch.GetElapsedTime(begun) < Long * 4, "Too slow: it may have looked for itself.");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => late.WaitAsync(Long, Token));
        Assert.Equal(0, account.Held);
    }

    [Fact]
    public async Task Waiting_ends_after_a_while()
    {
        CardAccount account = Open(patience: TimeSpan.FromMilliseconds(200));
        const string Late = "The graphics card had no room for the scene in time.";

        // On a slow machine the short time can also be over before the first scene has its room.
        CardAccount.Reservation? first = null;
        for (long start = Stopwatch.GetTimestamp(); first is null && Stopwatch.GetElapsedTime(start) < Long;)
        {
            try
            {
                first = await Reserve(account, 500);
            }
            catch (RayTracerException exception) when (exception.Message == Late)
            {
            }
        }

        Assert.NotNull(first);
        var failure = await Assert.ThrowsAsync<RayTracerException>(() => Reserve(account, 600).WaitAsync(Long, Token));
        Assert.Equal(Late, failure.Message);
        Assert.Equal(500, account.Held);
    }

    [Fact]
    public async Task Memory_that_another_program_takes_or_gives_back_is_seen_while_waiting()
    {
        CardAccount account = Open();
        CardAccount.Reservation first = await Reserve(account, 500);
        first.Keep(500);
        Task<CardAccount.Reservation> waiting = Reserve(account, 600);
        _card.Limit = 1100;
        using (await waiting.WaitAsync(Long, Token))
        {
            waiting = Reserve(account, 700);
            _card.Limit = 650;
            Assert.Equal(NoRoom, (await Assert.ThrowsAsync<RayTracerException>(() => waiting.WaitAsync(Long, Token))).Message);
        }

        first.Dispose();
        Assert.Equal(0, account.Held);
    }

    [Fact]
    public async Task A_scene_that_can_never_fit_is_refused_at_once_wherever_it_stands()
    {
        CardAccount account = Open();
        await Assert.ThrowsAsync<RayTracerException>(() => Reserve(account, 1001));
        using CardAccount.Reservation first = await Reserve(account, 500);
        Task<CardAccount.Reservation> waiting = Reserve(account, 600), never = Reserve(account, 1001);
        Assert.Equal(NoRoom, (await Assert.ThrowsAsync<RayTracerException>(() => never.WaitAsync(Long, Token))).Message);
        Assert.False(waiting.IsCompleted);
        first.Dispose();
        (await waiting.WaitAsync(Long, Token)).Dispose();
    }

    [Theory]
    [InlineData(400L, 400)]
    [InlineData(5000L, 1000)]
    [InlineData(null, 1000)]
    public async Task The_setting_only_lowers_the_limit(long? most, long expected)
    {
        CardAccount account = Open(most: most);
        (await Reserve(account, expected)).Dispose();
        await Assert.ThrowsAsync<RayTracerException>(() => Reserve(account, expected + 1));
    }

    [Fact]
    public async Task What_the_card_needs_for_itself_is_taken_off()
    {
        CardAccount account = Open(new SimulatedCard { Limit = 1000, OwnBytes = 150 }, new CardSettings());
        (await Reserve(account, 850)).Dispose();
        await Assert.ThrowsAsync<RayTracerException>(() => Reserve(account, 851));
    }

    [Fact]
    public async Task Nobody_waits_for_a_card_that_was_lost()
    {
        CardAccount account = Open();
        using CardAccount.Reservation first = await Reserve(account, 500);
        Task<CardAccount.Reservation> waiting = Reserve(account, 600);
        Assert.Throws<RayTracerException>(() => _card.Fail(CardFailure.Lost));
        var failure = await Assert.ThrowsAsync<RayTracerException>(() => waiting.WaitAsync(Long, Token));
        Assert.Equal(CardFailure.Lost.Message(), failure.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_setting_below_1_is_refused(long bytes)
    {
        var refusal = Assert.Throws<InvalidRequestException>(
            () => new VulkanRayTracer(new VulkanRayTracerOptions { MaxCardMemoryBytes = bytes }));
        Assert.Contains("MaxCardMemoryBytes", refusal.Message, StringComparison.Ordinal);
    }
}
