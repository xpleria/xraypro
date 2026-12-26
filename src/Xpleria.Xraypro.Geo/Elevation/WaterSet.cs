using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

// What a build derives from a list of water bodies and one elevation source: the shapes, and the levels
// found so far. Neither depends on the requested area or the step, only on the bodies and the source.
internal sealed class WaterSet
{
    // Roughly what a shape's fingerprint and levels take.
    private const long BytesForLevels = 400;

    private readonly ConcurrentDictionary<WaterShape, string> _fingerprints = new();

    internal WaterSet(IReadOnlyList<WaterBody> water, SourcePlane plane)
    {
        Shapes = [.. water.OrderBy(body => body.Kind == WaterKind.Sea).ThenBy(body => body.Id.Value, StringComparer.Ordinal)
            .Select(body => new WaterShape(body, plane))];
        Bytes = Shapes.Sum(shape => shape.Bytes + BytesForLevels);
    }

    internal WaterShape[] Shapes { get; }

    internal ConcurrentDictionary<WaterShape, double?> Levels { get; } = new();

    // By the outermost body, whose level those inside it take.
    internal ConcurrentDictionary<WaterShape, double?> HostLevels { get; } = new();

    internal long Bytes { get; }

    internal string Fingerprint(WaterShape shape) => _fingerprints.GetOrAdd(shape, static s => Hash([s.Body], false));

    // Of everything a shape and a level are made from. Without names it is the key of a stored level.
    internal static string Hash(IReadOnlyList<WaterBody> water, bool named = true)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (WaterBody body in water)
        {
            if (named)
            {
                byte[] id = Encoding.UTF8.GetBytes(body.Id.Value);
                hash.AppendData(BitConverter.GetBytes(id.Length));
                hash.AppendData(id);
                hash.AppendData(BitConverter.GetBytes((int)body.Kind));
                hash.AppendData(BitConverter.GetBytes(body.Islands.Length));
            }

            foreach (ImmutableArray<GeoPoint> ring in body.Islands.Prepend(body.Outline))
            {
                hash.AppendData(BitConverter.GetBytes(ring.Length));
                hash.AppendData(MemoryMarshal.AsBytes(ring.AsSpan()));
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

// The sets and the single levels last used, together up to a number of bytes. A level is kept apart from its set
// too, because another area has another set with the same bodies in it.
internal sealed class WaterSets
{
    // Roughly what an entry takes beside its content.
    private const long BytesForEntry = 300;

    private readonly Lock _gate = new();
    private readonly LinkedList<(object Key, object? Value, long Bytes)> _used = new();
    private readonly Dictionary<object, LinkedListNode<(object Key, object? Value, long Bytes)>> _places = [];
    private long _bytes;

    internal long Limit { get; set; } = 64L << 20;

    internal long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    internal WaterSet Of(IElevationSource source, SourcePlane plane, IReadOnlyList<WaterBody> water)
    {
        var key = new SetKey(source, WaterSet.Hash(water));
        if (TryFind(key, out object? kept))
        {
            return (WaterSet)kept!;
        }

        var made = new WaterSet(water, plane);
        return (WaterSet)Keep(key, made, made.Bytes)!;
    }

    internal bool TryLevel(LevelKey key, out double? level)
    {
        bool found = TryFind(key, out object? kept);
        level = (double?)kept;
        return found;
    }

    internal void KeepLevel(LevelKey key, double? level) => Keep(key, level, 2L * key.Shapes.Length);

    private bool TryFind(object key, out object? value)
    {
        lock (_gate)
        {
            if (!_places.TryGetValue(key, out var node))
            {
                value = null;
                return false;
            }

            _used.Remove(node);
            _used.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
    }

    // Gives what is used from now on: another request may have been faster.
    private object? Keep(object key, object? value, long content)
    {
        long bytes = content + BytesForEntry;
        lock (_gate)
        {
            if (_places.TryGetValue(key, out var other))
            {
                return other.Value.Value;
            }

            // What is larger than the limit is not kept, and does not push the others out.
            if (bytes <= Limit)
            {
                _places[key] = _used.AddFirst((key, value, bytes));
                _bytes += bytes;
                while (_bytes > Limit)
                {
                    (object last, _, long freed) = _used.Last!.Value;
                    _used.RemoveLast();
                    _places.Remove(last);
                    _bytes -= freed;
                }
            }

            return value;
        }
    }

    /// <summary>A level depends on the source, the body and the outlines of the body and of the water beside it.</summary>
    internal sealed record LevelKey(IElevationSource Source, FeatureId Water, string Shapes);

    private sealed record SetKey(IElevationSource Source, string Water);
}
