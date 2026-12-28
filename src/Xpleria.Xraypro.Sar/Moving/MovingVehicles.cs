using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>
/// The moving vehicles of an image and their echoes. In each step of the exposure a vehicle is traced where it truly is in
/// the middle of the step, and what the scene hides is left out. Its echoes land between the places that belong to the
/// start and the end of the step, see <see cref="EchoPlace"/>.
/// </summary>
internal sealed class MovingVehicles
{
    /// <summary>Most vehicles of one image (start value).</summary>
    public const int Most = 1000;

    /// <summary>Greatest speed over ground for which vehicles around the image are searched (start value).</summary>
    public const double GreatestSpeed = 36;

    /// <summary>
    /// An echo displaced by more than this share of the vehicle's distance from the path lies far outside any real beam
    /// (start value). It is judged at every moment of the exposure.
    /// </summary>
    public const double GreatestDisplacement = 0.5;

    // Metres on every side when it is asked whether a vehicle can appear. Its corners and the ends of its heights hold it
    // but for less than that.
    private const double Spare = 1;

    /// <summary>
    /// Greatest distance from the middle of a vehicle to a corner for which the search area has room (start value). For a
    /// lorry of 16.5 m it is 8.4 m.
    /// </summary>
    public const double GreatestHalfDiagonal = 10;

    // Rays across a vehicle in each direction, if the pixels are too large to need as many (start value).
    private const int FewestRays = 16;

    // Rays start at whole layers above the reference height, so that the highest place of a scene does not change their
    // rounding, and at least this far above that place.
    private const double LayerHeight = 500;
    private const double Room = 1;

    // Rays reach this far below the lowest ground at a vehicle, so that rounding cuts nothing off (start value).
    private const double Buried = 0.05;

    // Below this cosine of its angle from straight down, a ray needs no closer neighbours; about one degree.
    private const double LeastCosine = 0.02;

    // What a vehicle needs beside its states and its echoes: its shape with a search structure (estimated).
    private const int ShapeBytes = 4000;
    private const int MomentBytes = 128;

    private const int Batch = 4096;

    private readonly LocalFrame _scene;
    private readonly TerrainGrid _ground;
    private readonly TerrainResult _terrain;
    private readonly ImageFrame _frame;
    private readonly Vector3 _across;
    private readonly Vector3 _along;
    private readonly double _highest;
    private readonly double _flight;
    private readonly double _speed;
    private readonly Exposure _exposure;
    private readonly List<Track> _tracks = [];

    // Vehicles without an echo in the image. They can still stand in front of one that has.
    private readonly List<Track> _others = [];

    private MovingVehicles(Scene scene, SceneMesh mesh, ImageFrame frame, SarGeometry geometry, Exposure exposure)
    {
        _scene = scene.Frame;
        _ground = scene.Terrain;
        _terrain = new TerrainResult(scene.Frame, scene.Terrain, scene.Report.Terrain, scene.Credits, []);
        _frame = frame;
        (double sine, double cosine) = Trigonometry.SinCos(frame.LookDirectionDegrees * Math.PI / 180);
        _across = new Vector3((float)sine, (float)cosine, 0);
        _along = new Vector3((float)cosine, (float)-sine, 0);
        _highest = mesh.HighestMetres;

        // The path runs along the image lines' axis, in one direction or the other.
        _flight = Math.Cos((geometry.PathDirectionDegrees - frame.LookDirectionDegrees - 90) * Math.PI / 180) > 0 ? 1 : -1;
        _speed = geometry.PathSpeedMetresPerSecond!.Value;
        _exposure = exposure;
    }

    /// <summary>Number of vehicles that are drawn.</summary>
    public int Count => _tracks.Count;

    /// <summary>
    /// Number of vehicles that would appear in the image but are left out, and of those drawn without a part of their steps.
    /// </summary>
    public int LeftOut { get; private set; }

    /// <summary>Memory of those that are drawn.</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Rays that they need at most.</summary>
    public long Rays { get; private set; }

    /// <summary>Whether one of those that are drawn would climb or descend if the terrain could tell slopes.</summary>
    public bool MissesClimb { get; private set; }

    /// <summary>The echoes of those that are drawn.</summary>
    public IEnumerable<EchoRuns> Echoes => _tracks.Select(track => track.Echoes!);

