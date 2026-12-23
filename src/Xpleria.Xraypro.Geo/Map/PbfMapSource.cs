using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>Map features from a regional OpenStreetMap extract in PBF format.</summary>
/// <remarks>
/// The first use reads the file once completely and sorts what is needed into tiles; later requests
/// read tiles only. With a cache folder the sort works on disk, so its memory does not grow with the nodes
/// and ways of the extract, and the nodes of the extract must be sorted by id. Without a cache folder
/// everything is held in memory, which suits small extracts only.
/// </remarks>
public sealed partial class PbfMapSource : IMapSource
{
    private const int FormatVersion = 7;
    private const double TileNorth = 0.02;
    private const double TileEast = 0.03;

    // An object over more tiles than this is kept once, in a part that every request reads.
    private const long LargeTiles = 16;
    private const string Large = "large";

    // Water objects are kept a second time in tiles of their own, so that a request for water only, which
    // may cover a whole lake, does not parse the buildings and roads of its box.
    private const string WaterTiles = "w-";

    // Roads and rails, again in tiles of their own, for a request for roads only: most of a full tile is
    // houses and land cover.
    private const string RoadTiles = "r-";

    private readonly string _file;
    private readonly string? _cacheFolder;
    private readonly Lock _gate = new();
    private readonly TileCache _tiles = new() { Limit = 256L * 1024 * 1024 };
    private Preparation? _preparation;

    // For tests: called when a sort starts, with the token that stops it.
    internal Action<CancellationToken>? SortStarts { get; set; }

    // For a measuring run: where the time of a request goes.
    internal Action<string>? Trace { get; set; }

    // For tests: answer requests for water from the tiles that hold everything.
    internal bool FullTilesOnly { get; set; }

    // For tests: hold every object of the tiles during a request, also those that its layers do not need.
    internal bool HoldEverything { get; init; }

    /// <summary>Reads <paramref name="file"/>.</summary>
    /// <param name="file">A PBF extract.</param>
    /// <param name="descriptor">The source and its credit, with the address of the data set.</param>
    /// <param name="cacheFolder">Where the tiles are kept; null holds them in memory.</param>
    public PbfMapSource(string file, SourceDescriptor descriptor, string? cacheFolder = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Credit.DatasetUrl is null)
        {
            throw new InvalidRequestException(nameof(descriptor), "a credit with its DatasetUrl is expected.");
        }

