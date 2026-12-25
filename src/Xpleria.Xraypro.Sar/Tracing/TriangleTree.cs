using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>Bounding volume hierarchy over triangles, built with the binned surface area heuristic (Wald 2007).</summary>
internal sealed class TriangleTree
{
    /// <summary>No path from the root is longer, whatever the triangles look like.</summary>
    public const int GreatestDepth = DepthOfHalving + 32;

    private const int DepthOfHalving = 48;
    private const int Bins = 16;
    private const int GreatestLeaf = 8;
    private const float StepCost = 1;
    private const float TriangleCost = 1;
    private const int TrianglesBetweenCancellationChecks = 4096;

    private readonly Node[] _nodes;
    private readonly Vector3[] _corners;
    private readonly uint[] _primitives;

    public TriangleTree(RayGeometry geometry, CancellationToken ct)
    {
        int count = geometry.Indices.Length / 3;
        var builder = new Builder(geometry, count, ct);
        _nodes = builder.Build();

        _corners = new Vector3[3 * count];
        _primitives = new uint[count];
        ReadOnlySpan<Vector3> vertices = geometry.Vertices.Span;
        ReadOnlySpan<uint> indices = geometry.Indices.Span;
        for (int i = 0; i < count; i++)
        {
            int triangle = builder.Order[i];
            _primitives[i] = (uint)triangle;
            for (int corner = 0; corner < 3; corner++)
            {
                _corners[3 * i + corner] = vertices[(int)indices[3 * triangle + corner]];
            }
        }

        Vector3 extent = Vector3.Max(Vector3.Abs(_nodes[0].Low), Vector3.Abs(_nodes[0].High));
        Extent = Math.Max(extent.X, Math.Max(extent.Y, extent.Z));
    }

    /// <summary>Memory of the finished tree.</summary>
    public long SizeBytes => ((long)_nodes.Length * Unsafe.SizeOf<Node>()) + ((long)_corners.Length * Unsafe.SizeOf<Vector3>())
        + ((long)_primitives.Length * sizeof(uint));

    /// <summary>The most that a tree over so many triangles can take: one triangle in each leaf.</summary>
    public static long GreatestBytes(long triangles) => triangles == 0
        ? 0
        : (((2 * triangles) - 1) * Unsafe.SizeOf<Node>()) + (triangles * ((3L * Unsafe.SizeOf<Vector3>()) + sizeof(uint)));

    /// <summary>The largest coordinate, without its sign.</summary>
    public float Extent { get; }

    public void Trace(ref TracedRay ray, bool any, Span<Waiting> stack)
    {
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        ref Vector3 corners = ref MemoryMarshal.GetArrayDataReference(_corners);
        if (!nodes.IsCrossedBy(ray, out _))
        {
            return;
        }

        int waiting = 0;
        int current = 0;
        while (true)
        {
            ref Node node = ref Unsafe.Add(ref nodes, current);
            if (node.Count == 0)
            {
                bool left = Unsafe.Add(ref nodes, node.First).IsCrossedBy(ray, out float leftNear);
                bool right = Unsafe.Add(ref nodes, node.First + 1).IsCrossedBy(ray, out float rightNear);
                if (left && right)
                {
                    bool leftFirst = leftNear <= rightNear;
                    stack[waiting++] = new Waiting(leftFirst ? node.First + 1 : node.First, Math.Max(leftNear, rightNear));
                    current = leftFirst ? node.First : node.First + 1;
                    continue;
                }

                if (left || right)
                {
                    current = left ? node.First : node.First + 1;
                    continue;
                }
            }
            else
            {
                for (int i = node.First; i < node.First + node.Count; i++)
                {
                    ref Vector3 corner = ref Unsafe.Add(ref corners, 3 * i);
                    ray.Test(
                        corner.AsVector128(),
                        Unsafe.Add(ref corner, 1).AsVector128(),
                        Unsafe.Add(ref corner, 2).AsVector128(),
                        _primitives[i]);
                }

                if (any && ray.HasHit)
                {
                    return;
                }
            }

            do
            {
                if (waiting == 0)
                {
                    return;
                }
            }
            while (stack[--waiting].Near > ray.BestDistance);
            current = stack[waiting].Node;
        }
    }

    /// <summary>A node that is still to be visited, and where the ray enters it.</summary>
    public readonly record struct Waiting(int Node, float Near);

    /// <summary>A leaf holds <see cref="Count"/> triangles from <see cref="First"/>; an inner node has two children there.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Node
    {
        public Vector3 Low;
        public int First;
        public Vector3 High;
        public int Count;

        // The integers are read as the fourth elements and must be cleared: as numbers they are subnormal, and some
        // processors need 200 ns for one operation with such a number.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool IsCrossedBy(in TracedRay ray, out float near)
        {
            Vector128<float> corner = Vector128.Create(-1, -1, -1, 0).AsSingle();
            return ray.Crosses(
                Unsafe.As<Vector3, Vector128<float>>(ref Unsafe.AsRef(in Low)) & corner,
                Unsafe.As<Vector3, Vector128<float>>(ref Unsafe.AsRef(in High)) & corner,
                out near);
        }
    }

    private struct Box()
    {
        public Vector3 Low = new(float.PositiveInfinity);
        public Vector3 High = new(float.NegativeInfinity);

        public void Add(in Box other)
        {
            Low = Vector3.Min(Low, other.Low);
            High = Vector3.Max(High, other.High);
        }

