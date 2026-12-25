using System.Collections.Concurrent;
using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Weather;

/// <summary>
/// The built-in weather: a function of seed, place and time. Storm cells and rain areas drift with one wind per
/// seed. All numbers are invented for a plausible picture.
/// </summary>
public sealed class WeatherField : IWeatherField
{
    private const string Purpose = "weather";

    private const double MetresPerDegree = 111_200;
    private const double EarthRadiusMetres = 6_371_000;

    private const double CellMetres = 40_000;
    private const long SlotSeconds = 30 * 60;
    private const double LongestLifeSeconds = 60 * 60;

    private const double NoiseScaleMetres = 60_000;
    private const long NoiseSliceSeconds = 3 * 60 * 60;
    private const double RainThreshold = 0.6;
    private const double RainPeak = 0.4;

    private const int MaximumCachedCells = 20_000;

    private readonly PhiloxKey _cells;
    private readonly PhiloxKey _noise;
    private readonly ConcurrentDictionary<(int Band, int Column, long Slot), ImmutableArray<Storm>> _storms = new();

    /// <summary>Creates the field of one seed.</summary>
    /// <param name="options">The seed.</param>
    public WeatherField(WeatherFieldOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Seed = options.Seed;
        PhiloxKey key = RandomKeys.ForPurpose(options.Seed, Purpose);
        _cells = RandomKeys.Derive(key, new PhiloxBlock(1, 0, 0, 0));
        _noise = RandomKeys.Derive(key, new PhiloxBlock(2, 0, 0, 0));

        PhiloxBlock wind = Philox.Generate(key, new PhiloxBlock(3, 0, 0, 0));
        (double sin, double cos) = Trigonometry.SinCos(Share(wind.Word0) * 2 * Math.PI);
        double speed = 5 + (10 * Share(wind.Word1));
        WindEast = speed * sin;
        WindNorth = speed * cos;
    }

    /// <inheritdoc/>
    public ulong? Seed { get; }

    internal double WindEast { get; }

    internal double WindNorth { get; }

    /// <inheritdoc/>
    public float IntensityAt(in GeoPosition position, DateTimeOffset time)
    {
        double height = Math.Max(position.HeightMetres, 0);
        if (height >= 12_000)
        {
            return 0;
        }

        double seconds = (time - DateTimeOffset.UnixEpoch).TotalSeconds;
        double sum = Rain(position.LatitudeDegrees, position.LongitudeDegrees, height, seconds)
            + Storms(position.LatitudeDegrees, position.LongitudeDegrees, height, seconds);
        return (float)Math.Min(sum, 1);
    }

    // The storm cells that are alive at a time and can reach the place.
    private double Storms(double latitude, double longitude, double height, double seconds)
    {
        long now = (long)Math.Floor(seconds / SlotSeconds);
        double sum = 0;
        for (long slot = now - 2; slot <= now; slot++)
        {
            // Where the air at the place was in the middle of the slot; a cell of this slot started near there.
            double age = seconds - ((slot + 0.5) * SlotSeconds);
            (double south, double west) = Back(latitude, longitude, age);

            // The wind's error over half a slot and the widest cell, together.
            double reach = (Math.Sqrt((WindEast * WindEast) + (WindNorth * WindNorth)) * SlotSeconds / 2) + 10_000;
            double reachNorth = reach / MetresPerDegree;
            int first = Band(south - reachNorth), last = Band(south + reachNorth);
            for (int band = first; band <= last; band++)
            {
                int columns = Columns(band);
                double width = 360.0 / columns;
                double reachEast = reachNorth / Math.Max(Math.Cos(Wgs84Radians(south)), 0.05);
                long from = (long)Math.Floor((west - reachEast + 180) / width);
                long to = (long)Math.Floor((west + reachEast + 180) / width);
                to = Math.Min(to, from + columns - 1);
                for (long column = from; column <= to; column++)
                {
                    int wrapped = (int)(((column % columns) + columns) % columns);
                    foreach (Storm storm in Born(band, wrapped, slot))
                    {
                        sum += Of(storm, latitude, longitude, height, seconds);
                    }
                }
            }
        }

        return sum;
    }

    private double Of(in Storm storm, double latitude, double longitude, double height, double seconds)
    {
        double age = seconds - storm.Born;
        if (age <= 0 || age >= storm.Life || height >= storm.Top)
        {
            return 0;
        }

        double cos = Math.Max(Math.Cos(Wgs84Radians(storm.Latitude)), 0.05);
        double north = (latitude - storm.Latitude) * MetresPerDegree - (WindNorth * age);
        double east = (Math.IEEERemainder(longitude - storm.Longitude, 360) * MetresPerDegree * cos) - (WindEast * age);
        double radius = storm.Width / 2;
        double squared = ((east * east) + (north * north)) / (radius * radius);
        if (squared >= 1)
        {
            return 0;
        }

        double across = (1 - squared) * (1 - squared);
        double up = height / storm.Top;
        double grown = Math.Sin(Math.PI * age / storm.Life);
        return storm.Peak * across * (1 - (up * up * up * up)) * grown * grown;
    }

