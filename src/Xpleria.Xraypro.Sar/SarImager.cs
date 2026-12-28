using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Appearance;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Moving;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar;

/// <summary>How an image is made. Place, time and series are part of the area.</summary>
public sealed record SarRequest
{
    /// <summary>The area.</summary>
    public required SarArea Area { get; init; }

    /// <summary>Side of a pixel.</summary>
    public required double PixelSpacingMetres { get; init; }

    /// <summary>What the columns count.</summary>
    public RangeProjection Projection { get; init; } = RangeProjection.Ground;

    /// <summary>
    /// Smallest distance at which two things are still apart, from one to 16 pixels; null means 1.5 pixels. Without
    /// speckle 0 is possible as well and leaves the pixels as sharp as they are.
    /// </summary>
    public double? ResolutionMetres { get; init; }

    /// <summary>
    /// Time over which the echoes of moving vehicles are collected, around the time of the area. Null means the time that
    /// the resolution needs. More than 32 s count as 32 s (start value).
    /// </summary>
    public double? ExposureSeconds { get; init; }

    /// <summary>Independent speckle patterns that are averaged, from 1 to 64. More of them make the image smoother.</summary>
    public int Looks { get; init; } = 4;

    /// <summary>
    /// Changes the speckle. Images of a series match only if it is equal; other images differ in speckle in any case.
    /// It is text in JSON, because it can exceed what a JavaScript number holds.
    /// </summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public ulong MeasurementSeed { get; init; }
}

/// <summary>What an image is expected to need. Its scene is not known yet, so its data and its slopes are left out.</summary>
public sealed record SarEstimate
{
    /// <summary>Pixels of the image.</summary>
    public required long Pixels { get; init; }

    /// <summary>
    /// Rays on level ground, with the usual share for buildings. Steep ground can need several times as many, and so can
    /// anything that lies more than 500 m above the ground height of the image.
    /// </summary>
    public required long Rays { get; init; }

    /// <summary>
    /// Least memory if the image is handed over row by row. The scene comes on top, and about 20 MB for each further
    /// core.
    /// </summary>
    public required long MemoryBytes { get; init; }

    /// <summary>Least memory if the image is returned as a whole. The same things come on top.</summary>
    public required long InMemoryBytes { get; init; }

    /// <summary>
    /// The finest pixel spacing, from the one asked for upwards, that keeps to all limits when the image is handed over
    /// row by row, as far as is known without the scene; null if there is none.
    /// </summary>
    public required double? FittingPixelSpacingMetres { get; init; }
}

/// <summary>Settings for all images of a <see cref="SarImager"/>.</summary>
public sealed record SarOptions
{
    // One for all, so that two default settings are equal.
    private static readonly VisualBrightness Visual = new();

    /// <summary>Cores for one image; null means all but one.</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>
    /// Images that one <see cref="SarImager"/> works on at the same time (start value). Others wait, and can be cancelled
    /// while they wait. Each image takes its own cores and its own memory.
    /// </summary>
    public int MaxConcurrentImages { get; init; } = 1;

    /// <summary>Largest image accepted, in pixels.</summary>
    public long MaxPixels { get; init; } = 110_000_000;

    /// <summary>
    /// Memory for one image with its scene. It is checked before the scene is loaded and again when its
    /// size is known. If it is short, fewer cores are used before the image is refused.
    /// It counts what is kept while the image is made. The process can need more for a time, because .NET does not clear
    /// memory at once; leave room for that.
    /// </summary>
    public long MaxMemoryBytes { get; init; } = 2_000_000_000;

    /// <summary>
    /// Rays that one image may use. They are estimated before the scene is loaded and again with its slopes, and counted
    /// while the image is made. Null means 4 times the second estimate (start value), and more where something lies more
    /// than 500 m above the ground height of the image: a ray counts once for each 500 m of height that it is followed
    /// through. The estimates leave that out, so a limit given here can stop such an image that they let pass.
    /// </summary>
    public long? MaxRays { get; init; }

    /// <summary>
    /// Greatest distance between the two surfaces of a double reflection, from 0 to 1,000 m; 0 leaves such reflections
    /// out (start value).
    /// </summary>
    public double MaxReflectionMetres { get; init; } = 100;

