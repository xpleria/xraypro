using System.Runtime.ExceptionServices;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

public sealed partial class PbfMapSource
{
    // How many tiles are parsed at once, at most.
    internal int ParseThreads { get; init; } = Math.Min(4, Environment.ProcessorCount);

    // For tests: called after each tile that was parsed.
    internal Action? TileParsed { get; set; }

    // The bytes that the parsed tiles in memory take, as estimated.
    internal long HeldBytes => _tiles.Bytes;

    // What the layers need of the tiles of these keys, in the order of the keys. The rest is let go tile by tile:
    // of a wide area it is far more than the cache may keep. Tiles in memory are taken first, so that
    // parsing the others does not drop one that this request needs.
    private OsmObject[][] Fetch(Prepared prepared, IReadOnlyList<string> keys, MapLayers layers, CancellationToken ct)
    {
        var parsed = new OsmObject[keys.Count][];
        var missing = new List<int>();
        for (int i = 0; i < keys.Count; i++)
        {
            if (_tiles.TryGet(keys[i], out OsmObject[] tile))
            {
                parsed[i] = Needed(tile);
            }
            else
            {
                missing.Add(i);
            }
        }

        // Each tile has its own place in the result, so the order in which they are finished does not matter.
        var options = new ParallelOptions { MaxDegreeOfParallelism = ParseThreads, CancellationToken = ct };
        try
        {
            Parallel.ForEach(missing, options, i => parsed[i] = Needed(Parse(prepared, keys[i])));
        }
        catch (AggregateException error)
        {
            ExceptionDispatchInfo.Throw(error.InnerExceptions[0]);
        }

        return parsed;

        OsmObject[] Needed(OsmObject[] tile) => HoldEverything ? tile : OsmFeatures.Needed(tile, layers);
    }

    // Parses a whole tile and keeps it. Nothing changes the objects of a tile after this.
    private OsmObject[] Parse(Prepared prepared, string key)
    {
        byte[]? bytes = null;
        if (prepared.Folder is null)
        {
            prepared.Memory!.TryGetValue(key, out bytes);
        }
        else
        {
            string path = Path.Combine(prepared.Folder, key + ".pbf");
            bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        OsmObject[] tile = bytes is null ? [] : ReadTile(prepared.Folder, key, bytes);
        _tiles.Add(key, tile, Estimate(key, tile));
        TileParsed?.Invoke();
        return tile;
    }

    // The objects of one stored tile, as they were before writing.
    private OsmObject[] ReadTile(string? folder, string key, byte[] bytes)
    {
        try
        {
            OsmObject[] objects = PbfReader.ReadAll(bytes);
            return objects.Length > 0 ? objects : throw new InvalidDataException("It holds no object.");
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            string advice = folder is null ? "" : $"; delete the folder {folder} and ask again";
            throw new DataUnavailableException(Descriptor.Id, $"the map tile {key}.pbf cannot be read{advice}.", false, error);
        }
    }

    // Reads every stored tile, past the cache, and returns how many there are. For measurements and tests.
    internal async Task<int> ReadEveryTileAsync(CancellationToken ct)
    {
        Prepared prepared = await PreparedAsync(ct).ConfigureAwait(false);
        int read = 0;
        foreach (string key in prepared.Folder is null
            ? prepared.Memory!.Keys.Order(StringComparer.Ordinal)
            : Directory.EnumerateFiles(prepared.Folder, "*.pbf").Select(p => Path.GetFileNameWithoutExtension(p)!)
                .Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            ReadTile(prepared.Folder, key,
                prepared.Folder is null ? prepared.Memory![key] : File.ReadAllBytes(Path.Combine(prepared.Folder, key + ".pbf")));
            read++;
        }

        return read;
    }

    // What the objects of a tile take in memory, from the sizes of their fields on a 64 bit runtime.
    private static long Estimate(string key, OsmObject[] tile)
    {
        static long Text(string text) => 24 + (2L * text.Length);

        long bytes = 128 + Text(key);
        foreach (OsmObject item in tile)
        {
            bytes += 8 + 48;
            if (item.Tags.Count > 0)
            {
                bytes += 24 + 24;
                foreach (OsmTag tag in item.Tags)
                {
                    bytes += 16 + Text(tag.Key) + Text(tag.Value);
                }
            }

            switch (item)
            {
                case OsmWay way:
                    bytes += 24 + (8L * way.Nodes.Length);
                    break;
                case OsmRelation relation:
                    bytes += 24;
                    foreach (OsmMember member in relation.Members)
                    {
                        bytes += 24 + Text(member.Role);
                    }

                    break;
            }
        }

        return bytes;
    }

    // The least recently used tile is dropped first. Safe for requests at the same time.
    private sealed class TileCache
    {
        private readonly Lock _gate = new();
        private readonly LinkedList<(string Key, OsmObject[] Tile, long Bytes)> _used = new();
        private readonly Dictionary<string, LinkedListNode<(string Key, OsmObject[] Tile, long Bytes)>> _byKey =
            new(StringComparer.Ordinal);

        private long _bytes;

        public long Limit { get; set; }

        public long Bytes
        {
            get
            {
                lock (_gate)
                {
                    return _bytes;
                }
            }
        }

        public bool TryGet(string key, out OsmObject[] tile)
        {
            lock (_gate)
            {
                if (!_byKey.TryGetValue(key, out LinkedListNode<(string Key, OsmObject[] Tile, long Bytes)>? node))
                {
                    tile = [];
                    return false;
                }

                _used.Remove(node);
                _used.AddFirst(node);
                tile = node.Value.Tile;
                return true;
            }
        }

        public void Add(string key, OsmObject[] tile, long bytes)
        {
            lock (_gate)
            {
                // A tile larger than the limit is not kept, and does not push the others out.
                if (bytes > Limit || _byKey.ContainsKey(key))
                {
                    return;
                }

                _byKey[key] = _used.AddFirst((key, tile, bytes));
                _bytes += bytes;
                while (_bytes > Limit)
                {
                    (string oldest, _, long freed) = _used.Last!.Value;
                    _used.RemoveLast();
                    _byKey.Remove(oldest);
                    _bytes -= freed;
                }
            }
        }
    }
}
