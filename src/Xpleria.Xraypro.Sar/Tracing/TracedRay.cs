using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// One ray on its way through the scene, with the best hit so far.
/// </summary>
/// <remarks>
/// <para>
/// <b>The answer does not depend on the search structure.</b> The distance of a hit is limited to the interval in which
/// the ray crosses the triangle's own box. That interval comes from the same arithmetic as for the boxes of the tree,
/// and each of its steps is monotone, so a box around the triangle never starts later or ends earlier. A box that starts
/// beyond the best hit therefore holds no better one, and none at the same distance with a lower number.
/// </para>
/// <para>
/// <b>Nor does it depend on the rest of the scene.</b> The triangle's own box is widened only by its own size and the
/// ray's origin. The boxes of the tree are widened by the size of the whole scene, which is never less.
/// </para>
/// <para>
/// <b>No ray slips between two adjoining triangles.</b> The test is the watertight one of Woop, Benthin and Wald (2013).
/// Both triangles compute the same value for a shared edge, except for its sign. If it is exactly 0, that edge alone is
/// computed again in double precision, by both triangles.
/// A triangle seen exactly edge-on is not hit; in a closed surface its neighbours cover the ray.
/// </para>
/// </remarks>
internal struct TracedRay
{
    /// <summary>Boxes are widened by this part of the largest coordinate; the rounding of the triangle test is smaller.</summary>
    private const float Widening = 1f / (1 << 21);

    private const float SmallestComponent = 1e-30f;

    private readonly Vector128<float> _origin;
    private readonly Vector128<int> _axes;
    private readonly Vector128<float> _scale;
    private readonly Vector128<float> _shear;
    private readonly Vector128<float> _backwards;
    private readonly Vector128<float> _nearLimit;
    private readonly float _originSize;

    public TracedRay(in Ray ray, float sceneExtent)
    {
        Vector3 origin = ray.Origin;
        Vector3 direction = ray.Direction;
        Vector3 size = Vector3.Abs(direction);

        // The axis along which the ray runs fastest comes third.
        float x, y, z;
        if (size.Z >= size.X && size.Z >= size.Y)
        {
            _axes = Vector128.Create(0, 1, 2, 3);
            (x, y, z) = (direction.X, direction.Y, direction.Z);
        }
        else if (size.X >= size.Y)
        {
            _axes = Vector128.Create(1, 2, 0, 3);
            (x, y, z) = (direction.Y, direction.Z, direction.X);
        }
        else
        {
            _axes = Vector128.Create(2, 0, 1, 3);
            (x, y, z) = (direction.Z, direction.X, direction.Y);
        }

        _origin = origin.AsVector128();
        _scale = Vector128.Create(1, 1, 1 / z, 0);
        _shear = Vector128.Create(x / z, y / z, 0, 0);

        Vector3 inverse = new(Inverse(direction.X), Inverse(direction.Y), Inverse(direction.Z));
        InverseDirection = inverse.AsVector128();
        _backwards = Vector128.LessThan(InverseDirection, Vector128<float>.Zero);

        _originSize = Math.Max(Math.Abs(origin.X), Math.Max(Math.Abs(origin.Y), Math.Abs(origin.Z)));
        Vector128<float> signed = Widened(sceneExtent);
        NearOrigin = _origin + signed;
        FarOrigin = _origin - signed;
        _nearLimit = Vector128.Create(0, 0, 0, ray.MinimumDistance);

        MinimumDistance = ray.MinimumDistance;
        BestDistance = ray.MaximumDistance;
        _primitive = RayHit.None;
    }

    private uint _primitive;
    private float _u;
    private float _v;

    /// <summary>The origin, moved so that a box starts a little earlier.</summary>
    public Vector128<float> NearOrigin { get; }

    /// <summary>The origin, moved so that a box ends a little later.</summary>
    public Vector128<float> FarOrigin { get; }

    public Vector128<float> InverseDirection { get; }

    public float MinimumDistance { get; }

    /// <summary>Distance of the best hit so far, or the ray's greatest distance.</summary>
    public float BestDistance { get; private set; }

    public readonly bool HasHit => _primitive != RayHit.None;

    public readonly RayHit Result => HasHit ? new RayHit(BestDistance, _primitive, _u, _v) : RayHit.Miss;

