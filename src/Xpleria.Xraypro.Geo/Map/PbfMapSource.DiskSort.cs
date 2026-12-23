using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

// The sort on disk: its memory does not grow with the nodes and ways of the extract. Every node goes to
// a file in the order of its id; each way looks its nodes up there and is appended to the spool file of
// every tile it reaches. The tiles are then built one at a time from their spools. Relations, the boxes
// of their member ways and one spooled tile are held in memory.
public sealed partial class PbfMapSource
{
    private const byte NodeRecord = 1;
    private const byte WayRecord = 2;
    private const byte RelationRecord = 3;
    private const byte PointRecord = 4;

    // For tests: the sizes of the block cache, of one block and of the appends collected before writing.
    internal long CacheBytes { get; set; } = 256L << 20;

    internal int BlockRecords { get; set; } = 4096;

    internal int BatchBytes { get; set; } = 64 << 20;

    // For tests: keeps the temporary files until the sort ends.
    internal bool KeepSortFiles { get; set; }

    private void SortToFolder(string done, DataCredit credit, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_cacheFolder!);
            RemoveLeftovers(_cacheFolder!);

            // Written beside and moved at the end, so that a half sorted folder is never taken. The lock
            // is taken before the folder exists and tells other processes that this sort is running.
            string work = done + ".tmp-" + Guid.NewGuid().ToString("N");
            string mark = work + ".lock";
            try
            {
                using (new FileStream(mark, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    try
                    {
                        Directory.CreateDirectory(work);
                        GeoBounds? box = SortInside(work, ct);
                        File.WriteAllText(Path.Combine(work, "box.json"), JsonSerializer.Serialize(box));
                        File.WriteAllText(Path.Combine(work, "credit.json"), JsonSerializer.Serialize(credit));
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            Directory.Move(work, done);
                        }
                        catch (IOException) when (Directory.Exists(done))
                        {
                            // Another process was faster; its tiles are the same.
                        }
                    }
                    finally
                    {
                        if (Directory.Exists(work))
                        {
                            Directory.Delete(work, true);
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    File.Delete(mark);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Removed by the next sort.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DataUnavailableException(
                Descriptor.Id,
                $"the map tiles could not be written to the cache folder; check its free space and rights. {error.Message}",
                true,
                error);
        }
    }

    // What a sort that crashed has left behind: its folder, its lock or both. A running sort holds its
    // lock and is left alone. Where files cannot be locked, nobody can tell, and nothing is removed.
    private static void RemoveLeftovers(string cacheFolder)
    {
        if (!LocksWork(cacheFolder))
        {
            return;
        }

        IEnumerable<string> marks = Directory.GetDirectories(cacheFolder, "map-*.tmp-*").Select(f => f + ".lock")
            .Concat(Directory.GetFiles(cacheFolder, "map-*.lock"))
            .Distinct(StringComparer.Ordinal).ToArray();
        foreach (string mark in marks)
        {
            string folder = mark[..^".lock".Length];
            try
            {
                using (new FileStream(mark, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                {
                    if (Directory.Exists(folder))
                    {
                        Directory.Delete(folder, true);
                    }
                }

                File.Delete(mark);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // In use, or removed by another process in this moment.
            }
        }
    }

    // Whether a second exclusive opening of a file is refused. Some file systems and settings allow it.
    private static bool LocksWork(string cacheFolder)
    {
        string probe = Path.Combine(cacheFolder, "probe-" + Guid.NewGuid().ToString("N"));
        using var held = new FileStream(
            probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            using var again = new FileStream(probe, FileMode.Open, FileAccess.Write, FileShare.None);
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private GeoBounds? SortInside(string work, CancellationToken ct)
    {
        SortStarts?.Invoke(ct);
        GeoBounds? header;
        using (ExtractStream first = ExtractStream.Open(_file, Descriptor.Id))
        {
            header = PbfHeader.ReadBounds(first);
        }

        string temporary = Path.Combine(work, "sort");
        Directory.CreateDirectory(temporary);
        var laps = new Laps(Trace, "sort");

        // For a measuring run: the size of the sort's own files, and the most seen.
        long now = 0, most = 0;
        void Size(string at)
        {
            if (Trace is null)
            {
                return;
            }

            now = new DirectoryInfo(work).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
            most = Math.Max(most, now);
            Trace(FormattableString.Invariant($"  sort files after {at}: {now} bytes"));
        }

        void Used(params string[] files)
        {
            foreach (string file in KeepSortFiles ? [] : files)
            {
                File.Delete(file);
            }
        }

        using ExtractStream stream = ExtractStream.Open(_file, Descriptor.Id);
        using var source = new PBFOsmStreamSource(stream);
        var relations = new Dictionary<long, Relation>();
        var memberBoxes = new Dictionary<long, Box?>();
        while (source.MoveNext(true, true, false))
        {
            ct.ThrowIfCancellationRequested();
            if (source.Current() is Relation relation && relation.Id is long id && Relevant(relation.Tags))
            {
                relations[id] = relation;
                foreach (RelationMember member in (relation.Members ?? []).Where(m => m.Type == OsmGeoType.Way))
                {
                    memberBoxes[member.Id] = null;
                }
            }
        }

        laps.Done("relations");
        var spool = new Spool(temporary, BatchBytes);
        string nodeFile = Path.Combine(temporary, "nodes");
        string tagFile = Path.Combine(temporary, "tags");
        string tagIndex = Path.Combine(temporary, "tag-index");
        source.Reset();
        SortNodes(source, spool, nodeFile, tagFile, tagIndex, Descriptor.Id, ct);
        laps.Done("nodes");
        Size("the nodes");

        string memberFile = Path.Combine(temporary, "members");
        var memberWays = new HashSet<long>();
        var coasts = new List<ImmutableArray<GeoPoint>>();
        long looking = 0;
        using (var nodes = new Records(nodeFile, BlockRecords, CacheBytes))
        using (var index = new Records(tagIndex, BlockRecords, BlockRecords * 16L * 16))
        using (var tags = new BinaryReader(File.OpenRead(tagFile), Encoding.UTF8))
        using (var members = new BinaryWriter(File.Create(memberFile), Encoding.UTF8))
        {
            source.Reset();
            while (source.MoveNext(true, false, true))
            {
                ct.ThrowIfCancellationRequested();
                if (source.Current() is not Way way || way.Id is not long id)
                {
                    continue;
                }

                bool member = memberBoxes.ContainsKey(id);
                bool relevant = Relevant(way.Tags);
                if (!member && !relevant)
                {
                    continue;
                }

                if (IsCoast(way.Tags))
                {
                    AddCoast(coasts, way.Nodes ?? [], node => nodes.TryFind(node, out long at)
                        ? new GeoPoint(Degrees((int)at), Degrees((int)(at >> 32))) : null);
                }

                long asked = Stopwatch.GetTimestamp();
                (byte[] chunk, Box? box) = Chunk(way, id, nodes, index, tags);
                looking += Stopwatch.GetTimestamp() - asked;
                if (relevant && box is Box own)
                {
                    foreach (string key in TileKeys(own, way.Tags))
                    {
                        spool.Add(key, chunk);
                    }
                }

                if (member && memberWays.Add(id))
                {
                    memberBoxes[id] = box;
                    members.Write(id);
                    members.Write(chunk.Length);
                    members.Write(chunk);
                }
            }
        }

        laps.Done("ways");
        Trace?.Invoke(FormattableString.Invariant(
            $"  in the ways: node look-ups and way records {(double)looking / Stopwatch.Frequency:F2} s; so far {spool.Cost}"));
        Size("the ways");
        Used(nodeFile, tagFile, tagIndex);
        File.WriteAllBytes(Path.Combine(work, CoastFile), CoastBytes(coasts, header));
        laps.Done("coast and sea states");
        PlaceRelations(relations, memberBoxes, spool, memberFile, ct);
        spool.Flush();
        laps.Done("relations into the spools");
        Trace?.Invoke(FormattableString.Invariant($"  after the relations: {spool.Cost}"));
        Size("the relations");
        Used(memberFile);
        now = Trace is null ? 0 : new DirectoryInfo(work).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        long building = 0, summing = 0, bytes = 0;
        var summaries = new Summaries();
        foreach (string key in spool.Keys)
        {
            ct.ThrowIfCancellationRequested();
            long from = Stopwatch.GetTimestamp();
            byte[] tile = BuildTile(Path.Combine(temporary, key));
            File.WriteAllBytes(Path.Combine(work, key + ".pbf"), tile);
            long built = Stopwatch.GetTimestamp();
            summaries.Add(key, tile, ct);
            building += built - from;
            summing += Stopwatch.GetTimestamp() - built;
            bytes += tile.Length;

            string spooled = Path.Combine(temporary, key);
            now += tile.Length;
            most = Math.Max(most, now);
            now -= Trace is null || KeepSortFiles ? 0 : new FileInfo(spooled).Length;
            Used(spooled);
        }

        laps.Done("all tiles");
        Trace?.Invoke(FormattableString.Invariant(
            $"  sort of {spool.Keys.Count} tiles, {bytes} bytes: building them {(double)building / Stopwatch.Frequency:F2} s, summaries {(double)summing / Stopwatch.Frequency:F2} s"));

        File.WriteAllBytes(Path.Combine(work, SummaryFile), summaries.ToBytes());

        if (Trace is not null)
        {
            Size("the summary file");
            Trace(FormattableString.Invariant(
                $"  sort temporary files left: {Directory.GetFiles(temporary).Length}"));
            Trace(FormattableString.Invariant(
                $"  sort files at the most: {most} bytes, {(double)most / new FileInfo(_file).Length:F1} times the extract"));
        }

        Directory.Delete(temporary, true);
        laps.Done("summary file and clearing up");
        return header;
    }

    // Writes every node in the order of its id, and the tagged points into their tiles.
    private static void SortNodes(
        PBFOsmStreamSource source, Spool spool, string nodeFile, string tagFile, string tagIndex, string sourceId,
        CancellationToken ct)
    {
        using var nodes = new BinaryWriter(File.Create(nodeFile));
        using var tags = new BinaryWriter(File.Create(tagFile), Encoding.UTF8);
        using var index = new BinaryWriter(File.Create(tagIndex));
        long last = long.MinValue;
        while (source.MoveNext(false, true, true))
        {
            ct.ThrowIfCancellationRequested();
            if (source.Current() is not Node node || node.Id is not long id
                || node.Latitude is not double north || node.Longitude is not double east)
            {
                continue;
            }

            if (id <= last)
            {
                throw new DataUnavailableException(
                    sourceId,
                    FormattableString.Invariant(
                        $"the nodes of the extract are not sorted by id (node {id} follows {last}); sort the file with `osmium sort`."),
                    false);
            }

            last = id;
            int latitude = (int)Math.Round(north * 1e7), longitude = (int)Math.Round(east * 1e7);
            nodes.Write(id);
            nodes.Write(latitude);
            nodes.Write(longitude);
            if (node.Tags is { Count: > 0 } && Relevant(node.Tags))
            {
                index.Write(id);
                index.Write(tags.BaseStream.Position);
                WriteTags(tags, node.Tags);
                byte[] record = NodeBytes(PointRecord, id, latitude, longitude, node.Tags);
                foreach (string key in TileKeys(Box.Add(null, Degrees(latitude), Degrees(longitude)), null))
                {
                    spool.Add(key, record);
                }
            }
        }
    }

    // A way with those of its nodes that the extract has, ready to be appended to a tile.
    private static (byte[] Chunk, Box? Box) Chunk(Way way, long id, Records nodes, Records index, BinaryReader tags)
    {
        using var bytes = new MemoryStream();
        using var into = new BinaryWriter(bytes, Encoding.UTF8);
        long[] ids = way.Nodes ?? [];
        into.Write(WayRecord);
        into.Write(id);
        into.Write(ids.Length);
        foreach (long node in ids)
        {
            into.Write(node);
        }

        WriteTags(into, way.Tags);
        Box? box = null;
        foreach (long node in ids)
        {
            if (!nodes.TryFind(node, out long value))
            {
                continue;
            }

            int latitude = (int)value, longitude = (int)(value >> 32);
            TagsCollectionBase? own = null;
            if (index.TryFind(node, out long offset))
            {
                tags.BaseStream.Position = offset;
                own = ReadTags(tags);
            }

            into.Write(NodeBytes(NodeRecord, node, latitude, longitude, own));
            box = Box.Add(box, Degrees(latitude), Degrees(longitude));
        }

        into.Flush();
        return (bytes.ToArray(), box);
    }

    private static void PlaceRelations(
        Dictionary<long, Relation> relations, Dictionary<long, Box?> memberBoxes, Spool spool, string memberFile,
        CancellationToken ct)
    {
        var tilesOfWay = new Dictionary<long, HashSet<string>>();
        foreach ((long id, Relation relation) in relations)
        {
            ct.ThrowIfCancellationRequested();
            long[] ways = [.. (relation.Members ?? []).Where(m => m.Type == OsmGeoType.Way).Select(m => m.Id)];
            Box? box = null;
            foreach (long way in ways)
            {
                if (memberBoxes.GetValueOrDefault(way) is Box part)
                {
                    box = Box.Add(box, part.South, part.West);
                    box = Box.Add(box, part.North, part.East);
                }
            }

            if (box is not Box whole)
            {
                continue;
            }

            byte[] record = RelationBytes(id, relation);
            foreach (string key in TileKeys(whole, relation.Tags))
            {
                spool.Add(key, record);
                foreach (long way in ways)
                {
                    if (!tilesOfWay.TryGetValue(way, out HashSet<string>? keys))
                    {
                        tilesOfWay[way] = keys = new HashSet<string>(StringComparer.Ordinal);
                    }

                    keys.Add(key);
                }
            }
        }

        using var members = new BinaryReader(File.OpenRead(memberFile), Encoding.UTF8);
        long end = members.BaseStream.Length;
        while (members.BaseStream.Position < end)
        {
            ct.ThrowIfCancellationRequested();
            long way = members.ReadInt64();
            byte[] chunk = members.ReadBytes(members.ReadInt32());
            if (tilesOfWay.TryGetValue(way, out HashSet<string>? keys))
            {
                foreach (string key in keys)
                {
                    spool.Add(key, chunk);
                }
            }
        }
    }

    private static byte[] BuildTile(string spoolFile)
    {
        var members = new Members();
        var relations = new Dictionary<long, Relation>();
        var ways = new Dictionary<long, Way>();
        var nodes = new Dictionary<long, (double North, double East)>();
        var points = new Dictionary<long, TagsCollectionBase>();
        using (var spool = new BinaryReader(new BufferedStream(File.OpenRead(spoolFile), 1 << 16), Encoding.UTF8))
        {
            long end = spool.BaseStream.Length;
            while (spool.BaseStream.Position < end)
            {
                byte kind = spool.ReadByte();
                long id = spool.ReadInt64();
                if (kind is NodeRecord or PointRecord)
                {
                    nodes[id] = (Degrees(spool.ReadInt32()), Degrees(spool.ReadInt32()));
                    if (ReadTags(spool) is { Count: > 0 } tags)
                    {
                        points[id] = tags;
                    }

                    if (kind == PointRecord)
                    {
                        members.Points.Add(id);
                    }
                }
                else if (kind == WayRecord)
                {
                    var its = new long[spool.ReadInt32()];
                    for (int i = 0; i < its.Length; i++)
                    {
                        its[i] = spool.ReadInt64();
                    }

                    ways[id] = new Way { Id = id, Nodes = its, Tags = ReadTags(spool) };
                    members.Ways.Add(id);
                }
                else
                {
                    var its = new RelationMember[spool.ReadInt32()];
                    for (int i = 0; i < its.Length; i++)
                    {
                        var type = (OsmGeoType)spool.ReadByte();
                        long member = spool.ReadInt64();
                        its[i] = new RelationMember { Type = type, Id = member, Role = spool.ReadString() };
                    }

                    relations[id] = new Relation { Id = id, Members = its, Tags = ReadTags(spool) };
                    members.Relations.Add(id);
                }
            }
        }

        return Tile(members, relations, ways, nodes, points);
    }

    // The tiles of an object with these tags; points pass none and are kept in the full tiles only.
    private static IEnumerable<string> TileKeys(Box box, TagsCollectionBase? tags)
    {
        (long south, long west, long north, long east) = box.Tiles();
        IEnumerable<string> keys = (north - south + 1) * (east - west + 1) > LargeTiles ? [Large] : Keys(box);
        bool water = IsWater(tags), road = IsRoad(tags);
        return keys.SelectMany(key => (water, road) switch
        {
            (true, true) => new[] { key, WaterTiles + key, RoadTiles + key },
            (true, false) => [key, WaterTiles + key],
            (false, true) => [key, RoadTiles + key],
            _ => [key],
        });
    }

    // The same arithmetic as the PBF reader uses, so that the tiles get the same numbers.
    private static double Degrees(int steps) => 0.000000001 * (100L * steps);

    private static byte[] NodeBytes(byte kind, long id, int latitude, int longitude, TagsCollectionBase? tags)
    {
        using var bytes = new MemoryStream();
        using var into = new BinaryWriter(bytes, Encoding.UTF8);
        into.Write(kind);
        into.Write(id);
        into.Write(latitude);
        into.Write(longitude);
        WriteTags(into, tags);
        into.Flush();
        return bytes.ToArray();
    }

    private static byte[] RelationBytes(long id, Relation relation)
    {
        using var bytes = new MemoryStream();
        using var into = new BinaryWriter(bytes, Encoding.UTF8);
        RelationMember[] members = relation.Members ?? [];
        into.Write(RelationRecord);
        into.Write(id);
        into.Write(members.Length);
        foreach (RelationMember member in members)
        {
            into.Write((byte)member.Type);
            into.Write(member.Id);
            into.Write(member.Role ?? string.Empty);
        }

        WriteTags(into, relation.Tags);
        into.Flush();
        return bytes.ToArray();
    }

    private static void WriteTags(BinaryWriter into, TagsCollectionBase? tags)
    {
        into.Write(tags?.Count ?? 0);
        foreach (Tag tag in tags ?? Enumerable.Empty<Tag>())
        {
            into.Write(tag.Key);
            into.Write(tag.Value ?? string.Empty);
        }
    }

    private static TagsCollection? ReadTags(BinaryReader from)
    {
        int count = from.ReadInt32();
        if (count == 0)
        {
            return null;
        }

        var tags = new TagsCollection();
        for (int i = 0; i < count; i++)
        {
            string key = from.ReadString();
            tags.Add(new Tag(key, from.ReadString()));
        }

        return tags;
    }

    // Appends to many spool files without keeping any of them open.
    private sealed class Spool(string folder, int batchBytes)
    {
        private readonly Dictionary<string, List<byte[]>> _waiting = new(StringComparer.Ordinal);
        private long _size;

        public SortedSet<string> Keys { get; } = new(StringComparer.Ordinal);

        // For a measuring run.
        private long _ticks, _flushes, _opened, _written;

        public string Cost => FormattableString.Invariant(
            $"{_flushes} flushes, {_opened} files opened, {_written} bytes written, {(double)_ticks / Stopwatch.Frequency:F2} s");

        public void Add(string key, byte[] record)
        {
            if (!_waiting.TryGetValue(key, out List<byte[]>? records))
            {
                _waiting[key] = records = [];
                Keys.Add(key);
            }

            records.Add(record);
            _size += record.Length;
            if (_size >= batchBytes)
            {
                Flush();
            }
        }

        public void Flush()
        {
            long from = Stopwatch.GetTimestamp();
            _flushes++;
            _opened += _waiting.Count;
            _written += _size;
            foreach ((string key, List<byte[]> records) in _waiting)
            {
                using var file = new FileStream(Path.Combine(folder, key), FileMode.Append, FileAccess.Write);
                foreach (byte[] record in records)
                {
                    file.Write(record);
                }
            }

            _waiting.Clear();
            _size = 0;
            _ticks += Stopwatch.GetTimestamp() - from;
        }
    }

    // A file of 16 byte records, a long id and a long value, in rising order of id, read through a cache
    // of blocks. Only the first id of each block is held for good.
    private sealed class Records : IDisposable
    {
        private const int RecordBytes = 16;

        private readonly FileStream _file;
        private readonly int _perBlock;
        private readonly int _blocks;
        private readonly long[] _first;
        private readonly Dictionary<int, LinkedListNode<(int Block, byte[] Bytes)>> _cached = [];
        private readonly LinkedList<(int Block, byte[] Bytes)> _used = new();

        public Records(string path, int perBlock, long cacheBytes)
        {
            _file = File.OpenRead(path);
            _perBlock = perBlock;
            _blocks = (int)Math.Clamp(cacheBytes / (perBlock * (long)RecordBytes), 1, int.MaxValue);
            long blockBytes = perBlock * (long)RecordBytes;
            _first = new long[(_file.Length + blockBytes - 1) / blockBytes];
            Span<byte> id = stackalloc byte[8];
            for (int i = 0; i < _first.Length; i++)
            {
                _file.Position = i * blockBytes;
                _file.ReadExactly(id);
                _first[i] = BinaryPrimitives.ReadInt64LittleEndian(id);
            }
        }

        public bool TryFind(long id, out long value)
        {
            value = 0;
            int block = Array.BinarySearch(_first, id);
            block = block >= 0 ? block : ~block - 1;
            if (block < 0)
            {
                return false;
            }

            byte[] bytes = Block(block);
            int low = 0, high = (bytes.Length / RecordBytes) - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                long found = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(middle * RecordBytes));
                if (found == id)
                {
                    value = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan((middle * RecordBytes) + 8));
                    return true;
                }

                if (found < id)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return false;
        }

        public void Dispose() => _file.Dispose();

        private byte[] Block(int block)
        {
            if (_cached.TryGetValue(block, out LinkedListNode<(int Block, byte[] Bytes)>? held))
            {
                _used.Remove(held);
                _used.AddFirst(held);
                return held.Value.Bytes;
            }

            long from = block * (long)_perBlock * RecordBytes;
            var bytes = new byte[(int)Math.Min(_perBlock * (long)RecordBytes, _file.Length - from)];
            _file.Position = from;
            _file.ReadExactly(bytes);
            if (_cached.Count >= _blocks)
            {
                _cached.Remove(_used.Last!.Value.Block);
                _used.RemoveLast();
            }

            _cached[block] = _used.AddFirst((block, bytes));
            return bytes;
        }
    }
}
