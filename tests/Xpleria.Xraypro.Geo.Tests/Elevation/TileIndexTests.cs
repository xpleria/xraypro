using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

public sealed class TileIndexTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tile-index-").FullName;

    public TileIndexTests() => Directory.CreateDirectory(Tiles);

    private string Tiles => Path.Combine(_root, "tiles");

    private string Cache => Path.Combine(_root, "cache");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task ANewSourceReadsOnlyNewAndChangedFiles()
    {
        string first = Write("a.xyz", 0);
        await Source().PrepareAsync(CancellationToken.None);

        // Same length and time: the index answers, so the file is not read.
        Spoil(first, keepTime: true);
        Write("b.xyz", 2);
        await Source().PrepareAsync(CancellationToken.None);

        Spoil(first, keepTime: false);
        await Assert.ThrowsAsync<DataUnavailableException>(() => Source().PrepareAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AFailedRunKeepsWhatItFinished()
    {
        string first = Write("a.xyz", 0);
        string last = Write("b.xyz", 2);
        Spoil(last, keepTime: false);
        await Assert.ThrowsAsync<DataUnavailableException>(() => Source(threads: 1).PrepareAsync(CancellationToken.None));

        Spoil(first, keepTime: true);
        Write("b.xyz", 2);
        await Source().PrepareAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ACancelledRunLeavesTheSourceUsable()
    {
        Write("a.xyz", 0);
        ElevationTileSource source = Source();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.PrepareAsync(cancelled.Token));
        await source.PrepareAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TheIndexHoldsTheLowestAndHighestHeight()
    {
        Write("a.xyz", 0);
        await Source().PrepareAsync(CancellationToken.None);

        string index = File.ReadAllText(Assert.Single(Directory.GetFiles(Cache, "*.index.json", SearchOption.AllDirectories)));

        Assert.Contains("\"Lowest\":400,\"Highest\":403", index, StringComparison.Ordinal);
    }

    // Two by two samples of 1 m in UTM 32 with the heights 400 to 403.
    private string Write(string name, int west)
    {
        string path = Path.Combine(Tiles, name);
        File.WriteAllText(path, string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{500000 + west} 5300000 400\n{500001 + west} 5300000 401\n{500000 + west} 5300001 402\n{500001 + west} 5300001 403\n"));
        return path;
    }

    private static void Spoil(string path, bool keepTime)
    {
        DateTime written = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, new string('x', (int)new FileInfo(path).Length));
        File.SetLastWriteTimeUtc(path, keepTime ? written : written.AddSeconds(5));
    }

    private ElevationTileSource Source(int threads = -1) => new(
        Tiles,
        new ElevationDescriptor(
            new SourceDescriptor(new DataCredit
            {
                SourceId = "a",
                AttributionText = "Synthetic",
                LicenceName = "none",
                LicenceUrl = new Uri("https://example.org/licence"),
                DatasetUrl = new Uri("https://example.org/data"),
                DatasetVersion = "1",
                Duties = LicenceDuties.Attribution,
            }),
            ElevationKind.Ground, ElevationCrs.Utm(32, true), 1, new VerticalDatum("DHHN2016"), null),
        new ElevationCacheOptions(Cache))
    { Threads = threads };
}
