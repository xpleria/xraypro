using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Appearance;

/// <summary>
/// Invented brightness of surfaces: a diffuse part and one that shows only when the surface faces the radar. The
/// values set an order, they are not measured.
/// </summary>
public sealed class VisualBrightness : IBrightnessProfile
{
    /// <inheritdoc/>
    public string Name => "visual/2";

    /// <inheritdoc/>
    public double EchoPerBeamArea(SurfaceClass material, double cosine)
    {
        (double diffuse, double facing, double sharpness) = material switch
        {
            SurfaceClass.Water => (0.001, 2.0, 400.0),
            SurfaceClass.Asphalt => (0.035, 0.5, 100),

            // Without a facing part: it made walls so bright that the line at their foot did not show.
            SurfaceClass.Concrete or SurfaceClass.BuiltUp => (0.15, 0, 1),
            SurfaceClass.Roof => (0.2, 1, 40),
            SurfaceClass.Metal => (0.3, 5, 60),
            SurfaceClass.Vegetation => (0.12, 0, 1),
            SurfaceClass.Tree => (0.25, 0, 1),
            _ => (0.08, 0.1, 10),
        };
        return (diffuse * cosine) + (facing * Math.Pow(cosine, sharpness - 1));
    }

    /// <inheritdoc/>
    public double ReflectedShare(SurfaceClass material) => material switch
    {
        SurfaceClass.Water => 0.8,
        SurfaceClass.Asphalt => 0.7,
        SurfaceClass.Concrete or SurfaceClass.BuiltUp => 0.8,
        SurfaceClass.Roof => 0.6,
        SurfaceClass.Metal => 0.9,
        SurfaceClass.Vegetation => 0.1,
        SurfaceClass.Tree => 0,
        _ => 0.3,
    };
}
