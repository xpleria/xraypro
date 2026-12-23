using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// The sea of real extracts. Runs only where XRAYPRO_COAST names a folder of extracts and XRAYPRO_MEASURE a report
// file; one picture of each extract is written beside the report, with land, sea and the coast lines.
public sealed class CoastMeasurements
{
    [Fact]
    public async Task MeasureTheSea()
    {
        string? folder = Environment.GetEnvironmentVariable("XRAYPRO_COAST");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && folder is not null, "Measuring was not asked for.");
        CancellationToken ct = TestContext.Current.CancellationToken;
        foreach (string extract in Directory.EnumerateFiles(folder!, "*.pbf").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(extract).Split('.')[0];
            string cache = Directory.CreateTempSubdirectory().FullName;
            try
            {
                GeoBounds box;
                using (ExtractStream stream = ExtractStream.Open(extract, "osm"))
                {
                    box = PbfHeader.ReadBounds(stream) ?? throw new InvalidDataException("The extract states no box.");
                }

                var credit = new SourceDescriptor(new DataCredit
                {
                    SourceId = "osm",
                    AttributionText = "OpenStreetMap contributors",
                    LicenceName = "ODbL 1.0",
                    LicenceUrl = new Uri("https://opendatacommons.org/licenses/odbl/1-0/"),
                    DatasetUrl = new Uri("https://www.openstreetmap.org"),
                    DatasetVersion = "1",
                    Duties = LicenceDuties.Attribution,
                });
                var preparing = new PbfMapSource(extract, credit, cache) { Trace = line => Write(report!, $"{name}: {line}") };
                await Timed(report!, $"{name}: preparing", () => preparing.PrepareAsync(ct));

                var middle = new GeoPoint(
                    (box.SouthDegrees + box.NorthDegrees) / 2, (box.WestDegrees + box.EastDegrees) / 2);
                var one = new PbfMapSource(extract, credit, cache);
                await Timed(report!, $"{name}: one answer of one new cell", () => one.GetFeaturesAsync(
                    new GeoBounds(
                        middle.LatitudeDegrees - 0.01, middle.LongitudeDegrees - 0.01,
                        middle.LatitudeDegrees + 0.01, middle.LongitudeDegrees + 0.01),
                    MapLayers.Water, ct).AsTask());

                MapData? data = null;
                var all = new PbfMapSource(extract, credit, cache);
                await Timed(report!, $"{name}: the whole box", async () =>
                    data = await all.GetFeaturesAsync(box, MapLayers.Water, ct));
                WaterBody[] sea = [.. data!.Water.Where(w => w.Kind == WaterKind.Sea)];
                int largest = sea.Length == 0 ? 0 : sea.Max(w => w.Outline.Length + w.Islands.Sum(i => i.Length));
                string undecided = string.Join(
                    "; ", data.Notices.Where(n => n.Code == "water.sea-undecided").Select(n => n.Text));
                Write(report!, FormattableString.Invariant(
                    $"{name}: {sea.Length} pieces, {largest} points in the largest, {data.Coastlines.Length} coast lines; undecided: {(undecided.Length == 0 ? "none" : undecided)}"));
                Picture(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report!))!, name + ".png"), box, sea, data);
            }
            finally
            {
                Directory.Delete(cache, recursive: true);
            }
        }
    }

    private static void Write(string report, string line) => File.AppendAllText(report, line + Environment.NewLine);

    private static async Task Timed(string report, string what, Func<Task> work)
    {
        long held = GC.GetTotalMemory(true), allocated = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        await work();
        double seconds = clock.Elapsed.TotalSeconds;
        using Process process = Process.GetCurrentProcess();
        Write(report, FormattableString.Invariant(
            $"{what}: {seconds:F2} s, allocated {(GC.GetTotalAllocatedBytes(true) - allocated) >> 20} MB, held {(GC.GetTotalMemory(true) - held) >> 20} MB, peak working set {process.PeakWorkingSet64 >> 20} MB"));
    }

    // North at the top, 1600 points wide; sea blue, land sand, coast lines black.
    private static void Picture(string path, GeoBounds box, WaterBody[] sea, MapData data)
    {
        const int width = 1600;
        double across = (box.EastDegrees - box.WestDegrees)
            * Math.Cos((box.SouthDegrees + box.NorthDegrees) / 2 * Math.PI / 180);
        int height = Math.Clamp((int)(width * (box.NorthDegrees - box.SouthDegrees) / across), 1, 6000);
        double X(GeoPoint p) => (p.LongitudeDegrees - box.WestDegrees) / (box.EastDegrees - box.WestDegrees) * width;
        double Y(GeoPoint p) => (box.NorthDegrees - p.LatitudeDegrees) / (box.NorthDegrees - box.SouthDegrees) * height;
        var rows = new byte[height * ((width * 3) + 1)];
        void Set(int x, int y, byte red, byte green, byte blue)
        {
            if ((uint)x < width && (uint)y < (uint)height)
            {
                int at = (y * ((width * 3) + 1)) + 1 + (x * 3);
                (rows[at], rows[at + 1], rows[at + 2]) = (red, green, blue);
            }
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Set(x, y, 214, 196, 150);
            }
        }

        foreach (WaterBody piece in sea)
        {
            var crossings = new List<double>[height];
            foreach (IReadOnlyList<GeoPoint> ring in piece.Islands.Prepend(piece.Outline))
            {
                for (int i = 0; i < ring.Count; i++)
                {
                    double ax = X(ring[i]), ay = Y(ring[i]);
                    double bx = X(ring[(i + 1) % ring.Count]), by = Y(ring[(i + 1) % ring.Count]);
                    int first = Math.Max(0, (int)Math.Ceiling(Math.Min(ay, by) - 0.5));
                    for (int y = first; y < height && y + 0.5 < Math.Max(ay, by); y++)
                    {
                        (crossings[y] ??= []).Add(ax + (((y + 0.5) - ay) / (by - ay) * (bx - ax)));
                    }
                }
            }

            for (int y = 0; y < height; y++)
            {
                if (crossings[y] is not { } at)
                {
                    continue;
                }

                at.Sort();
                for (int i = 0; i + 1 < at.Count; i += 2)
                {
                    for (int x = (int)Math.Ceiling(at[i] - 0.5); x + 0.5 < at[i + 1]; x++)
                    {
                        Set(x, y, 90, 140, 200);
                    }
                }
            }
        }

        foreach (IReadOnlyList<GeoPoint> line in data.Coastlines)
        {
            for (int i = 1; i < line.Count; i++)
            {
                double ax = X(line[i - 1]), ay = Y(line[i - 1]), dx = X(line[i]) - ax, dy = Y(line[i]) - ay;
                int steps = (int)Math.Min(4 * width, Math.Max(Math.Abs(dx), Math.Abs(dy))) + 1;
                for (int step = 0; step <= steps; step++)
                {
                    Set((int)(ax + (dx * step / steps)), (int)(ay + (dy * step / steps)), 0, 0, 0);
                }
            }
        }

        WritePng(path, width, height, rows);
    }

    // The rows already start with the filter byte 0.
    private static void WritePng(string path, int width, int height, byte[] rows)
    {
        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        Chunk(file, "IHDR"u8, header);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zip.Write(rows);
        }

        Chunk(file, "IDAT"u8, packed.ToArray());
        Chunk(file, "IEND"u8, []);
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> type, byte[] data)
    {
        var number = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        byte[] body = [.. type, .. data];
        file.Write(body);
        uint crc = uint.MaxValue;
        foreach (byte value in body)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        file.Write(number);
    }
}
