using System.Numerics;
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
        card.Trace(scene, new RayBatch(new Ray[100], new RayHit[100]), any: false);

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

    // Two batches, so that the second finds the answer of the first in the card's memory and in its own.
    [Theory]
    [InlineData(Loss.Answer, 0, "100 of 100 hits are empty; of 2 groups 2 have no proof, 0 have that of another batch, and 0 saw")]
    [InlineData(Loss.Answer, 1, "100 of 100 hits are empty; of 2 groups 2 have no proof, 0 have that of another batch, and 0 saw")]
    [InlineData(Loss.Half, 1, "49 of 100 hits are empty; of 2 groups 2 have no proof, 0 have that of another batch, and 0 saw")]
    [InlineData(Loss.OneHit, 1, "1 of 100 hits are empty; of 2 groups 0 have no proof, 0 have that of another batch, and 0 saw")]
    [InlineData(Loss.OneWord, 1, "1 of 100 hits are empty; of 2 groups 0 have no proof, 0 have that of another batch, and 0 saw")]
    [InlineData(Loss.Work, 0, "0 of 100 hits are empty; of 2 groups 0 have no proof, 2 have that of another batch, and 0 saw")]
    [InlineData(Loss.Work, 1, "0 of 100 hits are empty; of 2 groups 0 have no proof, 2 have that of another batch, and 0 saw")]
    [InlineData(Loss.OneGroup, 1, "0 of 100 hits are empty; of 2 groups 0 have no proof, 1 have that of another batch, and 0 saw")]
    [InlineData(Loss.Rays, 1, "0 of 100 hits are empty; of 2 groups 0 have no proof, 0 have that of another batch, and 2 saw")]
    public void Incomplete_answer_never_reaches_the_caller_and_ends_the_card(Loss loss, int good, string gap)
    {
        VulkanCard card = new(_driver.Load, null, Settings with { BatchesAtOnce = 1 });
        ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        for (int i = 0; i < good; i++)
        {
            Trace(card, scene);
        }

        int live = _driver.Live;
        _driver.WhenAnswering = () => loss;
        var hits = new RayHit[100];
        Array.Fill(hits, new RayHit(42, 42, 42, 42));
        var failure = Assert.Throws<RayTracerException>(() => card.Trace(scene, new RayBatch(new Ray[100], hits), any: false));
        Assert.Equal("The graphics card gave an incomplete answer.", failure.Message);
        Assert.Contains(gap, failure.InnerException?.Message, StringComparison.Ordinal);
        Assert.All(hits, hit => Assert.Equal(42, hit.Distance));

        // The card may still work on it, so it gets nothing more to do, and nothing of it is released.
        int handedOver = _driver.Work.Count;
        _driver.WhenAnswering = () => Loss.None;
        Assert.Throws<RayTracerException>(() => Trace(card, scene));
        Assert.Throws<RayTracerException>(() => card.Send(Geometry(), CancellationToken.None));
        scene.Dispose();
        card.GiveUp();
        card.Dispose();
        Assert.Equal((CardFailure.Incomplete, live, handedOver), (card.Failure, _driver.Live, _driver.Work.Count));
        Assert.Empty(_driver.Faults);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(CardSettings.GreatestBatch)]
    public void Complete_answers_pass_at_every_size(int rays)
    {
        using VulkanCard card = Start();
        using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        for (int i = 0; i < 3; i++)
        {
            var hits = new RayHit[rays];
            card.Trace(scene, new RayBatch(new Ray[rays], hits), any: false);
            Assert.All(hits, hit => Assert.True(hit.IsMiss));
        }

        Assert.Empty(_driver.Faults);
    }

    [Fact]
    public void Card_that_was_lost_while_it_answered_counts_as_lost()
    {
        VulkanCard card = Start();
        ICardScene scene = card.Send(Geometry(), CancellationToken.None);

        // While the first batch is answered, a second one finds the loss.
        int answers = 0;
        Exception? second = null;
        _driver.WhenAnswering = () =>
        {
            if (++answers == 1)
            {
                _driver.WhenSubmitting = () => Result.ErrorDeviceLost;
                second = Record.Exception(() => Trace(card, scene));
            }

            return Loss.Answer;
        };
        Assert.Equal(CardFailure.Lost.Message(), Assert.Throws<RayTracerException>(() => Trace(card, scene)).Message);
        Assert.IsType<RayTracerException>(second);

        // Also if the loss is noted only when the gap has been found already. No call of the driver lies between the two, so
        // the driver cannot bring that about.
        Assert.Equal(CardFailure.Lost.Message(), card.Refuse("a gap").Message);
        scene.Dispose();
        card.Dispose();
        Assert.Equal((CardFailure.Lost, 0), (card.Failure, _driver.Live));
        Assert.Empty(_driver.Faults);
    }

    [Fact]
    public void Old_rays_that_look_like_the_number_of_the_batch_do_not_pass_for_it()
    {
        VulkanCard card = new(_driver.Load, null, Settings with { BatchesAtOnce = 1, Counter = new BatchCounter(0) });
        ICardScene scene = card.Send(Geometry(), CancellationToken.None);

        // The second ray lies where the next batch, with only one, has its number.
        float next = BitConverter.UInt32BitsToSingle(BatchProof.Number(2));
        Ray[] rays = [default, new Ray(new Vector3(next), next, new Vector3(next), next)];
        card.Trace(scene, new RayBatch(rays, new RayHit[2]), any: false);
        _driver.WhenAnswering = () => Loss.Rays;
        var failure = Assert.Throws<RayTracerException>(() => card.Trace(scene, new RayBatch(new Ray[1], new RayHit[1]), any: false));
        Assert.Contains("and 1 saw rays of another batch", failure.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Answer_left_by_an_earlier_card_does_not_pass()
    {
        using (VulkanCard first = new(_driver.Load, null, new CardSettings { BatchesAtOnce = 1 }))
        using (ICardScene old = first.Send(Geometry(), CancellationToken.None))
        {
            Trace(first, old);
        }

        VulkanCard card = new(_driver.Load, null, new CardSettings { BatchesAtOnce = 1 });
        ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        _driver.WhenAnswering = () => Loss.Work;
        var failure = Assert.Throws<RayTracerException>(() => Trace(card, scene));
        Assert.Equal(CardFailure.Incomplete.Message(), failure.Message);
    }

    // As in an application that has loaded the library twice.
    [Fact]
    public void Counters_do_not_all_begin_at_the_same_number()
    {
        long[] first = [.. Enumerable.Range(0, 100).Select(_ => BatchCounter.StartAnywhere().Next())];
        Assert.NotEqual(1, first.Distinct().Count());
        Assert.All(first, number => Assert.InRange(number, 1, 1L << 53));
    }

    [Fact]
    public void Old_proof_does_not_pass_for_a_hit()
    {
        uint number = BatchProof.Number(5), mark = BatchProof.Mark(5), old = BatchProof.Number(4);
        uint[] proof = [number, number, mark, 0];
        Assert.Null(BatchProof.FindGap([0x3F800000, 5, 0x3E800000, 0x3E800000, .. proof], 1, 5));
        Assert.NotNull(BatchProof.FindGap([old, old, BatchProof.Mark(4), 1, .. proof], 1, 5));
    }

    [Fact]
    public void Answer_of_a_batch_with_the_same_number_does_not_pass()
    {
        const long Later = 5 + (long)uint.MaxValue - 1;
        Assert.Equal(BatchProof.Number(5), BatchProof.Number(Later));
        uint[] behindRays = new uint[8], answer = new uint[8];
        BatchProof.Prepare(behindRays, answer, 5);
        uint[] complete = [0x7F800000, uint.MaxValue, 0, 0, BatchProof.Number(5), behindRays[0], behindRays[7], 0];
        Assert.Null(BatchProof.FindGap(complete, 1, 5));
        Assert.NotNull(BatchProof.FindGap(complete, 1, Later));
        Assert.True(float.IsNaN(BitConverter.UInt32BitsToSingle(BatchProof.Mark(long.MaxValue))));
    }

    [Fact]
    public void Numbers_of_batches_never_stand_for_nothing_and_do_not_come_again_soon()
    {
        // Around the places where 32 bits, with and without a sign, come to their end.
        foreach (long middle in new long[] { 10, int.MaxValue, uint.MaxValue })
        {
            uint[] numbers = [.. Enumerable.Range(-10, 21).Select(step => BatchProof.Number(middle + step))];
            Assert.All(numbers, number => Assert.InRange(number, 1u, uint.MaxValue - 1));
            Assert.Distinct(numbers);
        }
    }

    [Fact]
    public void Scene_at_an_address_that_does_not_fit_is_refused()
    {
        using VulkanCard card = Start();
        int live = _driver.Live;
        ulong usual = _driver.AddressOffset;
        _driver.AddressOffset = usual + 2;
        var failure = Assert.Throws<RayTracerException>(() => card.Send(Geometry(), CancellationToken.None));
        Assert.Equal("The driver of the graphics card gave memory at an address that does not fit.", failure.Message);
        Assert.Equal((CardFailure.None, live), (card.Failure, _driver.Live));

        // The next one may fit.
        _driver.AddressOffset = usual;
        using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        Trace(card, scene);
        Assert.Empty(_driver.Faults);
    }

    [Fact]
    public void Batches_wait_on_the_card_for_the_tree_of_their_scene()
    {
        using VulkanCard card = Start();
        using ICardScene first = card.Send(Geometry(), CancellationToken.None), second = card.Send(Geometry(), CancellationToken.None);
        ulong[] built = [.. _driver.Work.Select(work => work.Builds).Where(semaphore => semaphore != 0)];
        nint builder = _driver.Work[^1].Queue;
        _driver.Work.Clear();
        Trace(card, second);
        Trace(card, first);
        Assert.Equal([built[1], built[0]], _driver.Work.Select(work => work.After));

        // The first slot to be used has another queue than the sender, which is the case that needs the semaphore.
        Assert.NotEqual(builder, _driver.Work[0].Queue);
        Assert.Empty(_driver.Faults);
    }

    [Fact]
    public void Card_goes_on_after_any_step_that_failed_for_want_of_memory()
    {
        // A wait that fails ends the card, so here the waits do not; the test of all steps covers them.
        _driver.WaitsCanFail = false;
        using var card = new VulkanCard(_driver.Load, null, Settings with { BatchesAtOnce = 1 });
        int live = _driver.Live, before = _driver.Calls;
        SendAndTrace();
        int steps = _driver.Calls - before;
        Assert.InRange(steps, 20, 100);

        for (int step = 1; step <= steps; step++)
        {
            _driver.FailAt = _driver.Calls + step;
            Assert.Throws<RayTracerException>(SendAndTrace);
            Assert.Equal((_driver.FailAt, live, CardFailure.None), (_driver.Calls, _driver.Live, card.Failure));

            // The same recorders again: there is one for sending and one for batches.
            SendAndTrace();
            Assert.True(_driver.Faults.Count == 0, $"step {step}: {string.Join("; ", _driver.Faults)}");
        }

        void SendAndTrace()
        {
            using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
            Trace(card, scene);
        }
    }

    [Fact]
    public void Card_lost_while_work_is_handed_over_counts_as_silent_if_nobody_can_say_that_it_has_stopped()
    {
        VulkanCard card = Start();
        ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        int live = _driver.Live;
        _driver.WhenSubmitting = () => Result.ErrorDeviceLost;
        _driver.WhenWaiting = () => Result.Timeout;
        Assert.Throws<RayTracerException>(() => Trace(card, scene));
        scene.Dispose();
        card.Dispose();
        Assert.Equal((CardFailure.Silent, live), (card.Failure, _driver.Live));
        Assert.Empty(_driver.Faults);
    }

    [Fact]
    public void Failure_found_by_another_batch_stops_sending_and_leaves_the_hits_alone()
    {
        foreach (bool sending in new[] { true, false })
        {
            _driver.Dispose();
            _driver = new SimulatedDriver();
            VulkanCard card = Start();
            ICardScene scene = card.Send(Geometry(), CancellationToken.None);
            _driver.Work.Clear();

            // While the first piece of work is waited for, a batch finds that the card does not answer.
            int waits = 0;
            _driver.WhenWaiting = () =>
            {
                if (++waits == 1)
                {
                    Assert.Throws<RayTracerException>(() => Trace(card, scene));
                    return Result.Success;
                }

                return Result.Timeout;
            };
            var hits = new RayHit[100];
            Array.Fill(hits, new RayHit(42, 42, 42, 42));
            Assert.Throws<RayTracerException>(() =>
            {
                if (sending)
                {
                    card.Send(Geometry(1000), CancellationToken.None);
                }
                else
                {
                    card.Trace(scene, new RayBatch(new Ray[100], hits), any: false);
                }
            });
            Assert.Equal(2, _driver.Work.Count);
            Assert.All(hits, hit => Assert.Equal(42, hit.Distance));
            Assert.Empty(_driver.Faults);
        }
    }

    [Fact]
    public void Batch_during_which_the_card_is_given_up_leaves_the_hits_alone()
    {
        foreach ((bool givesUp, bool waiting) in new[] { (false, true), (true, true), (true, false) })
        {
            _driver.Dispose();
            _driver = new SimulatedDriver();
            VulkanCard card = Start();
            ICardScene scene = card.Send(Geometry(), CancellationToken.None);
            if (waiting)
            {
                _driver.WhenWaiting = Answer;
            }
            else
            {
                _driver.WhenSubmitting = Answer;
            }

            var hits = new RayHit[100];
            Array.Fill(hits, new RayHit(42, 42, 42, 42));
            Exception? failure = Record.Exception(() => card.Trace(scene, new RayBatch(new Ray[100], hits), any: false));

            // The first round shows that a card which works does write them.
            Assert.Equal(givesUp, failure is RayTracerException);
            Assert.All(hits, hit => Assert.Equal(givesUp, hit.Distance == 42));

            Result Answer()
            {
                if (givesUp)
                {
                    card.GiveUp();
                }

                return Result.Success;
            }
        }
    }

    [Fact]
    public void Block_that_only_the_driver_makes_too_large_is_refused()
    {
        // The block for sending is a little smaller than 16 MiB, and the driver rounds it up to that.
        _driver.GreatestBlock = (16 << 20) - 1;
        Assert.Contains("too large", Assert.Throws<RayTracerException>(() => Start()).Message, StringComparison.Ordinal);
        Assert.Equal(0, _driver.Live);
    }

    [Fact]
    public void Limits_of_the_driver_for_blocks_of_memory_are_kept()
    {
        _driver.HeapBytes = 1 << 20;
        Assert.Contains("kind and size", Assert.Throws<RayTracerException>(() => Start()).Message, StringComparison.Ordinal);
        Assert.Equal(0, _driver.Live);

        // The card itself has one block for sending and four for each of the two batches; a scene needs three, and keeps one.
        _driver.HeapBytes = 1UL << 33;
        _driver.MostBlocks = 12;
        using VulkanCard card = Start();
        using (card.Send(Geometry(), CancellationToken.None))
        {
            var failure = Assert.Throws<RayTracerException>(() => card.Send(Geometry(), CancellationToken.None));
            Assert.Equal("There are too many scenes on the graphics card.", failure.Message);
        }

        card.Send(Geometry(), CancellationToken.None).Dispose();
    }

    [Theory]
    [InlineData(100UL, 250UL, 64u, 150UL)]
    [InlineData((1UL << 36) - 10, 20UL, 36u, 30UL)]
    public void Clock_of_the_card_may_start_again_at_zero(ulong from, ulong to, uint bits, ulong expected) =>
        Assert.Equal(expected, VulkanCard.Elapsed(from, to, bits));

    [Fact]
    public void Failed_batch_does_not_touch_the_hits()
    {
        using VulkanCard card = Start();
        using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
        _driver.WhenWaiting = () => Result.ErrorDeviceLost;
        var hits = new RayHit[100];
        Array.Fill(hits, new RayHit(42, 42, 42, 42));
        Assert.Throws<RayTracerException>(() => card.Trace(scene, new RayBatch(new Ray[100], hits), any: false));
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
        var failure = Assert.Throws<RayTracerException>(() => card.Measure(Geometry(1024)));
        Assert.Equal("The scene is too large for the graphics card.", failure.Message);
        Assert.Equal((CardFailure.None, live), (card.Failure, _driver.Live));

        // The same for one block of memory: 36 MB of corners and numbers.
        Assert.InRange(card.Measure(Geometry(1000)).Greatest, 36_000_000, 37_000_000);
        _driver.GreatestBlock = 32 << 20;
        using VulkanCard other = Start();
        Assert.Contains("too large", Assert.Throws<RayTracerException>(() => other.Measure(Geometry(1000))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, 0, false)]
    [InlineData(1000, 0, false)]
    [InlineData(4, 1_000_000, false)]
    [InlineData(4, 0, true)]
    public void Scene_takes_no_more_than_was_measured_and_keeps_what_it_says(int cells, int more, bool hasSmallHeap)
    {
        (_driver.MorePerBuffer, _driver.HasSmallHeap) = ((ulong)more, hasSmallHeap);
        using VulkanCard card = Start();
        ulong before = _driver.Taken;
        Assert.Equal((long)before, card.OwnBytes);
        long need = card.Measure(Geometry(cells)).Greatest;
        Assert.Equal(before, _driver.Taken);

        _driver.MostTaken = before;
        using (ICardScene scene = card.Send(Geometry(cells), CancellationToken.None))
        {
            Assert.InRange((long)(_driver.MostTaken - before), scene.Bytes + 1, need);
            Assert.Equal(scene.Bytes, (long)(_driver.Taken - before));
        }

        Assert.Equal(before, _driver.Taken);
    }

    [Fact]
    public void Limit_is_a_share_of_what_the_driver_leaves_to_this_card()
    {
        _driver.HeapBytes = 8_000_000_000;
        _driver.Budget = (5_000_000_000, 0);
        using (VulkanCard card = Start())
        {
            Assert.Equal(4_000_000_000, card.ReadLimit(0));

            // What the card itself uses is not taken off, what a second one in the process uses is.
            using ICardScene scene = card.Send(Geometry(), CancellationToken.None);
            Assert.Equal(4_000_000_000, card.ReadLimit(0));
            _driver.Budget = (5_000_000_000, 300_000_000);
            Assert.Equal(3_700_000_000, card.ReadLimit(0));

            // What failed cards hold is part of that, but counts also if the driver misses it.
            Assert.Equal(3_700_000_000, card.ReadLimit(200_000_000));
            Assert.Equal(3_600_000_000, card.ReadLimit(400_000_000));

            // Another program is seen in the budget.
            _driver.Budget = (1_000_000_000, 0);
            Assert.Equal(800_000_000, card.ReadLimit(0));
        }

        _driver.Budget = null;
        using VulkanCard silent = Start();
        Assert.Equal(4_000_000_000, silent.ReadLimit(0));
        Assert.Equal(3_000_000_000, silent.ReadLimit(1_000_000_000));
        Assert.Empty(_driver.Faults);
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
