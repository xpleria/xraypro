using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Moving;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Traces image lines. It does not work with single rays but with the interval between two neighbouring rays of a
/// line: the interval is lit as a whole, is halved, or is an edge. So a slope never gets dark pixels only because its
/// rays lie far apart. One instance works for one thread.
/// </summary>
internal sealed class LineTracer : IBlockTracer
{
    /// <summary>How often the interval between two first rays is halved at most.</summary>
    public const int MostHalvings = 6;

    // Two hits this close to each other's plane lie on one surface; float rounding is about 1 mm at 14 km.
    private const double PlaneTolerance = 0.005;
    private const double ParallelCosine = 0.9999;

    // Rays run through fixed layers, counted from the reference height, and start anew in each. If they started above
    // the highest place of the scene, a mast outside the image would change their rounding and move them across edges.
    private const double LayerHeight = 500;

    // How far a ray runs on below its layer, so that no gap opens. It must stay below the room above the highest place,
    // or a hit there could depend on whether the scene has the layer above.
    private const double Overlap = 0.1;
    private const double Room = 1;

    // Reflected and return rays start this far off their surface, about twice the step of a float 16 km from the origin.
    private const float Off = 0.004f;

    // A double reflection fades with this power of the cosine between its direction and the one to the radar. Below the
    // least share, at 27 degrees, it is left out.
    private const double Lobe = 60;
    private const double LeastShare = 0.001;

    // Of the two surfaces the steeper one counts as the first. Both together turn the ray back, so it is tilted by at
    // least 38 degrees; for a radar only a few hundred metres away it can be somewhat less. This is the cosine of 30.
    private const float LevelNormal = 0.866f;

    private readonly SceneMesh _mesh;
    private readonly IRayScene _scene;
    private readonly ImageFrame _frame;
    private readonly Vector3 _across;
    private readonly Vector3 _along;
    private readonly int _layers;
    private readonly double _floor;
    private readonly int _mostHalvings;
    private readonly RayBudget? _budget;
    private readonly VehicleShadows? _shadows;

    private readonly Ray[] _rays;
    private readonly RayHit[] _hits;
    private readonly double[] _angles;
    private readonly bool[] _starts;
    private readonly int[] _lineOfRay;
    private readonly List<Pair>[] _waiting;

    // The rays that hit nothing in the layers above, with their places in the batch. Empty if there is one layer.
    private readonly Ray[] _lowerRays;
    private readonly RayHit[] _lowerHits;
    private readonly int[] _lowerSlots;
    private readonly SurfaceBrightness _brightness;

    // Intervals whose reflections are still to be followed, and those that are on their way back.
    private readonly Mirror[] _mirrors;
    private readonly Ray[] _mirrorRays;
    private readonly Echo[] _echoes;
    private int _mirrorCount;
    private int _firstRow;

