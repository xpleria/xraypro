using System.Numerics;
using Silk.NET.Vulkan;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>What the marker of a batch notices when the driver reports success and the results are not there.</summary>
public sealed class CardWitnessTests
{
    private const int Count = 130;

    private static readonly CardGeometry Square = new(TestScenes.Triangles(TestScenes.Square(10, 0)));

    private static VulkanCard Start(SimulatedDriver driver, CardWitness witness) =>
        new(driver.Load, null, new CardSettings { BatchesAtOnce = 1, Witness = witness });

    // Each batch has distances of its own, so that an old answer can be told from a new one.
    private static RayHit[] Trace(VulkanCard card, ICardScene scene, float distance, int count = Count)
    {
        var hits = new RayHit[count];
        Ray[] rays = [.. Enumerable.Range(0, count).Select(i => new Ray(default, 0, Vector3.UnitZ, distance + i))];
        card.Trace(scene, new RayBatch(rays, hits), any: false);
        return hits;
    }

    private static RayHit[] Right(float distance) => [.. Enumerable.Range(0, Count).Select(i => new RayHit(distance + i, (uint)i, 0, 0))];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Good_batches_leave_no_finding(bool readsBack)
    {
        using var driver = new SimulatedDriver { Computes = true };
        var witness = new CardWitness { ReadsBack = readsBack };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        Assert.Equal(Right(1000), Trace(card, scene, 1000));
        Assert.Equal(Right(2000), Trace(card, scene, 2000));
        Trace(card, scene, 3000, CardSettings.GreatestBatch);
        Assert.Equal((3L, "It answers."), (witness.Batches, witness.Ask()));
        Assert.Empty(witness.Findings);
        Assert.Empty(driver.Faults);
    }

    [Theory]
    [InlineData(0, 0, "rays of another batch: seen by 3 of 3 groups, one has the number 1")]
    [InlineData(0, 0.9, "rays of another batch: seen by 3 of 3 groups, one has the number 1")]
    [InlineData(1, 0, "of another batch: 3 of 3 proofs, one has the number 1")]
    [InlineData(1, 0.5, "of another batch: 1 of 3 proofs, one has the number 1")]
    [InlineData(2, 0, "still empty: 130 of 130 hits, the first is 0, and 3 of 3 proofs")]
    [InlineData(2, 0.5, "still empty: 64 of 130 hits, the first is 66, and 3 of 3 proofs")]
    [InlineData(2, 0.99, "still empty: 0 of 130 hits, the first is -1, and 2 of 3 proofs")]
    public void Results_that_are_old_or_missing_are_noticed_although_the_driver_reports_success(int step, double part, string expected)
    {
        using var driver = new SimulatedDriver { Computes = true };
        var witness = new CardWitness { WaitForMore = () => { } };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        Trace(card, scene, 1000);
        Assert.Empty(witness.Findings);

        driver.Does = (_, i) => i == step ? part : 1;
        Trace(card, scene, 2000);
        string finding = Assert.Single(witness.Findings);
        Assert.Equal($"batch 2, 130 rays, place 0, queue 0: {expected}; later: {expected}", finding);
    }

    [Fact]
    public void Results_that_come_after_the_driver_reported_success_are_told_from_those_that_never_come()
    {
        using var driver = new SimulatedDriver { Computes = true, IsLate = true };
        var witness = new CardWitness { WaitForMore = driver.CatchUp };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        driver.Does = (_, i) => i == 2 ? 0 : 1;
        Trace(card, scene, 1000);
        Assert.EndsWith("; later: complete", Assert.Single(witness.Findings), StringComparison.Ordinal);
    }

    // The card may still use the memory of such a batch, so nothing of ours may touch it again.
    [Fact]
    public void After_an_incomplete_answer_a_trial_can_stop_and_leave_its_memory_alone()
    {
        using var driver = new SimulatedDriver { Computes = true };
        var kept = new List<(string Name, int Rays, uint First, int Count, bool Any)>();
        bool hasWaited = false;
        var witness = new CardWitness
        {
            StopsAtFinding = true,
            WaitForMore = () => hasWaited = true,
            Keep = (name, sent, back, answer, count, any) =>
            {
                Assert.False(hasWaited);
                Assert.Empty(back);
                kept.Add((name, sent.Length, answer[0], count, any));
            },
        };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        Trace(card, scene, 1000);
        Assert.False(witness.HasStopped);
        Assert.Empty(kept);
        driver.Does = (_, i) => i == 2 ? 0 : 1;
        Trace(card, scene, 2000);
        Assert.True(witness.HasStopped);
        Assert.Equal(("batch 2, 130 rays, place 0, queue 0", 131 * 32, CardWitness.Nothing, 130, false), Assert.Single(kept));

        driver.Does = (_, _) => 1;
        int before = driver.Met;
        Assert.Throws<RayTracerException>(() => Trace(card, scene, 3000));
        Assert.StartsWith("Not asked", witness.Ask(), StringComparison.Ordinal);
        Assert.Equal(before, driver.Met);
        Assert.Equal(CardFailure.None, card.Failure);
        Assert.Single(witness.Findings);
    }

