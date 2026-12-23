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
    private readonly ConcurrentDictionary<WaterShape, string> _fingerprints = new();

    internal WaterSet(IReadOnlyList<WaterBody> water, SourcePlane plane)
    {
        Shapes = [.. water.OrderBy(body => body.Kind == WaterKind.Sea).ThenBy(body => body.Id.Value, StringComparer.Ordinal)
            .Select(body => new WaterShape(body, plane))];
        Bytes = Shapes.Sum(shape => shape.Bytes);
    }

    internal WaterShape[] Shapes { get; }

    internal ConcurrentDictionary<WaterShape, double?> Levels { get; } = new();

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

// The sets last used, up to a number of bytes.
internal sealed class WaterSets
{
    private readonly Lock _gate = new();
    private readonly LinkedList<((IElevationSource Source, string Water) Key, WaterSet Set)> _used = new();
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
        (IElevationSource, string) key = (source, WaterSet.Hash(water));
        lock (_gate)
        {
            if (Find(key) is { } kept)
            {
                return kept;
            }
        }

        var made = new WaterSet(water, plane);
        lock (_gate)
        {
            if (Find(key) is { } other)
            {
                return other;
            }

            // A set larger than the limit is not kept, and does not push the others out.
            if (made.Bytes <= Limit)
            {
                _used.AddFirst((key, made));
                _bytes += made.Bytes;
                while (_bytes > Limit)
                {
                    _bytes -= _used.Last!.Value.Set.Bytes;
                    _used.RemoveLast();
                }
            }
        }

        return made;
    }

    // Under the lock. A handful of sets at most, so a walk is enough.
    private WaterSet? Find((IElevationSource, string) key)
    {
        for (var node = _used.First; node is not null; node = node.Next)
        {
            if (node.Value.Key.Equals(key))
            {
                _used.Remove(node);
                _used.AddFirst(node);
                return node.Value.Set;
            }
        }

        return null;
    }
}