        _file = file;
        _cacheFolder = cacheFolder;
        Descriptor = descriptor;
    }

    /// <inheritdoc/>
    public SourceDescriptor Descriptor { get; }

    // For a measuring run: told every tag that could not be read, possibly more than once.
    internal Action<string, string, string>? Rejected { get; set; }

    /// <summary>How many bytes of parsed tiles are kept in memory for later requests; 0 keeps none.</summary>
    /// <remarks>
    /// The least recently used tiles are dropped first. The bytes are estimated from the sizes of the
    /// objects. The default is 256 MB.
    /// </remarks>
    public long TileCacheBytes
    {
        get => _tiles.Limit;
        init => _tiles.Limit = value >= 0
            ? value : throw new InvalidRequestException(nameof(TileCacheBytes), "0 or more is expected.");
    }

    /// <summary>Sorts the extract into tiles, if that has not been done.</summary>
    public Task PrepareAsync(CancellationToken ct) => PreparedAsync(ct);

    /// <inheritdoc/>
    public async ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Prepared prepared = await PreparedAsync(ct).ConfigureAwait(false);
        return await Task.Run(() => Features(prepared, bounds, layers, ct), ct).ConfigureAwait(false);
    }

    private MapData Features(Prepared prepared, GeoBounds bounds, MapLayers layers, CancellationToken ct)
    {
        bool water = layers == MapLayers.Water && !FullTilesOnly;
        bool roads = layers == MapLayers.Roads && !FullTilesOnly;
        string set = water ? WaterTiles : roads ? RoadTiles : string.Empty;
        var keys = new SortedSet<string>(StringComparer.Ordinal) { set + Large };
        AddKeys(keys, Boxes(bounds), set);
        var objects = new Objects();
        while (true)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (OsmGeo[] tile in Fetch(prepared, [.. keys.Where(objects.Read.Add)], layers, ct))
            {
                objects.Add(tile);
            }

            double loaded = clock.Elapsed.TotalSeconds;
            var counts = new NoticeCounts { Rejected = Rejected };
            MapData all = OsmFeatures.Read(
                objects.Nodes, objects.Ways, [.. objects.Relations.Values], prepared.Box, counts, layers);
            double read = clock.Elapsed.TotalSeconds;
            MapBuilding[] buildings = [.. all.Buildings.Where(b => Touches(bounds, b.Area.Outer))];

            // A part may lie in a tile that the request does not touch, inside an outline that it does.
            int before = keys.Count;
            foreach (MapBuilding building in water || roads ? [] : buildings)
            {
                AddKeys(keys, [Box.Of(building.Area.Outer)], set);
            }

            if (keys.Count != before)
            {
                continue;
            }

            List<WaterBody> sea = (layers & MapLayers.Water) != 0 ? Sea(prepared, bounds, counts, ct) : [];
            MapData selected = Selected(all, buildings, sea, bounds, layers, counts);
            Trace?.Invoke(string.Create(CultureInfo.InvariantCulture,
                $"map tiles {keys.Count} of {bounds.SouthDegrees:F3} {bounds.WestDegrees:F3}, {layers}, {objects.Ways.Count} ways and {objects.Relations.Count} relations, {all.Buildings.Length} buildings with {all.Buildings.Sum(b => b.Parts.Count(p => p.Id != b.Id))} parts inside: parsed in {loaded:F2} s, objects built in {read - loaded:F2} s, selected in {clock.Elapsed.TotalSeconds - read:F2} s, {HeldBytes >> 20} MB of parsed tiles held"));
            return selected;
        }
    }

    private MapData Selected(
        MapData all, MapBuilding[] buildings, List<WaterBody> sea, GeoBounds bounds, MapLayers layers, NoticeCounts counts)
    {
        bool Has(MapLayers layer) => (layers & layer) != 0;
        return new MapData
        {
            Buildings = Has(MapLayers.Buildings) ? [.. buildings] : [],
            Ways = [.. all.Ways.Where(w => Has(w.Kind == MapWayKind.Waterway ? MapLayers.Water : MapLayers.Roads)
                || (w.Bridge && Has(MapLayers.Bridges))).Where(w => Touches(bounds, w.Line))],
            BridgeOutlines = Has(MapLayers.Bridges)
                ? [.. all.BridgeOutlines.Where(o => Touches(bounds, o.Area.Outer))] : [],
            Areas = [.. all.Areas.Where(a => Has(OsmFeatures.LayerOf(a.Kind)) && Touches(bounds, a.Area.Outer))],
            Water = Has(MapLayers.Water) ? [.. all.Water.Concat(sea).Where(w => Touches(bounds, w.Outline))] : [],
            Points = [.. all.Points.Where(p => Has(p.Kind == MapPointKind.Tree ? MapLayers.Trees : MapLayers.WindPower)
                && bounds.Contains(p.Position))],
            Coastlines = Has(MapLayers.Water) ? [.. all.Coastlines.Where(c => Touches(bounds, c))] : [],
            Credits = new CreditSet([Descriptor.Credit]),
            Notices = counts.ToNotices(),
        };
    }

    // The file is sorted once; the sort stops only when nobody waits for it any more.
    private async Task<Prepared> PreparedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Preparation preparation;
        lock (_gate)
        {
            if (_preparation is null || _preparation.Task.IsFaulted || _preparation.Task.IsCanceled)
            {
                var cancel = new CancellationTokenSource();
                _preparation = new Preparation(cancel)
                {
                    Task = Task.Run(() => Prepare(cancel.Token), CancellationToken.None),
                };
            }

            preparation = _preparation;
            preparation.Waiting++;
        }

        try
        {
            return await preparation.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            bool abandoned;
            lock (_gate)
            {
                abandoned = --preparation.Waiting == 0 && !preparation.Task.IsCompleted;
                if (abandoned)
                {
                    _preparation = null;
                    preparation.Cancel.Cancel();
                }
            }

            // The half sorted folder is gone when the caller hears of the cancellation.
            if (abandoned)
            {
                await ((Task)preparation.Task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private sealed class Preparation(CancellationTokenSource cancel)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public Task<Prepared> Task { get; init; } = null!;

        public int Waiting { get; set; }
    }

    // Where the tiles of this extract are kept, whether it has been sorted or not; null without a cache folder.
    internal string? TileFolder() => TileFolder(new FileInfo(_file));

    private string? TileFolder(FileInfo info)
    {
        if (_cacheFolder is null)
        {
            return null;
        }

        DataCredit credit = Descriptor.Credit;
        string identity = string.Create(CultureInfo.InvariantCulture,
            $"{credit.SourceId}|{credit.DatasetVersion}|{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{FormatVersion}");
        return Path.Combine(_cacheFolder, "map-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24]);
    }

    private Prepared Prepare(CancellationToken ct)
    {
        var info = new FileInfo(_file);
        if (!info.Exists)
        {
            throw new DataUnavailableException(Descriptor.Id, "the map extract is missing.", false);
        }

        if (_cacheFolder is null)
        {
            var memory = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var summaries = new Summaries();
            byte[] coast = [];
            GeoBounds? box = Sort(
                (key, bytes) =>
                {
                    memory[key] = bytes;
                    summaries.Add(key, bytes, ct);
                },
                coasts => coast = coasts,
                ct);
            return new Prepared(null, memory, box, new(() => new SummaryIndex(summaries.Entries))) { Coast = coast };
        }

        DataCredit credit = Descriptor.Credit;
        string done = TileFolder(info)!;
        if (!Directory.Exists(done))
        {
            SortToFolder(done, credit, ct);
        }

        return new Prepared(done, null,
            JsonSerializer.Deserialize<GeoBounds?>(File.ReadAllText(Path.Combine(done, "box.json"))),
            new(() => new SummaryIndex(Summaries.FromFolder(done))));
    }

    // Three passes: relations say which ways are needed, ways say which nodes are.
    private GeoBounds? Sort(Action<string, byte[]> write, Action<byte[]> writeCoasts, CancellationToken ct)
    {
        SortStarts?.Invoke(ct);
        GeoBounds? header;
        using (ExtractStream first = ExtractStream.Open(_file, Descriptor.Id))
        {
            header = PbfHeader.ReadBounds(first);
        }

        using ExtractStream stream = ExtractStream.Open(_file, Descriptor.Id);
        using var source = new PBFOsmStreamSource(stream);
        var relations = new Dictionary<long, Relation>();
        var ways = new Dictionary<long, Way>();
        var nodes = new Dictionary<long, (double North, double East)>();
        var points = new Dictionary<long, TagsCollectionBase>();
        var memberWays = new HashSet<long>();
        var neededNodes = new HashSet<long>();

        while (source.MoveNext(true, true, false))
        {
            ct.ThrowIfCancellationRequested();
            if (source.Current() is Relation relation && relation.Id is long id && Relevant(relation.Tags))
            {
                relations[id] = relation;
                memberWays.UnionWith((relation.Members ?? []).Where(m => m.Type == OsmGeoType.Way).Select(m => m.Id));
            }
        }

        source.Reset();
        while (source.MoveNext(true, false, true))
        {
            ct.ThrowIfCancellationRequested();
            if (source.Current() is Way way && way.Id is long id && (memberWays.Contains(id) || Relevant(way.Tags)))
            {
                ways[id] = way;
                neededNodes.UnionWith(way.Nodes ?? []);
            }
        }

        source.Reset();
        while (source.MoveNext(false, true, true))
        {
            ct.ThrowIfCancellationRequested();
            if (source.Current() is Node node && node.Id is long id
                && node.Latitude is double north && node.Longitude is double east)
            {
                bool point = node.Tags is { Count: > 0 } && Relevant(node.Tags);
                if (point)
                {
                    points[id] = node.Tags!;
                }

                if (point || neededNodes.Contains(id))
                {
                    nodes[id] = (north, east);
                }
            }
        }

        var tiles = new Dictionary<string, Members>(StringComparer.Ordinal);
        void Assign(Box box, TagsCollectionBase? tags, Action<Members> add)
        {
            foreach (string key in TileKeys(box, tags))
            {
                if (!tiles.TryGetValue(key, out Members? members))
                {
                    tiles[key] = members = new Members();
                }

                add(members);
            }
        }

        Box? Extent(IEnumerable<long> ids)
        {
            Box? box = null;
            foreach (long id in ids)
            {
                if (nodes.TryGetValue(id, out (double North, double East) at))
                {
                    box = Box.Add(box, at.North, at.East);
                }
            }

            return box;
        }

        var coasts = new List<ImmutableArray<GeoPoint>>();
        foreach ((long id, Way way) in ways.OrderBy(w => w.Key))
        {
            if (IsCoast(way.Tags))
            {
                AddCoast(coasts, way.Nodes ?? [], node => nodes.TryGetValue(node, out (double North, double East) at)
                    ? new GeoPoint(at.North, at.East) : null);
            }
        }

        writeCoasts(CoastBytes(coasts, header));
        foreach ((long id, Way way) in ways)
        {
            if (Relevant(way.Tags) && Extent(way.Nodes ?? []) is Box box)
            {
                Assign(box, way.Tags, m => m.Ways.Add(id));
            }
        }

        foreach ((long id, Relation relation) in relations)
        {
            IEnumerable<long> its = (relation.Members ?? []).Where(m => m.Type == OsmGeoType.Way && ways.ContainsKey(m.Id))
                .SelectMany(m => ways[m.Id].Nodes ?? []);
            if (Extent(its) is Box box)
            {
                Assign(box, relation.Tags, m => m.Relations.Add(id));
            }
        }

        foreach (long id in points.Keys)
        {
            (double north, double east) = nodes[id];
            Assign(Box.Add(null, north, east), null, m => m.Points.Add(id));
        }

        foreach ((string key, Members members) in tiles)
        {
            ct.ThrowIfCancellationRequested();
            write(key, Tile(members, relations, ways, nodes, points));
        }

        return header;
    }

    private byte[] Tile(
        Members members, Dictionary<long, Relation> relations, Dictionary<long, Way> ways,
        Dictionary<long, (double North, double East)> nodes, Dictionary<long, TagsCollectionBase> points,
        Objects? written = null)
    {
        var wayIds = new SortedSet<long>(members.Ways);
        foreach (long id in members.Relations)
        {
            wayIds.UnionWith((relations[id].Members ?? [])
                .Where(m => m.Type == OsmGeoType.Way && ways.ContainsKey(m.Id)).Select(m => m.Id));
        }

        var nodeIds = new SortedSet<long>(members.Points);
        foreach (long id in wayIds)
        {
            nodeIds.UnionWith((ways[id].Nodes ?? []).Where(nodes.ContainsKey));
        }

        // A block of the file whose objects have neither tags nor a user name is written without a table of
        // strings and cannot be read back. So an object without tags gets a name, which the reader drops again.
        static void Name(OsmGeo item)
        {
            if (item.Tags is null || item.Tags.Count == 0)
            {
                item.UserName = TileUser;
            }
        }

        // A writer that failed is not put back.
        PbfTileWriter writer = _writers.TryTake(out PbfTileWriter? free) ? free : new PbfTileWriter();
        byte[] bytes = writer.Write(InOrder());
        _writers.Add(writer);
        if (written is not null)
        {
            AsRead(written);
        }

        return bytes;

        IEnumerable<OsmGeo> InOrder()
        {
            foreach (long id in nodeIds)
            {
                (double north, double east) = nodes[id];
                var node = new Node
                {
                    Id = id,
                    Latitude = north,
                    Longitude = east,
                    Tags = points.TryGetValue(id, out TagsCollectionBase? tags) ? tags : null,
                };
                Name(node);
                written?.Nodes.Add(id, node);
                yield return node;
            }

            foreach (long id in wayIds)
            {
                Name(ways[id]);
                written?.Ways.Add(id, ways[id]);
                yield return ways[id];
            }

            foreach (long id in members.Relations.Order())
            {
                Name(relations[id]);
                written?.Relations.Add(id, relations[id]);
                yield return relations[id];
            }
        }
    }

    // Makes the objects of a written tile into what reading it gives: coordinates in the steps of the
    // format, computed as the writer and the reader do, and empty tags instead of none.
    private static void AsRead(Objects tile)
    {
        static double Stored(double degrees) => OsmSharp.IO.PBF.Encoder.DecodeLatLon(OsmSharp.IO.PBF.Encoder.EncodeLatLon(degrees, 0, 100), 0, 100);

        foreach (Node node in tile.Nodes.Values)
        {
            node.Latitude = Stored(node.Latitude!.Value);
            node.Longitude = Stored(node.Longitude!.Value);
            node.Tags ??= new TagsCollection();
        }

        foreach (Way way in tile.Ways.Values)
        {
            way.Nodes ??= [];
            way.Tags ??= new TagsCollection();
        }

        foreach (Relation relation in tile.Relations.Values)
        {
            relation.Tags ??= new TagsCollection();
        }
    }

    // More than the conversion needs is kept; the meaning of the tags is read in one place only.
    private static bool Relevant(TagsCollectionBase? tags) => tags is not null
        && (tags.ContainsKey("building") || tags.ContainsKey("building:part") || tags.ContainsKey("highway")
            || tags.ContainsKey("railway") || tags.ContainsKey("waterway") || tags.ContainsKey("water")
            || tags.ContainsKey("natural") || tags.ContainsKey("landuse") || tags.ContainsKey("man_made")
            || tags.ContainsKey("amenity") || tags.ContainsKey("power"));

    // Whether a water request may return something of an object with these tags.
    private static bool IsWater(TagsCollectionBase? tags) => tags is not null
        && (tags.ContainsKey("waterway") || tags.ContainsKey("water")
            || (tags.TryGetValue("natural", out string? natural) && natural is "water" or "coastline" or "wetland")
            || (tags.TryGetValue("landuse", out string? use) && use is "reservoir" or "basin"));

    // Whether a roads request may return something of an object with these tags.
    private static bool IsRoad(TagsCollectionBase? tags) => tags is not null
        && (tags.ContainsKey("highway") || tags.ContainsKey("railway"));

    private static void AddKeys(SortedSet<string> keys, IEnumerable<Box> boxes, string set)
    {
        foreach (Box box in boxes)
        {
            (long south, long west, long north, long east) = box.Tiles();
            if ((north - south + 1) * (east - west + 1) > 1_000_000)
            {
                throw new RequestTooLargeException("The requested map area is too large.");
            }

            keys.UnionWith(Keys(box).Select(key => set + key));
        }
    }

    private static IEnumerable<string> Keys(Box box)
    {
        (long south, long west, long north, long east) = box.Tiles();
        for (long y = south; y <= north; y++)
        {
            for (long x = west; x <= east; x++)
            {
                yield return string.Create(CultureInfo.InvariantCulture, $"t{y}_{x}");
            }
        }
    }

    // Bounds that cross the 180 degree meridian are two boxes.
    private static Box[] Boxes(GeoBounds b) => b.WestDegrees <= b.EastDegrees
        ? [new Box(b.SouthDegrees, b.WestDegrees, b.NorthDegrees, b.EastDegrees)]
        : [new Box(b.SouthDegrees, b.WestDegrees, b.NorthDegrees, 180),
            new Box(b.SouthDegrees, -180, b.NorthDegrees, b.EastDegrees)];

    private static bool Touches(GeoBounds bounds, ImmutableArray<GeoPoint> points)
    {
        Box own = Box.Of(points);
        return Boxes(bounds).Any(b => own.South <= b.North && own.North >= b.South
            && own.West <= b.East && own.East >= b.West);
    }

    private readonly record struct Box(double South, double West, double North, double East)
    {
        public static Box Add(Box? box, double north, double east) => box is Box b
            ? new Box(Math.Min(b.South, north), Math.Min(b.West, east), Math.Max(b.North, north), Math.Max(b.East, east))
            : new Box(north, east, north, east);

        public static Box Of(ImmutableArray<GeoPoint> points)
        {
            Box? box = null;
            foreach (GeoPoint point in points)
            {
                box = Add(box, point.LatitudeDegrees, point.LongitudeDegrees);
            }

            return box ?? new Box(91, 181, 91, 181);
        }

        public (long South, long West, long North, long East) Tiles() => (
            (long)Math.Floor(South / TileNorth), (long)Math.Floor(West / TileEast),
            (long)Math.Floor(North / TileNorth), (long)Math.Floor(East / TileEast));
    }

    private sealed record Prepared(
        string? Folder, Dictionary<string, byte[]>? Memory, GeoBounds? Box, Lazy<SummaryIndex> Summary)
    {
        public SeaCache Sea { get; } = new();

        // The joined coast lines, where there is no folder; they are not one of the tiles.
        public byte[] Coast { get; init; } = [];
    }

    private sealed class Members
    {
        public List<long> Ways { get; } = [];

        public List<long> Relations { get; } = [];

        public List<long> Points { get; } = [];
    }

    private sealed class Objects
    {
        public HashSet<string> Read { get; } = new(StringComparer.Ordinal);

        public Dictionary<long, Node> Nodes { get; } = [];

        public Dictionary<long, Way> Ways { get; } = [];

        public Dictionary<long, Relation> Relations { get; } = [];

        public void Add(OsmGeo[] tile)
        {
            foreach (OsmGeo item in tile)
            {
                switch (item)
                {
                    case Node node when node.Id is long id:
                        Nodes[id] = node;
                        break;
                    case Way way when way.Id is long id:
                        Ways[id] = way;
                        break;
                    case Relation relation when relation.Id is long id:
                        Relations[id] = relation;
                        break;
                }
            }
        }
    }
}
