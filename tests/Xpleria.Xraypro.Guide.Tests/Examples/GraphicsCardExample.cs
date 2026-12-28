using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Gpu;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

// Compiled only: a test run must not start the graphics card of the PC it runs on.
internal static class GraphicsCardExample
{
    public static (VulkanRayTracer Card, SarImager Imager) Create(ISceneSource scenes)
    {
        #region example
        // "scenes" is the scene source. Make the tracer once, when the application starts.
        var card = new VulkanRayTracer();
        Console.WriteLine(card.DeviceName ?? card.UnavailableReason);
        var imager = new SarImager(scenes, tracer: card);
        #endregion

        return (card, imager);
    }
}