    /// <summary>
    /// Chooses the vehicles whose echoes can land in the image, in the order given. One that no longer fits is left out,
    /// and the next one is tried.
    /// </summary>
    /// <param name="scene">The scene.</param>
    /// <param name="mesh">The same scene as surfaces.</param>
    /// <param name="frame">Where the image lies.</param>
    /// <param name="geometry">The path, with a known speed.</param>
    /// <param name="exposure">The exposure.</param>
    /// <param name="vehicles">Vehicles with a state for each moment.</param>
    /// <param name="most">Greatest number of them.</param>
    /// <param name="mostBytes">Memory for them. It must not depend on the number of threads, or the image would.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">A vehicle has no usable place.</exception>
    public static MovingVehicles Choose(
        Scene scene, SceneMesh mesh, ImageFrame frame, SarGeometry geometry, Exposure exposure,
        IEnumerable<Target> vehicles, int most, long mostBytes, CancellationToken ct)
    {
        var chosen = new MovingVehicles(scene, mesh, frame, geometry, exposure);
        foreach (Target vehicle in vehicles)
        {
            ct.ThrowIfCancellationRequested();
            chosen.Take(vehicle, most, mostBytes);
        }

        return chosen;
    }

    /// <summary>
    /// Keeps as many of the vehicles without an echo as fit. They only hide those with one, so they come after all echoes.
    /// </summary>
    /// <param name="mostBytes">Memory for them and for the vehicles that are drawn.</param>
    public void KeepOthers(long mostBytes)
    {
        long each = ShapeBytes + ((long)MomentBytes * _exposure.Moments);
        long room = _tracks.Count == 0 ? 0 : Math.Clamp((mostBytes - SizeBytes) / each, 0, Most);
        if (_others.Count > room)
        {
            _others.RemoveRange((int)room, _others.Count - (int)room);
        }

        SizeBytes += each * _others.Count;
    }

    /// <summary>A vehicle in each step in which it stands on the ground of the scene, whether its echo is drawn or not.</summary>
    public IReadOnlyList<VehicleBox> BoxesOf(Target vehicle)
    {
        Track track = OnGround(vehicle);
        var boxes = new List<VehicleBox>(_exposure.Steps);
        for (int step = 0; step < _exposure.Steps; step++)
        {
            if (TryAdd(new MeshBuilder(), track, step, out LocalPoint foot, out (double East, double North) ahead) is Vector3[] corners)
            {
                (double length, double width) = (track.Size.LengthMetres / 2, track.Size.WidthMetres / 2);
                (double across, double along) = (Across(ahead.East, ahead.North), Along(ahead.East, ahead.North));
                (double low, double top) = (double.PositiveInfinity, double.NegativeInfinity);
                foreach (Vector3 corner in corners)
                {
                    (low, top) = (Math.Min(low, corner.Z), Math.Max(top, corner.Z));
                }

                boxes.Add(new VehicleBox(
                    step, (Across(foot.EastMetres, foot.NorthMetres), Along(foot.EastMetres, foot.NorthMetres)),
                    (length * across, length * along), (-width * along, width * across), low, top));
            }
        }

        return boxes;
    }

    /// <summary>
    /// Where a vehicle is during the exposure, whatever its height, with room for its size in any direction and for the
    /// ground from which its climb is taken. A scene that holds all of it shows the vehicle like any other that does.
    /// </summary>
    public GroundPart PlacesOf(Target vehicle)
    {
        Track track = TrackOf(_scene, vehicle, _ => 0, state => state.Velocity);
        double around = HalfDiagonal(track.Size) + GroundMotion.ReachMetres;
        double[] across = [.. track.Moments.Select(moment => Across(moment.Foot.EastMetres, moment.Foot.NorthMetres))];
        double[] along = [.. track.Moments.Select(moment => Along(moment.Foot.EastMetres, moment.Foot.NorthMetres))];
        return new GroundPart(across.Min() - around, across.Max() + around, along.Min() - around, along.Max() + around);
    }