    /// <summary>How bright surfaces are.</summary>
    public IBrightnessProfile Brightness { get; init; } = Visual;

    /// <summary>
    /// The radar's own noise in decibels, from -100 to 0; 0 dB is a surface that returns as much as its own area. Null
    /// leaves it out (start value).
    /// </summary>
    public double? NoiseFloorDecibels { get; init; } = -25;

    /// <summary>
    /// The radar's wavelength (start value). It decides how long the echoes of moving vehicles are collected, and nothing
    /// else.
    /// </summary>
    public double WavelengthMetres { get; init; } = 0.031;

    /// <summary>Whether images have speckle, the grain of a real radar image. Without it they show its mean.</summary>
    public bool Speckle { get; init; } = true;

    /// <summary>
    /// Whether the processor makes the image if the tracer given to the <see cref="SarImager"/> fails with a
    /// <see cref="RayTracerException"/>. The image then has the notice <c>sar.tracer-fallback</c> with the message of that
    /// exception. An image that is handed over row by row can change only before its first row. Otherwise, and always if this
    /// is false, the image ends with the exception.
    /// </summary>
    public bool FallBackToProcessor { get; init; } = true;

    /// <summary>Gives the time of a request that names none.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>Makes radar images. It may be used by several threads at once.</summary>
public sealed class SarImager
{
    // Greatest number of rays in one call of the tracer.
    private const int Batch = 32768;

    // Purpose of the random numbers. It is part of their key.
    private const string Speckle = "speckle";

    // Rays an image may use for each one estimated, unless the settings give a number.
    private const long RaysPerEstimated = 4;

    // Share of the free memory that moving vehicles may take (start value).
    private const double MovingShare = 0.5;

    private const int MostLooks = 64;
    private const double MostResolutionPixels = 16;

    private static readonly string Version =
        typeof(SarImager).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    private readonly ISceneSource _scenes;
    private readonly AreaResolver _resolver;
    private readonly IPlatformSource? _platforms;
    private readonly ITargetSource? _targets;
    private readonly TimeProvider _clock;
    private readonly IRayTracer _tracer;
    private readonly bool _fallsBack;
    private readonly int _threads;
    private readonly long _mostPixels;
    private readonly long _mostBytes;
    private readonly long? _mostRays;
    private readonly double _reflection;
    private readonly string _profile;
    private readonly SurfaceBrightness _brightness;
    private readonly double _noise;
    private readonly bool _speckle;
    private readonly double _wavelength;

    // Free places for images. It needs no release, because nobody asks it for a handle of the system.
    private readonly SemaphoreSlim _places;

    /// <summary>Creates the service.</summary>
    /// <param name="scenes">Gives terrain and scenes.</param>
    /// <param name="platforms">Gives the state of an aircraft by its name; null if no request names one.</param>
    /// <param name="options">Settings.</param>
    /// <param name="tracer">
    /// Finds what the rays hit in the scene of an image; null means the processor. What the rays hit of moving vehicles is
    /// always found by the processor.
    /// </param>
    /// <param name="targets">Gives the ground vehicles; null means that images show none but parked cars.</param>
    /// <exception cref="InvalidRequestException">A setting is out of range.</exception>
    public SarImager(
        ISceneSource scenes, IPlatformSource? platforms = null, SarOptions? options = null, IRayTracer? tracer = null,
        ITargetSource? targets = null)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        _scenes = scenes;
        _resolver = new AreaResolver(scenes);
        _platforms = platforms;
        _targets = targets;
        _clock = options?.Clock ?? TimeProvider.System;
        _tracer = tracer ?? new ProcessorRayTracer();
        _threads = options?.MaxDegreeOfParallelism ?? Math.Max(1, Environment.ProcessorCount - 1);
        if (_threads < 1)
        {
            throw new InvalidRequestException(nameof(SarOptions.MaxDegreeOfParallelism), "at least 1 is expected.");
        }

        options ??= new SarOptions();
        _fallsBack = options.FallBackToProcessor && _tracer is not ProcessorRayTracer;
        (_mostPixels, _mostBytes) = (options.MaxPixels, options.MaxMemoryBytes);
        if (_mostPixels < 1)
        {
            throw new InvalidRequestException(nameof(SarOptions.MaxPixels), "at least 1 is expected.");
        }

