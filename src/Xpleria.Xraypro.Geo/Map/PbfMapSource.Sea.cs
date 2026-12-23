using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

// The sea. Preparing joins the coast lines, settles every cell of a fixed grid over the extract and keeps both
// in one file. A request reads the coast lines only for cells with a coast that it has not met, so that a place
// gets the same polygons whatever is asked.
public sealed partial class PbfMapSource
{
    private const string CoastFile = "coast.bin";

    private const double SeaCell = SeaBuilder.Side;

    // Cells of one request, and points of sea outlines kept for later requests.
    private const long SeaCellsAtMost = 10_000;
    private const long SeaPointsKept = 1_000_000;

    private sealed class SeaCache
    {
        public Dictionary<(int Row, int Column), SeaBuilder.Sea> Cells { get; } = [];

        public long Points { get; set; }

        public SeaBuilder.Grid? Grid { get; set; }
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

    // The states of the cells, then the chains.
    private byte[] CoastBytes(List<ImmutableArray<GeoPoint>> ways, GeoBounds? box)
    {
        ImmutableArray<GeoPoint>[] chains =
        [
            .. SeaBuilder.Join(ways).Select(chain => ImmutableArray.CreateRange(chain, p => new GeoPoint(
                Math.Round(p.LatitudeDegrees * 1e7) / 1e7, Math.Round(p.LongitudeDegrees * 1e7) / 1e7))),
        ];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SeaBuilder.Grid grid = SeaBuilder.Settle(() => chains, box);
        Trace?.Invoke(FormattableString.Invariant(
            $"sea states of {grid.States.Length} cells: {clock.Elapsed.TotalSeconds:F2} s"));
        using var bytes = new MemoryStream();
        using (var into = new BinaryWriter(bytes))
        {
            into.Write(grid.South);
            into.Write(grid.West);
            into.Write(grid.Rows);
            into.Write(grid.Columns);
            into.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(grid.States.AsSpan()));
            foreach (ImmutableArray<GeoPoint> chain in chains)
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

    private static BinaryReader CoastReader(Prepared prepared) => new(prepared.Folder is string folder
        ? File.OpenRead(Path.Combine(folder, CoastFile))
        : new MemoryStream(prepared.Coast, false));

    private static SeaBuilder.Grid States(BinaryReader from)
    {
        int south = from.ReadInt32(), west = from.ReadInt32(), rows = from.ReadInt32(), columns = from.ReadInt32();
        var states = new SeaBuilder.CellState[rows * columns];
        from.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(states.AsSpan()));
        return new SeaBuilder.Grid(south, west, rows, columns, states);
    }

    // One chain in memory at a time.
    private static IEnumerable<ImmutableArray<GeoPoint>> Chains(Prepared prepared, CancellationToken ct)
    {
        using BinaryReader from = CoastReader(prepared);
        States(from);
        Stream stream = from.BaseStream;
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
                if (cache.Grid is null)
                {
                    using BinaryReader from = CoastReader(prepared);
                    cache.Grid = States(from);
                }

                SeaBuilder.Grid grid = cache.Grid;
                (int Row, int Column)[] coastal =
                    [.. missing.Where(key => grid.At(key.Row, key.Column) == SeaBuilder.CellState.Coast)];
                SeaBuilder.Sea[] made = coastal.Length == 0 ? [] : SeaBuilder.Build(
                    () => Chains(prepared, ct), [.. coastal.Select(CellBounds)], prepared.Box);
                var ofCoast = coastal.Zip(made).ToDictionary(pair => pair.First, pair => pair.Second);
                foreach ((int Row, int Column) key in missing)
                {
                    SeaBuilder.Sea one = grid.At(key.Row, key.Column) switch
                    {
                        SeaBuilder.CellState.Coast => ofCoast[key],
                        SeaBuilder.CellState.Sea => SeaBuilder.Open(CellBounds(key), prepared.Box),
                        SeaBuilder.CellState.Unsettled => new SeaBuilder.Sea([], 1),
                        _ => new SeaBuilder.Sea([], 0),
                    };
                    long points = 1 + one.Parts.Sum(p => p.Outline.Length + p.Islands.Sum(r => (long)r.Length));
                    if (cache.Points + points > SeaPointsKept)
                    {
                        cache.Cells.Clear();
                        cache.Points = 0;
                    }

                    cache.Cells[key] = found[key] = one;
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
                    "parts of the map are taken as land because the coast lines do not settle whether they are sea", "part of the map is taken as land because the coast lines do not settle whether it is sea");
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
