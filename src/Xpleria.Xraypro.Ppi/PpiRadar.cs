using System.Reflection;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Shared;

namespace Xpleria.Xraypro.Ppi;

/// <summary>Draws what a rotating radar sees of the ground: brightness by direction and slant range.</summary>
public sealed class PpiRadar
{
    // The terrain and the cells of the surface have at most this many steps from the radar to the edge.
    private const double MostStepsOut = 2_000;

    // The echo from -40 to 0 dB fills the values from 1 to 1023.
    private const double FaintestDecibels = -40;

    private static readonly string Version = typeof(PpiRadar).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly ISceneSource _scenes;
    private readonly IPlatformSource? _platforms;
    private readonly PpiOptions _options;

    /// <summary>Creates the radar.</summary>
    /// <param name="scenes">Terrain, buildings and land cover.</param>
    /// <param name="platforms">Finds aircraft by identity.</param>
    /// <param name="options">Block length, limits, strengths and clock.</param>
    /// <exception cref="ArgumentException">An option is impossible.</exception>
    public PpiRadar(ISceneSource scenes, IPlatformSource? platforms = null, PpiOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        _scenes = scenes;
        _platforms = platforms;
        _options = options ?? new PpiOptions();
        if (_options.WalksPerSpoke is < 1 or > 64 || !(_options.WideBlockLengthMetres >= 0)
            || !(_options.MaximumRangeMetres > 0) || _options.Strength is null || _options.Clock is null)
        {
            throw new ArgumentException(
                "1 to 64 walks, lengths above 0, strengths and a clock are expected.", nameof(options));
        }
    }

    /// <summary>
    /// The usual elevation for <see cref="RequestConvention.ToScan"/>: from straight down to 10 degrees above the horizontal, as <see cref="PpiRequest.TallBeam"/>.
    /// </summary>
    public static ScanDefaults Defaults { get; } = new(-40, 100);

    /// <summary>Steps of the walk in one cell of the terrain or the surface, whichever is smaller.</summary>
    internal double StepsPerCell { get; init; } = 2;

    /// <summary>Threads for one picture; -1 is as many as there are processors. The result is the same.</summary>
    internal int Threads { get; init; } = -1;

    /// <summary>Scans a sector. Terrain and objects hide what lies behind them.</summary>
    /// <exception cref="InvalidRequestException">The request is incomplete or impossible.</exception>
    /// <exception cref="RequestTooLargeException">Too many spokes or blocks, or too great a range.</exception>
    /// <exception cref="DataUnavailableException">No terrain covers the sector.</exception>
    public async ValueTask<SpokeSet> ScanAsync(PpiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        Scan scan = request.Scan ?? throw new InvalidRequestException(nameof(request.Scan), "a scan is expected.");
        (PlatformState radar, DateTimeOffset time) = Radar(request);
        var notices = new List<Notice>();

        double length = request.BlockLengthMetres ?? _options.BlockLengthMetres;
        if (!(length > 0 && double.IsFinite(length)))
        {
            throw new InvalidRequestException(nameof(request.BlockLengthMetres), "a length above 0 is expected.");
        }

        if (request.BlockLengthMetres is null)
        {
            notices.Add(new Notice("input.defaulted", FormattableString.Invariant(
                $"No block length was chosen; {length} m is used.")));
        }

        Sector sector = scan.Sector;
        double beam = scan.BeamWidthDegrees;
        double farthest = sector.MaximumRangeMetres, height = radar.Position.HeightMetres;
        bool cut = false;
        if (radar.RegionRadiusMetres is double region)
        {
            if (!(region > 0 && double.IsFinite(region)))
            {
                throw new InvalidRequestException(nameof(request.Radar), "a region radius above 0 is expected.");
            }

            double edge = RegionEdge.SlantRangeMetres(region, height);
            if (farthest > edge)
            {
                (farthest, cut) = (edge, true);
                notices.Add(new Notice("range.clipped-to-region", "The range ends at the edge of the aircraft's region."));
            }
        }

        if (farthest <= sector.MinimumRangeMetres)
        {
            throw new InvalidRequestException(
                nameof(Sector.MinimumRangeMetres), "a range inside the aircraft's region is expected.");
        }

        if (farthest > _options.MaximumRangeMetres)
        {
            throw new RequestTooLargeException(FormattableString.Invariant(
                $"a range of up to {_options.MaximumRangeMetres / 1000} km is expected."));
        }

        double span = farthest - sector.MinimumRangeMetres;
        double wanted = Math.Max(1, Math.Ceiling((span / length) - 1e-9));
        Check(scan.SpokeCount, wanted, sector, span);
        int blocks = (int)wanted;

        double detail = Math.Max(length, farthest / MostStepsOut);
        GeoPoint below = radar.Position.Point;
        Scene scene = await _scenes.GetSceneAsync(
            Wanted(below, scan, farthest, detail, length >= _options.WideBlockLengthMetres, time), ct).ConfigureAwait(false);

        // A frame of the source's own would put the radar somewhere else.
        LocalPoint place = scene.Frame.ToLocal(radar.Position);
        if (Math.Abs(place.EastMetres) > 0.01 || Math.Abs(place.NorthMetres) > 0.01)
        {
            throw new InvalidRequestException(
                nameof(request.Radar), "a scene whose frame has its origin below the radar is expected.");
        }

        var surface = new SurfaceMap(scene, detail, farthest, ct);
        double[] strength = Strengths();
        double step = Math.Min(scene.Terrain.Layout.SpacingMetres, detail) / StepsPerCell;
        var walk = new SightWalk(scene.Terrain, surface, strength, place.UpMetres, step, sector, length);
        if (walk.Below >= place.UpMetres)
        {
            throw new InvalidRequestException(nameof(request.Radar), "a radar above the ground and its objects is expected.");
        }

        var spokes = new Spoke[scan.SpokeCount];
        bool gaps = false;
        Parallel.For(0, spokes.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Threads }, index =>
        {
            double azimuth = scan.SpokeAzimuthDegrees(index);
            var sums = new SightWalk.BlockSums(blocks);
            for (int i = 0; i < _options.WalksPerSpoke; i++)
            {
                ct.ThrowIfCancellationRequested();
                double direction = azimuth + (beam * (((i + 0.5) / _options.WalksPerSpoke) - 0.5));
                walk.Walk(
                    direction * Math.PI / 180, farthest, RegionInPlane(scene.Frame, radar, direction), sums);
                if (cut)
                {
                    // What a last block has beyond the region.
                    walk.Weigh(sums.Outside, farthest, sector.MinimumRangeMetres + (blocks * length));
                }
            }

            if (sums.Unseen.AsSpan().ContainsAnyExcept(0))
            {
                Volatile.Write(ref gaps, true);
            }

            spokes[index] = Finish(sums, azimuth, scan, length, cut ? double.PositiveInfinity : farthest);
        });

