using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Invented brightness of surfaces, profile "visual/1": a diffuse part and one that shows only when the surface faces
/// the radar. The values set an order, they are not measured.
/// </summary>
internal static class SurfaceBrightness
{
    /// <summary>Name and version, as recorded with every image.</summary>
    public const string Profile = "visual/1";

    /// <summary>Greatest value of <see cref="PerArea"/>, which keeps the integer sums from overflowing.</summary>
    public const double Greatest = 1000;

    /// <summary>
    /// Echo of a surface for each unit of area that the beam has across its direction: the echo for its own area,
    /// divided by the cosine.
    /// </summary>
    /// <param name="material">Class of the surface.</param>
    /// <param name="cosine">Cosine of the angle between the surface's normal and the direction to the radar.</param>
    public static double PerArea(SurfaceClass material, double cosine)
    {
        (double diffuse, double facing, double sharpness) = material switch
        {
            SurfaceClass.Water => (0.001, 2.0, 400.0),
            SurfaceClass.Asphalt => (0.02, 0.5, 100),
            SurfaceClass.Concrete or SurfaceClass.BuiltUp => (0.15, 1, 40),
            SurfaceClass.Roof => (0.2, 1, 40),
            SurfaceClass.Metal => (0.3, 5, 60),
            SurfaceClass.Vegetation => (0.12, 0, 1),
            SurfaceClass.Tree => (0.25, 0, 1),
            _ => (0.08, 0.1, 10),
        };
        return Math.Clamp((diffuse * cosine) + (facing * Math.Pow(cosine, sharpness - 1)), 0, Greatest);
    }

    /// <summary>Share that a surface keeps in a double reflection.</summary>
    public static double Mirrored(SurfaceClass material) => material switch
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
