using System.Numerics;

namespace Xpleria.Xraypro.Sar.Tracing;

internal sealed class ProcessorRayScene : IRayScene
{
    private const int RaysBetweenCancellationChecks = 1024;

    private TriangleTree? _triangles;
    private HeightPyramid? _terrain;
    private readonly float _extent;

    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running;
    private bool _disposed;

    public ProcessorRayScene(RayGeometry geometry, CancellationToken ct)
    {
        if (geometry.Indices.Length > 0)
        {
            _triangles = new TriangleTree(geometry, ct);
            _extent = _triangles.Extent;
        }

        if (geometry.Terrain is { } terrain)
        {
            _terrain = new HeightPyramid(terrain, (uint)(geometry.Indices.Length / 3), ct);
            _extent = Math.Max(_extent, _terrain.Extent);
        }

        SizeBytes = (_triangles?.SizeBytes ?? 0) + (_terrain?.SizeBytes ?? 0);
    }

    /// <summary>The most that a prepared scene can take, known before it is prepared.</summary>
    public static long GreatestBytes(RayGeometry geometry) => TriangleTree.GreatestBytes(geometry.Indices.Length / 3)
        + (geometry.Terrain is { } terrain ? HeightPyramid.BytesFor(terrain.Rows, terrain.Columns) : 0);

    public int PreferredBatchSize => 32_768;

    public long SizeBytes { get; }

    public ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
    {
        if (hits.Length < rays.Length)
        {
            throw new ArgumentException("There must be room for one hit per ray.", nameof(hits));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _running++;
        }

        try
        {
            return Trace(rays.Span, hits.Span, query == RayQuery.AnyHit, ct)
                ? ValueTask.CompletedTask
                : ValueTask.FromCanceled(ct);
        }
        finally
        {
            lock (_gate)
            {
                _running--;
                FreeIfUnused();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
            FreeIfUnused();
        }

        return new ValueTask(_idle.Task);
    }

    // Called inside the lock. The caller may keep the scene object, so the large arrays are let go here.
    private void FreeIfUnused()
    {
        if (_disposed && _running == 0)
        {
            _triangles = null;
            _terrain = null;
            _idle.TrySetResult();
        }
    }

    private bool Trace(ReadOnlySpan<Ray> rays, Span<RayHit> hits, bool any, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return false;
        }

        Span<TriangleTree.Waiting> nodes = stackalloc TriangleTree.Waiting[TriangleTree.GreatestDepth];
        Span<HeightPyramid.Waiting> blocks = stackalloc HeightPyramid.Waiting[HeightPyramid.GreatestStack];

        for (int i = 0; i < rays.Length; i++)
        {
            if (i % RaysBetweenCancellationChecks == RaysBetweenCancellationChecks - 1 && ct.IsCancellationRequested)
            {
                return false;
            }

            CheckRay(rays[i]);
            var ray = new TracedRay(rays[i], _extent);
            _triangles?.Trace(ref ray, any, nodes);
            if (_terrain is not null && !(any && ray.HasHit))
            {
                _terrain.Trace(ref ray, any, blocks);
            }

            hits[i] = ray.Result;
        }

        return true;
    }

    [System.Diagnostics.Conditional("DEBUG")]
    private static void CheckRay(in Ray ray)
    {
        // Written so that NaN fails every condition.
        bool valid = float.IsFinite(ray.Origin.X) && float.IsFinite(ray.Origin.Y) && float.IsFinite(ray.Origin.Z)
            && Math.Abs(ray.Direction.Length() - 1) <= 2e-6f
            && ray.MinimumDistance >= 0 && float.IsFinite(ray.MinimumDistance) && float.IsFinite(ray.MaximumDistance);
        if (!valid)
        {
            throw new ArgumentException($"Not a valid ray: {ray}.");
        }
    }
}
