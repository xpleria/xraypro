using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>What the vehicles from outside the loaded scene have in common.</summary>
internal sealed record OutsideView
{
    /// <summary>Gives the small scenes.</summary>
    public required ISceneSource Source { get; init; }

    /// <summary>Prepares the small scenes and the vehicles.</summary>
    public required IRayTracer Tracer { get; init; }

    /// <summary>How bright surfaces are.</summary>
    public required SurfaceBrightness Brightness { get; init; }

    /// <summary>The picture that is traced.</summary>
    public required ImagePlacement Picture { get; init; }

    /// <summary>The same picture in the radar's own grid.</summary>
    public required ImageFrame Frame { get; init; }

    /// <summary>The series of the image.</summary>
    public required SarSeries Series { get; init; }

    /// <summary>The exposure.</summary>
    public required Exposure Exposure { get; init; }

    /// <summary>The terrain on which the scene of the image stands. The small scenes must stand on it as well.</summary>
    public required TerrainOrigin Terrain { get; init; }

    /// <summary>Greatest number of vehicles.</summary>
    public required int Most { get; init; }

    /// <summary>Memory for their echoes. Like the next one, it must not depend on the number of threads.</summary>
    public required long MostBytes { get; init; }

    /// <summary>Memory for one small scene, prepared for the rays.</summary>
    public required long MostSceneBytes { get; init; }

    /// <summary>Refuses the image if it needs too many rays together with these.</summary>
    public required Action<long> CheckRays { get; init; }
}

/// <summary>
/// The echoes of moving vehicles that are not in the loaded scene, or stand so close to its edge that what hides them may be
/// missing. Each one is traced against a small scene of its own, which is given up again before the image is traced.
/// </summary>
internal sealed class OutsideVehicles
{
    /// <summary>Most small scenes of one image (start value).</summary>
    public const int Most = 50;

    /// <summary>Small scenes in memory at the same time (start value), whatever the number of threads.</summary>
    public const int AtOnce = 2;

    // No ground on Earth lies outside these heights.
    private const double LowestGround = -500;
    private const double HighestGround = 9000;

    private readonly OutsideView _view;
    private readonly FoundVehicles _found;
    private readonly List<EchoRuns> _echoes = [];

    private OutsideVehicles(OutsideView view, FoundVehicles found) => (_view, _found) = (view, found);

    /// <summary>
    /// Number of vehicles whose echo may touch the image but that are left out, and of those drawn without a part of their
    /// steps.
    /// </summary>
    public int LeftOut { get; private set; }

    /// <summary>Whether one that is drawn would climb or descend if the terrain could tell slopes.</summary>
    public bool MissesClimb { get; private set; }

    /// <summary>Number of vehicles that are drawn.</summary>
    public int Count => _echoes.Count;

    /// <summary>Memory of their echoes.</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Rays that they needed at most.</summary>
    public long Rays { get; private set; }

    /// <summary>Credits of the small scenes that were used.</summary>
    public CreditSet Credits { get; private set; } = CreditSet.None;

    /// <summary>Their notices, one for each code.</summary>
    public List<Notice> Notices { get; } = [];

    /// <summary>Their seeds.</summary>
    public HashSet<SeedUse> Seeds { get; } = [];

    /// <summary>Chooses the vehicles in the order given, loads their scenes and traces them.</summary>
    /// <param name="view">What they have in common.</param>
    /// <param name="found">All vehicles around the image. Waiting ones can hide a moving one.</param>
    /// <param name="outside">The moving ones that the loaded scene does not hold.</param>
    /// <param name="expected">Tells where a vehicle and its echo are.</param>
    /// <param name="ct">Cancels the work.</param>
    public static async Task<OutsideVehicles> DrawAsync(
        OutsideView view, FoundVehicles found, IEnumerable<Target> outside, MovingVehicles expected, CancellationToken ct)
    {
        var drawn = new OutsideVehicles(view, found);
        view.CheckRays(0);
        List<Place> places = await drawn.ChooseAsync(outside, expected, ct).ConfigureAwait(false);
        foreach (Place[] some in places.Chunk(AtOnce))
        {
            SmallScene?[] scenes = await Task.WhenAll(some.Select(place => Task.Run(() => drawn.LoadAsync(place, ct), ct)))
                .ConfigureAwait(false);

            // One after another, so that the same ones fit every time.
            var chosen = new List<(SmallScene Scene, MovingVehicles Vehicle)>(AtOnce);
            for (int i = 0; i < some.Length; i++)
            {
                if (drawn.Take(some[i], scenes[i], ct) is MovingVehicles vehicle)
                {
                    chosen.Add((scenes[i]!, vehicle));
                }
            }

            view.CheckRays(drawn.Rays);
            bool[] traced = await Task.WhenAll(
                chosen.Select(one => Task.Run(() => drawn.TraceAsync(one.Scene, one.Vehicle, ct), ct))).ConfigureAwait(false);
            for (int i = 0; i < traced.Length; i++)
            {
                drawn.Keep(chosen[i].Scene, chosen[i].Vehicle, traced[i]);
            }
        }

        return drawn;
    }

    /// <summary>Adds the echoes in some rows to those of the image.</summary>
    public void AddTo(RowSums sums, int firstRow, int rows)
    {
        foreach (EchoRuns echoes in _echoes)
        {
            echoes.AddTo(sums, firstRow, rows);
        }
    }

