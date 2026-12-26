using System.Collections.Immutable;
using System.Reflection;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Shared;

namespace Xpleria.Xraypro.Weather;

/// <summary>Samples a weather field into spokes and blocks.</summary>
public sealed class WeatherRadar
{
    // Samples of one block: across, in height, along.
    private const int Across = 3;
    private const int InHeight = 3;
    private const int Along = 2;

    private static readonly string Version = typeof(WeatherRadar).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly IWeatherField _field;
    private readonly IPlatformSource? _platforms;
    private readonly WeatherRadarOptions _options;

    /// <summary>Creates the radar.</summary>
    /// <param name="field">The weather.</param>
    /// <param name="platforms">Finds aircraft by identity.</param>
    /// <param name="options">Block length, limits and clock.</param>
    public WeatherRadar(IWeatherField field, IPlatformSource? platforms = null, WeatherRadarOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        _field = field;
        _platforms = platforms;
        _options = options ?? new WeatherRadarOptions();
    }

    /// <summary>
    /// The usual elevation for <see cref="RequestConvention.ToScan"/>: level, and as high as the beam is wide: one row of beams.
    /// </summary>
    public static ScanDefaults Defaults { get; } = new(0, null);

    /// <summary>Threads for one picture; -1 is as many as there are processors. The result is the same.</summary>
    internal int Threads { get; init; } = -1;

    /// <summary>
    /// Scans a sector. Terrain does not block the beams, and rain does not weaken the beam behind it.
    /// </summary>
    /// <exception cref="InvalidRequestException">The request is incomplete or impossible.</exception>
    /// <exception cref="RequestTooLargeException">Too many spokes or blocks.</exception>
    public ValueTask<SpokeSet> ScanAsync(WeatherRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        Scan scan = request.Scan ?? throw new InvalidRequestException(nameof(request.Scan), "a scan is expected.");
        (PlatformState radar, DateTimeOffset time) = Radar(request);
        var notices = new List<Notice>();

        double length;
        if (request.BlockLengthMetres is double given)
        {
            length = given;
        }
        else
        {
            length = _options.BlockLengthMetres;
            notices.Add(new Notice("input.defaulted", FormattableString.Invariant(
                $"No block length was chosen; {length} m is used.")));
        }

        if (!(length > 0 && double.IsFinite(length)))
        {
            throw new InvalidRequestException(nameof(request.BlockLengthMetres), "a length above 0 is expected.");
        }

        Sector sector = scan.Sector;
        double beam = scan.BeamWidthDegrees;
        double farthest = sector.MaximumRangeMetres;
        if (radar.RegionRadiusMetres is double region)
        {
            if (!(region > 0 && double.IsFinite(region)))
            {
                throw new InvalidRequestException(nameof(request.Radar), "a region radius above 0 is expected.");
            }

            double height = radar.Position.HeightMetres;
            double edge = Math.Max(
                RegionEdge.SlantRangeMetres(region, height), ReachOfTheHighestSample(sector, beam, region, height));
            if (farthest > edge)
            {
                farthest = edge;
                notices.Add(new Notice("range.clipped-to-region", "The range ends at the edge of the aircraft's region."));
            }
        }

        if (farthest <= sector.MinimumRangeMetres)
        {
            throw new InvalidRequestException(
                nameof(Sector.MinimumRangeMetres), "a range inside the aircraft's region is expected.");
        }

        double span = farthest - sector.MinimumRangeMetres;
        double wantedRows = Rows(sector.ElevationOpeningDegrees, beam);
        double wantedSpokes = scan.SpokeCount * wantedRows;
        double wantedBlocks = Math.Max(1, Math.Ceiling((span / length) - 1e-9));
        Check(wantedSpokes, wantedBlocks, sector, span);

        int rows = (int)wantedRows, blocks = (int)wantedBlocks, columns = scan.SpokeCount;
        double spacing = sector.ElevationOpeningDegrees / rows;
        double lowest = rows == 1
            ? sector.CentreElevationDegrees
            : sector.CentreElevationDegrees - (sector.ElevationOpeningDegrees / 2) + (spacing / 2);

        var frame = new LocalFrame(radar.Position);
        var spokes = new Spoke[rows * columns];
        try
        {
            Parallel.For(0, spokes.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads }, index =>
            {
                double azimuth = scan.SpokeAzimuthDegrees(index % columns);
                double elevation = lowest + ((index / columns) * spacing);
                spokes[index] = Sample(
                    frame, radar, time, azimuth, elevation, beam, sector.MinimumRangeMetres, length, blocks, ct);
            });
        }
        catch (AggregateException error) when (error.InnerExceptions.Count > 0)
        {
            // The field is the application's: its own error reaches the caller, not the loop's wrapper.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerExceptions[0]);
        }

