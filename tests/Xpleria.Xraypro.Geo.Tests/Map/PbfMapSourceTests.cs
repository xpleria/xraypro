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
            Assert.Equal("osm:way/2", Assert.Single(house.Parts).Id.Value);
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
    public async Task UnsortedNodesAreRefusedAndNothingIsLeft()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string cache = Path.Combine(_folder, "cache");
        var source = new PbfMapSource(WideExtract(2, 1, 3, 4, 5, 6), Source(), cache);

        DataUnavailableException error = await Assert.ThrowsAsync<DataUnavailableException>(
            () => source.PrepareAsync(ct));

        Assert.Contains("osmium sort", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(cache));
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
        using var running = new FileStream(live + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);

        await new PbfMapSource(Extract(), Source(), cache).PrepareAsync(ct);

        Assert.False(Directory.Exists(dead));
        Assert.False(File.Exists(dead + ".lock"));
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