        public void Add(Vector3 point)
        {
            Low = Vector3.Min(Low, point);
            High = Vector3.Max(High, point);
        }

        public readonly float HalfSurface()
        {
            Vector3 size = High - Low;
            return size.X * size.Y + size.Y * size.Z + size.Z * size.X;
        }
    }

    private sealed class Builder
    {
        private readonly Box[] _boxes;
        private readonly Vector3[] _centres;
        private readonly Node[] _nodes;
        private readonly CancellationToken _ct;
        private int _used = 1;

        public Builder(RayGeometry geometry, int count, CancellationToken ct)
        {
            _ct = ct;
            _boxes = new Box[count];
            _centres = new Vector3[count];
            _nodes = new Node[2 * count - 1];
            Order = new int[count];
            ReadOnlySpan<Vector3> vertices = geometry.Vertices.Span;
            ReadOnlySpan<uint> indices = geometry.Indices.Span;
            for (int i = 0; i < count; i++)
            {
                var box = new Box();
                box.Add(vertices[(int)indices[3 * i]]);
                box.Add(vertices[(int)indices[3 * i + 1]]);
                box.Add(vertices[(int)indices[3 * i + 2]]);
                _boxes[i] = box;
                _centres[i] = 0.5f * box.Low + 0.5f * box.High;
                Order[i] = i;
            }
        }

        /// <summary>The triangles in the order of the leaves.</summary>
        public int[] Order { get; }

        public Node[] Build()
        {
            Build(0, 0, Order.Length, 0);
            return _nodes.AsSpan(0, _used).ToArray();
        }

        private void Build(int node, int first, int count, int depth)
        {
            if (count >= TrianglesBetweenCancellationChecks)
            {
                _ct.ThrowIfCancellationRequested();
            }

            var box = new Box();
            var centres = new Box();
            foreach (int triangle in Order.AsSpan(first, count))
            {
                box.Add(_boxes[triangle]);
                centres.Add(_centres[triangle]);
            }

            int left = count == 1 ? 0 : Split(first, count, depth, box, centres);
            _nodes[node] = new Node { Low = box.Low, High = box.High, First = first, Count = count };
            if (left == 0)
            {
                return;
            }

            int children = _used;
            _used += 2;
            _nodes[node].First = children;
            _nodes[node].Count = 0;
            Build(children, first, left, depth + 1);
            Build(children + 1, first + left, count - left, depth + 1);
        }

        /// <summary>Orders the triangles into two groups. Returns the size of the first, or 0 for a leaf.</summary>
        private int Split(int first, int count, int depth, in Box box, in Box centres)
        {
            // Badly placed triangles could make a path as long as their number. Halving ends it.
            if (depth >= DepthOfHalving)
            {
                return count <= GreatestLeaf ? 0 : count / 2;
            }

            Vector3 size = centres.High - centres.Low;
            float bestCost = float.PositiveInfinity;
            int bestAxis = -1;
            int bestBin = 0;
            Span<Box> boxes = stackalloc Box[Bins];
            Span<int> counts = stackalloc int[Bins];
            Span<float> rightCosts = stackalloc float[Bins];
            for (int axis = 0; axis < 3; axis++)
            {
                if (!(size[axis] > 0))
                {
                    continue;
                }

                boxes.Fill(new Box());
                counts.Clear();
                float low = centres.Low[axis];
                float scale = Bins / size[axis];
                foreach (int triangle in Order.AsSpan(first, count))
                {
                    int bin = Bin(_centres[triangle][axis], low, scale);
                    boxes[bin].Add(_boxes[triangle]);
                    counts[bin]++;
                }

                var right = new Box();
                int rightCount = 0;
                for (int bin = Bins - 1; bin > 0; bin--)
                {
                    right.Add(boxes[bin]);
                    rightCount += counts[bin];
                    rightCosts[bin] = rightCount == 0 ? 0 : rightCount * right.HalfSurface();
                }

                var left = new Box();
                int leftCount = 0;
                for (int bin = 1; bin < Bins; bin++)
                {
                    left.Add(boxes[bin - 1]);
                    leftCount += counts[bin - 1];
                    if (leftCount == 0 || leftCount == count)
                    {
                        continue;
                    }

                    float cost = leftCount * left.HalfSurface() + rightCosts[bin];
                    if (cost < bestCost)
                    {
                        (bestCost, bestAxis, bestBin) = (cost, axis, bin);
                    }
                }
            }

            if (bestAxis < 0)
            {
                return count <= GreatestLeaf ? 0 : count / 2;
            }

            float surface = box.HalfSurface();
            if (count <= GreatestLeaf && StepCost * surface + TriangleCost * bestCost >= TriangleCost * count * surface)
            {
                return 0;
            }

            Span<int> order = Order.AsSpan(first, count);
            float bestLow = centres.Low[bestAxis];
            float bestScale = Bins / size[bestAxis];
            int split = 0;
            for (int i = 0; i < order.Length; i++)
            {
                if (Bin(_centres[order[i]][bestAxis], bestLow, bestScale) < bestBin)
                {
                    (order[split], order[i]) = (order[i], order[split]);
                    split++;
                }
            }

            return split;
        }

        // For centres that almost coincide the product can be infinite or NaN, which .NET 8 turns into the smallest int.
        // Any bin is right then, because the tree's shape does not change a hit.
        private static int Bin(float centre, float low, float scale) =>
            Math.Clamp((int)((centre - low) * scale), 0, Bins - 1);
    }
}
