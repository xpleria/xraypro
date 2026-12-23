using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Appearance;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Keeps the values of a brightness profile within their limits, so that the integer sums hold them.</summary>
internal sealed class SurfaceBrightness
{
    /// <summary>Greatest echo of a surface for each unit of area across the beam.</summary>
    public const double Greatest = 1000;

    private readonly IBrightnessProfile _profile;

    /// <summary>Takes a profile and asks it for all classes, at angles from 0 to 90 degrees in steps of 0.1.</summary>
    /// <exception cref="InvalidRequestException">The profile has no name, or a value is out of range.</exception>
    public SurfaceBrightness(IBrightnessProfile profile)
    {
        _profile = profile;
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            throw new InvalidRequestException(nameof(SarOptions.Brightness), "a name with a version is expected.");
        }

        foreach (SurfaceClass material in Enum.GetValues<SurfaceClass>())
        {
            Check(profile.ReflectedShare(material), 1, $"{nameof(profile.ReflectedShare)} of {material}");
            for (int tenth = 0; tenth <= 900; tenth++)
            {
                // The cosine of 90 degrees comes out as 6e-17.
                double cosine = tenth == 900 ? 0 : Math.Cos(tenth * Math.PI / 1800);
                Check(profile.EchoPerBeamArea(material, cosine), Greatest, string.Create(
                    CultureInfo.InvariantCulture,
                    $"{nameof(profile.EchoPerBeamArea)} of {material} at {tenth / 10.0} degrees"));
            }
        }
    }

    /// <summary>See <see cref="IBrightnessProfile.EchoPerBeamArea"/>.</summary>
    public double PerArea(SurfaceClass material, double cosine) =>
        Within(_profile.EchoPerBeamArea(material, cosine), Greatest);

    /// <summary>See <see cref="IBrightnessProfile.ReflectedShare"/>.</summary>
    public double Mirrored(SurfaceClass material) => Within(_profile.ReflectedShare(material), 1);

    // Between the angles that were checked a profile can still give anything, also no number.
    private static double Within(double value, double greatest) => value > 0 ? Math.Min(value, greatest) : 0;

    private static void Check(double value, double greatest, string what)
    {
        if (!(value >= 0 && value <= greatest))
        {
            throw new InvalidRequestException(nameof(SarOptions.Brightness), string.Create(
                CultureInfo.InvariantCulture, $"{what} is {value}; a value from 0 to {greatest} is expected."));
        }
    }
}