        if (_mostBytes < 1)
        {
            throw new InvalidRequestException(nameof(SarOptions.MaxMemoryBytes), "at least 1 is expected.");
        }

        _mostRays = options.MaxRays;
        if (_mostRays < 1)
        {
            throw new InvalidRequestException(nameof(SarOptions.MaxRays), "at least 1 is expected.");
        }

        if (options.MaxConcurrentImages < 1)
        {
            throw new InvalidRequestException(nameof(SarOptions.MaxConcurrentImages), "at least 1 is expected.");
        }

        _places = new SemaphoreSlim(options.MaxConcurrentImages);
        _reflection = options.MaxReflectionMetres;
        if (!(_reflection >= 0 && _reflection <= 1000))
        {
            throw new InvalidRequestException(nameof(SarOptions.MaxReflectionMetres), "a value from 0 to 1000 is expected.");
        }

        IBrightnessProfile profile = options.Brightness
            ?? throw new InvalidRequestException(nameof(SarOptions.Brightness), "a value is expected.");
        _brightness = new SurfaceBrightness(profile);
        _profile = profile.Name;
        _speckle = options.Speckle;
        _wavelength = options.WavelengthMetres;
        if (!(_wavelength > 0 && double.IsFinite(_wavelength)))
        {
            throw new InvalidRequestException(nameof(SarOptions.WavelengthMetres), "a number above 0 is expected.");
        }

        if (options.NoiseFloorDecibels is double decibels)
        {
            _noise = decibels is >= -100 and <= 0
                ? Math.Pow(10, decibels / 10)
                : throw new InvalidRequestException(nameof(SarOptions.NoiseFloorDecibels), "a value from -100 to 0 is expected.");
        }
    }

    /// <summary>
    /// Prepares the scenes of moving vehicles. They are small and many, so the way to a card would cost more than it saves,
    /// and an image needs a card's memory only once. Only tests replace it.
    /// </summary>
    internal IRayTracer VehicleTracer { get; init; } = new ProcessorRayTracer();

    // The variants differ in a parameter that is not optional, so no call can mean two of them.
#pragma warning disable RS0026

