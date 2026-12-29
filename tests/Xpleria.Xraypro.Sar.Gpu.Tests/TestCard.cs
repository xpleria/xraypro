using Silk.NET.Vulkan;
using Xpleria.Xraypro.Sar.Gpu.Cards;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>
/// The card for the tests that need one. The variable XRAYPRO_TEST_CARD says which: "real", or "software" for a card
/// emulated in software. Without it these tests are skipped; with it they fail if the card is missing.
/// </summary>
internal static class TestCard
{
    private static readonly string? Wanted = Environment.GetEnvironmentVariable("XRAYPRO_TEST_CARD");

    // Most tests use one tracer, as an application does. The end of the process releases it.
    private static readonly Lazy<VulkanRayTracer> OfAll = new(() => Start(new CardSettings { ProcessorBatch = 0 }));

    public static bool IsSoftware => Wanted == "software";

    /// <summary>A tracer that sends every batch to the card, however small.</summary>
    public static VulkanRayTracer Shared
    {
        get
        {
            Require();
            return OfAll.Value;
        }
    }

    public static VulkanRayTracer Start(CardSettings settings)
    {
        Require();
        var tracer = new VulkanRayTracer(
            settings with { AllowSoftware = IsSoftware }, used => new VulkanCard(Vk.GetApi, IsSoftware ? "llvmpipe" : null, used));
        Assert.Null(tracer.UnavailableReason);
        return tracer;
    }

    /// <summary>
    /// For a test that only asks the system's driver which cards there are. On the build service it always runs, also where
    /// there is no driver; elsewhere only if a card is asked for, because nobody else's work on the card may be disturbed.
    /// </summary>
    public static void RequireDriver()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
        {
            Require();
        }
    }

    private static void Require()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Wanted), "Needs a graphics card; set XRAYPRO_TEST_CARD to real or software.");
        Assert.True(Wanted is "real" or "software", "XRAYPRO_TEST_CARD must be real or software.");
    }
}
