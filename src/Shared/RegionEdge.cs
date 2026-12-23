namespace Xpleria.Xraypro.Shared;

/// <summary>
/// Where an aircraft's region ends for its radar. One source file, compiled into every module that cuts a range there, so
/// that all of them cut it at the same place.
/// </summary>
internal static class RegionEdge
{
    private const double EarthRadius = 6_371_000;

    /// <summary>
    /// The slant range from a radar to sea level at a distance on the ground, on a sphere. The real Earth differs by at
    /// most 15 m at 1,000 km.
    /// </summary>
    public static double SlantRangeMetres(double groundDistanceMetres, double radarHeightMetres)
    {
        double half = Math.Sin(Math.Min(groundDistanceMetres / EarthRadius, Math.PI) / 2);
        return Math.Sqrt((radarHeightMetres * radarHeightMetres)
            + (4 * EarthRadius * (EarthRadius + radarHeightMetres) * half * half));
    }
}
