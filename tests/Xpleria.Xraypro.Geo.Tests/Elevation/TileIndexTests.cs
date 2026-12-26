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

    [Fact]
    public async Task SourcesOfOneFolderDoNotLoseEachOthersHeights()
    {
        Write("a.xyz", 0);
        Write("b.xyz", 2);
        await Source().PrepareAsync(CancellationToken.None);
        var first = new TileIndex(Path.Combine(_root, "index.json"));
        var second = new TileIndex(Path.Combine(_root, "index.json"));
        var listed = new TileEntry("a", 1, 1, 0, 0, 1, 1, 2, 2, null, null);
        first.Set(listed);
        second.Set(listed);

        first.Set(listed.With([400, 403]));
        first.Save();
        second.Save();

        Assert.Equal(403, new TileIndex(Path.Combine(_root, "index.json")).Find("a", 1, 1)!.Highest);
    }

    [Fact]
    public async Task FilesOfOneNameInTwoFoldersAreNotTakenForEachOther()
    {
        string other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        string first = Write("a.xyz", 0);
        string second = Path.Combine(other, "a.xyz");
        File.WriteAllText(second, File.ReadAllText(first).Replace(" 40", " 50", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(second, File.GetLastWriteTimeUtc(first));
        var bounds = new GeoBounds(47.84, 9.0, 47.85, 9.01);

        await Source().GetElevationAsync(bounds, 1, CancellationToken.None);
        await Source(folder: other).GetElevationAsync(bounds, 1, CancellationToken.None);

        Assert.Equal(2, Directory.GetFiles(Cache, "*.tile", SearchOption.AllDirectories).Length);
    }

    // Two processes with one cache folder get in each other's way: a file cannot be replaced or read for a moment.
    // A folder in the place of the file is refused in the same way on every system.
    [Theory]
    [InlineData("credit")]
    [InlineData("tile")]
    [InlineData("open")]
    [InlineData("cache")]
    public async Task ACacheThatCannotBeUsedCostsNoResult(string blocked)
    {
        Write("a.xyz", 0);
        var bounds = new GeoBounds(47.852, 9.0, 47.854, 9.001);
        float[] expected = (await Source().GetElevationAsync(bounds, 1, CancellationToken.None)).Heights.ToArray();
        string tile = Assert.Single(Directory.GetFiles(Cache, "*.tile", SearchOption.AllDirectories));
        Assert.Equal([400f, 401f, 402f, 403f], expected.Where(float.IsFinite).Order());
        string credit = tile + ".credit.json";
        Assert.True(File.Exists(credit));

        FileStream? open = null;
        if (blocked == "open")
        {
            open = new FileStream(tile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        else if (blocked == "cache")
        {
            Directory.Delete(Cache, recursive: true);
            File.WriteAllText(Cache, "not a folder");
        }
        else
        {
            File.Delete(tile);
            File.Delete(credit);
            Directory.CreateDirectory(blocked == "tile" ? tile : credit);
        }

        using (open)
        {
            ElevationGrid grid = await Source().GetElevationAsync(bounds, 1, CancellationToken.None);
            Assert.Equal(expected, grid.Heights.ToArray());
        }

        // Without its credit no tile is stored, and nothing half written stays behind.
        Assert.True(blocked != "credit" || !File.Exists(tile));
        Assert.True(blocked == "cache" || Directory.GetFiles(Cache, "*", SearchOption.AllDirectories)
            .All(file => file.EndsWith(".json", StringComparison.Ordinal) || file.EndsWith(".tile", StringComparison.Ordinal)));
    }

    // Samples 2 m apart: read with a spacing of 1 m there is a gap between them.
    [Fact]
    public async Task ATileReadWithAnotherSpacingIsNotTakenFromTheCache()
    {
        File.WriteAllText(
            Path.Combine(Tiles, "a.xyz"), "500000 5300000 400\n500002 5300000 401\n500000 5300002 402\n500002 5300002 403\n");
        var bounds = new GeoBounds(47.852, 9.0, 47.854, 9.001);

        await Source(spacing: 2).PrepareAsync(CancellationToken.None);
        await Source(spacing: 1).PrepareAsync(CancellationToken.None);
        ElevationGrid wide = await Source(spacing: 2).GetElevationAsync(bounds, 1, CancellationToken.None);
        ElevationGrid close = await Source(spacing: 1).GetElevationAsync(bounds, 1, CancellationToken.None);

        Assert.Equal(2, wide.SpacingX);
        Assert.Equal(1, close.SpacingX);
        Assert.Equal([400f, 401f, 402f, 403f], close.Heights.ToArray().Where(float.IsFinite).Order());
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

    private ElevationTileSource Source(int threads = -1, string? folder = null, double spacing = 1) => new(
        folder ?? Tiles,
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
            ElevationKind.Ground, ElevationCrs.Utm(32, true), spacing, new VerticalDatum("DHHN2016"), null),
        new ElevationCacheOptions(Cache))
    { Threads = threads };
}