    /// <summary>Places an area on the ground and chooses its terrain.</summary>
    /// <param name="inputs">A point, a polygon or a slant range.</param>
    /// <param name="radar">The radar.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">An input is missing, or the area cannot be seen.</exception>
    /// <exception cref="DataUnavailableException">No terrain covers the area.</exception>
    public Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, PlatformState radar, CancellationToken ct = default) =>
        _resolver.ResolveAsync(inputs, radar, ct);

    /// <summary>Places an area seen from a known aircraft.</summary>
    /// <param name="inputs">A point, a polygon or a slant range.</param>
    /// <param name="platformId">Name of the aircraft.</param>
    /// <param name="time">Time of the image; null means now.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">The aircraft is not known, an input is missing, or the area cannot be seen.</exception>
    /// <exception cref="DataUnavailableException">No terrain covers the area.</exception>
    public Task<Resolved<SarArea>> ResolveAsync(
        SarInputs inputs, string platformId, DateTimeOffset? time = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(platformId);
        return _platforms is null
            ? throw new InvalidRequestException(nameof(platformId), "a source of aircraft is expected; there is none.")
            : _resolver.ResolveAsync(inputs, _platforms.GetState(platformId, time ?? _clock.GetUtcNow()), ct);
    }

    /// <summary>Places a further area of a series, so that its image matches the others.</summary>
    /// <param name="inputs">A point or a polygon.</param>
    /// <param name="series">The series of an area resolved before.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">The area does not fit the series.</exception>
    /// <exception cref="DataUnavailableException">The terrain of the series does not cover the area.</exception>
    public Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, SarSeries series, CancellationToken ct = default) =>
        _resolver.ResolveAsync(inputs, series, ct);

    /// <summary>Makes an image in memory.</summary>
    /// <exception cref="InvalidRequestException">The request cannot be met.</exception>
    /// <exception cref="RequestTooLargeException">The image is above a limit of the settings.</exception>
    /// <exception cref="DataUnavailableException">Data is missing.</exception>
    /// <exception cref="RayTracerException">The tracer failed, and the processor may not take over.</exception>
    public async Task<SarImage> RenderAsync(SarRequest request, CancellationToken ct = default)
    {
        var collector = new ImageCollector();
        await RenderAsync(request, collector, ct).ConfigureAwait(false);
        return collector.Image!;
    }

    /// <summary>
    /// Makes an image and hands it over row by row, so it is never in memory as a whole, unless it is turned against the
    /// flight path.
    /// </summary>
    /// <remarks>
    /// The image keeps its place among <see cref="SarOptions.MaxConcurrentImages"/> until the sink is done. So a sink must
    /// not wait for another image of the same <see cref="SarImager"/>.
    /// </remarks>
    /// <exception cref="InvalidRequestException">The request cannot be met.</exception>
    /// <exception cref="RequestTooLargeException">The image is above a limit of the settings.</exception>
    /// <exception cref="DataUnavailableException">Data is missing.</exception>
    /// <exception cref="RayTracerException">
    /// The tracer failed after the first row was handed over, or the processor may not take over.
    /// </exception>
    public async Task<ProductInfo> RenderAsync(SarRequest request, ISarImageSink sink, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sink);
        (ImagePlacement placement, ImagePlacement picture, double resolution) = Place(request);
        SarArea area = request.Area;
        SizeLimits limits = Limits(request, placement, sink is ImageCollector);

        // What can be refused without data is refused before it waits.
        limits.Check(0);
        if (_mostRays is not null)
        {
            limits.Check(0, rays: RaysOnLevelGround(picture));
        }

        PlatformState radar = area.Series.Geometry.Radar;
        Exposure exposure = Exposure.For(
            area.Series.Geometry, request.ExposureSeconds, _wavelength,
            Math.Max(1, resolution) * request.PixelSpacingMetres);
        Func<GeoBounds, Task<FoundVehicles>>? find = _targets is null
            ? null
            : bounds => FoundVehicles.FindAsync(_targets, bounds, radar, exposure, ct);
        await _places.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            LoadedScene loaded = await SceneLoader.LoadAsync(
                _scenes, picture, area, _reflection, picture.BorderMetres, find, ct).ConfigureAwait(false);
            FoundVehicles? around = find is not null && ShowsMoving(area.Series.Geometry)
                ? await AroundAsync(picture, loaded, area.Series.Geometry, exposure, find).ConfigureAwait(false)
                : null;

            // The rest is calculation, so it leaves the caller's thread.
            return await Task.Run(
                () => TraceAsync(request, placement, picture, resolution, limits, loaded, around, exposure, sink, ct),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _places.Release();
        }
    }

