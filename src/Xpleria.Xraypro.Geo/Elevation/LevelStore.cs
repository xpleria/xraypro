using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// Finished water levels on disk, one file each. The key names everything a level depends on, so a file
/// is never wrong, only unused. A folder that cannot be read or written costs time, not a result.
/// </summary>
internal static class LevelStore
{
    // Changes with the way a level is found (page 35, step 2).
    private const string Version = "level/1";

    internal static string PathFor(string folder, string elevationStamp, string shapes)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', Version, elevationStamp, shapes)));
        return Path.Combine(folder, "water-levels", Convert.ToHexString(hash) + ".txt");
    }

    // True if the level was stored; a body without any height is stored as "none".
    internal static bool TryRead(string path, out double? level)
    {
        level = null;
        try
        {
            string text = File.ReadAllText(path);
            if (text == "none")
            {
                return true;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && double.IsFinite(value))
            {
                level = value;
                return true;
            }

            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void Write(string path, double? level)
    {
        string beside = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(beside, level?.ToString("R", CultureInfo.InvariantCulture) ?? "none");
            File.Move(beside, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(beside);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                // Left behind; it is never read.
            }
        }
    }
}
