using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Appearance;

/// <summary>
/// How bright surfaces are. An implementation must give the same value for the same input every time, and several
/// threads ask it at once.
/// </summary>
public interface IBrightnessProfile
{
    /// <summary>Name and version, recorded with every image. Other values need another version.</summary>
    string Name { get; }

    /// <summary>
    /// Echo of a surface for each unit of area that the beam has across its direction: the echo for its own area,
    /// divided by the cosine. From 0 to 1,000.
    /// </summary>
    /// <param name="material">Class of the surface.</param>
    /// <param name="cosine">
    /// Cosine of the angle between the surface's normal and the direction to the radar, from 0 to 1.
    /// </param>
    double EchoPerBeamArea(SurfaceClass material, double cosine);

    /// <summary>Share that a surface keeps in a double reflection, from 0 to 1.</summary>
    /// <param name="material">Class of the surface.</param>
    double ReflectedShare(SurfaceClass material);
}
