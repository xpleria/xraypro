using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class MovingSarExample
{
    public static SarImager Create(ISceneSource scenes, RadarWorld world)
    {
        #region example
        // "world" is a RadarWorld over a map; "scenes" is the scene source.
        var imager = new SarImager(scenes, targets: world);
        #endregion

        return imager;
    }
}
