using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using OsmSharp.Streams;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Rules;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Map;

// What bounds on the heights of an area need from the map, found once by the sort, so that no object has
// to be read for them (page 30, "Height bounds before loading").
public sealed partial class PbfMapSource : ISummarisedMapSource
{
    private const string SummaryFile = "summary.bin";

    // The blocks of ground that a shore or a deck touches: about 1 km each way at 48 degrees.
    private const double BlockNorth = 0.009;
    private const double BlockEast = 0.0135;
    private const double PieceMetres = 200;

    // How far from a shore the level of its water looks, and how far beside a deck the ground counts, each
    // with half a piece of a line.
    private const double ShoreMetres = 200 + (PieceMetres / 2);
    private const double DeckMetres = 60 + (PieceMetres / 2);

    private enum EntryKind : byte
    {
        Objects,
        Water,
        Deck,
        Outline,
        Clearance,
    }

    // Height is above ground for objects, the greatest physical height for a deck, the mapped height for an outline, the
    // physical height of a way that a deck may cross for a clearance.
    private sealed record Entry(EntryKind Kind, Box Box, double Height, int Layer, long[] Blocks);

    async ValueTask<AreaSummary> ISummarisedMapSource.GetSummaryAsync(GeoBounds area, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Prepared prepared = await PreparedAsync(ct).ConfigureAwait(false);
        return await Task.Run(
            () => prepared.Summary.Value.Of(area, ct) with { Sea = Sea(prepared, area, new NoticeCounts(), ct).Count > 0 },
            ct).ConfigureAwait(false);
    }

    // What one tile says. Without an id an entry counts as often as it comes, else once for all tiles.
    private readonly record struct Found(string? Id, Entry Entry);

    // Collects the entries of the tiles that hold everything. An object in several tiles is taken once.
    private sealed class Summaries
    {
        private readonly HashSet<(EntryKind, string, Box)> _seen = [];

        // The blocks of lines already walked: a large body lies in many tiles.
        private readonly ConcurrentDictionary<(EntryKind, string, Box), (ImmutableArray<ImmutableArray<GeoPoint>> Lines, long[] Blocks)> _walked = new();

        public List<Entry> Entries { get; } = [];

        public void Add(string key, byte[] tile, CancellationToken ct)
        {
            var objects = new Objects();
            if (Counts(key))
            {
                ct.ThrowIfCancellationRequested();
                using var source = new PBFOsmStreamSource(new MemoryStream(tile));
                objects.Add([.. source]);
            }

            Add(Of(key, objects, ct));
        }

        // Tiles come in the order of their keys.
        public void Add(List<Found> tile)
        {
            foreach ((string? id, Entry entry) in tile)
            {
                if (id is null || _seen.Add((entry.Kind, id, entry.Box)))
                {
                    Entries.Add(entry);
                }
            }
        }

        private static bool Counts(string key) =>
            !key.StartsWith(WaterTiles, StringComparison.Ordinal) && !key.StartsWith(RoadTiles, StringComparison.Ordinal);

