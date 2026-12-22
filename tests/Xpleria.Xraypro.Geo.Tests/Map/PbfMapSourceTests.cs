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
        Assert.Empty(Directory.GetDirectories(cache));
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