#pragma warning restore RS0026

    /// <summary>
    /// Says what an image is expected to need, without loading any data. It does not refuse an image that is above a
    /// limit but names a pixel spacing that fits.
    /// </summary>
    /// <exception cref="InvalidRequestException">The request cannot be met.</exception>
    /// <exception cref="RequestTooLargeException">A side has more pixels than can be counted.</exception>
    public SarEstimate Estimate(SarRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (ImagePlacement placement, ImagePlacement picture, _) = Place(request);
        SizeLimits limits = Limits(request, placement, collected: false);
        long rays = RaysOnLevelGround(picture);
        return new SarEstimate
        {
            Pixels = limits.Pixels,
            Rays = rays,
            MemoryBytes = limits.LeastBytes,
            InMemoryBytes = Limits(request, placement, collected: true).LeastBytes,
            FittingPixelSpacingMetres = limits.Within(rays) ? request.PixelSpacingMetres : limits.Fitting(0, rays),
        };
    }

    // The image, and what is traced for it: the image with the border that its filter needs.
    private (ImagePlacement Placement, ImagePlacement Picture, double Resolution) Place(SarRequest request)
    {
        SarArea area = request.Area ?? throw new InvalidRequestException(nameof(request.Area), "a value is expected.");
        ImagePlacement placement = ImagePlacement.Create(area, request.PixelSpacingMetres, request.Projection);
        double resolution = ResolutionPixels(request);
        if (request.ExposureSeconds is double seconds && !(seconds > 0 && double.IsFinite(seconds)))
        {
            throw new InvalidRequestException(nameof(request.ExposureSeconds), "a number above 0 is expected.");
        }

        return (placement, placement.Widened(ImageFinish.Border(resolution)), resolution);
    }

    private SizeLimits Limits(SarRequest request, ImagePlacement placement, bool collected) => new(
        placement, collected, request.ResolutionMetres, _speckle, request.Looks, Batch, _reflection,
        _mostPixels, _mostBytes, _mostRays ?? long.MaxValue);

    private long RaysOnLevelGround(ImagePlacement picture) => RayEstimate.OnLevelGround(
        picture.ToFrame(picture.Grid.ReferenceHeightMetres, picture.Grid.ReferenceHeightMetres, _reflection));

    private double ResolutionPixels(SarRequest request)
    {
        if (request.Looks is < 1 or > MostLooks)
        {
            throw new InvalidRequestException(nameof(request.Looks), $"a value from 1 to {MostLooks} is expected.");
        }

        if (request.ResolutionMetres is not double metres)
        {
            return ImageFinish.UsualResolution;
        }

        if (metres == 0 && !_speckle)
        {
            return 0;
        }

        // The quotient of two equal sizes in decimals can be a little off.
        double pixels = metres / request.PixelSpacingMetres;
        return pixels is >= 1 - 1e-9 and <= MostResolutionPixels + 1e-9
            ? Math.Clamp(pixels, 1, MostResolutionPixels)
            : throw new InvalidRequestException(nameof(request.ResolutionMetres), string.Create(
                CultureInfo.InvariantCulture,
                $"a value from {request.PixelSpacingMetres} to {MostResolutionPixels * request.PixelSpacingMetres} m is expected, that is 1 to {MostResolutionPixels} pixels."));
    }

    private static bool ShowsMoving(SarGeometry geometry) =>
        geometry.PathSpeedMetresPerSecond >= Exposure.SlowestMetresPerSecond;

    // All vehicles whose echo can appear in the image. The area can be hundreds of times as large as the image. If the source
    // cannot serve it, the image is made with the vehicles of its own scene.
    private async Task<FoundVehicles?> AroundAsync(
        ImagePlacement picture, LoadedScene loaded, SarGeometry geometry, Exposure exposure,
        Func<GeoBounds, Task<FoundVehicles>> find)
    {
        try
        {
            return await find(picture.Search(
                loaded.LowestMetres, loaded.HighestMetres, _reflection, picture.BorderMetres,
                MovingVehicles.GreatestSpeed, GroundMotion.GreatestClimbMetresPerSecond,
                geometry.PathSpeedMetresPerSecond!.Value, exposure.Seconds,
                MovingVehicles.GreatestDisplacement, MovingVehicles.GreatestHalfDiagonal)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is DataUnavailableException or RequestTooLargeException)
        {
            return null;
        }
    }

    // The picture is what is traced: the image with the border that its filter needs.
    private async Task<ProductInfo> TraceAsync(
        SarRequest request, ImagePlacement placement, ImagePlacement picture, double resolution, SizeLimits limits,
        LoadedScene loaded, FoundVehicles? around, Exposure exposure, ISarImageSink sink, CancellationToken ct)
    {
        (Scene scene, FoundVehicles? vehicles) = (loaded.Scene, loaded.Vehicles);
        SarArea area = request.Area;
        SarGeometry geometry = area.Series.Geometry;
        SceneMesh mesh = SceneMesh.Create(
            scene, request.PixelSpacingMetres, ct, WaitingVehicles.On(scene, vehicles?.Waiting ?? []));

        // For another tracer this is only an estimate; its real size is checked as well.
        limits.Check(mesh.SizeBytes, ProcessorRayScene.GreatestBytes(mesh.Geometry));
        ImageFrame frame = picture.ToFrame(
            mesh.LowestMetres, mesh.HighestMetres, _reflection, aimed => LineTops.Of(mesh, aimed, ct), ct);

        (long expected, long coarser) = RayEstimate.On(mesh.Geometry.Terrain!, frame, ct);
        long prepares = ProcessorRayScene.GreatestBytes(mesh.Geometry);
        limits.Check(mesh.SizeBytes, prepares, expected, coarser);
        double? collected = vehicles is not null && ShowsMoving(geometry) ? exposure.Seconds : null;

        // The threads get what the vehicles do not need. The other way round the image would depend on their number.
        MovingVehicles? moving = null;
        OutsideVehicles? outside = null;
        VehicleShadows? shadows = null;
        long more = 0;
        if (collected is not null && !(around ?? vehicles!).Moving.IsEmpty)
        {
            long share = (long)(MovingShare * limits.Left(mesh.SizeBytes + prepares));
            moving = MovingVehicles.Choose(scene, mesh, frame, geometry, exposure, [], MovingVehicles.Most, share, ct);
            ILookup<bool, Target> inside = (around ?? vehicles!).Moving.ToLookup(
                vehicle => Holds(picture, loaded, moving.PlacesOf(vehicle)));
            moving = MovingVehicles.Choose(
                scene, mesh, frame, geometry, exposure, inside[true], MovingVehicles.Most, share, ct);

            long own = moving.Rays;

            // Nothing else is in memory yet, so the small scenes may take as much again as the echoes.
            outside = await OutsideVehicles.DrawAsync(
                new OutsideView
                {
                    Source = _scenes, Tracer = VehicleTracer, Brightness = _brightness, Picture = picture, Frame = frame,
                    Series = area.Series, Exposure = exposure, Terrain = scene.Report.Terrain,
                    Most = MovingVehicles.Most - moving.Count, MostBytes = share - moving.SizeBytes,
                    MostSceneBytes = share / OutsideVehicles.AtOnce,
                    CheckRays = rays => limits.Check(mesh.SizeBytes, prepares, expected + own + rays, coarser + own + rays),
                },
                around ?? vehicles!, inside[false], moving, ct).ConfigureAwait(false);

            // They get the memory that all echoes leave, so they never cost a vehicle its echo.
            moving.KeepOthers(share - outside.SizeBytes);

            // A vehicle whose echo is not in the image can still throw its shadow into it. For that it must stand in the
            // loaded scene, which reaches towards the radar as far as anything can hide the image.
            shadows = VehicleShadows.Create(
                frame, exposure.Steps, (around ?? vehicles!).Moving.Select(moving.BoxesOf), MovingVehicles.Most,
                share - moving.SizeBytes - outside.SizeBytes, ct);
            more = moving.Rays + outside.Rays;
            limits.Check(mesh.SizeBytes, prepares, expected + more, coarser + more);
        }

        // The estimate counts a ray once. How many layers it really passes is not known before it is traced, so only the
        // usual limit allows for them, and no image is refused because of them. A ray to a vehicle has no layers.
        double usual = RaysPerEstimated * ((expected * RayEstimate.MostLayers(frame, mesh.HighestMetres)) + more);
        var notices = new List<Notice>(scene.Report.Notices);
        notices.AddRange(((around ?? vehicles)?.Notices ?? []).Except(notices));
        notices.AddRange((outside?.Notices ?? []).ExceptBy(notices.Select(known => known.Code), notice => notice.Code));
        if (MovingNotDrawn(request, vehicles, collected) is Notice missing)
        {
            notices.Add(missing);
        }

        if (collected is not null && around is null)
        {
            notices.Add(new Notice(
                "sar.outside-vehicles-missing",
                "Moving vehicles from outside the area are missing: their source has no data or took too long, or the area is too large for it. A new attempt may help."));
        }

        if ((moving?.LeftOut ?? 0) + (outside?.LeftOut ?? 0) is int missed and > 0)
        {
            notices.Add(new Notice("sar.vehicles-left-out", string.Create(
                CultureInfo.InvariantCulture,
                $"{missed} moving vehicles are missing or too faint: there are more than {MovingVehicles.Most}, or more than {OutsideVehicles.Most} outside the area; or too little memory is left, their surroundings have no data, or they are too fast for this aircraft, at least for a part of the exposure.")));
        }

        if (moving?.MissesClimb == true || outside?.MissesClimb == true)
        {
            notices.Add(new Notice(
                "sar.climb-unknown",
                "The echoes of vehicles on slopes are misplaced: the ground heights come from a surface model, which gives no usable slopes."));
        }

        if (shadows?.LeftOut is int unshaded and > 0)
        {
            notices.Add(new Notice("sar.shadows-left-out", string.Create(
                CultureInfo.InvariantCulture,
                $"The shadows of {unshaded} moving vehicles are missing: there are more than {MovingVehicles.Most}, or too little memory is left.")));
        }

        if ((moving?.Count ?? 0) + (outside?.Count ?? 0) + (shadows?.Count ?? 0) > 0 && exposure.IsShortened)
        {
            notices.Add(new Notice("sar.exposure-shortened", string.Create(
                CultureInfo.InvariantCulture,
                $"Moving vehicles are drawn with an exposure of {exposure.Seconds} s instead of a longer one, so they are smeared too little.")));
        }

        if (VirtualPath(geometry, scene.Frame) is Notice notice)
        {
            notices.Add(notice);
        }

        if (frame.CutsTops)
        {
            notices.Add(new Notice(
                "sar.high-top",
                "Something nearly as high as the radar may be cut off at the far edge."));
        }

        CreditSet credits = vehicles is null
            ? scene.Credits
            : scene.Credits.Union((around ?? vehicles).Credits).Union(outside?.Credits ?? CreditSet.None);
        IReadOnlyList<SeedUse> seeds = vehicles is null
            ? scene.Report.Seeds
            : [.. scene.Report.Seeds.Union(_targets!.Seeds).Union(outside?.Seeds ?? [])];
        Action<int, Memory<byte>>? beyond = area.Polygon is GeoQuad polygon
            ? (row, mask) => placement.MarkOutside(polygon, row, mask.Span, (byte)SarPixelState.Outside)
            : null;
        PhiloxKey? key = _speckle
            ? RandomKeys.ForMeasurement(request.MeasurementSeed, Speckle, geometry.Radar.Position, geometry.Radar.Time)
            : null;
        SinkDelivery? delivery = null;
        try
        {
            return await MakeAsync(_tracer).ConfigureAwait(false);
        }
        catch (RayTracerException failure) when (_fallsBack && (sink is ImageCollector || delivery?.HasBegun != true))
        {
            // An application's sink cannot take back rows, and one image must not mix two tracers. Rows in memory of the
            // library's own are simply written again.
            ct.ThrowIfCancellationRequested();
            notices.Add(new Notice(
                "sar.tracer-fallback", $"The processor made the image, because {_tracer.Name} failed: {failure.Message}"));
            return await MakeAsync(new ProcessorRayTracer()).ConfigureAwait(false);
        }

        // Makes the whole image with one tracer. All that counts or adds up is made here, or cleared where it is used, so
        // that nothing of an image that failed gets into the next one.
        async Task<ProductInfo> MakeAsync(IRayTracer tracer)
        {
            // The sink and the caller share this list, so neither may change it.
            IReadOnlyList<Notice> known = [.. notices];
            var info = new ProductInfo
            {
                Time = geometry.Radar.Time,
                Seeds = _speckle ? [.. seeds, new SeedUse(Speckle, request.MeasurementSeed)] : seeds,
                LibraryVersion = Version,
                Radar = geometry.Radar,
                VerticalDatum = scene.Terrain.Datum.Name,
                BuildingHeights = scene.Report.BuildingHeights,
                Credits = credits,
                Profiles = [.. area.Series.Scene.Profiles, _profile, tracer.Name],
                Notices = known,
            };
            var header = new SarImageHeader
            {
                Placement = placement.Describe(area), Grid = placement.Grid, Credits = credits, Notices = known,
                ExposureSeconds = collected, Tracer = tracer.Name,
            };
            ImageFinish? finish = _speckle || resolution > 0 || _noise > 0
                ? new ImageFinish(placement.Grid, resolution, _noise, key, request.Looks)
                : null;
            var budget = new RayBudget(_mostRays ?? (long)Math.Ceiling(usual), frame.Rows, outside?.Rays ?? 0);

            // Filled when the number of threads is known. A turned picture is filtered after the tracing has ended.
            using var cores = new SemaphoreSlim(0);
            finish?.Share(cores);
            delivery = new SinkDelivery(sink, header, beyond, finish);
            return placement.IsTurned
                ? await delivery.RunWholeAsync(stop => TurnAsync(tracer, budget, cores, stop), () => info, ct).ConfigureAwait(false)
                : await delivery.RunAsync(
                    (deliver, stop) => RenderAsync(tracer, budget, cores, deliver, stop), () => info, ct).ConfigureAwait(false);
        }

        // The ray scene is released here, before the sink hears that the image is complete. If the image has failed
        // already, that is what the caller needs to know, not that the release failed as well.
        async Task RenderAsync(
            IRayTracer tracer, RayBudget budget, SemaphoreSlim cores, BlockRenderer.Deliver deliver, CancellationToken stop)
        {
            IRayScene prepared = await tracer.PrepareAsync(mesh.Geometry, stop).ConfigureAwait(false);
            try
            {
                long size = mesh.SizeBytes + prepared.SizeBytes;
                limits.Check(size);
                if (moving is not null)
                {
                    // Only a tracer that keeps more than the processor's can fail here.
                    size += moving.SizeBytes + outside!.SizeBytes + (shadows?.SizeBytes ?? 0);
                    limits.Check(size);
                }

                (int threads, long left) = limits.Share(size, _threads);
                cores.Release(threads);
                if (moving is not null)
                {
                    await moving.TraceAsync(VehicleTracer, prepared, _brightness, budget, threads, stop).ConfigureAwait(false);
                }

                var renderer = new BlockRenderer(
                    () => new LineTracer(mesh, prepared, frame, _brightness, Batch, budget: budget, shadows: shadows),
                    threads, reach: frame.BorderRows, mostDistantBytes: left, cores: cores);
                await renderer.RenderAsync(
                    frame.Rows, frame.Columns,
                    async (sums, first, rows, token) =>
                    {
                        moving?.AddTo(sums, first, rows);
                        outside?.AddTo(sums, first, rows);
                        await deliver(sums, first, rows, token).ConfigureAwait(false);
                        budget.Finish(rows);
                    },
                    stop).ConfigureAwait(false);
            }
            catch (Exception)
            {
                try
                {
                    await prepared.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The first failure counts.
                }

                throw;
            }

            await prepared.DisposeAsync().ConfigureAwait(false);
        }

        // A finished row of a turned picture needs nearly all lines, so the picture is made as a whole.
        async Task<TurnedImage> TurnAsync(
            IRayTracer tracer, RayBudget budget, SemaphoreSlim cores, CancellationToken stop)
        {
            var image = new TurnedImage(picture.Grid, frame);
            await RenderAsync(
                tracer, budget, cores,
                (sums, first, rows, _) =>
                {
                    image.Take(sums, first, rows);
                    return default;
                },
                stop).ConfigureAwait(false);
            image.Complete();
            (sink as ImageCollector)?.Reuse(image.Arrays);
            return image;
        }
    }

    // Whether the loaded scene holds a place and everything that can hide it from the radar.
    private static bool Holds(ImagePlacement picture, LoadedScene loaded, GroundPart place) => picture
        .Corners(picture.WithFront(place, loaded.LowestMetres, loaded.HighestMetres)).Corners.All(loaded.Area.Contains);

    // Whoever gives no source of vehicles misses nothing, unless the request has an exposure for them.
    private static Notice? MovingNotDrawn(SarRequest request, FoundVehicles? vehicles, double? exposureSeconds)
    {
        string? reason = vehicles is null ? (request.ExposureSeconds is null ? null : "there is no source of vehicles")
            : exposureSeconds is null ? "the aircraft is too slow, or its speed is not known"
            : null;
        return reason is null ? null : new Notice("sar.moving-not-drawn", $"Moving vehicles are missing: {reason}.");
    }

    // The image is made from a path at right angles to the view, whatever the real course is.
    private static Notice? VirtualPath(SarGeometry geometry, LocalFrame atAnchor)
    {
        if (geometry.Radar.Velocity is not Velocity v || geometry.Radar.GroundSpeedMetresPerSecond is not > 0.1)
        {
            return null;
        }

        // Counted from north at the anchor, like the path.
        GeoPosition position = geometry.Radar.Position;
        LocalVector local = atAnchor.ToLocalDirection(
            new GeoPoint(position.LatitudeDegrees, position.LongitudeDegrees),
            new LocalVector(v.EastMetresPerSecond, v.NorthMetresPerSecond, 0));
        double course = Math.Atan2(local.East, local.North) * 180 / Math.PI;
        double angle = Math.Abs(Math.IEEERemainder(course - geometry.PathDirectionDegrees, 360));
        return angle <= 5 ? null : new Notice("sar.virtual-path", string.Create(
            CultureInfo.InvariantCulture, $"Drawn as if the aircraft flew {angle:0} degrees off its real course."));
    }
}
