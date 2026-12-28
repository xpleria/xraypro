using Silk.NET.Vulkan;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Start, failure and release of a card, with a simulated driver.</summary>
public sealed class VulkanCardTests : IDisposable
{
    private static readonly CardSettings Settings = new() { BatchesAtOnce = 2, Clock = new CardClock() };

    private SimulatedDriver _driver = new();

    public void Dispose() => _driver.Dispose();

    private VulkanCard Start(string? wanted = null) => new(_driver.Load, wanted, Settings);

    private static CardGeometry Geometry(int cells = 4) => new(new RayGeometry(
        TestScenes.Square(10, 7), new uint[] { 0, 1, 2 }, TestScenes.Terrain(cells, cells, 1, (_, _) => 0)));

    private static void Trace(VulkanCard card, ICardScene scene) =>
        card.Trace(scene, new Ray[100], new RayHit[100], any: false);

    private void WholeLife()
    {
        using VulkanCard card = Start();
        using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        Trace(card, scene);
        Trace(card, scene);
    }

    [Fact]
    public void Everything_is_released()
    {
        WholeLife();
        Assert.Equal(0, _driver.Live);
        Assert.Empty(_driver.Faults);
    }

    [Theory]
    [InlineData(Result.ErrorOutOfDeviceMemory)]
    [InlineData(Result.ErrorDeviceLost)]
    [InlineData(Result.ErrorUnknown)]
    public void Failure_at_any_step_releases_everything_once_and_in_order(Result failure)
    {
        WholeLife();
        int steps = _driver.Calls;
        Assert.InRange(steps, 60, 500);

        for (int step = 1; step <= steps; step++)
        {
            _driver.Dispose();
            _driver = new SimulatedDriver { FailAt = step, FailWith = failure };

            var thrown = Assert.Throws<RayTracerException>(WholeLife);

            // If the wait itself fails for another reason than a loss, nobody knows whether the card still works.
            bool isWait = thrown.Message == CardFailure.Silent.Message();
            Assert.True(failure != Result.ErrorDeviceLost || thrown.Message == CardFailure.Lost.Message(), thrown.Message);
            Assert.True(isWait || _driver.Live == 0, $"step {step}: {_driver.Live} objects are left");
            Assert.True(_driver.Faults.Count == 0, $"step {step}: {string.Join("; ", _driver.Faults)}");
        }
    }

    [Fact]
    public void Card_that_does_not_answer_is_never_released()
    {
        VulkanCard card = Start();
        ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        int live = _driver.Live;
        _driver.WhenWaiting = () => Result.Timeout;
        var failure = Assert.Throws<RayTracerException>(() => Trace(card, scene));
        Assert.Equal("The graphics card does not answer.", failure.Message);

        // Whatever the driver says later, it stays that way.
        _driver.WhenWaiting = () => Result.ErrorDeviceLost;
        Assert.Throws<RayTracerException>(() => Trace(card, scene));
        Assert.Throws<RayTracerException>(() => card.Send(Geometry(), CancellationToken.None));
        scene.Dispose();
        card.Dispose();
        Assert.Equal(CardFailure.Silent, card.Failure);
        Assert.Equal(live, _driver.Live);
    }

    [Fact]
    public void Failed_batch_does_not_touch_the_hits()
    {
        using VulkanCard card = Start();
        using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        _driver.WhenWaiting = () => Result.ErrorDeviceLost;
        var hits = new RayHit[100];
        Array.Fill(hits, new RayHit(42, 42, 42, 42));
        Assert.Throws<RayTracerException>(() => card.Trace(scene, new Ray[100], hits, any: false));
        Assert.All(hits, hit => Assert.Equal(42, hit.Distance));
    }

    [Fact]
    public void Sending_can_be_cancelled_between_two_pieces()
    {
        using (VulkanCard card = Start())
        {
            int live = _driver.Live, waits = 0;
            using var stop = new CancellationTokenSource();
            _driver.WhenWaiting = () =>
            {
                waits++;
                stop.Cancel();
                return Result.Success;
            };

            // About 36 MB, which is three pieces.
            Assert.Throws<OperationCanceledException>(() => card.Send(Geometry(1000), stop.Token));
            Assert.Equal((1, live), (waits, _driver.Live));

            _driver.WhenWaiting = () => Result.Success;
            using ICardScene scene = card.Send(Geometry(1000), CancellationToken.None);
            Trace(card, scene);
        }

        Assert.Equal(0, _driver.Live);
        Assert.Empty(_driver.Faults);
    }

    [Fact]
    public void Scene_above_the_limit_of_the_driver_is_refused()
    {
        using VulkanCard card = Start();
        int live = _driver.Live;
        var failure = Assert.Throws<RayTracerException>(() => card.Send(Geometry(1024), CancellationToken.None));
        Assert.Equal("The scene is too large for the graphics card.", failure.Message);
        Assert.Equal((CardFailure.None, live), (card.Failure, _driver.Live));
    }

    [Fact]
    public void Separate_card_is_preferred_and_a_name_chooses_another()
    {
        _driver.Cards.Clear();
        _driver.Cards.AddRange(
        [
            ("emulated", PhysicalDeviceType.Cpu, true), ("built in", PhysicalDeviceType.IntegratedGpu, true),
            ("old", PhysicalDeviceType.DiscreteGpu, false), ("separate", PhysicalDeviceType.DiscreteGpu, true),
        ]);
        using (VulkanCard card = Start())
        {
            Assert.StartsWith("separate,", card.Name, StringComparison.Ordinal);
        }

        using (VulkanCard card = Start("BUILT"))
        {
            Assert.StartsWith("built in,", card.Name, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(null, true, null, "There is no graphics card with a suitable driver.")]
    [InlineData(PhysicalDeviceType.Cpu, true, null, "The only graphics card is emulated in software.")]
    [InlineData(PhysicalDeviceType.DiscreteGpu, true, "other", "There is no graphics card with the name that was asked for.")]
    [InlineData(PhysicalDeviceType.DiscreteGpu, false, null, "The graphics card or its driver does not support ray queries.")]
    public void Machine_without_a_suitable_card_is_refused_with_the_reason(
        PhysicalDeviceType? type, bool hasRayQueries, string? wanted, string reason)
    {
        _driver.Cards.Clear();
        if (type is { } known)
        {
            _driver.Cards.Add(("simulated", known, hasRayQueries));
        }

        Assert.Equal(reason, Assert.Throws<RayTracerException>(() => Start(wanted)).Message);
        Assert.Equal(0, _driver.Live);
    }

    [Fact]
    public void Machine_without_Vulkan_is_refused_with_the_reason()
    {
        var failure = Assert.Throws<RayTracerException>(() => new VulkanCard(() => throw new FileNotFoundException(), null, Settings));
        Assert.Equal("Vulkan is not installed on this machine.", failure.Message);
    }
}