    // Most vehicles of the search area have no echo in the image. The place along the path tells that nearly always, without
    // any data; the others need the heights of their ground.
    private async Task<List<Place>> ChooseAsync(IEnumerable<Target> outside, MovingVehicles expected, CancellationToken ct)
    {
        var places = new List<Place>();
        foreach (Target vehicle in outside)
        {
            ct.ThrowIfCancellationRequested();
            if (expected.Expect(vehicle, LowestGround, HighestGround) is (false, false))
            {
                continue;
            }

            GroundPart part = expected.PlacesOf(vehicle);
            SceneRequest request = SceneLoader.Request(
                _view.Series, _view.Picture.Grid.PixelSpacingMetres, SceneFootprint.FromQuad(_view.Picture.Corners(part)),
                _view.Terrain);
            HeightExtent heights;
            try
            {
                heights = await SceneLoader.HeightsAsync(_view.Source, request, _view.Picture.Bounds(part), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception e) when (e is DataUnavailableException or RequestTooLargeException)
            {
                LeftOut++;
                continue;
            }

            (bool canAppear, bool isBeyondBeam) =
                expected.Expect(vehicle, heights.LowestGroundMetres, heights.HighestGroundMetres);
            if (canAppear ? places.Count == Math.Min(Most, _view.Most) : isBeyondBeam)
            {
                LeftOut++;
            }
            else if (canAppear)
            {
                places.Add(new Place(vehicle, part, request, heights.LowestGroundMetres));
            }
        }

        return places;
    }

    // Null if there are no data, or if they take too much memory.
    private async Task<SmallScene?> LoadAsync(Place place, CancellationToken ct)
    {
        ImagePlacement picture = _view.Picture;
        (double height, double top) = _found.Reach();
        try
        {
            (GeoBounds area, _, _) = await SceneLoader.ShrinkAsync(
                _view.Source, place.Request, (low, high) => picture.Bounds(picture.WithFront(place.Part, low, high)),
                place.LowestMetres, _view.Frame.RadarHeightMetres + 1, Math.Max(WaitingVehicles.RoomMetres, height), top, ct)
                .ConfigureAwait(false);
            Scene scene = await SceneLoader.SceneAsync(_view.Source, place.Request, area, ct).ConfigureAwait(false);
            SceneMesh mesh = SceneMesh.Create(
                scene, picture.Grid.PixelSpacingMetres, ct, WaitingVehicles.On(scene, _found.Waiting));
            return mesh.SizeBytes + ProcessorRayScene.GreatestBytes(mesh.Geometry) <= _view.MostSceneBytes
                ? new SmallScene(scene, mesh)
                : null;
        }
        catch (Exception e) when (e is DataUnavailableException or RequestTooLargeException)
        {
            return null;
        }
    }

    // With the real ground it turns out whether the echo touches the image, and what it needs.
    private MovingVehicles? Take(Place place, SmallScene? small, CancellationToken ct)
    {
        if (small is null)
        {
            LeftOut++;
            return null;
        }

        MovingVehicles vehicle = MovingVehicles.Choose(
            small.Scene, small.Mesh, _view.Frame, _view.Series.Geometry, _view.Exposure, [place.Vehicle], 1,
            _view.MostBytes - SizeBytes, ct);
        if (vehicle.Count == 0)
        {
            LeftOut += vehicle.LeftOut;
            return null;
        }

        SizeBytes += vehicle.SizeBytes;
        Rays += vehicle.Rays;
        return vehicle;
    }

    // One that was not traced gives back what was set aside for it.
    private void Keep(SmallScene small, MovingVehicles vehicle, bool isTraced)
    {
        if (!isTraced)
        {
            LeftOut++;
            SizeBytes -= vehicle.SizeBytes;
            Rays -= vehicle.Rays;
            return;
        }

        LeftOut += vehicle.LeftOut;
        MissesClimb |= vehicle.MissesClimb;
        _echoes.AddRange(vehicle.Echoes);
        Credits = Credits.Union(small.Scene.Credits);
        Notices.AddRange(small.Scene.Report.Notices.Where(notice => Notices.TrueForAll(known => known.Code != notice.Code)));
        Seeds.UnionWith(small.Scene.Report.Seeds);
    }

    // False if the prepared scene takes too much memory. Only a tracer that keeps more than the processor's can do that.
    private async Task<bool> TraceAsync(SmallScene small, MovingVehicles vehicle, CancellationToken ct)
    {
        IRayScene prepared = await _view.Tracer.PrepareAsync(small.Mesh.Geometry, ct).ConfigureAwait(false);
        await using (prepared.ConfigureAwait(false))
        {
            if (small.Mesh.SizeBytes + prepared.SizeBytes > _view.MostSceneBytes)
            {
                return false;
            }

            await vehicle.TraceAsync(
                _view.Tracer, prepared, _view.Brightness, new RayBudget(vehicle.Rays, 1), 1, ct).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>A vehicle that needs a small scene, with its places during the exposure.</summary>
    private sealed record Place(Target Vehicle, GroundPart Part, SceneRequest Request, double LowestMetres);

    private sealed record SmallScene(Scene Scene, SceneMesh Mesh);
}
