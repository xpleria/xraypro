namespace Xpleria.Xraypro.Core;

/// <summary>Directions in degrees.</summary>
internal static class Angles
{
    /// <summary>Into 0 (inclusive) to 360.</summary>
    public static double NormalizeAzimuth(double degrees)
    {
        double turned = degrees % 360;
        if (turned < 0)
        {
            turned += 360;
        }

        // A tiny negative angle plus 360 rounds to 360.
        return turned >= 360 ? 0 : turned;
    }

    /// <summary>From <paramref name="from"/> to <paramref name="to"/> the short way, -180 to 180.</summary>
    public static double Difference(double to, double from) => Math.IEEERemainder(to - from, 360);
}
