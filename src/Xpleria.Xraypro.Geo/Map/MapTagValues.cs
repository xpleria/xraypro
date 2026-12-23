using System.Globalization;
using System.Text.RegularExpressions;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

// Common parsing for OSM values. A missing tag is not an invalid tag.
internal static class MapTagValues
{
    private const string InvalidCode = "map.tag.invalid";
    private const string InvalidText = "map tag values could not be read";
    private const string OneInvalidText = "map tag value could not be read";
    private static readonly Regex FeetAndInches = new(
        @"\A\s*(\d+)'(\d+(?:\.\d+)?)""\s*\z", RegexOptions.CultureInvariant);
    private static readonly Regex Metres = new(
        @"\A\s*(\d+(?:\.\d+)?)(?:\s*m)?\s*\z", RegexOptions.CultureInvariant);
    private static readonly Regex WholeNumber = new(@"\A\s*\d+\s*\z", RegexOptions.CultureInvariant);

    internal static double? Height(string? value, NoticeCounts notices, bool allowZero = false)
    {
        if (value is null)
        {
            return null;
        }

        double height = double.NaN;
        Match feet = FeetAndInches.Match(value);
        if (feet.Success &&
            double.TryParse(feet.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out double ft) &&
            double.TryParse(feet.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double inches) &&
            inches < 12)
        {
            height = (ft * 0.3048) + (inches * 0.0254);
        }
        else
        {
            Match metres = Metres.Match(value);
            if (metres.Success && double.TryParse(metres.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed))
            {
                height = parsed;
            }
        }

        if (double.IsFinite(height) && (height > 0 || (allowZero && height == 0)) && height <= 1000)
        {
            return height;
        }

        notices.Add(InvalidCode, InvalidText, OneInvalidText);
        return null;
    }

    internal static int? Levels(string? value, NoticeCounts notices, bool allowZero = false)
    {
        if (value is null)
        {
            return null;
        }

        if (WholeNumber.IsMatch(value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int levels) && levels <= 200 && levels >= (allowZero ? 0 : 1))
        {
            return levels;
        }

        notices.Add(InvalidCode, InvalidText, OneInvalidText);
        return null;
    }
}