    // The storm cells born in one cell of the Earth in one slot of time: 0 to 3.
    private ImmutableArray<Storm> Born(int band, int column, long slot)
    {
        if (_storms.TryGetValue((band, column, slot), out ImmutableArray<Storm> known))
        {
            return known;
        }

        PhiloxKey key = RandomKeys.Derive(_cells, new PhiloxBlock((uint)band, (uint)column, (uint)slot, (uint)(slot >> 32)));
        int count = (int)(Philox.Generate(key, default).Word0 % 4);
        var storms = ImmutableArray.CreateBuilder<Storm>(count);
        double south = -90 + (band * 180.0 / Bands);
        double width = 360.0 / Columns(band);
        for (int i = 1; i <= count; i++)
        {
            PhiloxBlock place = Philox.Generate(key, new PhiloxBlock((uint)i, 0, 0, 0));
            PhiloxBlock shape = Philox.Generate(key, new PhiloxBlock((uint)i, 1, 0, 0));
            PhiloxBlock life = Philox.Generate(key, new PhiloxBlock((uint)i, 2, 0, 0));
            storms.Add(new Storm(
                south + (Share(place.Word0) * 180.0 / Bands),
                -180 + ((column + Share(place.Word1)) * width),
                (slot + Share(place.Word2)) * SlotSeconds,
                (LongestLifeSeconds / 2) * (1 + Share(life.Word0)),
                3_000 + (7_000 * Share(shape.Word0)),
                6_000 + (6_000 * Share(shape.Word1)),
                0.4 + (0.6 * Share(shape.Word2))));
        }

        if (_storms.Count >= MaximumCachedCells)
        {
            _storms.Clear();
        }

        return _storms.GetOrAdd((band, column, slot), storms.MoveToImmutable());
    }

    // Two noise fields of neighbouring time slices, each drifted from its own time, blended smoothly.
    private double Rain(double latitude, double longitude, double height, double seconds)
    {
        if (height >= 4_000)
        {
            return 0;
        }

        long slice = (long)Math.Floor(seconds / NoiseSliceSeconds);
        double share = Smooth((seconds / NoiseSliceSeconds) - slice);
        double value = ((1 - share) * Slice(latitude, longitude, seconds, slice))
            + (share * Slice(latitude, longitude, seconds, slice + 1));
        double upper = Math.Max(value - RainThreshold, 0) / (1 - RainThreshold);
        double taper = Math.Min((4_000 - height) / 1_000, 1);
        return RainPeak * Smooth(upper) * taper;
    }

    private double Slice(double latitude, double longitude, double seconds, long slice)
    {
        (double south, double west) = Back(latitude, longitude, seconds - (slice * (double)NoiseSliceSeconds));
        (double sinLat, double cosLat) = Trigonometry.SinCos(Wgs84Radians(south));
        (double sinLon, double cosLon) = Trigonometry.SinCos(Wgs84Radians(west));

        // On the sphere, so that the noise has no seam.
        const double Scale = EarthRadiusMetres / NoiseScaleMetres;
        double x = cosLat * cosLon * Scale, y = cosLat * sinLon * Scale, z = sinLat * Scale;
        int i = (int)Math.Floor(x), j = (int)Math.Floor(y), k = (int)Math.Floor(z);
        double u = Smooth(x - i), v = Smooth(y - j), w = Smooth(z - k);

        double sum = 0;
        for (int corner = 0; corner < 8; corner++)
        {
            int a = corner & 1, b = (corner >> 1) & 1, c = corner >> 2;
            PhiloxBlock block = Philox.Generate(
                _noise, new PhiloxBlock((uint)(i + a), (uint)(j + b), (uint)(k + c), (uint)slice));
            sum += Share(block.Word0) * (a == 0 ? 1 - u : u) * (b == 0 ? 1 - v : v) * (c == 0 ? 1 - w : w);
        }

        return sum;
    }

    private (double Latitude, double Longitude) Back(double latitude, double longitude, double age)
    {
        double cos = Math.Max(Math.Cos(Wgs84Radians(latitude)), 0.05);
        return (
            Math.Clamp(latitude - (WindNorth * age / MetresPerDegree), -90, 90),
            longitude - (WindEast * age / (MetresPerDegree * cos)));
    }

    private static int Bands => (int)(180 * MetresPerDegree / CellMetres);

    private static int Band(double latitude) => Math.Clamp((int)Math.Floor((latitude + 90) * Bands / 180), 0, Bands - 1);

    // Rounded before it is used, so that both systems count the same columns.
    private static int Columns(int band)
    {
        double middle = -90 + ((band + 0.5) * 180.0 / Bands);
        double cos = Math.Round(Math.Cos(Wgs84Radians(middle)), 12);
        return Math.Max(1, (int)(360 * MetresPerDegree * cos / CellMetres));
    }

    private static double Wgs84Radians(double degrees) => degrees * (Math.PI / 180);

    private static double Smooth(double share) => share * share * (3 - (2 * share));

    private static double Share(uint word) => word / 4294967296.0;

    private readonly record struct Storm(
        double Latitude, double Longitude, double Born, double Life, double Width, double Top, double Peak);
}
