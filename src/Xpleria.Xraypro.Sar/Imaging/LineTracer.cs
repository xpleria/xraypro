using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;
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

    private readonly SceneMesh _mesh;
    private readonly IRayScene _scene;
    private readonly ImageFrame _frame;
    private readonly Vector3 _across;
    private readonly Vector3 _along;
    private readonly int _layers;
    private readonly double _floor;
    private readonly int _mostHalvings;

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
    private int _firstRow;

    /// <param name="mesh">The scene.</param>
    /// <param name="scene">The same scene, prepared for rays.</param>
    /// <param name="frame">Where the image lies.</param>
    /// <param name="batch">Most rays of one call; at least 2.</param>
    /// <param name="mostHalvings">Fewer than <see cref="MostHalvings"/> only for tests that must fail then.</param>
    public LineTracer(SceneMesh mesh, IRayScene scene, ImageFrame frame, int batch, int mostHalvings = MostHalvings)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)mostHalvings, (uint)MostHalvings, nameof(mostHalvings));
        _mostHalvings = mostHalvings;
        ArgumentOutOfRangeException.ThrowIfLessThan(batch, 2);
        _mesh = mesh;
        _scene = scene;
        _frame = frame;
        (double sine, double cosine) = Math.SinCos(frame.LookDirectionDegrees * Math.PI / 180);
        _across = new Vector3((float)sine, (float)cosine, 0);
        _along = new Vector3((float)cosine, (float)-sine, 0);
        double highest = Math.Min(mesh.HighestMetres + Room, frame.RadarHeightMetres);
        _layers = (int)Math.Max(1, Math.Ceiling((highest - frame.ReferenceHeightMetres) / LayerHeight));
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
        _waiting = [.. Enumerable.Range(0, MostHalvings).Select(_ => new List<Pair>())];
    }

    /// <summary>Memory that a tracer takes at most: its arrays, and lists that each grow to a batch.</summary>
    public static long GreatestBytes(int batch) => (long)batch * (
        (2 * (Unsafe.SizeOf<Ray>() + Unsafe.SizeOf<RayHit>())) + sizeof(double) + sizeof(bool) + (2 * sizeof(int))
        + (MostHalvings * Unsafe.SizeOf<Pair>()));

    /// <summary>Rays traced so far. A ray counts once for each layer it is traced in.</summary>
    public long Rays { get; private set; }

    /// <summary>Most pairs that ever waited at once.</summary>
    public int MostWaiting { get; private set; }

    /// <summary>Traces all rows of the sums.</summary>
    public Task TraceAsync(RowSums sums, CancellationToken ct) => TraceAsync(sums, sums.FirstRow, sums.Rows, ct);

    /// <inheritdoc/>
    public async Task TraceAsync(RowSums sums, int firstRow, int rows, CancellationToken ct)
    {
        _firstRow = firstRow;
        foreach (List<Pair> list in _waiting)
        {
            list.Clear();
        }

        int firstLine = firstRow * ImageFrame.Density;
        var planes = new LinePlane[rows * ImageFrame.Density];
        for (int i = 0; i < planes.Length; i++)
        {
            planes[i] = _frame.Line(firstLine + i);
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

                    Aim(count, line, planes[line], planes[line].AngleTo(_frame.TargetAcross(ray)));
                    _starts[count] = ray == first;
                    count++;
                    ray++;
                }

                if (count == 0)
                {
                    return;
                }

                await TraceBatchAsync(planes, count, ct).ConfigureAwait(false);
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
                    Aim(i, pair.Line, planes[pair.Line], (pair.Near.Angle + pair.Far.Angle) / 2);
                }

                await TraceBatchAsync(planes, count, ct).ConfigureAwait(false);
                for (int i = 0; i < count; i++)
                {
                    Pair pair = list[start + i];
                    Sample middle = Read(i, planes[pair.Line]);
                    Decide(sums, planes[pair.Line], pair with { Far = middle }, level + 1);
                    Decide(sums, planes[pair.Line], pair with { Near = middle }, level + 1);
                }

                list.RemoveRange(start, count);
            }

            MostWaiting = Math.Max(MostWaiting, _waiting.Sum(list => list.Count));
        }
    }

    private void Aim(int slot, int line, in LinePlane plane, double angle)
    {
        _rays[slot] = RayIn(_layers - 1, plane, angle);
        _angles[slot] = angle;
        _lineOfRay[slot] = line;
    }

    // The part of a ray in a layer. It starts there, not at the radar, where a float would be too coarse. In a
    // layer above the radar the ray has no length and hits nothing.
    private Ray RayIn(int layer, in LinePlane plane, double angle)
    {
        double bottom = _frame.ReferenceHeightMetres + (layer * LayerHeight);
        (double sine, double cosine) = Math.SinCos(angle);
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
    private async ValueTask TraceBatchAsync(LinePlane[] planes, int count, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _scene.TraceAsync(_rays.AsMemory(0, count), _hits.AsMemory(0, count), RayQuery.Nearest, ct)
            .ConfigureAwait(false);
        Rays += count;
        for (int layer = _layers - 2; layer >= 0; layer--)
        {
            int left = 0;
            for (int i = 0; i < count; i++)
            {
                if (_hits[i].IsMiss)
                {
                    _lowerSlots[left] = i;
                    _lowerRays[left] = RayIn(layer, planes[_lineOfRay[i]], _angles[i]);
                    left++;
                }
            }

            if (left == 0)
            {
                return;
            }

            ct.ThrowIfCancellationRequested();
            await _scene.TraceAsync(_lowerRays.AsMemory(0, left), _lowerHits.AsMemory(0, left), RayQuery.Nearest, ct)
                .ConfigureAwait(false);
            Rays += left;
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
        double echo = SurfaceBrightness.PerArea(_mesh.ClassOf(hit.PrimitiveId, east, north), cosine);
        return new Sample(_angles[slot], range, _frame.Column(plane, range), hit.PrimitiveId, (float)echo);
    }

    private void Decide(RowSums sums, in LinePlane plane, in Pair pair, int halvings)
    {
        (_, Sample a, Sample b) = pair;
        if (a.Primitive == RayHit.None && b.Primitive == RayHit.None)
        {
            return;
        }

        if (a.Primitive != RayHit.None && b.Primitive != RayHit.None && OnOneSurface(plane, a, b))
        {
            double range = (a.Range + b.Range) / 2;
            double area = _frame.LineSpacingMetres * range * Math.Abs(b.Angle - a.Angle);
            Spread(sums, plane, pair, (a.Echo + b.Echo) / 2 * area);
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
        int row = _firstRow + (pair.Line / ImageFrame.Density);
        (double from, double to) = (pair.Near.Column, pair.Far.Column);
        if (_frame.StartRangeMetres is not double start)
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
                double pixel = _frame.PixelArea(plane, start + ((column + 0.5) * _frame.SpacingMetres));
                sums.Add(row, low, high, echo * share / pixel);
            }
        }
    }

    private bool OnOneSurface(in LinePlane plane, in Sample a, in Sample b)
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

        // Of two surfaces in one plane a ray may report either. Taken as different they would leave gaps everywhere.
        Vector3 normalA = _mesh.NormalOf(a.Primitive);
        Vector3 normalB = _mesh.NormalOf(b.Primitive);
        if (Math.Abs(Vector3.Dot(normalA, normalB)) < ParallelCosine)
        {
            return false;
        }

        (double sineA, double cosineA) = Math.SinCos(a.Angle);
        (double sineB, double cosineB) = Math.SinCos(b.Angle);
        double across = (b.Range * sineB) - (a.Range * sineA);
        double up = (a.Range * cosineA) - (b.Range * cosineB);
        return Math.Abs(Off(normalA)) <= PlaneTolerance && Math.Abs(Off(normalB)) <= PlaneTolerance;

        double Off(Vector3 normal) => (Vector3.Dot(normal, _across) * across) + (normal.Z * up);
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
}
