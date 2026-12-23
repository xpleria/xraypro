using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using OsmSharp;
using OsmSharp.Streams;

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
                var readers = new ConcurrentBag<(Exchange Stream, PBFOsmStreamSource Source)>();
                Timed(F($"{set}: sources used again, {threads} threads"), () => Parallel.For(0, bytes.Length, options, i =>
                {
                    if (!readers.TryTake(out (Exchange Stream, PBFOsmStreamSource Source) reader))
                    {
                        var stream = new Exchange();
                        reader = (stream, new PBFOsmStreamSource(stream));
                    }

                    reader.Stream.Next(bytes[i]);
                    again[i] = Read(reader.Source);
                    readers.Add(reader);
                }));
                Say(F($"{set}: {fresh.Sum()} objects, the same per tile: {fresh.SequenceEqual(again)}"));
            }
        }

        void Timed(string what, Action work)
        {
            GC.Collect();
            TimeSpan cpu = Environment.CpuUsage.TotalTime;
            var clock = Stopwatch.StartNew();
            work();
            Say(F($"{what}: {clock.Elapsed.TotalSeconds:F2} s, processor {(Environment.CpuUsage.TotalTime - cpu).TotalSeconds:F2} s"));
        }
    }

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static long Read(PBFOsmStreamSource source)
    {
        long count = 0;
        while (source.MoveNext())
        {
            OsmGeo item = source.Current();
            count += item.Id is not null ? 1 : 0;
        }

        return count;
    }

    // One tile after the other through the same stream, which ends after each until the next is put in.
    private sealed class Exchange : Stream
    {
        private byte[] _bytes = [];
        private int _at;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Next(byte[] bytes) => (_bytes, _at) = (bytes, 0);

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = Math.Min(buffer.Length, _bytes.Length - _at);
            _bytes.AsSpan(_at, count).CopyTo(buffer);
            _at += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