        // May be called from several threads.
        public List<Found> Of(string key, Objects objects, CancellationToken ct)
        {
            var found = new List<Found>();
            if (!Counts(key))
            {
                return found;
            }

            ct.ThrowIfCancellationRequested();
            MapData data = OsmFeatures.Read(
                objects.Nodes, objects.Ways, [.. objects.Relations.Values], null, new NoticeCounts());

            // Buildings and wind power of a small tile are one entry; the large part keeps one for each.
            var standing = new List<(Box Box, double Height)>();
            var ignored = new NoticeCounts();
            foreach (MapBuilding building in data.Buildings.SelectMany(b => b.Parts.IsEmpty ? [b] : b.Parts.AsEnumerable()))
            {
                ImmutableArray<GeoPoint> ring = building.Area.Outer;
                if (ring.Length < 3 || HeightRule.Underground(building))
                {
                    continue;
                }

                double east = 111_320 * Math.Cos(ring[0].LatitudeDegrees * Math.PI / 180);
                ImmutableArray<PlanePoint> outline =
                [
                    .. ring.Select(p => new PlanePoint(
                        (float)((p.LongitudeDegrees - ring[0].LongitudeDegrees) * east),
                        (float)((p.LatitudeDegrees - ring[0].LatitudeDegrees) * 111_320))),
                ];
                // The rule changes at limits of length and area, and the scene measures the outline a little
                // differently. So it is asked for a little smaller and a little larger one too.
                double top = 0;
                foreach (float scale in new[] { 0.995f, 1f, 1.005f })
                {
                    ImmutableArray<PlanePoint> sized =
                        [.. outline.Select(p => new PlanePoint(p.EastMetres * scale, p.NorthMetres * scale))];
                    HeightResult height = HeightRule.Apply(building, building.Type, sized, 0, "extent", ignored);
                    top = Math.Max(top, height.TopUpMetres.Value);
                }

                standing.Add((Box.Of(ring), top));
            }

            foreach (MapPoint point in data.Points)
            {
                double height = GeoSceneSource.WindSize(point).Height;
                if (height > 0)
                {
                    standing.Add((Box.Of([point.Position]), height));
                }
            }

            if (key == Large)
            {
                found.AddRange(standing.Select(s => new Found(null, new Entry(EntryKind.Objects, s.Box, s.Height, 0, []))));
            }
            else if (standing.Count > 0)
            {
                var all = new Box(
                    standing.Min(s => s.Box.South), standing.Min(s => s.Box.West),
                    standing.Max(s => s.Box.North), standing.Max(s => s.Box.East));
                found.Add(new Found(null, new Entry(EntryKind.Objects, all, standing.Max(s => s.Height), 0, [])));
            }

            foreach (WaterBody body in data.Water)
            {
                Box box = Box.Of(body.Outline);
                long[] blocks = Walked(
                    EntryKind.Water, body.Id.Value, box, [Closed(body.Outline), .. body.Islands.Select(Closed)], ShoreMetres);
                found.Add(new Found(body.Id.Value, new Entry(EntryKind.Water, box, 0, 0, blocks)));
            }

            // What a deck has to clear; less than 6 m changes nothing.
            foreach (MapWay way in data.Ways.Where(w => w.MaxPhysicalHeightMetres > 6))
            {
                found.Add(new Found(
                    way.Id.Value,
                    new Entry(EntryKind.Clearance, Box.Of(way.Line), way.MaxPhysicalHeightMetres!.Value, 0, [])));
            }

            foreach (MapWay way in data.Ways.Where(w => w.Bridge && !w.Tunnel))
            {
                Box box = Box.Of(way.Line);
                long[] blocks = Walked(EntryKind.Deck, way.Id.Value, box, [way.Line], DeckMetres);
                found.Add(new Found(
                    way.Id.Value,
                    new Entry(EntryKind.Deck, box, way.MaxPhysicalHeightMetres ?? 0, way.Layer, blocks)));
            }

            foreach (MapBridgeOutline outline in data.BridgeOutlines)
            {
                Box box = Box.Of(outline.Area.Outer);
                long[] blocks = Walked(EntryKind.Outline, outline.Id.Value, box, [outline.Area.Outer], DeckMetres);
                found.Add(new Found(
                    outline.Id.Value,
                    new Entry(EntryKind.Outline, box, outline.HeightMetres ?? 0, 0, blocks)));
            }

            return found;
        }

        private long[] Walked(
            EntryKind kind, string id, Box box, ImmutableArray<ImmutableArray<GeoPoint>> lines, double margin)
        {
            if (_walked.TryGetValue((kind, id, box), out var walked) && walked.Lines.Length == lines.Length
                && walked.Lines.Zip(lines).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second.AsSpan())))
            {
                return walked.Blocks;
            }

