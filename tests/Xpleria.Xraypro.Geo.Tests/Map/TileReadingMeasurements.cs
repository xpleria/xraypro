using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

/// <summary>Where the time goes when stored map tiles are read; runs only when asked for.</summary>
public sealed class TileReadingMeasurements
{
    [Fact]
    public void MeasureTheReadingOfTiles()
    {
        string? tiles = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && !string.IsNullOrEmpty(tiles), "Measuring was not asked for.");
        void Say(string line) => File.AppendAllText(report!, line + Environment.NewLine);

        string folder = Directory.GetDirectories(tiles!, "map-*")[0];
        foreach (string set in new[] { "w-t", "t" })
        {
            var files = new List<string>();
            for (int y = 2352; y <= 2397; y++)
            {
                for (int x = 294; x <= 339; x++)
                {
                    string path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{set}{y}_{x}.pbf"));
                    if (File.Exists(path))
                    {
                        files.Add(path);
                    }
                }
            }

            byte[][] bytes = [];
            Timed($"{set}: files read", () => bytes = [.. files.Select(File.ReadAllBytes)]);
            Say(F($"{set}: {files.Count} files, {bytes.Sum(b => (long)b.Length) / 1e6:F1} MB"));
            byte[] smallest = bytes.MinBy(b => b.Length)!;
            Timed(F($"{set}: smallest tile, {smallest.Length} bytes, 100 times, a new source each, 1 thread"), () =>
            {
                for (int i = 0; i < 100; i++)
                {
                    Read(new PBFOsmStreamSource(new MemoryStream(smallest)));
                }
            });

            foreach (int threads in new[] { 1, 4 })
            {
                var options = new ParallelOptions { MaxDegreeOfParallelism = threads };
                long[] fresh = new long[bytes.Length], again = new long[bytes.Length];
                Timed(F($"{set}: a new source for each tile, {threads} threads"), () => Parallel.For(0, bytes.Length, options, i =>
                    fresh[i] = Read(new PBFOsmStreamSource(new MemoryStream(bytes[i])))));
                var readers = new ConcurrentBag<PbfTileReader>();
                Timed(F($"{set}: sources used again, {threads} threads"), () => Parallel.For(0, bytes.Length, options, i =>
                {
                    PbfTileReader reader = readers.TryTake(out PbfTileReader? free) ? free : new PbfTileReader();
                    again[i] = Read(reader.Read(bytes[i]));
                    readers.Add(reader);
                }));
                Say(F($"{set}: the same content in each tile: {fresh.SequenceEqual(again)}"));
            }
        }

        void Timed(string what, Action work)
        {
            GC.Collect();
            using Process self = Process.GetCurrentProcess();
            TimeSpan cpu = self.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            work();
            self.Refresh();
            Say(F($"{what}: {clock.Elapsed.TotalSeconds:F2} s, processor {(self.TotalProcessorTime - cpu).TotalSeconds:F2} s"));
        }
    }

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // Stands for the whole content of a tile, in its order.
    private static long Read(IEnumerable<OsmGeo> objects)
    {
        long sum = 0;
        foreach (OsmGeo item in objects)
        {
            var hash = new HashCode();
            hash.Add(item.Type);
            hash.Add(item.Id);
            hash.Add(item.UserName);
            foreach (Tag tag in item.Tags ?? new TagsCollection())
            {
                hash.Add(tag.Key);
                hash.Add(tag.Value);
            }

            switch (item)
            {
                case Node node:
                    hash.Add(node.Latitude);
                    hash.Add(node.Longitude);
                    break;
                case Way way:
                    foreach (long id in way.Nodes ?? [])
                    {
                        hash.Add(id);
                    }

                    break;
                case Relation relation:
                    foreach (RelationMember member in relation.Members ?? [])
                    {
                        hash.Add((member.Type, member.Id, member.Role));
                    }

                    break;
            }

            sum = unchecked((sum * 31) + hash.ToHashCode());
        }

        return sum;
    }
}
