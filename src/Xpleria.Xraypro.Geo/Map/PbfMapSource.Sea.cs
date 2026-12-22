using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

// The sea. Preparing joins the coast lines and keeps them in one file. A request reads that file once for the
// cells of a fixed grid that it has not met, so that a place gets the same polygons whatever is asked.
public sealed partial class PbfMapSource
{
    private const string CoastFile = "coast.bin";

    // The side of a sea cell in degrees.
    private const double SeaCell = 0.25;

    // Cells of one request, and points of sea outlines kept for later requests.
    private const long SeaCellsAtMost = 10_000;
    private const long SeaPointsKept = 1_000_000;

    private sealed class SeaCache
    {
        public Dictionary<(int Row, int Column), SeaBuilder.Sea> Cells { get; } = [];

        public long Points { get; set; }
    }

    private static bool IsCoast(OsmSharp.Tags.TagsCollectionBase? tags) =>
        tags is not null && tags.TryGetValue("natural", out string? natural) && natural == "coastline";

    // A coast way in pieces where the extract lacks one of its points.
    private static void AddCoast(
        List<ImmutableArray<GeoPoint>> coasts, long[] nodes, Func<long, GeoPoint?> place)
    {
        var line = ImmutableArray.CreateBuilder<GeoPoint>();
        foreach (long node in nodes.Append(long.MinValue))
        {
            if (node != long.MinValue && place(node) is GeoPoint point)
            {
                line.Add(point);
                continue;
            }

            if (line.Count >= 2)
            {
                coasts.Add(line.ToImmutable());
            }

            line.Clear();
        }
    }

    private static byte[] CoastBytes(List<ImmutableArray<GeoPoint>> ways)
    {
        using var bytes = new MemoryStream();
        using (var into = new BinaryWriter(bytes))
        {
            foreach (ImmutableArray<GeoPoint> chain in SeaBuilder.Join(ways))
            {
                into.Write(chain.Length);
                foreach (GeoPoint point in chain)
                {
                    into.Write((int)Math.Round(point.LatitudeDegrees * 1e7));
                    into.Write((int)Math.Round(point.LongitudeDegrees * 1e7));
                }
            }
        }

        return bytes.ToArray();
    }

    // One chain in memory at a time.
    private static IEnumerable<ImmutableArray<GeoPoint>> Chains(Prepared prepared, CancellationToken ct)
    {
        using Stream stream = prepared.Folder is string folder
            ? File.OpenRead(Path.Combine(folder, CoastFile))
            : new MemoryStream(prepared.Coast, false);
        using var from = new BinaryReader(stream);
        while (stream.Position < stream.Length)
        {
            ct.ThrowIfCancellationRequested();
            var points = new GeoPoint[from.ReadInt32()];
            for (int i = 0; i < points.Length; i++)
            {
                double latitude = from.ReadInt32() / 1e7;
                points[i] = new GeoPoint(latitude, from.ReadInt32() / 1e7);
            }

            yield return System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(points);
        }
    }

    private static List<WaterBody> Sea(Prepared prepared, GeoBounds bounds, NoticeCounts counts, CancellationToken ct)
    {
        var keys = new SortedSet<(int Row, int Column)>();
        foreach (Box box in Boxes(bounds))
        {
            // Bounds that end at 90 or 180 degrees have no cell beyond.
            static int Index(double degrees, double end) =>
                (int)Math.Clamp(Math.Floor(degrees / SeaCell), -end / SeaCell, (end / SeaCell) - 1);
            int south = Index(box.South, 90), north = Index(box.North, 90);
            int west = Index(box.West, 180), east = Index(box.East, 180);
            if ((north - south + 1L) * (east - west + 1L) > SeaCellsAtMost)
            {
                throw new RequestTooLargeException("The requested map area is too large.");
            }

            for (int row = south; row <= north; row++)
            {
                for (int column = west; column <= east; column++)
                {
                    keys.Add((row, column));
                }
            }
        }

        var found = new Dictionary<(int Row, int Column), SeaBuilder.Sea>();
        SeaCache cache = prepared.Sea;
        lock (cache)
        {
            (int Row, int Column)[] missing = [.. keys.Where(key => !cache.Cells.ContainsKey(key))];
            foreach ((int Row, int Column) key in keys)
            {
                if (cache.Cells.TryGetValue(key, out SeaBuilder.Sea? known))
                {
                    found[key] = known;
                }
            }

            if (missing.Length > 0)
            {
                SeaBuilder.Sea[] built = SeaBuilder.Build(
                    () => Chains(prepared, ct), [.. missing.Select(CellBounds)], prepared.Box);
                for (int i = 0; i < missing.Length; i++)
                {
                    long points = 1 + built[i].Parts.Sum(p => p.Outline.Length + p.Islands.Sum(r => (long)r.Length));
                    if (cache.Points + points > SeaPointsKept)
                    {
                        cache.Cells.Clear();
                        cache.Points = 0;
                    }

                    cache.Cells[missing[i]] = found[missing[i]] = built[i];
                    cache.Points += points;
                }
            }
        }

        var water = new List<WaterBody>();
        foreach ((int Row, int Column) key in keys)
        {
            SeaBuilder.Sea sea = found[key];
            for (int i = 0; i < sea.Undecided; i++)
            {
                counts.Add(
                    "water.sea-undecided",
                    "parts of the map are taken as land because the coast lines do not settle whether they are sea");
            }

            water.AddRange(sea.Parts.Select((part, i) => new WaterBody(
                new FeatureId(FormattableString.Invariant($"sea/{key.Row}/{key.Column}/{i}")),
                WaterKind.Sea, part.Outline, part.Islands.Select(ring => (IReadOnlyList<GeoPoint>)ring))));
        }

        return water;
    }

    private static GeoBounds CellBounds((int Row, int Column) key) => new(
        key.Row * SeaCell, key.Column * SeaCell, (key.Row + 1) * SeaCell, (key.Column + 1) * SeaCell);
}