            long[] blocks = Blocks(lines, margin);
            _walked[(kind, id, box)] = (lines, blocks);
            return blocks;
        }

        private static ImmutableArray<GeoPoint> Closed(ImmutableArray<GeoPoint> ring) => ring.Add(ring[0]);

        private static long[] Blocks(ImmutableArray<ImmutableArray<GeoPoint>> lines, double margin)
        {
            var blocks = new SortedSet<long>();
            void Around(double latitude, double longitude)
            {
                double north = margin / 111_000;
                double east = north / Math.Max(Math.Cos(latitude * Math.PI / 180), 0.05);
                for (long y = (long)Math.Floor((latitude - north) / BlockNorth);
                    y <= (long)Math.Floor((latitude + north) / BlockNorth); y++)
                {
                    for (long x = (long)Math.Floor((longitude - east) / BlockEast);
                        x <= (long)Math.Floor((longitude + east) / BlockEast); x++)
                    {
                        blocks.Add((y << 32) | (uint)(int)x);
                    }
                }
            }

            foreach (ImmutableArray<GeoPoint> line in lines)
            {
                for (int i = 0; i < line.Length; i++)
                {
                    GeoPoint a = line[i], b = line[Math.Min(i + 1, line.Length - 1)];
                    double dy = b.LatitudeDegrees - a.LatitudeDegrees, dx = b.LongitudeDegrees - a.LongitudeDegrees;
                    double length = 111_000 * Math.Sqrt((dy * dy) + Math.Pow(dx * Math.Cos(a.LatitudeDegrees * Math.PI / 180), 2));

                    // A segment across the 180 degree meridian counts by its ends only.
                    int pieces = Math.Abs(dx) > 180 ? 1 : Math.Max(1, (int)Math.Ceiling(length / PieceMetres));
                    for (int piece = 0; piece < pieces; piece++)
                    {
                        double share = (double)piece / pieces;
                        Around(a.LatitudeDegrees + (dy * share), a.LongitudeDegrees + (Math.Abs(dx) > 180 ? 0 : dx * share));
                    }

                    Around(b.LatitudeDegrees, b.LongitudeDegrees);
                }
            }

            return [.. blocks];
        }

        public byte[] ToBytes()
        {
            using var bytes = new MemoryStream();
            using var into = new BinaryWriter(bytes, Encoding.UTF8);
            into.Write(Entries.Count);
            foreach (Entry entry in Entries)
            {
                into.Write((byte)entry.Kind);
                into.Write(entry.Box.South);
                into.Write(entry.Box.West);
                into.Write(entry.Box.North);
                into.Write(entry.Box.East);
                into.Write(entry.Height);
                into.Write(entry.Layer);
                into.Write(entry.Blocks.Length);
                foreach (long block in entry.Blocks)
                {
                    into.Write(block);
                }
            }

            into.Flush();
            return bytes.ToArray();
        }

        public static List<Entry> FromBytes(byte[] bytes)
        {
            using var from = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            int count = from.ReadInt32();
            var entries = new List<Entry>();
            while (from.BaseStream.Position < from.BaseStream.Length)
            {
                var kind = (EntryKind)from.ReadByte();
                var box = new Box(from.ReadDouble(), from.ReadDouble(), from.ReadDouble(), from.ReadDouble());
                double height = from.ReadDouble();
                int layer = from.ReadInt32();
                var blocks = new long[from.ReadInt32()];
                for (int i = 0; i < blocks.Length; i++)
                {
                    blocks[i] = from.ReadInt64();
                }

                entries.Add(new Entry(kind, box, height, layer, blocks));
            }

            return entries.Count == count ? entries : throw new InvalidDataException("The summary is cut off.");
        }

        // The stored entries of a tile folder. A file that is missing or damaged is built from the tiles again.
        public static List<Entry> FromFolder(string folder)
        {
            string path = Path.Combine(folder, SummaryFile);
            try
            {
                return FromBytes(File.ReadAllBytes(path));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or OverflowException)
            {
                var summaries = new Summaries();
                foreach (string tile in Directory.EnumerateFiles(folder, "*.pbf").Order(StringComparer.Ordinal))
                {
                    summaries.Add(Path.GetFileNameWithoutExtension(tile), File.ReadAllBytes(tile), CancellationToken.None);
                }

                string beside = path + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(beside, summaries.ToBytes());
                    File.Move(beside, path, true);
                }
                catch (Exception stored) when (stored is IOException or UnauthorizedAccessException)
                {
                    // Costs time in a later run, not a result.
                }

                return summaries.Entries;
            }
        }
    }

    private sealed class SummaryIndex
    {
        private readonly List<Entry> _objects = [];
        private readonly List<Entry> _water = [];
        private readonly List<Entry> _clearances = [];

        // Decks and outlines, under every tile that their box reaches; the very wide ones apart.
        private readonly Dictionary<string, List<Entry>> _decks = new(StringComparer.Ordinal);
        private readonly List<Entry> _wide = [];

        public SummaryIndex(List<Entry> entries)
        {
            foreach (Entry entry in entries)
            {
                if (entry.Kind == EntryKind.Objects)
                {
                    _objects.Add(entry);
                }
                else if (entry.Kind == EntryKind.Water)
                {
                    _water.Add(entry);
                }
                else if (entry.Kind == EntryKind.Clearance)
                {
                    _clearances.Add(entry);
                }
                else if (TileCount(entry.Box) > LargeTiles)
                {
                    _wide.Add(entry);
                }
                else
                {
                    foreach (string key in Keys(entry.Box))
                    {
                        if (!_decks.TryGetValue(key, out List<Entry>? list))
                        {
                            _decks[key] = list = [];
                        }

                        list.Add(entry);
                    }
                }
            }
        }

        private static long TileCount(Box box)
        {
            (long south, long west, long north, long east) = box.Tiles();
            return (north - south + 1) * (east - west + 1);
        }

        private static bool Meet(Box a, Box b) =>
            a.South <= b.North && a.North >= b.South && a.West <= b.East && a.East >= b.West;

        public AreaSummary Of(GeoBounds area, CancellationToken ct)
        {
            Box[] boxes = Boxes(area);
            bool Reaches(Box box) => boxes.Any(b => Meet(b, box));

            // A deck at the area, then every deck at one already taken, and so on: more than the rule needs.
            var taken = new HashSet<Entry>(ReferenceEqualityComparer.Instance);
            var open = new Queue<Entry>();
            void Take(Box box)
            {
                IEnumerable<Entry> near = TileCount(box) > _decks.Count
                    ? _decks.Values.SelectMany(list => list)
                    : Keys(box).SelectMany(key => _decks.GetValueOrDefault(key) ?? []);
                foreach (Entry entry in near.Concat(_wide))
                {
                    if (Meet(entry.Box, box) && taken.Add(entry))
                    {
                        open.Enqueue(entry);
                    }
                }
            }

            foreach (Box box in boxes)
            {
                Take(box);
            }

            var reached = new List<Box>();
            while (open.TryDequeue(out Entry? entry))
            {
                ct.ThrowIfCancellationRequested();
                reached.Add(entry.Box);
                Take(entry.Box);
            }

            var blocks = new HashSet<long>(taken.SelectMany(e => e.Blocks));
            foreach (Entry body in _water)
            {
                if (Reaches(body.Box) || reached.Any(box => Meet(box, body.Box)))
                {
                    blocks.UnionWith(body.Blocks);
                }
            }

            Entry[] decks = [.. taken.Where(e => e.Kind == EntryKind.Deck)];
            return new AreaSummary(
                _objects.Where(o => Reaches(o.Box)).Select(o => o.Height).DefaultIfEmpty(0).Max(),
                decks.Select(d => d.Layer).Distinct().Count(),
                decks.Select(d => d.Height)
                    .Concat(_clearances.Where(c => Reaches(c.Box) || reached.Any(box => Meet(box, c.Box))).Select(c => c.Height))
                    .DefaultIfEmpty(0).Max(),
                taken.Where(e => e.Kind == EntryKind.Outline).Select(e => e.Height).DefaultIfEmpty(0).Max(),
                [.. blocks.Order().Select(Bounds)]);
        }

        private static GeoBounds Bounds(long block)
        {
            long y = block >> 32;
            long x = (int)block;
            return new GeoBounds(
                Math.Max(-90, y * BlockNorth), Math.Max(-180, x * BlockEast),
                Math.Min(90, (y + 1) * BlockNorth), Math.Min(180, (x + 1) * BlockEast));
        }
    }
}
