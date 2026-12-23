using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

#region example
public static class Heights
{
    /// <summary>The height of the radar above the terrain below it; above sea level where there is no terrain.</summary>
    public static async Task<double> AboveGroundAsync(IElevationSource elevation, PlatformState radar, CancellationToken ct)
    {
        GeoPosition at = radar.Position;
        var around = new GeoBounds(
            at.LatitudeDegrees - 0.0005, at.LongitudeDegrees - 0.0005,
            at.LatitudeDegrees + 0.0005, at.LongitudeDegrees + 0.0005);
        ElevationGrid grid = await elevation.GetElevationAsync(around, elevation.Descriptor.NativeSpacingMetres, ct);
        float[] known = [.. grid.Heights.ToArray().Where(float.IsFinite)];
        return at.HeightMetres - (known.Length > 0 ? known.Average() : 0);
    }
}
#endregion
