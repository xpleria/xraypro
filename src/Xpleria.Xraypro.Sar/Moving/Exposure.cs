namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>The time over which the echoes of moving vehicles are collected, in equal steps around the centre time.</summary>
/// <param name="Seconds">Duration.</param>
/// <param name="Steps">Number of steps; even, so that one moment is the centre time.</param>
/// <param name="IsShortened">Whether a longer duration was asked for or calculated.</param>
internal readonly record struct Exposure(double Seconds, int Steps, bool IsShortened)
{
    /// <summary>Longest duration (start value).</summary>
    public const double MostSeconds = 32;

    // Start values. In half a second a car that turns with 2.5 m/s2 stays within 0.08 m of a straight line.
    private const double LongestStep = 0.5;
    private const int FewestSteps = 16;

    /// <summary>Number of moments: the ends of all steps.</summary>
    public int Moments => Steps + 1;

    /// <summary>The moment that is the centre time.</summary>
    public int CentreMoment => Steps / 2;

    /// <summary>The exposure for a duration, which is shortened if it is too long.</summary>
    /// <param name="seconds">Duration, finite and above 0.</param>
    public static Exposure Of(double seconds)
    {
        double used = Math.Min(seconds, MostSeconds);
        int half = (int)Math.Ceiling(used / (2 * LongestStep));
        return new Exposure(used, Math.Max(FewestSteps, 2 * half), seconds > MostSeconds);
    }

    /// <summary>The duration that a radar needs for a resolution along its path.</summary>
    /// <param name="wavelength">Wavelength in metres.</param>
    /// <param name="range">Distance from the radar.</param>
    /// <param name="speed">Speed along the path.</param>
    /// <param name="resolution">Resolution in metres.</param>
    public static double SecondsFor(double wavelength, double range, double speed, double resolution) =>
        wavelength * range / (2 * speed * resolution);

    /// <summary>Seconds from the centre time to a moment; negative before it.</summary>
    public double Offset(int moment) => Seconds * (((double)moment / Steps) - 0.5);
}