    /// <summary>
    /// Whether the echo of a vehicle can touch the image, before its ground and so its climb are known. It says yes too
    /// often rather than too rarely.
    /// </summary>
    /// <param name="vehicle">The vehicle.</param>
    /// <param name="lowest">Lowest ground that is possible there, above mean sea level.</param>
    /// <param name="highest">Highest ground.</param>
    /// <returns>Whether it can, and whether it could in a step in which it is displaced too far to be drawn.</returns>
    public (bool CanAppear, bool IsBeyondBeam) Expect(Target vehicle, double lowest, double highest)
    {
        const double Climb = GroundMotion.GreatestClimbMetresPerSecond;
        (Track track, Track rising) = (With(-Climb, lowest), With(Climb, lowest));

        // Above the radar no ground is possible that it could see. Because the Earth curves, ground far from the origin of
        // the frame can have a greater height above sea level than the radar and still lie below it.
        double away = track.Moments.Max(moment =>
            (moment.Foot.EastMetres * moment.Foot.EastMetres) + (moment.Foot.NorthMetres * moment.Foot.NorthMetres));
        double visible = _frame.RadarHeightMetres + (away / (2 * _frame.EarthRadiusMetres)) + Spare;
        double top = Math.Max(lowest, Math.Min(highest, visible)) - lowest;

        // How far the echo of a climbing vehicle is displaced depends on its height too.
        Track[] ends = [track, rising, With(-Climb, lowest + top), With(Climb, lowest + top)];
        double around = HalfDiagonal(track.Size) + Spare;
        var extent = new EchoExtent(_frame.Rows, _frame.Columns);
        var beyond = new EchoExtent(_frame.Rows, _frame.Columns);
        var corners = new Vector3[8];
        for (int step = 0; step < _exposure.Steps; step++)
        {
            // On the curved Earth the highest ground is not exactly above the lowest one. The upright box holds both.
            (LocalPoint foot, LocalPoint upper) = (Middle(track, step), Middle(ends[2], step));
            for (int i = 0; i < corners.Length; i++)
            {
                corners[i] = new Vector3(
                    (float)((i & 1) == 0
                        ? Math.Min(foot.EastMetres, upper.EastMetres) - around : Math.Max(foot.EastMetres, upper.EastMetres) + around),
                    (float)((i & 2) == 0
                        ? Math.Min(foot.NorthMetres, upper.NorthMetres) - around : Math.Max(foot.NorthMetres, upper.NorthMetres) + around),
                    (float)((i & 4) == 0 ? foot.UpMetres : upper.UpMetres + track.Size.HeightMetres));
            }

            // The radar looks to one side only. A place on the other side has the same distance, but no ray goes there.
            if (Across(foot.EastMetres, foot.NorthMetres) > _frame.RadarAcrossMetres)
            {
                Include(Track.CanBeDrawn(ends, step) ? extent : beyond, track, step, foot, corners, rising);
            }
        }

        return (!extent.IsEmpty, !beyond.IsEmpty);

        // The same vehicle on this ground, with this climb wherever the terrain will give one.
        Track With(double climb, double ground) => TrackOf(
            _scene, vehicle, state => vehicle.StandsOnGround ? ground : state.Position.HeightMetres,
            state => GroundMotion.KnowsSlopes(_terrain) && GroundMotion.ClimbsWithTerrain(vehicle, state)
                ? state.Velocity with { UpMetresPerSecond = climb } : state.Velocity);
    }

