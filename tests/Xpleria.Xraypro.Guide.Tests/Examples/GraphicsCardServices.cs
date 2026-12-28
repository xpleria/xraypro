using Microsoft.Extensions.DependencyInjection;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Gpu;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

// Compiled only: a test run must not start the graphics card of the PC it runs on.
internal static class GraphicsCardServices
{
    public static void Add(IServiceCollection services)
    {
        #region example
        // The card starts here and not with the first request. Without a suitable card this does not throw.
        var card = new VulkanRayTracer();
        services.AddSingleton<IRayTracer>(_ => card);
        services.AddSingleton<SarImager>();
        #endregion
    }
}