        return new(new SpokeSet
        {
            Quantity = SpokeQuantity.PrecipitationIntensity,
            SectorAngleDegrees = sector.AzimuthOpeningDegrees,
            BeamWidthDegrees = beam,
            SpokeSpacingDegrees = scan.SpokeSpacingDegrees,
            Spokes = [.. spokes],
            Info = new ProductInfo
            {
                Time = time,
                Seeds = _field.Seed is ulong seed ? [new SeedUse("weather", seed)] : [],
                LibraryVersion = Version,
                Radar = radar,
                Credits = new CreditSet([]),
                Profiles = [],
                Notices = notices,
            },
        });
    }

    private (PlatformState Radar, DateTimeOffset Time) Radar(WeatherRequest request)
    {
        if ((request.PlatformId is null) == (request.Radar is null))
        {
            throw new InvalidRequestException(
                nameof(request.PlatformId), "either the aircraft's identity or the radar's state is expected.");
        }

        if (request.Radar is PlatformState given)
        {
            DateTimeOffset at = request.Time ?? given.Time;
            return (given with { Time = at }, at);
        }

        if (_platforms is null)
        {
            throw new InvalidRequestException(
                nameof(request.PlatformId), "a platform source is needed to find an aircraft by identity.");
        }

        DateTimeOffset time = request.Time ?? _options.Clock.GetUtcNow();
        return (_platforms.GetState(request.PlatformId!, time), time);
    }

    // The slant range at which the highest sample leaves the region: beyond it no sample of any row lies inside. From
    // the triangle of the Earth's centre, the radar and the sample, with the angle t = region / R at the centre: the
    // range is (R + h) sin t / cos(t + e). The smallest radius of curvature of the Earth keeps it on the safe side.
    private static double ReachOfTheHighestSample(Sector sector, double beam, double region, double height)
    {
        const double Radius = 6_335_000;

        // The highest row is half a spacing below the upper edge, and its highest sample a third of a beam higher.
        double rows = Rows(sector.ElevationOpeningDegrees, beam);
        double top = rows == 1
            ? sector.CentreElevationDegrees
            : sector.CentreElevationDegrees + (sector.ElevationOpeningDegrees / 2 * (1 - (1 / rows)));
        double highest = Math.Min(top + (beam * ((InHeight - 1) / (2.0 * InHeight))), 90);
        double elevation = highest * (Math.PI / 180), centre = region / Radius;
        double closing = Math.Cos(centre + elevation);
        if (closing <= 0)
        {
            return double.PositiveInfinity;
        }

        // Below sea level at the edge it met the surface inside the region.
        double up = ((Radius + height) * Math.Cos(elevation) / closing) - Radius;
        return up > 0 ? (Radius + height) * Math.Sin(centre) / closing : 0;
    }

    private static double Rows(double opening, double beam) =>
        beam >= opening ? 1 : Math.Ceiling((opening / beam) - 1e-9);

    private void Check(double spokes, double blocks, Sector sector, double span)
    {
        if (spokes <= _options.MaximumSpokes && spokes * blocks <= _options.MaximumBlocks)
        {
            return;
        }

        string message = FormattableString.Invariant(
            $"{spokes} spokes of {blocks} blocks; at most {_options.MaximumSpokes} spokes and {_options.MaximumBlocks} blocks in total are expected.");

        // A longer block helps only if the spokes alone are within their limit.
        double? fittingLength = null;
        if (spokes <= _options.MaximumSpokes && spokes <= _options.MaximumBlocks)
        {
            fittingLength = Math.Ceiling(span / Math.Floor(_options.MaximumBlocks / spokes));
        }

        double? fittingBeam = null;
        for (double beam = 0.1; beam <= 360; beam = Math.Ceiling(beam * 101) / 100)
        {
            double count = Math.Max(1, Math.Ceiling((sector.AzimuthOpeningDegrees / beam) - 1e-9))
                * Rows(sector.ElevationOpeningDegrees, beam);
            double wanted = blocks;
            if (count <= _options.MaximumSpokes && count * wanted <= _options.MaximumBlocks)
            {
                fittingBeam = beam;
                break;
            }
        }

        throw new RequestTooLargeException(message)
        {
            FittingBlockLengthMetres = fittingLength,
            FittingBeamWidthDegrees = fittingBeam,
        };
    }

    private Spoke Sample(
        LocalFrame frame, PlatformState radar, DateTimeOffset time, double azimuth, double elevation, double beam,
        double start, double length, int blocks, CancellationToken ct)
    {
        const int Samples = Across * InHeight * Along;
        var values = new ushort[blocks];
        BlockState[]? states = null;
        Span<(double East, double North, double Up)> rays = stackalloc (double, double, double)[Across * InHeight];
        for (int i = 0; i < Across; i++)
        {
            for (int j = 0; j < InHeight; j++)
            {
                double a = (azimuth + (beam * (((i + 0.5) / Across) - 0.5))) * (Math.PI / 180);
                double e = Math.Clamp(elevation + (beam * (((j + 0.5) / InHeight) - 0.5)), -90, 90) * (Math.PI / 180);
                (double sinA, double cosA) = Trigonometry.SinCos(a);
                (double sinE, double cosE) = Trigonometry.SinCos(e);
                rays[(i * InHeight) + j] = (cosE * sinA, cosE * cosA, sinE);
            }
        }

        for (int block = 0; block < blocks; block++)
        {
            ct.ThrowIfCancellationRequested();
            double sum = 0;
            int valid = 0, outside = 0, unseen = 0;
            for (int k = 0; k < Along; k++)
            {
                double range = start + (length * (block + ((k + 0.5) / Along)));
                foreach ((double east, double north, double up) in rays)
                {
                    GeoPosition at = frame.ToGeographic(new LocalPoint(range * east, range * north, range * up));
                    if (!radar.IsInRegion(at.Point))
                    {
                        outside++;
                        continue;
                    }

                    float intensity = at.HeightMetres < 0 ? float.NaN : _field.IntensityAt(at, time);
                    if (float.IsNaN(intensity))
                    {
                        unseen++;
                        continue;
                    }

                    sum += Math.Clamp(intensity, 0f, 1f);
                    valid++;
                }
            }

            if (valid * 2 >= Samples)
            {
                values[block] = (ushort)Math.Round(sum / valid * 1023, MidpointRounding.AwayFromZero);
            }
            else
            {
                states ??= new BlockState[blocks];
                states[block] = unseen > outside ? BlockState.NotObserved : BlockState.OutsideCoverage;
            }
        }

        return new Spoke
        {
            AzimuthDegrees = azimuth,
            ElevationDegrees = elevation,
            AzimuthOpeningDegrees = beam,
            ElevationOpeningDegrees = beam,
            StartRangeMetres = start,
            BlockLengthMetres = length,
            Blocks = values,
            States = states is null ? (ReadOnlyMemory<BlockState>?)null : states,
        };
    }
}
