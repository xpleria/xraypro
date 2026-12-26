namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// Stores files that only save work. Others may use the folder at the same time, and a file that one of them has open
/// cannot be replaced everywhere: that costs time in a later run, not a result.
/// </summary>
internal static class CacheFile
{
    /// <summary>Stores a file whole or not at all.</summary>
    /// <param name="path">Its place; the folder is made if it is missing.</param>
    /// <param name="write">Writes the file with the name it is given.</param>
    /// <returns>Whether it was stored.</returns>
    internal static bool TryStore(string path, Action<string> write)
    {
        string beside = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            write(beside);
            File.Move(beside, path, overwrite: true);
            return true;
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

            return false;
        }
    }
}
