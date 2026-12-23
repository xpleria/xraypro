namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>
/// A place or a speed, seen from the point of the radar's path abeam of a vehicle at the centre time.
/// </summary>
/// <param name="Ahead">In the direction of flight.</param>
/// <param name="Across">Level, away from the radar.</param>
/// <param name="Up">Upwards; negative for a place below the radar.</param>
internal readonly record struct PathVector(double Ahead, double Across, double Up);

/// <summary>
/// Where the echo of a moving point lands. The processing takes everything for standing, so at each moment the echo
/// lands where a standing point with the same distance and the same change of distance would lie.
/// </summary>
/// <param name="Ahead">Place along the path, from the same point as <see cref="PathVector"/>.</param>
/// <param name="Range">Distance from the path.</param>
internal readonly record struct EchoPlace(double Ahead, double Range)
{
    /// <summary>The place at one moment.</summary>
    /// <param name="point">The point at that moment.</param>
    /// <param name="velocity">Its velocity.</param>
    /// <param name="pathSpeed">Speed of the radar along its path.</param>
    /// <param name="offset">Seconds since the centre time.</param>
    public static EchoPlace At(in PathVector point, in PathVector velocity, double pathSpeed, double offset)
    {
        double radar = pathSpeed * offset;
        double ahead = point.Ahead - radar;

        // The distance times its change; neither is needed alone.
        double product = (ahead * (velocity.Ahead - pathSpeed)) + (point.Across * velocity.Across) + (point.Up * velocity.Up);
        double seen = -product / pathSpeed;
        double square = (ahead * ahead) + (point.Across * point.Across) + (point.Up * point.Up) - (seen * seen);
        return new EchoPlace(radar + seen, Math.Sqrt(Math.Max(0, square)));
    }
}
