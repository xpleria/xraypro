using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class PbfMapSourceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("xraypro-map-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static SourceDescriptor Source() => new(new DataCredit
    {
        SourceId = "test-map",
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    [Theory]
    [InlineData(89.9, 10, 90, 10.1)]
    [InlineData(10, 179.9, 10.1, 180)]
    [InlineData(-90, -180, -89.9, -179.9)]
    public async Task BoundsThatEndAtTheEdgeOfTheWorldAreAnswered(double south, double west, double north, double east)
    {
        var source = new PbfMapSource(Extract(), Source(), null);

        MapData data = await source.GetFeaturesAsync(
            new GeoBounds(south, west, north, east), MapLayers.Water, TestContext.Current.CancellationToken);

        Assert.Empty(data.Water);
    }

    private string Extract()
    {
        string path = Path.Combine(_folder, "extract.osm.pbf");
        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();

        // A house across the tile border at longitude 9.00, a part in its eastern half, and a tree.
        (long Id, double North, double East)[] corners =
        [
            (1, 48.000, 8.999), (2, 48.000, 9.001), (3, 48.001, 9.001), (4, 48.001, 8.999),
            (5, 48.0002, 9.0002), (6, 48.0002, 9.001), (7, 48.0008, 9.001), (8, 48.0008, 9.0002),
        ];
        foreach ((long id, double north, double east) in corners)
        {
            target.AddNode(new Node { Id = id, Latitude = north, Longitude = east });
        }

        target.AddNode(new Node
        {
            Id = 9,
            Latitude = 48.0005,
            Longitude = 8.998,
            Tags = new TagsCollection(new Tag("natural", "tree")),
        });
        target.AddWay(new Way { Id = 1, Nodes = [1, 2, 3, 4, 1], Tags = new TagsCollection(new Tag("building", "house")) });
        target.AddWay(new Way { Id = 2, Nodes = [5, 6, 7, 8, 5], Tags = new TagsCollection(new Tag("building:part", "yes")) });
        target.Flush();
        target.Close();
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFeatureOnATileBorderComesOnceAndWholeForAnyRequest(bool cached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var source = new PbfMapSource(Extract(), Source(), cached ? Path.Combine(_folder, "cache") : null);

        MapData west = await source.GetFeaturesAsync(new GeoBounds(48, 8.9985, 48.0005, 8.9995), MapLayers.All, ct);
        MapData both = await source.GetFeaturesAsync(new GeoBounds(47.99, 8.99, 48.01, 9.01), MapLayers.All, ct);

        foreach (MapData data in new[] { west, both })
        {
            MapBuilding house = Assert.Single(data.Buildings);
            Assert.Equal("osm:way/1", house.Id.Value);
            Assert.Equal(4, house.Area.Outer.Length);
            Assert.Equal("osm:way/2", Assert.Single(house.Parts, p => p.Id != house.Id).Id.Value);
        }

        Assert.Single(both.Points);
        Assert.Equal("test-map", Assert.Single(both.Credits).SourceId);
    }

    [Fact]
    public async Task LayersSelectAndTheCacheIsReadAgain()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string extract = Extract(), cache = Path.Combine(_folder, "cache");
        var bounds = new GeoBounds(47.99, 8.99, 48.01, 9.01);
        await new PbfMapSource(extract, Source(), cache).PrepareAsync(ct);
        string made = Assert.Single(Directory.GetDirectories(cache));

        MapData data = await new PbfMapSource(extract, Source(), cache).GetFeaturesAsync(bounds, MapLayers.Trees, ct);

        Assert.Empty(data.Buildings);
        Assert.Single(data.Points);
        Assert.Equal(made, Assert.Single(Directory.GetDirectories(cache)));
        Assert.True(File.Exists(Path.Combine(made, "credit.json")));
    }

    // Trees with unreadable heights in several tiles. The smallest identifier is neither the first tree
    // of the file nor the one in the first tile.
    [Fact]
    public async Task TheExampleOfANoticeDependsNeitherOnThreadsNorOnTheCache()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string path = Path.Combine(_folder, "heights.osm.pbf");
        using (FileStream stream = File.Create(path))
        {
            var target = new PBFOsmStreamTarget(stream);
            target.Initialize();
            foreach ((long id, double north) in new[] { (7L, 48.000), (12, 48.010), (30, 48.020), (101, 48.030) })
            {
                target.AddNode(new Node
                {
                    Id = id, Latitude = north, Longitude = 9, UserName = "",
                    Tags = new TagsCollection(new Tag("natural", "tree"), new Tag("height", "tall")),
                });
            }

            target.Flush();
        }

        var bounds = new GeoBounds(47.99, 8.99, 48.04, 9.01);
        var texts = new List<string>();
        foreach (int threads in new[] { 1, Math.Max(8, Environment.ProcessorCount) })
        {
            string cache = Path.Combine(_folder, "cache" + threads);
            var source = new PbfMapSource(path, Source(), cache) { SortThreads = threads };
            for (int round = 0; round < 2; round++)
            {
                MapData data = await source.GetFeaturesAsync(bounds, MapLayers.Trees, ct);
                texts.Add(Assert.Single(data.Notices).Text);
            }

            MapData warm = await new PbfMapSource(path, Source(), cache).GetFeaturesAsync(bounds, MapLayers.Trees, ct);
            texts.Add(Assert.Single(warm.Notices).Text);
        }

        Assert.All(texts, text => Assert.Equal(
            "Some map details were ignored as unreadable (4 values), for example osm:node/101.", text));
    }

    // A lake of two member ways across several tiles, a river over more than 16 tiles, and a tagged
    // node that is a corner of the lake.
    private string WideExtract(params long[] order)
    {
        string path = Path.Combine(_folder, "wide.osm.pbf");
        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();
        var places = new Dictionary<long, (double North, double East)>
        {
            [1] = (48.00, 9.00), [2] = (48.00, 9.10), [3] = (48.05, 9.10), [4] = (48.05, 9.00),
            [5] = (48.10, 9.00), [6] = (48.10, 9.60),
        };
        foreach (long id in order.Length > 0 ? order : [1, 2, 3, 4, 5, 6])
        {
            target.AddNode(new Node
            {
                Id = id,
                Latitude = places[id].North,
                Longitude = places[id].East,
                Tags = id == 3 ? new TagsCollection(new Tag("natural", "tree")) : null,
            });
        }

        target.AddWay(new Way { Id = 1, Nodes = [1, 2, 3] });
        target.AddWay(new Way { Id = 2, Nodes = [3, 4, 1] });
        target.AddWay(new Way { Id = 3, Nodes = [5, 6], Tags = new TagsCollection(new Tag("waterway", "river")) });
        target.AddRelation(new Relation
        {
            Id = 1,
            Members =
            [
                new RelationMember { Type = OsmGeoType.Way, Id = 1, Role = "outer" },
                new RelationMember { Type = OsmGeoType.Way, Id = 2, Role = "outer" },
            ],
            Tags = new TagsCollection(new Tag("type", "multipolygon"), new Tag("natural", "water")),
        });
        target.Flush();
        target.Close();
        return path;
    }

    private static Dictionary<string, string> Tiles(string cache) => Directory
        .GetFiles(Assert.Single(Directory.GetDirectories(cache)), "*.pbf")
        .ToDictionary(path => Path.GetFileName(path), path => Convert.ToHexString(File.ReadAllBytes(path)));

    [Fact]
    public async Task TinyBlocksAndBatchesGiveTheSameTiles()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WideExtract();
        string plain = Path.Combine(_folder, "plain"), tiny = Path.Combine(_folder, "tiny");
        var source = new PbfMapSource(file, Source(), plain);
        await source.PrepareAsync(ct);
        await new PbfMapSource(file, Source(), tiny) { BlockRecords = 2, CacheBytes = 32, BatchBytes = 1 }
            .PrepareAsync(ct);

        Dictionary<string, string> tiles = Tiles(plain);
        Assert.Contains("large.pbf", tiles.Keys);
        Assert.True(tiles.Count > 4);
        Assert.Equal(tiles.OrderBy(t => t.Key), Tiles(tiny).OrderBy(t => t.Key));

        // What the geometry says, from disk and from memory.
        var around = new GeoBounds(48.04, 9.09, 48.06, 9.11);
        foreach (PbfMapSource each in new[] { source, new PbfMapSource(file, Source()) })
        {
            MapData data = await each.GetFeaturesAsync(around, MapLayers.All, ct);
            WaterBody lake = Assert.Single(data.Water);
            Assert.Equal(48.00, lake.Outline.Min(p => p.LatitudeDegrees), 1e-6);
            Assert.Equal(9.10, lake.Outline.Max(p => p.LongitudeDegrees), 1e-6);
            MapPoint tree = Assert.Single(data.Points);
            Assert.Equal(48.05, tree.Position.LatitudeDegrees, 1e-6);
        }
    }

    [Fact]
    public async Task RemovingTheSortsFilesEarlyChangesNoTileAndLeavesNone()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WideExtract();
        string kept = Path.Combine(_folder, "kept"), early = Path.Combine(_folder, "early");
        await new PbfMapSource(file, Source(), kept) { KeepSortFiles = true }.PrepareAsync(ct);
        var lines = new List<string>();
        await new PbfMapSource(file, Source(), early) { Trace = lines.Add }.PrepareAsync(ct);

        Assert.Equal(Tiles(kept).OrderBy(t => t.Key), Tiles(early).OrderBy(t => t.Key));
        Assert.Contains(lines, line => line.EndsWith("temporary files left: 0", StringComparison.Ordinal));
        Assert.Empty(Directory.GetDirectories(Assert.Single(Directory.GetDirectories(early))));
    }

    [Theory]
    [InlineData("stage sort ways:")]
    [InlineData("stage sort relations into the spools:")]
    public async Task ASortStoppedAfterFilesWereRemovedIsNotTakenForFinished(string at)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WideExtract();
        string cache = Path.Combine(_folder, "cache"), whole = Path.Combine(_folder, "whole");
        using var cancelled = new CancellationTokenSource();
        CancellationToken stopped = default;
        var source = new PbfMapSource(file, Source(), cache);
        source.SortStarts = stop => stopped = stop;
        source.Trace = line =>
        {
            if (line.Contains(at, StringComparison.Ordinal))
            {
                cancelled.Cancel();
                stopped.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.PrepareAsync(cancelled.Token));
        Assert.Empty(Directory.GetFileSystemEntries(cache));

        await new PbfMapSource(file, Source(), cache).PrepareAsync(ct);
        await new PbfMapSource(file, Source(), whole).PrepareAsync(ct);
        Assert.Equal(Tiles(whole).OrderBy(t => t.Key), Tiles(cache).OrderBy(t => t.Key));
    }

    // Buildings, bridges, wind power and water strewn over many tiles, at places that are no round numbers.
    private string StrewnExtract()
    {
        string path = Path.Combine(_folder, "strewn.osm.pbf");
        var random = new Random(3);
        var nodes = new List<Node>();
        var ways = new List<Way>();
        long Put(double north, double east, params Tag[] tags)
        {
            var node = new Node
            {
                Id = nodes.Count + 1,
                Latitude = Math.Round(north, 7),
                Longitude = Math.Round(east, 7),
                Tags = tags.Length == 0 ? null : new TagsCollection(tags),
                UserName = "u",
                TimeStamp = DateTime.UnixEpoch,
            };
            nodes.Add(node);
            return node.Id!.Value;
        }

        void Line(long[] its, params Tag[] tags) =>
            ways.Add(new Way { Id = ways.Count + 1, Nodes = its, Tags = new TagsCollection(tags) });

        void Ring(double north, double east, double size, params Tag[] tags)
        {
            long[] corners =
            [
                Put(north, east), Put(north, east + size), Put(north + (size * 0.7), east + size),
                Put(north + (size * 0.7), east),
            ];
            Line([.. corners, corners[0]], tags);
        }

        for (int i = 0; i < 150; i++)
        {
            double north = 48 + (random.NextDouble() * 0.3), east = 9 + (random.NextDouble() * 0.6);
            Ring(north, east, 0.0001 + (random.NextDouble() * 0.0004),
                new Tag("building", "yes"), new Tag("height", (3 + random.Next(60)).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (i % 5 == 0)
            {
                Line([Put(north, east + 0.01), Put(north + 0.02, east + 0.04)],
                    new Tag("highway", "primary"), new Tag("bridge", "yes"), new Tag("layer", "1"), new Tag("maxheight:physical", "8"));
                Ring(north + 0.01, east, 0.03, new Tag("natural", "water"));
                Put(north + 0.005, east + 0.005, new Tag("power", "generator"), new Tag("generator:source", "wind"));
            }
        }

        using FileStream file = File.Create(path);
        var target = new PBFOsmStreamTarget(file);
        target.Initialize();
        nodes.ForEach(target.AddNode);
        ways.ForEach(target.AddWay);
        target.Flush();
        target.Close();
        return path;
    }

    private static Dictionary<string, string> Sorted(string cache) => Directory
        .GetFiles(Assert.Single(Directory.GetDirectories(cache)))
        .ToDictionary(path => Path.GetFileName(path), path => Convert.ToHexString(File.ReadAllBytes(path)));

    [Fact]
    public async Task ThreadsAndFlushesChangeNoFileOfASort()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = StrewnExtract();
        string one = Path.Combine(_folder, "one"), many = Path.Combine(_folder, "many");
        await new PbfMapSource(file, Source(), one) { SortThreads = 1 }.PrepareAsync(ct);
        await new PbfMapSource(file, Source(), many) { SortThreads = 8, BatchBytes = 512, TileMemoryBytes = 4096 }
            .PrepareAsync(ct);

        Dictionary<string, string> files = Sorted(one);
        Assert.Contains("summary.bin", files.Keys);
        Assert.Contains("coast.bin", files.Keys);
        Assert.True(files.Keys.Count(name => name.EndsWith(".pbf", StringComparison.Ordinal)) > 64);
        Assert.Equal(files.OrderBy(t => t.Key), Sorted(many).OrderBy(t => t.Key));
    }

    // The sort takes the summary from the objects; without the file it is made from the written tiles.
    [Fact]
    public async Task TheSummaryOfASortIsThatOfItsTiles()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = StrewnExtract(), cache = Path.Combine(_folder, "cache");
        await new PbfMapSource(file, Source(), cache).PrepareAsync(ct);
        string summary = Path.Combine(Assert.Single(Directory.GetDirectories(cache)), "summary.bin");
        byte[] sorted = File.ReadAllBytes(summary);
        Assert.True(sorted.Length > 1000);

        File.Delete(summary);
        ISummarisedMapSource source = new PbfMapSource(file, Source(), cache);
        await source.GetSummaryAsync(Everything, ct);

        Assert.Equal(sorted, File.ReadAllBytes(summary));
    }

    // A folder in the place of the file is refused as a file is that another process holds.
    [Fact]
    public async Task ASummaryThatCannotBeReadOrWrittenCostsNoResult()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = StrewnExtract(), cache = Path.Combine(_folder, "cache");
        await new PbfMapSource(file, Source(), cache).PrepareAsync(ct);
        string folder = Assert.Single(Directory.GetDirectories(cache)), summary = Path.Combine(folder, "summary.bin");
        int files = Directory.GetFiles(folder).Length;
        File.Delete(summary);
        Directory.CreateDirectory(summary);

        ISummarisedMapSource source = new PbfMapSource(file, Source(), cache);
        Assert.NotNull(await source.GetSummaryAsync(Everything, ct));

        Assert.Equal(files - 1, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task ASortStoppedWhileThreadsBuildTilesLeavesNothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = StrewnExtract(), cache = Path.Combine(_folder, "cache");
        using var cancelled = new CancellationTokenSource();
        CancellationToken stopped = default;
        var source = new PbfMapSource(file, Source(), cache) { SortThreads = 8 };
        source.SortStarts = stop => stopped = stop;
        source.TileBuilt = _ =>
        {
            cancelled.Cancel();
            stopped.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.PrepareAsync(cancelled.Token));
        Assert.Empty(Directory.GetFileSystemEntries(cache));
    }

    private static readonly GeoBounds Everything = new(47.9, 8.9, 48.5, 10.0);

    private static string Answer(MapData data) => System.Text.Json.JsonSerializer.Serialize(new
    {
        data.Water, data.Ways, data.Coastlines, data.Buildings, data.Areas, data.Points, data.BridgeOutlines,
    });

    [Fact]
    public async Task KeptTilesGiveTheSameAnswerAsParsedOnes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WaterExtract(), cache = Path.Combine(_folder, "cache");
        int parsed = 0;
        var none = new PbfMapSource(file, Source(), cache) { TileCacheBytes = 0 };
        var all = new PbfMapSource(file, Source(), cache) { TileParsed = () => Interlocked.Increment(ref parsed) };
        string expected = Answer(await none.GetFeaturesAsync(Everything, MapLayers.All, ct));
        Assert.Equal(0, none.HeldBytes);

        Assert.Equal(expected, Answer(await all.GetFeaturesAsync(Everything, MapLayers.All, ct)));
        int first = parsed;
        Assert.Equal(expected, Answer(await all.GetFeaturesAsync(Everything, MapLayers.All, ct)));
        Assert.True(first > 0);
        Assert.Equal(first, parsed);

        // Room for half: tiles are dropped, and parsed again.
        int again = 0;
        var half = new PbfMapSource(file, Source(), cache)
        {
            TileCacheBytes = all.HeldBytes / 2,
            TileParsed = () => Interlocked.Increment(ref again),
        };
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(expected, Answer(await half.GetFeaturesAsync(Everything, MapLayers.All, ct)));
            Assert.InRange(half.HeldBytes, 1, half.TileCacheBytes);
        }

        Assert.True(again > first);
    }

    [Fact]
    public async Task AReaderUsedAgainReadsEachTileLikeANewOne()
    {
        string cache = Path.Combine(_folder, "cache");
        foreach (string file in new[] { WaterExtract(), RoadExtract() })
        {
            await new PbfMapSource(file, Source(), cache).PrepareAsync(TestContext.Current.CancellationToken);
        }

        string[] tiles = Directory.GetFiles(cache, "*.pbf", SearchOption.AllDirectories);
        Assert.True(tiles.Length > 2);
        using var reader = new PbfTileReader();
        foreach (string path in tiles.Concat(tiles.AsEnumerable().Reverse()))
        {
            byte[] tile = File.ReadAllBytes(path);
            using var source = new PBFOsmStreamSource(new MemoryStream(tile));
            Assert.Equal(Text(source), Text(reader.Read(tile)));
        }

        static string Text(IEnumerable<OsmGeo> objects) => string.Join('\n', objects.Select(o => string.Join(' ',
            o.Type, o.Id, o.UserName, string.Join(',', (o.Tags ?? new TagsCollection()).Select(t => $"{t.Key}={t.Value}")),
            o switch
            {
                Node n => $"{n.Latitude:R} {n.Longitude:R}",
                Way w => string.Join(',', w.Nodes),
                Relation r => string.Join(',', r.Members.Select(m => $"{m.Type}{m.Id}{m.Role}")),
                _ => "",
            })));
    }

    [Fact]
    public async Task AWriterUsedAgainWritesTheSameBytesAsANewOne()
    {
        string cache = Path.Combine(_folder, "cache");
        foreach (string file in new[] { WaterExtract(), RoadExtract() })
        {
            await new PbfMapSource(file, Source(), cache).PrepareAsync(TestContext.Current.CancellationToken);
        }

        string[] tiles = Directory.GetFiles(cache, "*.pbf", SearchOption.AllDirectories);
        Assert.True(tiles.Length > 2);
        using var reader = new PbfTileReader();
        var writer = new PbfTileWriter();
        foreach (string path in tiles.Concat(tiles.AsEnumerable().Reverse()))
        {
            List<OsmGeo> objects = reader.Read(File.ReadAllBytes(path));
            using var bytes = new MemoryStream();
            var target = new PBFOsmStreamTarget(bytes);
            target.RegisterSource(objects);
            target.Pull();
            Assert.Equal(bytes.ToArray(), writer.Write(objects));
        }

        // Nothing of the tile before may be left in an empty one.
        Assert.Equal(new PbfTileWriter().Write([]), writer.Write([]));
    }

    [Fact]
    public async Task ADamagedTileDoesNotSpoilTheNextOnes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WaterExtract(), cache = Path.Combine(_folder, "cache");
        var source = new PbfMapSource(file, Source(), cache) { TileCacheBytes = 0, ParseThreads = 1 };
        string expected = Answer(await source.GetFeaturesAsync(Everything, MapLayers.All, ct));
        foreach (string path in Directory.GetFiles(cache, "t*.pbf", SearchOption.AllDirectories))
        {
            byte[] whole = File.ReadAllBytes(path);
            File.WriteAllBytes(path, whole[..(whole.Length * 2 / 3)]);
            await Assert.ThrowsAsync<DataUnavailableException>(
                async () => await source.GetFeaturesAsync(Everything, MapLayers.All, ct));
            File.WriteAllBytes(path, whole);
            Assert.Equal(expected, Answer(await source.GetFeaturesAsync(Everything, MapLayers.All, ct)));
        }
    }

    [Fact]
    public async Task TheNumberOfThreadsDoesNotChangeTheAnswer()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WaterExtract();
        var answers = new List<string>();
        foreach (int threads in new[] { 1, 8 })
        {
            var source = new PbfMapSource(file, Source()) { ParseThreads = threads };
            answers.Add(Answer(await source.GetFeaturesAsync(Everything, MapLayers.All, ct)));
        }

        Assert.Equal(answers[0], answers[1]);
    }

    [Fact]
    public async Task RequestsAtTheSameTimeShareTheTiles()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WaterExtract();
        var source = new PbfMapSource(file, Source());
        string expected = Answer(await new PbfMapSource(file, Source()) { TileCacheBytes = 0 }
            .GetFeaturesAsync(Everything, MapLayers.All, ct));

        MapData[] answers = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => source.GetFeaturesAsync(Everything, MapLayers.All, ct).AsTask()));

        Assert.All(answers, a => Assert.Equal(expected, Answer(a)));
    }

    [Fact]
    public async Task ACancelledRequestLeavesOnlyWholeTiles()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WaterExtract();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var source = new PbfMapSource(file, Source()) { TileParsed = cancel.Cancel };
        await source.PrepareAsync(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await source.GetFeaturesAsync(Everything, MapLayers.All, cancel.Token));
        Assert.True(source.HeldBytes > 0);

        MapData after = await source.GetFeaturesAsync(Everything, MapLayers.All, ct);
        MapData expected = await new PbfMapSource(file, Source()) { TileCacheBytes = 0 }
            .GetFeaturesAsync(Everything, MapLayers.All, ct);
        Assert.Equal(Answer(expected), Answer(after));
    }

    [Fact]
    public async Task LettingGoOfWhatTheLayersDoNotNeedChangesNoAnswer()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        MapLayers[] asked =
        [
            .. Enum.GetValues<MapLayers>(), MapLayers.Bridges | MapLayers.LandCover | MapLayers.Parking | MapLayers.WindPower,
        ];
        foreach (string file in new[] { WaterExtract(), RoadExtract() })
        {
            var source = new PbfMapSource(file, Source());
            var all = new PbfMapSource(file, Source()) { HoldEverything = true };
            foreach (MapLayers layers in asked)
            {
                MapData expected = await all.GetFeaturesAsync(Everything, layers, ct);
                MapData answer = await source.GetFeaturesAsync(Everything, layers, ct);
                Assert.Equal(Text(expected), Text(answer));
            }
        }

        static string Text(MapData data) => System.Text.Json.JsonSerializer.Serialize(new
        {
            data.Buildings, data.Ways, data.BridgeOutlines, data.Areas, data.Water, data.Points, data.Coastlines, data.Notices,
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaterIsAnsweredTheSameFromItsOwnTiles(bool cached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = WaterExtract();
        string? cache = cached ? Path.Combine(_folder, "cache") : null;
        var own = new PbfMapSource(file, Source(), cache);
        var full = new PbfMapSource(file, Source(), cache) { FullTilesOnly = true };

        foreach (GeoBounds bounds in new[]
        {
            new GeoBounds(48.001, 9.001, 48.009, 9.009),
            new GeoBounds(48.04, 9.09, 48.06, 9.11),
            new GeoBounds(47.9, 8.9, 48.5, 10.0),
        })
        {
            MapData a = await own.GetFeaturesAsync(bounds, MapLayers.Water, ct);
            MapData b = await full.GetFeaturesAsync(bounds, MapLayers.Water, ct);

            Assert.NotEmpty(a.Water);
            Assert.Equal(Text(b), Text(a));
        }

        // The pond, the lake with its island from two ways, the river line.
        MapData all = await own.GetFeaturesAsync(new GeoBounds(47.9, 8.9, 48.5, 10.0), MapLayers.Water, ct);
        Assert.Equal(2, all.Water.Length);
        Assert.Single(all.Ways);
        if (cache is not null)
        {
            Dictionary<string, string> tiles = Tiles(cache);
            Assert.Contains("w-large.pbf", tiles.Keys);
            Assert.True(tiles["w-large.pbf"].Length < tiles["large.pbf"].Length);
        }

        static string Text(MapData data) => System.Text.Json.JsonSerializer.Serialize(
            new { data.Water, data.Ways, data.Coastlines, data.Buildings, data.Notices });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoadsAreAnsweredTheSameFromTheirOwnTiles(bool cached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = RoadExtract();
        string? cache = cached ? Path.Combine(_folder, "cache") : null;
        var own = new PbfMapSource(file, Source(), cache);
        var full = new PbfMapSource(file, Source(), cache) { FullTilesOnly = true };

        static string Text(MapData data) => System.Text.Json.JsonSerializer.Serialize(
            new { data.Ways, data.Areas, data.Buildings, data.Water, data.Notices });

        // Around the squares, and on the long road far from them.
        var near = new GeoBounds(48.001, 9.001, 48.009, 9.009);
        var far = new GeoBounds(48.14, 9.44, 48.16, 9.46);
        foreach (GeoBounds bounds in new[] { near, far })
        {
            MapData answer = await own.GetFeaturesAsync(bounds, MapLayers.Roads, ct);
            Assert.Equal(Text(await full.GetFeaturesAsync(bounds, MapLayers.Roads, ct)), Text(answer));
        }

        MapData squares = await own.GetFeaturesAsync(near, MapLayers.Roads, ct);
        Assert.Equal(["osm:relation/1", "osm:way/3"], squares.Areas.Select(a => a.Id.Value));
        Assert.Equal(["osm:way/1", "osm:way/2"], squares.Ways.Select(w => w.Id.Value));
        MapData road = await own.GetFeaturesAsync(far, MapLayers.Roads, ct);
        Assert.Empty(road.Areas);
        Assert.Equal(["osm:way/1"], road.Ways.Select(w => w.Id.Value));

        if (cache is not null)
        {
            Dictionary<string, string> tiles = Tiles(cache);
            Assert.True(tiles["r-large.pbf"].Length <= tiles["large.pbf"].Length);
            Assert.True(tiles.Where(f => f.Key.StartsWith("r-t", StringComparison.Ordinal)).Sum(f => f.Value.Length)
                < tiles.Where(f => f.Key.StartsWith('t')).Sum(f => f.Value.Length));
        }
    }

    // A road over more than 16 tiles, a railway, a square as a way and one as a relation, a house and a meadow.
    private string RoadExtract()
    {
        string path = Path.Combine(_folder, "roads.osm.pbf");
        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();
        (double North, double East)[] places =
        [
            (48.002, 9.002), (48.30, 9.90),
            (48.003, 9.002), (48.003, 9.008),
            (48.004, 9.004), (48.004, 9.005), (48.005, 9.005),
            (48.006, 9.006), (48.006, 9.007), (48.007, 9.007),
            (48.007, 9.001), (48.007, 9.002), (48.008, 9.002),
        ];
        for (int i = 0; i < places.Length; i++)
        {
            target.AddNode(new Node { Id = i + 1, Latitude = places[i].North, Longitude = places[i].East });
        }

        void Way(long id, long[] nodes, params Tag[] tags) =>
            target.AddWay(new Way { Id = id, Nodes = nodes, Tags = new TagsCollection(tags) });
        Way(1, [1, 2], new Tag("highway", "primary"));
        Way(2, [3, 4], new Tag("railway", "rail"));
        Way(3, [5, 6, 7, 5], new Tag("highway", "pedestrian"), new Tag("area", "yes"));
        Way(4, [8, 9, 10, 8]);
        Way(5, [11, 12, 13, 11], new Tag("building", "house"), new Tag("height", "bad"));
        Way(6, [11, 12, 13, 11], new Tag("landuse", "meadow"));
        target.AddRelation(new Relation
        {
            Id = 1,
            Members = [new RelationMember { Type = OsmGeoType.Way, Id = 4, Role = "outer" }],
            Tags = new TagsCollection(
                new Tag("type", "multipolygon"), new Tag("highway", "pedestrian"), new Tag("area", "yes")),
        });
        target.Flush();
        target.Close();
        return path;
    }

    // A lake over more than 16 tiles, outer from two ways and with an island; a long road over as many; a
    // pond, a river line and a house.
    private string WaterExtract()
    {
        string path = Path.Combine(_folder, "water.osm.pbf");
        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();
        (double North, double East)[] places =
        [
            (48.00, 9.10), (48.00, 9.60), (48.20, 9.60), (48.20, 9.10),
            (48.08, 9.30), (48.08, 9.32), (48.10, 9.32), (48.10, 9.30),
            (48.002, 9.002), (48.002, 9.004), (48.004, 9.004),
            (48.005, 9.005), (48.006, 9.008), (48.30, 9.90),
            (48.007, 9.001), (48.007, 9.002), (48.008, 9.002),
        ];
        for (int i = 0; i < places.Length; i++)
        {
            target.AddNode(new Node { Id = i + 1, Latitude = places[i].North, Longitude = places[i].East });
        }

        void Way(long id, long[] nodes, params Tag[] tags) =>
            target.AddWay(new Way { Id = id, Nodes = nodes, Tags = new TagsCollection(tags) });
        Way(1, [1, 2, 3]);
        Way(2, [3, 4, 1]);
        Way(3, [5, 6, 7, 8, 5]);
        Way(4, [9, 10, 11, 9], new Tag("natural", "water"));
        Way(5, [12, 13], new Tag("waterway", "river"));
        Way(6, [12, 14], new Tag("highway", "primary"));
        Way(7, [15, 16, 17, 15], new Tag("building", "house"));
        target.AddRelation(new Relation
        {
            Id = 1,
            Members =
            [
                new RelationMember { Type = OsmGeoType.Way, Id = 1, Role = "outer" },
                new RelationMember { Type = OsmGeoType.Way, Id = 2, Role = "outer" },
                new RelationMember { Type = OsmGeoType.Way, Id = 3, Role = "inner" },
            ],
            Tags = new TagsCollection(new Tag("type", "multipolygon"), new Tag("natural", "water")),
        });
        target.Flush();
        target.Close();
        return path;
    }

    [Fact]
    public async Task UnsortedNodesAreRefusedAndNothingIsLeft()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string cache = Path.Combine(_folder, "cache");
        var source = new PbfMapSource(WideExtract(2, 1, 3, 4, 5, 6), Source(), cache);

        DataUnavailableException error = await Assert.ThrowsAsync<DataUnavailableException>(
            () => source.PrepareAsync(ct));

        Assert.Contains("osmium sort", error.Message, StringComparison.Ordinal);
        Assert.Equal("test-map", error.SourceId);
        Assert.Empty(Directory.GetFileSystemEntries(cache));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExtractThatCannotBeReadIsNotBlamedOnTheCacheFolder(bool cached)
    {
        string file = Extract();
        var source = new PbfMapSource(file, Source(), cached ? Path.Combine(_folder, "cache") : null);
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);

        DataUnavailableException error = await Assert.ThrowsAsync<DataUnavailableException>(
            () => source.PrepareAsync(TestContext.Current.CancellationToken));

        Assert.Contains("extract could not be read", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("cache folder", error.Message, StringComparison.Ordinal);
        Assert.Equal("test-map", error.SourceId);
    }

    [Fact]
    public async Task ASortRemovesWhatADeadOneLeftAndKeepsARunningOne()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string cache = Path.Combine(_folder, "cache");
        string dead = Path.Combine(cache, "map-old.tmp-dead"), live = Path.Combine(cache, "map-old.tmp-live");
        Directory.CreateDirectory(dead);
        Directory.CreateDirectory(live);
        File.WriteAllText(Path.Combine(dead, "nodes"), "x");
        File.WriteAllText(dead + ".lock", string.Empty);
        // A sort that died before it made its folder.
        string lone = Path.Combine(cache, "map-old.tmp-lone.lock");
        File.WriteAllText(lone, string.Empty);
        using var running = new FileStream(live + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);

        await new PbfMapSource(Extract(), Source(), cache).PrepareAsync(ct);

        Assert.False(Directory.Exists(dead));
        Assert.False(File.Exists(dead + ".lock"));
        Assert.False(File.Exists(lone));
        Assert.True(Directory.Exists(live));
        Assert.Equal(2, Directory.GetDirectories(cache).Length);
        Assert.Single(Directory.GetFiles(cache));
    }

    [Fact]
    public async Task ACacheFolderThatCannotBeWrittenIsAClearError()
    {
        string file = Path.Combine(_folder, "not-a-folder");
        File.WriteAllText(file, "x");
        var source = new PbfMapSource(Extract(), Source(), file);

        DataUnavailableException error = await Assert.ThrowsAsync<DataUnavailableException>(
            () => source.PrepareAsync(TestContext.Current.CancellationToken));

        Assert.Contains("free space", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledRequestDoesNotRestartTheSortForTheOthers()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var source = new PbfMapSource(Extract(), Source(), Path.Combine(_folder, "cache"));
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int sorts = 0;
        source.SortStarts = _ =>
        {
            Interlocked.Increment(ref sorts);
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
        };
        using var cancelled = new CancellationTokenSource();

        Task first = source.PrepareAsync(cancelled.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), ct));
        Task second = source.PrepareAsync(ct);
        await cancelled.CancelAsync();
        release.Set();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await second;
        Assert.Equal(1, sorts);
    }

    [Fact]
    public async Task TheSortStopsWhenNobodyWaitsForIt()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string cache = Path.Combine(_folder, "cache");
        var source = new PbfMapSource(Extract(), Source(), cache);
        using var started = new ManualResetEventSlim();
        source.SortStarts = stop =>
        {
            started.Set();
            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
        };
        using var cancelled = new CancellationTokenSource();

        Task only = source.PrepareAsync(cancelled.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), ct));
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only);
        Assert.Empty(Directory.GetFileSystemEntries(cache));
        source.SortStarts = null;
        await source.PrepareAsync(ct);
        Assert.Single(Directory.GetDirectories(cache));
    }

    [Fact]
    public async Task ACancelledPreparationLeavesNothingAndCanBeRepeated()
    {
        string extract = Extract(), cache = Path.Combine(_folder, "cache");
        var source = new PbfMapSource(extract, Source(), cache);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.PrepareAsync(cancelled.Token));
        await source.PrepareAsync(TestContext.Current.CancellationToken);

        Assert.Single(Directory.GetDirectories(cache));
    }
}
