using System.Diagnostics;
using System.Globalization;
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
            string[] files = [.. Directory.EnumerateFiles(folder, set + "*.pbf").Order(StringComparer.Ordinal)];
            byte[][] bytes = [];
            Timed($"{set}: files read", () => bytes = [.. files.Select(File.ReadAllBytes)]);
            Say(F($"{set}: {files.Length} files, {bytes.Sum(b => (long)b.Length) / 1e6:F1} MB"));
            foreach (int threads in new[] { 1, 4 })
            {
                var options = new ParallelOptions { MaxDegreeOfParallelism = threads };
                long objects = 0;
                Timed(F($"{set}: parsed, {threads} threads"), () => Parallel.ForEach(
                    bytes, options, tile => Interlocked.Add(ref objects, PbfReader.ReadAll(tile).Length)));
                Say(F($"{set}: {objects} objects"));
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
}