    /// <summary>
    /// Whether the ray crosses a box at a distance that can still matter. The fourth elements of the corners must be
    /// finite, and 0 for speed: subnormal numbers are very slow on some processors.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Crosses(Vector128<float> low, Vector128<float> high, out float near) =>
        Crosses(low, high, NearOrigin, FarOrigin, out near, out float far) && near <= BestDistance;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool Crosses(
        Vector128<float> low, Vector128<float> high, Vector128<float> nearOrigin, Vector128<float> farOrigin,
        out float near, out float far)
    {
        Vector128<float> first = Vector128.ConditionalSelect(_backwards, high, low);
        Vector128<float> last = Vector128.ConditionalSelect(_backwards, low, high);
        Vector128<float> starts = (first - nearOrigin) * InverseDirection + _nearLimit;
        Vector128<float> ends = (last - farOrigin) * InverseDirection + Vector128.Create(0, 0, 0, float.PositiveInfinity);

        starts = Vector128.MaxNative(starts, Vector128.Shuffle(starts, Vector128.Create(2, 3, 0, 1)));
        ends = Vector128.MinNative(ends, Vector128.Shuffle(ends, Vector128.Create(2, 3, 0, 1)));
        near = Vector128.MaxNative(starts, Vector128.Shuffle(starts, Vector128.Create(1, 0, 3, 2))).ToScalar();
        far = Vector128.MinNative(ends, Vector128.Shuffle(ends, Vector128.Create(1, 0, 3, 2))).ToScalar();
        return near <= far;
    }

    /// <summary>Tests a triangle and keeps it if it is the best hit so far. The fourth elements must be finite.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Test(Vector128<float> first, Vector128<float> second, Vector128<float> third, uint primitive)
    {
        Vector128<float> a = Shear(first);
        Vector128<float> b = Shear(second);
        Vector128<float> c = Shear(third);

        float u = Edge(c, b);
        float v = Edge(a, c);
        float w = Edge(b, a);
        if ((u < 0 || v < 0 || w < 0) && (u > 0 || v > 0 || w > 0))
        {
            return;
        }

        float sum = u + v + w;
        if (sum == 0)
        {
            return;
        }

        float distance = (u * a.GetElement(2) + v * b.GetElement(2) + w * c.GetElement(2)) / sum;
        Vector128<float> low = Vector128.MinNative(Vector128.MinNative(first, second), third);
        Vector128<float> high = Vector128.MaxNative(Vector128.MaxNative(first, second), third);
        Vector128<float> size = Vector128.MaxNative(Vector128.Abs(low), Vector128.Abs(high));
        Vector128<float> signed = Widened(Math.Max(size.GetElement(0), Math.Max(size.GetElement(1), size.GetElement(2))));
        if (!Crosses(low, high, _origin + signed, _origin - signed, out float near, out float far))
        {
            return;
        }

        distance = Math.Min(Math.Max(distance, near), far);
        if (distance > MinimumDistance
            && (distance < BestDistance || (distance == BestDistance && HasHit && primitive < _primitive)))
        {
            BestDistance = distance;
            _primitive = primitive;
            _u = v / sum;
            _v = w / sum;
        }
    }

    // How far a box is widened whose largest coordinate is given, with the signs of the direction.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly Vector128<float> Widened(float extent)
    {
        float widening = Widening * (extent + _originSize);
        Vector128<float> wide = Vector128.Create(widening, widening, widening, 0);
        return Vector128.ConditionalSelect(_backwards, -wide, wide);
    }

    private static float Inverse(float component) =>
        Math.Abs(component) >= SmallestComponent ? 1 / component : MathF.CopySign(1 / SmallestComponent, component);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly Vector128<float> Shear(Vector128<float> corner)
    {
        Vector128<float> point = Vector128.ShuffleNative(corner - _origin, _axes);
        return point * _scale - Vector128.Shuffle(point, Vector128.Create(2, 2, 2, 2)) * _shear;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Edge(Vector128<float> p, Vector128<float> q)
    {
        float px = p.GetElement(0), py = p.GetElement(1), qx = q.GetElement(0), qy = q.GetElement(1);
        float value = px * qy - py * qx;
        return value != 0 ? value : (float)((double)px * qy - (double)py * qx);
    }
}