    /// <param name="mesh">The scene.</param>
    /// <param name="scene">The same scene, prepared for rays.</param>
    /// <param name="frame">Where the image lies.</param>
    /// <param name="brightness">How bright its surfaces are.</param>
    /// <param name="batch">Most rays of one call; at least 2.</param>
    /// <param name="mostHalvings">Fewer than <see cref="MostHalvings"/> only for tests that must fail then.</param>
    /// <param name="budget">Rays that all tracers of the image may use together; null means any number.</param>
    /// <param name="shadows">What moving vehicles hide; null means nothing.</param>
    public LineTracer(
        SceneMesh mesh, IRayScene scene, ImageFrame frame, SurfaceBrightness brightness, int batch,
        int mostHalvings = MostHalvings, RayBudget? budget = null, VehicleShadows? shadows = null)
    {
        _shadows = shadows;
        _budget = budget;
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)mostHalvings, (uint)MostHalvings, nameof(mostHalvings));
        _mostHalvings = mostHalvings;
        ArgumentOutOfRangeException.ThrowIfLessThan(batch, 2);
        _mesh = mesh;
        _scene = scene;
        _frame = frame;
        _brightness = brightness;
        (double sine, double cosine) = Trigonometry.SinCos(frame.LookDirectionDegrees * Math.PI / 180);
        _across = new Vector3((float)sine, (float)cosine, 0);
        _along = new Vector3((float)cosine, (float)-sine, 0);
        _layers = LayersUpTo(frame, frame.Tops?.Max() ?? mesh.HighestMetres);
        _floor = mesh.LowestMetres - Room;
        _rays = new Ray[batch];
        _hits = new RayHit[batch];
        _angles = new double[batch];
        _starts = new bool[batch];
        _lineOfRay = new int[batch];
        int lower = _layers > 1 ? batch : 0;
        _lowerRays = new Ray[lower];
        _lowerHits = new RayHit[lower];
        _lowerSlots = new int[lower];
        int reflected = frame.ReflectionMetres > 0 ? batch : 0;
        _mirrors = new Mirror[reflected];
        _mirrorRays = new Ray[reflected];
        _echoes = new Echo[reflected];
        _waiting = [.. Enumerable.Range(0, MostHalvings).Select(_ => new List<Pair>())];
    }

    /// <summary>Memory that a tracer takes at most: its arrays, and lists that each grow to a batch.</summary>
    public static long GreatestBytes(int batch) => (long)batch * (
        (2 * (Unsafe.SizeOf<Ray>() + Unsafe.SizeOf<RayHit>())) + sizeof(double) + sizeof(bool) + (2 * sizeof(int))
        + (MostHalvings * Unsafe.SizeOf<Pair>())
        + Unsafe.SizeOf<Mirror>() + Unsafe.SizeOf<Ray>() + Unsafe.SizeOf<Echo>());

    /// <summary>Rays traced so far. A ray counts once for each layer it is traced in.</summary>
    public long Rays { get; private set; }

    /// <summary>Most pairs that ever waited at once.</summary>
    public int MostWaiting { get; private set; }

    /// <summary>Traces the whole image at once.</summary>
    public async Task TraceAsync(RowSums sums, CancellationToken ct)
    {
        var elsewhere = new DistantContributions(_frame.Rows, long.MaxValue);
        int border = _frame.BorderRows;
        await TraceAsync(sums, elsewhere, -border, _frame.Rows + (2 * border), ct).ConfigureAwait(false);
        elsewhere.MoveTo(sums, 0, _frame.Rows);
    }

    /// <inheritdoc/>
    public async Task TraceAsync(RowSums sums, DistantContributions elsewhere, int firstRow, int rows, CancellationToken ct)
    {
        _firstRow = firstRow;
        _mirrorCount = 0;
        foreach (List<Pair> list in _waiting)
        {
            list.Clear();
        }

        int firstLine = firstRow * ImageFrame.Density;
        int before = _frame.BorderRows * ImageFrame.Density;
        var planes = new LinePlane[rows * ImageFrame.Density];
        var layers = new int[planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            planes[i] = _frame.Line(firstLine + i);
            layers[i] = _frame.Tops is double[] tops ? LayersUpTo(_frame, tops[firstLine + i + before]) : _layers;
        }

        int line = 0;
        int ray = -1;
        Sample previous = default;
        while (true)
        {
            // The pairs halved most often come first. Their children find an empty list, so no list outgrows a batch.
            int level = MostHalvings - 1;
            while (level >= 0 && _waiting[level].Count == 0)
            {
                level--;
            }

            int count = 0;
            if (level < 0)
            {
                while (count < _rays.Length && line < planes.Length)
                {
                    // -1 means that the line has not begun.
                    (int first, int end) = _frame.RaysOf(firstLine + line);
                    ray = ray < 0 ? first : ray;
                    if (ray >= end)
                    {
                        ray = -1;
                        line++;
                        continue;
                    }

                    Aim(count, line, layers[line], planes[line], planes[line].AngleTo(_frame.TargetAcross(ray)));
                    _starts[count] = ray == first;
                    count++;
                    ray++;
                }

                if (count == 0)
                {
                    return;
                }

                await TraceBatchAsync(planes, layers, count, ct).ConfigureAwait(false);
                for (int i = 0; i < count; i++)
                {
                    int of = _lineOfRay[i];
                    Sample sample = Read(i, planes[of]);
                    if (!_starts[i])
                    {
                        Decide(sums, planes[of], new Pair(of, previous, sample), 0);
                    }

                    previous = sample;
                }
            }
            else
            {
                List<Pair> list = _waiting[level];
                count = Math.Min(list.Count, _rays.Length / 2);
                int start = list.Count - count;
                for (int i = 0; i < count; i++)
                {
                    Pair pair = list[start + i];
                    Aim(i, pair.Line, layers[pair.Line], planes[pair.Line], (pair.Near.Angle + pair.Far.Angle) / 2);
                }

                await TraceBatchAsync(planes, layers, count, ct).ConfigureAwait(false);
                for (int i = 0; i < count; i++)
                {
                    Pair pair = list[start + i];
                    Sample middle = Read(i, planes[pair.Line]);
                    Decide(sums, planes[pair.Line], pair with { Far = middle }, level + 1);
                    Decide(sums, planes[pair.Line], pair with { Near = middle }, level + 1);
                }

                list.RemoveRange(start, count);
            }

            // A step finishes at most a batch of intervals, so all their reflections fit into one.
            if (_mirrorCount > 0)
            {
                await ReflectAsync(sums, elsewhere, planes, ct).ConfigureAwait(false);
            }

            MostWaiting = Math.Max(MostWaiting, _waiting.Sum(list => list.Count));
        }
    }

    /// <summary>Layers that hold every place up to a height. In the layers above it a ray would hit nothing.</summary>
    public static int LayersUpTo(ImageFrame frame, double top) => (int)Math.Max(
        1, Math.Ceiling((Math.Min(top + Room, frame.RadarHeightMetres) - frame.ReferenceHeightMetres) / LayerHeight));

    // Comes before every call of the tracer.
    private void Count(int rays, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _budget?.Take(rays);
        Rays += rays;
    }

    private void Aim(int slot, int line, int layers, in LinePlane plane, double angle)
    {
        _rays[slot] = RayIn(layers - 1, plane, angle);
        _angles[slot] = angle;
        _lineOfRay[slot] = line;
    }

    // The part of a ray in a layer. It starts there, not at the radar, where a float would be too coarse. In a
    // layer above the radar the ray has no length and hits nothing.
    private Ray RayIn(int layer, in LinePlane plane, double angle)
    {
        double bottom = _frame.ReferenceHeightMetres + (layer * LayerHeight);
        (double sine, double cosine) = Trigonometry.SinCos(angle);
        double skipped = Math.Max(0, (plane.RadarUp - (bottom + LayerHeight)) / cosine);
        double up = plane.RadarUp - (skipped * cosine);
        double end = layer == 0 ? _floor : bottom - Overlap;
        Vector3 origin = Place(plane.RadarAcross + (skipped * sine), plane.Along, up);
        Vector3 direction = ((float)sine * _across) - ((float)cosine * Vector3.UnitZ);
        return new Ray(origin, 0, direction, (float)(Math.Max(0, up - end) / cosine));
    }

    private Vector3 Place(double across, double along, double up) => new(
        (float)((across * _across.X) + (along * _along.X)),
        (float)((across * _across.Y) + (along * _along.Y)),
        (float)up);

    // The first layer from above with a hit counts, and its ray replaces the one of the layers above.
    private async ValueTask TraceBatchAsync(LinePlane[] planes, int[] layers, int count, CancellationToken ct)
    {
        Count(count, ct);
        await _scene.TraceAsync(_rays.AsMemory(0, count), _hits.AsMemory(0, count), RayQuery.Nearest, ct)
            .ConfigureAwait(false);
        for (int down = 2; down <= _layers; down++)
        {
            int left = 0;
            for (int i = 0; i < count; i++)
            {
                int line = _lineOfRay[i];
                if (_hits[i].IsMiss && down <= layers[line])
                {
                    _lowerSlots[left] = i;
                    _lowerRays[left] = RayIn(layers[line] - down, planes[line], _angles[i]);
                    left++;
                }
            }

            if (left == 0)
            {
                return;
            }

            Count(left, ct);
            await _scene.TraceAsync(_lowerRays.AsMemory(0, left), _lowerHits.AsMemory(0, left), RayQuery.Nearest, ct)
                .ConfigureAwait(false);
            for (int i = 0; i < left; i++)
            {
                if (!_lowerHits[i].IsMiss)
                {
                    _rays[_lowerSlots[i]] = _lowerRays[i];
                    _hits[_lowerSlots[i]] = _lowerHits[i];
                }
            }
        }
    }

    private Sample Read(int slot, in LinePlane plane)
    {
        RayHit hit = _hits[slot];
        if (hit.IsMiss)
        {
            return new Sample(_angles[slot], double.PositiveInfinity, 0, RayHit.None, 0);
        }

        Ray ray = _rays[slot];
        double up = ray.Origin.Z + ((double)ray.Direction.Z * hit.Distance) - plane.RadarUp;
        double east = ray.Origin.X + ((double)ray.Direction.X * hit.Distance);
        double north = ray.Origin.Y + ((double)ray.Direction.Y * hit.Distance);
        double across = (east * _across.X) + (north * _across.Y) - plane.RadarAcross;
        double range = Math.Sqrt((up * up) + (across * across));
        double cosine = Math.Abs(Vector3.Dot(_mesh.NormalOf(hit.PrimitiveId), ray.Direction));
        double echo = _brightness.PerArea(_mesh.ClassOf(hit.PrimitiveId, east, north), cosine);
        return new Sample(_angles[slot], range, _frame.Column(plane, range), hit.PrimitiveId, (float)echo);
    }

    private void Decide(RowSums sums, in LinePlane plane, in Pair pair, int halvings)
    {
        (_, Sample a, Sample b) = pair;
        if (a.Primitive == RayHit.None && b.Primitive == RayHit.None)
        {
            return;
        }

        if (a.Primitive != RayHit.None && b.Primitive != RayHit.None && OnOneSurface(a, b, halvings))
        {
            double range = (a.Range + b.Range) / 2;
            double area = _frame.LineSpacingMetres * range * Math.Abs(b.Angle - a.Angle);
            if (_shadows is not null)
            {
                int line = (_firstRow * ImageFrame.Density) + pair.Line;
                area *= (_shadows.SeenShare(line, a.Angle, a.Range) + _shadows.SeenShare(line, b.Angle, b.Range)) / 2;
                if (area == 0)
                {
                    return;
                }
            }

            Spread(sums, plane, pair, (a.Echo + b.Echo) / 2 * area);
            if (_mirrors.Length > 0)
            {
                Mirrored(plane, pair.Line, a, area);
            }
        }
        else if (halvings < _mostHalvings)
        {
            _waiting[halvings].Add(pair);
        }

        // Otherwise it is an edge: nothing lies between the two.
    }

    // Divides an echo among the pixels between two hits. In slant range each pixel covers another area on the ground, so
    // each part is divided by that of its own pixel. The middle of the interval would not do: it can lie in front of the
    // image, even nearer than any ground.
    private void Spread(RowSums sums, in LinePlane plane, in Pair pair, double echo)
    {
        int row = RowOf(pair.Line);
        if (row < 0 || row >= _frame.Rows)
        {
            return;
        }

        (double from, double to) = (pair.Near.Column, pair.Far.Column);
        if (_frame.StartRangeMetres is null)
        {
            sums.Add(row, from, to, echo / _frame.PixelArea(plane, 0));
            return;
        }

        (from, to) = from <= to ? (from, to) : (to, from);
        double width = to - from;
        if (width < 1e-9)
        {
            (to, width) = (from, 0);
        }

        int end = (int)Math.Clamp(Math.Floor(to) + 1, 0, _frame.Columns);
        for (int column = (int)Math.Clamp(Math.Floor(from), 0, _frame.Columns); column < end; column++)
        {
            (double low, double high) = (Math.Max(from, column), Math.Min(to, column + 1.0));
            double share = width == 0 ? 1 : (high - low) / width;
            if (share > 0)
            {
                sums.Add(row, low, high, echo * share / _frame.PixelArea(plane, column));
            }
        }
    }

    // Lines count from the first one being traced.
    private int RowOf(int line) => _firstRow + (line / ImageFrame.Density);

    // Keeps an interval whose reflection may come back to the radar. The ray starts at the hit of its first ray: the
    // middle of the interval can lie below uneven ground.
    private void Mirrored(in LinePlane plane, int line, in Sample from, double area)
    {
        Vector3 normal = _mesh.NormalOf(from.Primitive);
        if (Math.Abs(normal.Z) > LevelNormal)
        {
            return;
        }

        (double sine, double cosine) = Trigonometry.SinCos(from.Angle);
        Vector3 place = Place(plane.RadarAcross + (from.Range * sine), plane.Along, plane.RadarUp - (from.Range * cosine));
        double kept = _brightness.Mirrored(_mesh.ClassOf(from.Primitive, place.X, place.Y));
        if (kept > 0)
        {
            Vector3 direction = ((float)sine * _across) - ((float)cosine * Vector3.UnitZ);
            Ray ray = Leave(place, direction, normal, _frame.ReflectionMetres);
            if (ray.Direction.Z < 0 && direction.Z < 0)
            {
                _mirrorRays[_mirrorCount] = ray;
                _mirrors[_mirrorCount++] = new Mirror(
                    line, from.Primitive, Math.Abs(normal.Z), ray.Direction.Z / direction.Z, from.Range, area * kept);
            }
        }
    }

    // The mirrored ray, on the side of the surface that the first one came from.
    private static Ray Leave(Vector3 place, Vector3 direction, Vector3 normal, double length)
    {
        Vector3 side = Vector3.Dot(direction, normal) > 0 ? -normal : normal;
        return new Ray(place + (Off * side), 0, Vector3.Normalize(Reflection.Of(direction, normal)), (float)length);
    }

    // Follows the kept intervals to a second surface and asks whether the way from there to the radar is free.
    private async ValueTask ReflectAsync(RowSums sums, DistantContributions elsewhere, LinePlane[] planes, CancellationToken ct)
    {
        int count = _mirrorCount;
        _mirrorCount = 0;
        Count(count, ct);
        await _scene.TraceAsync(_mirrorRays.AsMemory(0, count), _hits.AsMemory(0, count), RayQuery.Nearest, ct)
            .ConfigureAwait(false);
        int left = 0;
        for (int i = 0; i < count; i++)
        {
            if (!_hits[i].IsMiss && Return(_mirrors[i], planes[_mirrors[i].Line], _mirrorRays[i], _hits[i], out Ray back, out Echo echo))
            {
                (_rays[left], _echoes[left]) = (back, echo);
                left++;
            }
        }

        if (left == 0)
        {
            return;
        }

        Count(left, ct);
        await _scene.TraceAsync(_rays.AsMemory(0, left), _hits.AsMemory(0, left), RayQuery.AnyHit, ct).ConfigureAwait(false);
        for (int i = 0; i < left; i++)
        {
            if (_hits[i].IsMiss)
            {
                (int row, double column, double energy) = _echoes[i];
                if (sums.Holds(row))
                {
                    sums.Add(row, column, column, energy);
                }
                else
                {
                    elsewhere.Add(row, column, column, energy);
                }
            }
        }
    }

    // The way back from the second surface, and what arrives if it is free.
    private bool Return(in Mirror mirror, in LinePlane plane, in Ray ray, in RayHit hit, out Ray back, out Echo echo)
    {
        (back, echo) = (default, default);
        Vector3 normal = _mesh.NormalOf(hit.PrimitiveId);
        float level = Math.Abs(normal.Z);

        // The same path is found from its other end too. It counts from the steeper surface, or from the lower number.
        if (level < mirror.Level || (level == mirror.Level && hit.PrimitiveId < mirror.Primitive))
        {
            return false;
        }

        Vector3 place = ray.Origin + (hit.Distance * ray.Direction);
        double kept = _brightness.Mirrored(_mesh.ClassOf(hit.PrimitiveId, place.X, place.Y));
        Vector3 side = Vector3.Dot(ray.Direction, normal) > 0 ? -normal : normal;
        Vector3 start = place + (Off * side);
        double across = Vector3.Dot(place, _across);
        double along = Vector3.Dot(place, _along);
        double toAcross = plane.RadarAcross - across;
        double toAlong = plane.Along - along;
        double toUp = plane.RadarUp - place.Z;
        double distance = Math.Sqrt((toAcross * toAcross) + (toAlong * toAlong) + (toUp * toUp));
        Vector3 toRadar = Vector3.Normalize(
            ((float)(toAcross / distance) * _across) + ((float)(toAlong / distance) * _along)
            + ((float)(toUp / distance) * Vector3.UnitZ));
        double cosine = Vector3.Dot(Reflection.Of(ray.Direction, normal), toRadar);
        if (kept == 0 || cosine <= 0 || Vector3.Dot(side, toRadar) <= 0)
        {
            return false;
        }

        double share = Math.Pow(Math.Min(1, cosine), Lobe);
        double middle = (plane.Along + along) / 2;
        double row = Math.Floor((middle - _frame.StartAlongMetres) / _frame.SpacingMetres);
        if (share < LeastShare || row < 0 || row >= _frame.Rows || Math.Abs(row - RowOf(mirror.Line)) > _frame.BorderRows)
        {
            return false;
        }

        // Half the whole way, seen from the line in the middle.
        double range = (mirror.Range + hit.Distance + distance) / 2;

        // An image traces only rays that would reach low ground at its near edge or behind it. An echo that lands
        // farther away than its first ray would pass the height of the second surface could be missing in one image and
        // not in its neighbour, so it never counts. For a vertical wall that cannot happen.
        if (range > mirror.Range + (hit.Distance * mirror.Descent))
        {
            return false;
        }

        LinePlane landing = _frame.Plane(middle);
        double column = _frame.Column(landing, range);
        if (!(column >= 0 && column < _frame.Columns))
        {
            return false;
        }

        back = new Ray(start, 0, toRadar, (float)distance);
        echo = new Echo((int)row, column, mirror.Energy * kept * share / _frame.PixelArea(landing, (int)column));
        return true;
    }

    private bool OnOneSurface(in Sample a, in Sample b, int halvings)
    {
        if (a.Primitive == b.Primitive)
        {
            return true;
        }

        int faceA = _mesh.FaceOf(a.Primitive);
        int faceB = _mesh.FaceOf(b.Primitive);
        if (faceA == faceB)
        {
            // Two places on the terrain count as one surface only if they lie close together in the image.
            return faceA >= 0 || Math.Abs(a.Column - b.Column) <= 1;
        }

        // Two faces far apart in the image can have a gap between them, so rays are sent there first. If the last of them
        // still meet nothing else, the faces count as adjoining. That is not certain in a very flat view: a gap of n pixels
        // can remain if the plane passes the radar within about its height / (128 n). Dark, such pairs would open seams
        // between faces that do meet.
        if (Math.Abs(a.Column - b.Column) > 1 && halvings < _mostHalvings)
        {
            return false;
        }

        // Of two surfaces in one plane a ray may report either. Taken as different they would leave gaps everywhere.
        Vector3 normalA = _mesh.NormalOf(a.Primitive);
        Vector3 normalB = _mesh.NormalOf(b.Primitive);
        if (Math.Abs(Vector3.Dot(normalA, normalB)) < ParallelCosine)
        {
            return false;
        }

        (double sineA, double cosineA) = Trigonometry.SinCos(a.Angle);
        (double sineB, double cosineB) = Trigonometry.SinCos(b.Angle);
        double across = (b.Range * sineB) - (a.Range * sineA);
        double up = (a.Range * cosineA) - (b.Range * cosineB);
        return Math.Abs(Beside(normalA)) <= PlaneTolerance && Math.Abs(Beside(normalB)) <= PlaneTolerance;

        double Beside(Vector3 normal) => (Vector3.Dot(normal, _across) * across) + (normal.Z * up);
    }

    /// <summary>A ray with its hit.</summary>
    /// <param name="Angle">Angle from straight down.</param>
    /// <param name="Range">Distance of the hit from the radar.</param>
    /// <param name="Column">Column coordinate of the hit.</param>
    /// <param name="Primitive">What was hit, or <see cref="RayHit.None"/>.</param>
    /// <param name="Echo">See <see cref="SurfaceBrightness.PerArea"/>.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Sample(double Angle, double Range, double Column, uint Primitive, float Echo);

    private readonly record struct Pair(int Line, Sample Near, Sample Far);

    // The first surface of a double reflection: what was hit, how level it is, how fast the mirrored ray goes down
    // compared with the first one, how far the surface is from the radar.
    private readonly record struct Mirror(int Line, uint Primitive, float Level, float Descent, double Range, double Energy);

    private readonly record struct Echo(int Row, double Column, double Energy);
}