    // Another thread that meets the stop ends the image, and the image takes its memory back, before the finding is noted.
    [Fact]
    public void Finding_is_noted_also_if_the_image_has_ended_meanwhile()
    {
        using var driver = new SimulatedDriver { Computes = true };
        RayBatch? batch = null;
        CardWitness? witness = null;
        bool wasNoted = true;
        witness = new CardWitness
        {
            StopsAtFinding = true,
            WaitForMore = () =>
            {
                wasNoted = witness!.WaitUntilNoted(TimeSpan.Zero);
                batch!.TakeBack();
            },
        };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        driver.Does = (_, i) => i == 2 ? 0 : 1;
        batch = new RayBatch(new Ray[Count], new RayHit[Count]);
        Assert.NotNull(Record.Exception(() => card.Trace(scene, batch, any: false)));
        Assert.False(wasNoted);
        Assert.True(witness.WaitUntilNoted(TimeSpan.Zero));
        Assert.Single(witness.Findings);
    }

    [Fact]
    public void Finding_is_told_also_if_it_cannot_be_saved()
    {
        using var driver = new SimulatedDriver { Computes = true };
        var witness = new CardWitness { WaitForMore = () => { }, Keep = (_, _, _, _, _, _) => throw new IOException("No room.") };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        driver.Does = (_, i) => i == 2 ? 0 : 1;
        Trace(card, scene, 1000);
        Assert.EndsWith("; not saved: No room.", Assert.Single(witness.Findings), StringComparison.Ordinal);
    }

    // What the marker cannot notice. These are the reasons for tracing a batch once more and for reading back.
    [Fact]
    public void One_ray_left_out_within_a_group_is_not_noticed()
    {
        using var driver = new SimulatedDriver { Computes = true };
        var witness = new CardWitness { ReadsBack = true };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        Trace(card, scene, 1000);
        driver.Does = (_, i) => i == 1 ? (Count - 1.0) / Count : 1;
        RayHit[] hits = Trace(card, scene, 2000);
        Assert.Equal(1000 + Count - 1, hits[^1].Distance);
        Assert.Empty(witness.Findings);
    }

    [Fact]
    public void Rays_and_scenes_that_arrive_changed_are_noticed_by_reading_back()
    {
        using var driver = new SimulatedDriver { Computes = true };
        var witness = new CardWitness { ReadsBack = true, WaitForMore = () => { } };
        using VulkanCard card = Start(driver, witness);
        using ICardScene scene = card.Send(Square, CancellationToken.None);
        Trace(card, scene, 1000);
        driver.Does = (_, i) => i == 0 ? 0 : 1;
        Trace(card, scene, 2000);
        Assert.Contains(witness.Findings, finding => finding.Contains(": rays: ", StringComparison.Ordinal));

        // The first commands of a scene copy it there; those after them copy it back.
        witness.Findings.Clear();
        int commands = 0;
        driver.Does = (_, _) => ++commands == 1 ? 0.5 : 1;
        card.Send(Square, CancellationToken.None).Dispose();
        Assert.StartsWith("scene, from byte 0: ", Assert.Single(witness.Findings), StringComparison.Ordinal);
    }

    [Fact]
    public void Question_after_the_last_batch_tells_how_the_card_answers()
    {
        using var driver = new SimulatedDriver { Computes = true };
        var witness = new CardWitness();
        Assert.Equal("There is no card.", witness.Ask());
        using VulkanCard card = Start(driver, witness);
        Assert.Equal("It answers.", witness.Ask());
        driver.Does = (_, _) => 0;
        Assert.Equal("It reports success, but the number has not arrived: FFFFFFFF instead of 00000002.", witness.Ask());
        driver.WhenWaiting = () => Result.ErrorDeviceLost;
        Assert.StartsWith("The graphics card was lost.", witness.Ask(), StringComparison.Ordinal);
        Assert.Equal("It had failed before: The graphics card was lost.", witness.Ask());
        Assert.Equal(CardFailure.Lost, card.Failure);
    }
}