        if (gaps)
        {
            notices.Add(new Notice("ppi.terrain-gaps", "Some ground heights are missing; nothing is hidden behind ground there."));
        }

        SceneReport report = scene.Report;
        notices.AddRange(report.Notices);
        notices.Add(new Notice("ppi.terrain", FormattableString.Invariant(
            $"Ground heights: {report.Terrain.SourceId}, {report.Terrain.DatasetVersion}.")));
        return new SpokeSet
        {
            Quantity = SpokeQuantity.EchoIntensity,
            SectorAngleDegrees = sector.AzimuthOpeningDegrees,
            BeamWidthDegrees = beam,
            SpokeSpacingDegrees = scan.SpokeSpacingDegrees,
            Spokes = [.. spokes],
            Info = new ProductInfo
            {
                Time = time,
                Seeds = report.Seeds,
                LibraryVersion = Version,
                Radar = radar,
                Credits = scene.Credits,
                VerticalDatum = scene.Terrain.Datum.Name,
                Profiles = [_options.Strength.Name],
                Notices = [.. notices.Distinct()],
            },
        };
    }

    // From the sums to values: the echo over the block's own area, as far as it was measured.
    private Spoke Finish(SightWalk.BlockSums sums, double azimuth, Scan scan, double length, double limit)
    {
        Sector sector = scan.Sector;
        var values = new ushort[sums.Echo.Length];
        BlockState[]? states = null;
        for (int i = 0; i < values.Length; i++)
        {
            double begin = sector.MinimumRangeMetres + (i * length), end = Math.Min(begin + length, limit);
            double area = (end - begin) * (end + begin) / 2 * _options.WalksPerSpoke;
            double outside = sums.Outside[i], unseen = sums.Unseen[i];
            double valid = area - outside - unseen;
            if (valid < area * (0.5 - 1e-9))
            {
                states ??= new BlockState[values.Length];
                states[i] = unseen > outside ? BlockState.NotObserved : BlockState.OutsideCoverage;
                continue;
            }

            double echo = sums.Echo[i] / (_options.WalksPerSpoke * (end - begin) * (valid / area));
            if (echo > 0)
            {
                double share = 1 - (10 * Math.Log10(echo) / FaintestDecibels);
                values[i] = (ushort)Math.Round(1 + (1022 * Math.Clamp(share, 0, 1)), MidpointRounding.AwayFromZero);
            }
        }

        return new Spoke
        {
            AzimuthDegrees = azimuth,
            ElevationDegrees = sector.CentreElevationDegrees,
            AzimuthOpeningDegrees = scan.BeamWidthDegrees,
            ElevationOpeningDegrees = sector.ElevationOpeningDegrees,
            StartRangeMetres = sector.MinimumRangeMetres,
            BlockLengthMetres = length,
            Blocks = values,
            States = states is null ? (ReadOnlyMemory<BlockState>?)null : states,
        };
    }

    private double[] Strengths()
    {
        SurfaceClass[] classes = Enum.GetValues<SurfaceClass>();
        var strength = new double[classes.Max(material => (int)material) + 1];
        foreach (SurfaceClass material in classes)
        {
            double value = _options.Strength.Of(material);
            if (!(value >= 0 && double.IsFinite(value)))
            {
                throw new InvalidOperationException($"The strength of {material} in {_options.Strength.Name} is not 0 or more.");
            }

            strength[(int)material] = value;
        }

        return strength;
    }

    // Where the edge of the region lies in the plane of the frame, in one direction.
    private static double RegionInPlane(LocalFrame frame, PlatformState radar, double azimuth)
    {
        if (radar.RegionRadiusMetres is not double region)
        {
            return double.PositiveInfinity;
        }

        GeoPoint edge = Geodesy.From(radar.Position.Point, azimuth, region).Point;
        LocalPoint at = frame.ToLocal(
            new GeoPosition(edge.LatitudeDegrees, edge.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        return Math.Sqrt((at.EastMetres * at.EastMetres) + (at.NorthMetres * at.NorthMetres));
    }

    private (PlatformState Radar, DateTimeOffset Time) Radar(PpiRequest request)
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

    private void Check(double spokes, double blocks, Sector sector, double span)
    {
        if (spokes <= _options.MaximumSpokes && spokes * blocks <= _options.MaximumBlocks)
        {
            return;
        }

        // A longer block helps only if the spokes alone are within their limit.
        double? fittingLength = null;
        if (spokes <= _options.MaximumSpokes && spokes <= _options.MaximumBlocks)
        {
            fittingLength = Math.Ceiling(span / Math.Floor(_options.MaximumBlocks / spokes));
        }

        double? fittingBeam = null;
        for (double beam = 0.1; beam <= 360; beam = Math.Ceiling(beam * 101) / 100)
        {
            double count = Math.Max(1, Math.Ceiling((sector.AzimuthOpeningDegrees / beam) - 1e-9));
            if (count <= _options.MaximumSpokes && count * blocks <= _options.MaximumBlocks)
            {
                fittingBeam = beam;
                break;
            }
        }

        throw new RequestTooLargeException(FormattableString.Invariant(
            $"{spokes} spokes of {blocks} blocks; at most {_options.MaximumSpokes} spokes and {_options.MaximumBlocks} blocks in total are expected."))
        {
            FittingBlockLengthMetres = fittingLength,
            FittingBeamWidthDegrees = fittingBeam,
        };
    }

    // Long blocks take a surface model as it is and towns as areas; short ones the ground and each building.
    private static SceneRequest Wanted(
        GeoPoint below, Scan scan, double farthest, double detail, bool wide, DateTimeOffset time)
    {
        // The outer beams reach over the edge of the sector if the beam is wider than the step between spokes.
        Sector sector = scan.Sector;
        double opening = Math.Min(360, sector.AzimuthOpeningDegrees - scan.SpokeSpacingDegrees + scan.BeamWidthDegrees);
        sector = sector with { AzimuthOpeningDegrees = opening };
        return new SceneRequest
        {
            Frame = new LocalFrame(
                new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)),
            RequestedArea = SceneFootprint.FromSector(below, sector, farthest),
            LoadedArea = Around(below, sector, farthest),
            SmallestDetailMetres = detail,
            Time = time,
            SurfacePolicy = wide ? SurfaceModelPolicy.UseWithoutObjects : SurfaceModelPolicy.EstimateGround,
            Objects = wide ? SceneObjects.AsAreas : SceneObjects.Single,
        };
    }

    // Bounds around the sector on the ground, with 1 % to spare.
    private static GeoBounds Around(GeoPoint below, Sector sector, double farthest)
    {
        if (sector.AzimuthOpeningDegrees <= 180)
        {
            int parts = Math.Max(1, (int)Math.Ceiling(sector.AzimuthOpeningDegrees / 5));
            var points = new List<GeoPoint> { below };
            for (int i = 0; i <= parts; i++)
            {
                double azimuth = sector.CentreAzimuthDegrees + (sector.AzimuthOpeningDegrees * (((double)i / parts) - 0.5));
                points.Add(Geodesy.From(below, azimuth, farthest * 1.01).Point);
            }

            return GeoBounds.From(points);
        }

        double angle = farthest * 1.01 / 6_371_000, reach = angle * 180 / Math.PI;
        double south = below.LatitudeDegrees - reach, north = below.LatitudeDegrees + reach;
        if (south <= -90 || north >= 90)
        {
            return new GeoBounds(Math.Max(-90, south), -180, Math.Min(90, north), 180);
        }

        double sideways = Math.Asin(Math.Sin(angle) / Math.Cos(below.LatitudeDegrees * Math.PI / 180)) * 180 / Math.PI;
        static double Turned(double longitude) => longitude - (360 * Math.Floor((longitude + 180) / 360));
        return new GeoBounds(
            south, Turned(below.LongitudeDegrees - sideways), north, Turned(below.LongitudeDegrees + sideways));
    }
}
