using System.Text;

namespace Xpleria.Xraypro.Core;

/// <summary>
/// How the keys of <see cref="Philox"/> are made. Changing anything here changes every random result of the library.
/// </summary>
/// <remarks>
/// A key is used either to make further keys or to draw numbers, never for both: the same words would come
/// out twice. The types do not prevent it.
/// </remarks>
public static class RandomKeys
{
    private const ulong FnvOffsetBasis = 0xcbf29ce484222325;
    private const ulong FnvPrime = 0x100000001b3;

    /// <summary>The key of a seed for one purpose.</summary>
    /// <param name="seed">World, weather or measurement seed.</param>
    /// <param name="purpose">A fixed ASCII text, for example "speckle".</param>
    /// <exception cref="ArgumentException">The purpose is empty or not ASCII.</exception>
    public static PhiloxKey ForPurpose(ulong seed, string purpose)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        if (!Ascii.IsValid(purpose))
        {
            throw new ArgumentException("A purpose is an ASCII text.", nameof(purpose));
        }

        ulong hash = FnvOffsetBasis;
        foreach (char character in purpose)
        {
            hash = unchecked((hash ^ character) * FnvPrime);
        }

        return Derive(new PhiloxKey((uint)seed, (uint)(seed >> 32)), new PhiloxBlock((uint)hash, (uint)(hash >> 32), 0, 0));
    }

    /// <summary>The next key, from a key and four more words.</summary>
    public static PhiloxKey Derive(PhiloxKey key, PhiloxBlock words)
    {
        PhiloxBlock block = Philox.Generate(key, words);
        return new PhiloxKey(block.Word0, block.Word1);
    }

    /// <summary>
    /// The key of a measurement: seed and purpose, then latitude and longitude, then height and time.
    /// </summary>
    /// <param name="seed">Measurement seed.</param>
    /// <param name="purpose">A fixed ASCII text.</param>
    /// <param name="radar">Position of the radar, height above mean sea level; longitude is brought into -180 to 180 first.</param>
    /// <param name="time">Time of the measurement; the same instant gives the same key in any time zone.</param>
    /// <exception cref="ArgumentException">The purpose is empty or not ASCII.</exception>
    /// <exception cref="InvalidRequestException">The position is not usable.</exception>
    public static PhiloxKey ForMeasurement(ulong seed, string purpose, GeoPosition radar, DateTimeOffset time)
    {
        radar.Check(nameof(radar));
        ulong latitude = Bits(radar.LatitudeDegrees);
        ulong longitude = Bits(Wgs84.NormalizeLongitude(radar.LongitudeDegrees));
        ulong height = Bits(radar.HeightMetres);
        ulong ticks = (ulong)time.UtcTicks;

        PhiloxKey key = Derive(
            ForPurpose(seed, purpose),
            new PhiloxBlock((uint)latitude, (uint)(latitude >> 32), (uint)longitude, (uint)(longitude >> 32)));
        return Derive(key, new PhiloxBlock((uint)height, (uint)(height >> 32), (uint)ticks, (uint)(ticks >> 32)));
    }

    // Negative zero enters as zero.
    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value == 0 ? 0.0 : value);
}