    /// <summary>
    /// Traces the vehicles. Each one is worked on by one thread at a time. Echoes of a call before, which may have failed,
    /// are forgotten.
    /// </summary>
    /// <param name="tracer">Prepares the vehicles of a step.</param>
    /// <param name="scene">The static scene.</param>
    /// <param name="brightness">How bright surfaces are.</param>
    /// <param name="budget">Rays of the image.</param>
    /// <param name="threads">Vehicles worked on at the same time.</param>
    /// <param name="ct">Cancels the work.</param>
    public async Task TraceAsync(
        IRayTracer tracer, IRayScene scene, SurfaceBrightness brightness, RayBudget budget, int threads, CancellationToken ct)
    {
        foreach (Track track in _tracks)
        {
            track.Echoes!.Clear();
        }

        var unused = new ConcurrentBag<Buffers>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct };
        for (int step = 0; step < _exposure.Steps && _tracks.Count > 0; step++)
        {
            var builder = new MeshBuilder();
            var shapes = new List<Shape>(_tracks.Count);
            foreach (Track track in _tracks)
            {
                int first = builder.Vertices.Length;

                // Without an echo in this step it still hides what is behind it.
                if (TryAdd(builder, track, step, out LocalPoint foot, out _) is Vector3[] corners && track.IsDrawn(step)
                    && WindowOf(corners) is Window window)
                {
                    shapes.Add(new Shape(track, foot, first / 3, builder.Vertices.Length / 3, window));
                }
            }

            if (shapes.Count == 0)
            {
                continue;
            }

            foreach (Track other in _others)
            {
                TryAdd(builder, other, step, out _, out _);
            }

            IRayScene vehicles = await tracer.PrepareAsync(builder.ToGeometry(), ct).ConfigureAwait(false);
            await using (vehicles.ConfigureAwait(false))
            {
                int now = step;
                await Parallel.ForEachAsync(shapes, options, async (shape, token) =>
                {
                    Buffers buffers = unused.TryTake(out Buffers? used) ? used : new Buffers();
                    await TraceAsync(shape, now, builder, vehicles, scene, brightness, budget, buffers, token).ConfigureAwait(false);
                    unused.Add(buffers);
                }).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Adds the echoes in some rows to those of the image.</summary>
    public void AddTo(RowSums sums, int firstRow, int rows)
    {
        foreach (Track track in _tracks)
        {
            track.Echoes!.AddTo(sums, firstRow, rows);
        }
    }

    private void Take(Target vehicle, int most, long mostBytes)
    {
        Track track = OnGround(vehicle);
        var extent = new EchoExtent(_frame.Rows, _frame.Columns);
        var beyond = new EchoExtent(_frame.Rows, _frame.Columns);
        long rays = 0;
        for (int step = 0; step < _exposure.Steps; step++)
        {
            if (TryAdd(new MeshBuilder(), track, step, out LocalPoint foot, out _) is Vector3[] corners && WindowOf(corners) is Window window)
            {
                if (!track.IsDrawn(step))
                {
                    Include(beyond, track, step, foot, corners);
                    continue;
                }

                // One ray for the vehicle, and one that asks whether the scene hides the place.
                rays += 2L * window.Lines * window.Angles;
                Include(extent, track, step, foot, corners);
            }
        }

        if (extent.IsEmpty)
        {
            LeftOut += beyond.IsEmpty ? 0 : 1;
            _others.Add(track);
            return;
        }

        (int firstRow, (int First, int End)[] runs) = extent.ToRuns();
        long bytes = EchoRuns.BytesFor(runs) + ShapeBytes + ((long)MomentBytes * _exposure.Moments);
        if (_tracks.Count >= most || EchoRuns.Cells(runs) > Array.MaxLength || SizeBytes + bytes > mostBytes)
        {
            LeftOut++;
            _others.Add(track);
            return;
        }

        // Its echo is weaker than it should be, wherever the missing steps would land.
        LeftOut += track.LosesSteps ? 1 : 0;
        track.Echoes = new EchoRuns(firstRow, runs);
        _tracks.Add(track);
        MissesClimb |= !GroundMotion.KnowsSlopes(_terrain)
            && vehicle.States.Any(state => GroundMotion.ClimbsWithTerrain(vehicle, state));
        SizeBytes += bytes;
        Rays += rays;
    }

    private Track OnGround(Target vehicle) => TrackOf(
        _scene, vehicle, state => WaitingVehicles.BaseHeight(_terrain, vehicle, state),
        state => GroundMotion.VelocityOn(_terrain, vehicle, state));

    // The height of a state is that of the vehicle's underside above mean sea level, NaN beside the terrain.
    private Track TrackOf(
        LocalFrame frame, Target vehicle, Func<TargetState, double> heightOf, Func<TargetState, Velocity> velocityOf)
    {
        var moments = new Moment[_exposure.Moments];
        for (int i = 0; i < moments.Length; i++)
        {
            TargetState state = vehicle.States[i];
            GeoPoint at = state.Position.Point;
            double height = heightOf(state);

            // Without ground only the place along the path is used, and a height hardly moves that.
            LocalPoint foot = frame.ToLocal(new GeoPosition(
                at.LatitudeDegrees, at.LongitudeDegrees, double.IsNaN(height) ? 0 : height, VerticalReference.MeanSeaLevel));
            LocalVector velocity = frame.ToLocalDirection(at, velocityOf(state).Vector);
            (double east, double north) = Trigonometry.SinCos(state.HeadingDegrees * Math.PI / 180);
            LocalVector ahead = frame.ToLocalDirection(at, new LocalVector(east, north, 0));
            moments[i] = new Moment(
                foot, !double.IsNaN(height),
                new PathVector(
                    _flight * Along(velocity.East, velocity.North), Across(velocity.East, velocity.North), velocity.Up),
                (ahead.East, ahead.North));
        }

        LocalPoint centre = moments[_exposure.CentreMoment].Foot;
        LinePlane abeam = _frame.Plane(Along(centre.EastMetres, centre.NorthMetres));
        var displaced = new double[moments.Length];
        var limits = new double[moments.Length];
        for (int i = 0; i < moments.Length; i++)
        {
            PathVector place = From(abeam, moments[i].Foot);
            EchoPlace echo = EchoPlace.At(place, moments[i].Velocity, _speed, _exposure.Offset(i));
            double range = Math.Sqrt((place.Across * place.Across) + (place.Up * place.Up));
            displaced[i] = echo.Ahead - place.Ahead;
            limits[i] = GreatestDisplacement * range;
        }

        return new Track(moments, displaced, limits, abeam, vehicle.Size!);
    }

    private static double HalfDiagonal(TargetSize size) =>
        Math.Sqrt((size.LengthMetres * size.LengthMetres) + (size.WidthMetres * size.WidthMetres)) / 2;

    private static LocalPoint Middle(Track track, int step)
    {
        (LocalPoint start, LocalPoint end) = (track.Moments[step].Foot, track.Moments[step + 1].Foot);
        return new LocalPoint(
            (start.EastMetres + end.EastMetres) / 2, (start.NorthMetres + end.NorthMetres) / 2,
            (start.UpMetres + end.UpMetres) / 2);
    }

    // Adds the vehicle in the middle of a step and gives the corners of the part above the ground. There is none if there
    // is no ground below it.
    private Vector3[]? TryAdd(
        MeshBuilder builder, Track track, int step, out LocalPoint foot, out (double East, double North) ahead)
    {
        (Moment start, Moment end) = (track.Moments[step], track.Moments[step + 1]);
        foot = Middle(track, step);
        ahead = start.Ahead;
        if (!start.OnGround || !end.OnGround)
        {
            return null;
        }

        // Two opposite directions have no middle; then the one at the start counts.
        (double east, double north) = (start.Ahead.East + end.Ahead.East, start.Ahead.North + end.Ahead.North);
        double length = Math.Sqrt((east * east) + (north * north));
        if (length < 1e-6)
        {
            (east, north) = start.Ahead;
            length = Math.Sqrt((east * east) + (north * north));
        }

        ahead = (east / length, north / length);
        int first = builder.Vertices.Length;
        double hidden = PropShapes.AddVehicle(builder, _ground, foot, ahead, track.Size) - Buried;

        // The walls are upright, so the lower corners only move up.
        Vector3[] corners = builder.Vertices[first..].ToArray();
        for (int i = 0; i < corners.Length; i++)
        {
            corners[i].Z = Math.Max(corners[i].Z, (float)hidden);
        }

        return corners;
    }

    // The rays that hold the whole vehicle; none if a part of it is as high as the radar or lies behind it.
    private Window? WindowOf(ReadOnlySpan<Vector3> corners)
    {
        (double first, double last) = (double.PositiveInfinity, double.NegativeInfinity);
        (double near, double far) = (double.PositiveInfinity, double.NegativeInfinity);
        (double low, double top) = (double.PositiveInfinity, double.NegativeInfinity);
        double range = double.PositiveInfinity;
        foreach (Vector3 corner in corners)
        {
            double along = Along(corner.X, corner.Y);
            LinePlane plane = _frame.Plane(along);
            double away = Across(corner.X, corner.Y) - plane.RadarAcross;
            double down = plane.RadarUp - corner.Z;
            if (!(away > 0 && down > 0))
            {
                return null;
            }

            double angle = Math.Atan2(away, down);
            (first, last) = (Math.Min(first, along), Math.Max(last, along));
            (near, far) = (Math.Min(near, angle), Math.Max(far, angle));
            (low, top) = (Math.Min(low, corner.Z), Math.Max(top, corner.Z));
            range = Math.Min(range, Math.Sqrt((away * away) + (down * down)));
        }

        // As close as the first rays of the image on level ground.
        double apart = _frame.LineSpacingMetres * Math.Max(LeastCosine, Math.Cos((near + far) / 2)) / range;
        int lines = (int)Math.Max(FewestRays, Math.Ceiling((last - first) / _frame.LineSpacingMetres));
        int angles = (int)Math.Max(FewestRays, Math.Ceiling((far - near) / apart));
        double above = _frame.ReferenceHeightMetres
            + (LayerHeight * Math.Ceiling((Math.Max(_highest, top) + Room - _frame.ReferenceHeightMetres) / LayerHeight));
        return new Window(first, (last - first) / lines, lines, near, (far - near) / angles, angles, above, low - Room);
    }

    // Both the place and the range are nearly linear within a vehicle, so its corners hold all of it. One pixel more on
    // each side is room for the width of a ray. With a second track, which differs only in its climb, everything between
    // the two is held as well, for every height between the four lower corners, which come first, and the upper ones.
    private void Include(
        EchoExtent extent, Track track, int step, LocalPoint foot, ReadOnlySpan<Vector3> corners, Track? rising = null)
    {
        (double top, double bottom) = (double.PositiveInfinity, double.NegativeInfinity);
        (double left, double right) = (double.PositiveInfinity, double.NegativeInfinity);
        for (int i = 0; i < corners.Length; i++)
        {
            LocalPoint offset = Offset(corners[i]);
            for (int moment = step; moment <= step + 1; moment++)
            {
                PathVector velocity = track.Moments[moment].Velocity;
                Cover(moment, offset, velocity);
                if (rising is not null && i < 4)
                {
                    double high = corners[i + 4].Z - corners[i].Z;
                    CoverNearest(moment, offset, high, velocity);
                    CoverNearest(moment, offset, high, rising.Moments[moment].Velocity);
                }

                if (rising is not null && rising.Moments[moment].Velocity is var other && other != velocity)
                {
                    Cover(moment, offset, other);

                    // The place along the path changes evenly with the climb. The distance does not: it is greatest where
                    // the echo comes from abeam of the radar.
                    double from = Seen(moment, offset, velocity), to = Seen(moment, offset, other);
                    if ((from < 0) != (to < 0))
                    {
                        double share = from / (from - to);
                        Cover(moment, offset, new PathVector(
                            velocity.Ahead + (share * (other.Ahead - velocity.Ahead)),
                            velocity.Across + (share * (other.Across - velocity.Across)),
                            velocity.Up + (share * (other.Up - velocity.Up))));
                    }
                }
            }
        }

        extent.Add(top - 1, bottom + 1, left - 1, right + 1);

        LocalPoint Offset(Vector3 corner) => new(corner.X - foot.EastMetres, corner.Y - foot.NorthMetres, corner.Z - foot.UpMetres);

        void Cover(int moment, in LocalPoint offset, in PathVector velocity)
        {
            (_, _, double row, double column) = Landing(track, moment, offset, velocity);
            (top, bottom) = (Math.Min(top, row), Math.Max(bottom, row));
            (left, right) = (Math.Min(left, column), Math.Max(right, column));
        }

        // With a climb, the distance is smallest at some height below the radar, and that can lie between the corners. For
        // the climbs between two others it is never smaller than for both of them.
        void CoverNearest(int moment, in LocalPoint offset, double high, in PathVector velocity)
        {
            double climb = velocity.Up / _speed;
            double from = track.Moments[moment].Foot.UpMetres + offset.UpMetres - track.Abeam.RadarUp;
            double nearest = -climb * (Seen(moment, offset, velocity) + (climb * from)) / (1 - (climb * climb));
            if (nearest > from && nearest < from + high)
            {
                Cover(moment, offset with { UpMetres = offset.UpMetres + nearest - from }, velocity);
            }
        }

        // How far ahead of the radar the echo of a point seems to be.
        double Seen(int moment, in LocalPoint offset, in PathVector velocity) =>
            EchoOf(track, moment, offset, velocity).Ahead - (_speed * _exposure.Offset(moment));
    }

    // Where the echo of a point of the vehicle lands at a moment. All points have the vehicle's velocity: that a vehicle
    // turns on the spot while it drives through a bend is left out.
    private (LinePlane Plane, double Range, double Row, double Column) Landing(Track track, int moment, in LocalPoint offset) =>
        Landing(track, moment, offset, track.Moments[moment].Velocity);

    private (LinePlane Plane, double Range, double Row, double Column) Landing(
        Track track, int moment, in LocalPoint offset, in PathVector velocity)
    {
        EchoPlace echo = EchoOf(track, moment, offset, velocity);
        double along = track.Abeam.Along + (_flight * echo.Ahead);
        LinePlane plane = _frame.Plane(along);
        return (plane, echo.Range, (along - _frame.StartAlongMetres) / _frame.SpacingMetres, _frame.Column(plane, echo.Range));
    }

    private EchoPlace EchoOf(Track track, int moment, in LocalPoint offset, in PathVector velocity)
    {
        LocalPoint foot = track.Moments[moment].Foot;
        PathVector point = From(track.Abeam, new LocalPoint(
            foot.EastMetres + offset.EastMetres, foot.NorthMetres + offset.NorthMetres, foot.UpMetres + offset.UpMetres));
        return EchoPlace.At(point, velocity, _speed, _exposure.Offset(moment));
    }

    private PathVector From(in LinePlane abeam, in LocalPoint point) => new(
        _flight * (Along(point.EastMetres, point.NorthMetres) - abeam.Along),
        Across(point.EastMetres, point.NorthMetres) - abeam.RadarAcross, point.UpMetres - abeam.RadarUp);

    private double Across(double east, double north) => (east * _across.X) + (north * _across.Y);

    private double Along(double east, double north) => (east * _along.X) + (north * _along.Y);

    private async ValueTask TraceAsync(
        Shape shape, int step, MeshBuilder builder, IRayScene vehicles, IRayScene scene, SurfaceBrightness brightness,
        RayBudget budget, Buffers buffers, CancellationToken ct)
    {
        long all = (long)shape.Window.Lines * shape.Window.Angles;
        for (long start = 0; start < all; start += Batch)
        {
            int count = (int)Math.Min(Batch, all - start);
            for (int i = 0; i < count; i++)
            {
                (buffers.Rays[i], _) = RayOf(shape.Window, start + i);
            }

            ct.ThrowIfCancellationRequested();
            budget.Take(count);
            await vehicles.TraceAsync(buffers.Rays.AsMemory(0, count), buffers.Hits.AsMemory(0, count), RayQuery.Nearest, ct)
                .ConfigureAwait(false);

            // Hits on other vehicles count when it is their turn.
            int left = 0;
            for (int i = 0; i < count; i++)
            {
                RayHit hit = buffers.Hits[i];
                if (!hit.IsMiss && hit.PrimitiveId >= shape.FirstTriangle && hit.PrimitiveId < shape.EndTriangle)
                {
                    // Hits count only before the greatest distance, and at equal distance the scene wins.
                    buffers.Rays[left] = buffers.Rays[i] with { MaximumDistance = MathF.BitIncrement(hit.Distance) };
                    buffers.Found[left] = (start + i, hit);
                    left++;
                }
            }

            if (left == 0)
            {
                continue;
            }

            budget.Take(left);
            await scene.TraceAsync(buffers.Rays.AsMemory(0, left), buffers.Hits.AsMemory(0, left), RayQuery.AnyHit, ct)
                .ConfigureAwait(false);
            for (int i = 0; i < left; i++)
            {
                if (buffers.Hits[i].IsMiss)
                {
                    (long number, RayHit hit) = buffers.Found[i];
                    Land(shape, step, number, hit, builder.FaceOf((int)hit.PrimitiveId), brightness);
                }
            }
        }
    }

    // A ray of a window, and how far from the radar it starts. It starts below the radar, where a float is fine enough.
    private (Ray Ray, double Skipped) RayOf(in Window window, long number)
    {
        (LinePlane plane, double angle) = Aim(window, number);
        (double sine, double cosine) = Trigonometry.SinCos(angle);
        double skipped = Math.Max(0, (plane.RadarUp - window.Above) / cosine);
        double up = plane.RadarUp - (skipped * cosine);
        double across = plane.RadarAcross + (skipped * sine);
        var origin = new Vector3(
            (float)((across * _across.X) + (plane.Along * _along.X)),
            (float)((across * _across.Y) + (plane.Along * _along.Y)), (float)up);
        return (new Ray(origin, 0, Direction(sine, cosine), (float)((up - window.Below) / cosine)), skipped);
    }

    private (LinePlane Plane, double Angle) Aim(in Window window, long number)
    {
        (long line, long ray) = Math.DivRem(number, window.Angles);
        return (_frame.Plane(window.FirstAlong + ((line + 0.5) * window.AlongStep)), window.FirstAngle + ((ray + 0.5) * window.AngleStep));
    }

    private Vector3 Direction(double sine, double cosine) => ((float)sine * _across) - ((float)cosine * Vector3.UnitZ);

    private void Land(in Shape shape, int step, long number, in RayHit hit, in Face face, SurfaceBrightness brightness)
    {
        Window window = shape.Window;
        (LinePlane plane, double angle) = Aim(window, number);
        (double sine, double cosine) = Trigonometry.SinCos(angle);
        double distance = RayOf(window, number).Skipped + hit.Distance;
        double across = plane.RadarAcross + (distance * sine);
        LocalPoint foot = shape.Foot;
        var offset = new LocalPoint(
            (across * _across.X) + (plane.Along * _along.X) - foot.EastMetres,
            (across * _across.Y) + (plane.Along * _along.Y) - foot.NorthMetres,
            plane.RadarUp - (distance * cosine) - foot.UpMetres);
        (LinePlane startPlane, double startRange, double startRow, double startColumn) = Landing(shape.Track, step, offset);
        (_, _, double endRow, double endColumn) = Landing(shape.Track, step + 1, offset);

        // The echo of one ray is hardly wider than a pixel, so the pixel in its middle gives the area, also if that one lies
        // beside the image: in a larger image of the series the echo must be as bright.
        int column = (int)Math.Floor((startColumn + endColumn) / 2);
        double facing = Math.Abs(Vector3.Dot(face.Normal, Direction(sine, cosine)));
        double area = window.AlongStep * distance * window.AngleStep;
        double energy = brightness.PerArea(face.Class, facing) * area
            / _frame.PixelArea(startPlane, column) / _exposure.Steps;
        if (!(energy > 0 && double.IsFinite(energy)))
        {
            return;
        }

        // A ray stands for a strip of the surface. Its width keeps gaps from opening between the echoes of two rays.
        double tilt = Math.Abs(Vector3.Dot(face.Normal, ((float)cosine * _across) + ((float)sine * Vector3.UnitZ)));
        double deep = distance * window.AngleStep * tilt / Math.Max(facing, 1e-6);
        double wide = deep * (_frame.StartRangeMetres is null ? startPlane.GroundPerRange(startRange) : 1) / _frame.SpacingMetres;
        (startRow, endRow) = Widened(startRow, endRow, window.AlongStep / _frame.SpacingMetres);
        (startColumn, endColumn) = Widened(startColumn, endColumn, wide < 1 ? wide : 1);
        shape.Track.Echoes!.Add((startRow, startColumn), (endRow, endColumn), energy);
    }

    private static (double From, double To) Widened(double from, double to, double width) =>
        from <= to ? (from - (width / 2), to + (width / 2)) : (from + (width / 2), to - (width / 2));

    /// <summary>A vehicle at one end of a step, in the scene's frame.</summary>
    private readonly record struct Moment(LocalPoint Foot, bool OnGround, PathVector Velocity, (double East, double North) Ahead);

    /// <summary>A vehicle during the exposure, with the plane in which the radar is at the centre time.</summary>
    private sealed class Track(Moment[] moments, double[] displaced, double[] limits, LinePlane abeam, TargetSize size)
    {
        public Moment[] Moments { get; } = moments;

        public LinePlane Abeam { get; } = abeam;

        public TargetSize Size { get; } = size;

        /// <summary>Whether a step has no echo because it is displaced too far.</summary>
        public bool LosesSteps => Enumerable.Range(0, Moments.Length).Any(moment => !IsWithin(moment));

        public EchoRuns? Echoes { get; set; }

        /// <summary>Whether the echo of a step is not displaced too far, neither at its start nor at its end.</summary>
        public bool IsDrawn(int step) => IsWithin(step) && IsWithin(step + 1);

        /// <summary>
        /// The same for a vehicle whose climb and ground are anywhere between those of some tracks: the least and the
        /// greatest climb, each on the lowest and on the highest ground.
        /// </summary>
        public static bool CanBeDrawn(Track[] ends, int step) => CanBeWithin(ends, step) && CanBeWithin(ends, step + 1);

        // The displacement changes evenly with the climb and with the height, so it is least at an end, or 0 between them.
        // The ground at the centre time, which places the radar, can have another height; that makes centimetres.
        private static bool CanBeWithin(Track[] ends, int moment)
        {
            (double least, double greatest, double limit) = (double.PositiveInfinity, double.NegativeInfinity, 0);
            foreach (Track end in ends)
            {
                least = Math.Min(least, end.Displaced[moment]);
                greatest = Math.Max(greatest, end.Displaced[moment]);
                limit = Math.Max(limit, end.Limits[moment]);
            }

            return least <= limit + Spare && greatest >= -limit - Spare;
        }

        private bool IsWithin(int moment) => Math.Abs(Displaced[moment]) <= Limits[moment];

        private double[] Displaced { get; } = displaced;

        private double[] Limits { get; } = limits;
    }

    /// <summary>A grid of rays: places along the path, and angles from straight down.</summary>
    /// <param name="FirstAlong">Lower edge along the path.</param>
    /// <param name="AlongStep">Distance of its lines.</param>
    /// <param name="Lines">Number of lines.</param>
    /// <param name="FirstAngle">Smallest angle.</param>
    /// <param name="AngleStep">Angle between two rays.</param>
    /// <param name="Angles">Rays of a line.</param>
    /// <param name="Above">Height where the rays start, unless the radar is lower.</param>
    /// <param name="Below">Height where they end.</param>
    private readonly record struct Window(
        double FirstAlong, double AlongStep, int Lines, double FirstAngle, double AngleStep, int Angles, double Above, double Below);

    /// <summary>A vehicle in one step, with its triangles.</summary>
    private readonly record struct Shape(Track Track, LocalPoint Foot, int FirstTriangle, int EndTriangle, Window Window);

    private sealed class Buffers
    {
        public Ray[] Rays { get; } = new Ray[Batch];

        public RayHit[] Hits { get; } = new RayHit[Batch];

        public (long Number, RayHit Hit)[] Found { get; } = new (long, RayHit)[Batch];
    }
}
