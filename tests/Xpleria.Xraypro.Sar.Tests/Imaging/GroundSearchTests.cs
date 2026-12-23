using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>From a slant range to a place on uneven ground.</summary>
public sealed class GroundSearchTests
{
    private const double Spacing = 4;

    // The radar stands 10 km west of the middle of the terrain, 3,000 m high.
    private static readonly GeoPoint Middle = new(50, 9);
    private static readonly LocalFrame Frame = new(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));
    private static readonly GeoPoint Below = Geodesy.From(Middle, 270, 10000).Point;
    private static readonly GeoPosition Radar =
        new(Below.LatitudeDegrees, Below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel);

    private static readonly double Azimuth = Geodesy.Between(Below, Middle).StartAzimuthDegrees;

    // 1,200 m from west to east, 40 m from south to north; heights in the frame depend on east only.
    private static TerrainResult Ground(Func<double, double> height, double spacing = Spacing)
    {
        var layout = new TerrainLayout(-600, -20, spacing, (int)(1200 / spacing) + 1, (int)(40 / spacing) + 1);
        var heights = new float[layout.Columns * layout.Rows];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = (float)height(layout.WestMetres + (i % layout.Columns * spacing));
        }

        return new TerrainResult(
            Frame, GroundGrid.Create(layout, heights, new VerticalDatum("test")), new TerrainOrigin("test", "1", null),
            CreditSet.None, []);
    }

    private static double RangeTo(double east, double up)
    {
        LocalPoint radar = Frame.ToLocal(Radar);
        return PolarPoint.Between(radar, new LocalPoint(east, 0, up)).RangeMetres;
    }

    // Straight between the places of the line; none in a cell with a place without data.
    private static double HeightAt(float[] line, double east)
    {
        double at = (east + 600) / Spacing;
        int cell = (int)at;
        return at == cell ? line[cell] : line[cell] + ((line[cell + 1] - line[cell]) * (at - cell));
    }

    private static double East(GroundSearch.Result found) => Frame.ToLocal(new GeoPosition(
        found.Point.LatitudeDegrees, found.Point.LongitudeDegrees, found.HeightMetres, VerticalReference.MeanSeaLevel)).EastMetres;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(250, 123.4)]
    [InlineData(-40, -500)]
    public void FlatGroundHasOnePlace(double up, double east)
    {
        GroundSearch.Result found = GroundSearch.Find(Ground(_ => up), Radar, Azimuth, RangeTo(east, up));
        Assert.InRange(East(found) - east, -0.02, 0.02);
        Assert.Equal(up, found.HeightMetres, 1);
        Assert.Equal(1, found.Solutions);
        Assert.Null(found.Ambiguity);
    }

    [Fact]
    public void OnASteepSlopeTheNearestOfThreePlacesCounts()
    {
        // The ground rises by 40 m within one cell, so its top is nearer to the radar than its foot.
        TerrainResult terrain = Ground(east => east <= 0 ? 0 : 40);
        double range = RangeTo(0, 0) - 3;
        GroundSearch.Result found = GroundSearch.Find(terrain, Radar, Azimuth, range);
        Assert.Equal(3, found.Solutions);
        Assert.InRange(East(found), -3.3, -3);
        Assert.Equal(range, RangeTo(East(found), 0), 1);
        Assert.Equal("sar.range-ambiguous", found.Ambiguity!.Code);
        Assert.StartsWith("3 places", found.Ambiguity.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AStepDownIsFoundOnItsFace()
    {
        TerrainResult terrain = Ground(east => east <= 0 ? 40 : 0);
        double range = RangeTo(2, 20);
        GroundSearch.Result found = GroundSearch.Find(terrain, Radar, Azimuth, range);
        Assert.InRange(East(found), 1.95, 2.05);
        Assert.InRange(found.HeightMetres, 19.5, 20.5);
        Assert.Equal(1, found.Solutions);
    }

    [Fact]
    public void GroundWithoutDataIsRefused()
    {
        void Refused(Func<double, double> height, double range, string reason)
        {
            var refusal = Assert.Throws<InvalidRequestException>(
                () => GroundSearch.Find(Ground(height), Radar, Azimuth, range));
            Assert.Equal("SlantRangeMetres", refusal.Field);
            Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
        }

        Refused(east => east is > 90 and < 130 ? double.NaN : 0, RangeTo(110, 0), "no data");
        Refused(_ => double.NaN, RangeTo(0, 0), "no data");
        Refused(_ => 0, RangeTo(3000, 0), "no data");
        Refused(_ => 0, 2000, "no ground");
        Refused(_ => 0, RangeTo(601, 0), "reached");

        // A gap elsewhere does no harm.
        GroundSearch.Result found = GroundSearch.Find(
            Ground(east => east is > 90 and < 130 ? double.NaN : 0), Radar, Azimuth, RangeTo(60, 0));
        Assert.InRange(East(found), 59.98, 60.02);
    }

    // A piece of ground with data, from west to east, and the places on it that have the range.
    private sealed record Piece(double From, double To, List<double> Places);

    // The ground is straight within a cell, so the places there solve a quadratic equation.
    private static List<Piece> Solve(float[] line, double range)
    {
        LocalPoint radar = Frame.ToLocal(Radar);
        var pieces = new List<Piece>();
        for (int i = 0; i < 300; i++)
        {
            double slope = (line[i + 1] - line[i]) / Spacing;
            if (double.IsNaN(slope))
            {
                continue;
            }

            double start = -600 + (i * Spacing);
            if (pieces.Count == 0 || pieces[^1].To != start)
            {
                pieces.Add(new Piece(start, start, []));
            }

            pieces[^1] = pieces[^1] with { To = start + Spacing };
            (double away, double up) = (start - radar.EastMetres, line[i] - radar.UpMetres);
            double square = 1 + (slope * slope);
            double half = away + (slope * up);
            double rest = (away * away) + (radar.NorthMetres * radar.NorthMetres) + (up * up) - (range * range);
            double root = Math.Sqrt((half * half) - (square * rest));
            foreach (double at in new[] { (-half - root) / square, (-half + root) / square })
            {
                if (at >= 0 && at < Spacing)
                {
                    pieces[^1].Places.Add(start + at);
                }
            }
        }

        return pieces;
    }

    // Whether the place found is the right one by page 55 of the design: "the one with the smallest distance on the ground
    // counts", and "two solutions within one step of the walk are not seen, nor is one within a step of ground without data".
    private static bool IsNearest(List<Piece> pieces, double found, double step, out int passed)
    {
        (double At, int Piece)[] all = [.. pieces.SelectMany((piece, i) => piece.Places.Select(at => (at, i)))];
        int right = Array.IndexOf(all, all.MinBy(place => Math.Abs(place.At - found)));
        passed = right;

        // On ground that is nearly at right angles to the beam, 1 cm of range is more on the ground.
        return Math.Abs(all[right].At - found) < 0.5 && OnlyLimitsBefore(0);

        bool OnlyLimitsBefore(int i) => i == right
            || (i + 1 < right && all[i + 1].Piece == all[i].Piece && all[i + 1].At - all[i].At <= step + 0.01 && OnlyLimitsBefore(i + 2))
            || (i < right && Math.Min(all[i].At - pieces[all[i].Piece].From, pieces[all[i].Piece].To - all[i].At) <= step + 0.01
                && OnlyLimitsBefore(i + 1));
    }

    [Fact]
    public void AnyGroundEndsWithTheNearestPlaceAtTheDistanceOrARefusal()
    {
        var random = new Random(11);
        int places = 0;
        int passed = 0, same = 0;
        for (int run = 0; run < 300; run++)
        {
            double size = Math.Pow(10, random.NextDouble() * 3);
            float[] line = [.. Enumerable.Range(0, 302).Select(_ =>
                random.Next(run % 3 == 0 ? 20 : int.MaxValue) == 0 ? float.NaN : (float)(size * random.NextDouble()))];
            TerrainResult terrain = Ground(east => line[(int)Math.Round((east + 600) / Spacing)]);
            double range = RangeTo((random.NextDouble() * 1000) - 500, size / 2);
            try
            {
                GroundSearch.Result found = GroundSearch.Find(terrain, Radar, Azimuth, range);
                LocalPoint at = Frame.ToLocal(new GeoPosition(
                    found.Point.LatitudeDegrees, found.Point.LongitudeDegrees, found.HeightMetres, VerticalReference.MeanSeaLevel));
                Assert.InRange(PolarPoint.Between(Frame.ToLocal(Radar), at).RangeMetres - range, -0.11, 0.11);
                places++;

                List<Piece> pieces = Solve(line, range);
                string all = string.Join(", ", pieces.SelectMany(piece => piece.Places));
                string report = $"run {run}, size {size}: {at.EastMetres} found of {all}";
                Assert.True(IsNearest(pieces, at.EastMetres, Spacing, out int before), report);
                if (before > 0)
                {
                    passed++;
                    string finer = Finer(line, range, pieces, before);
                    same += finer == Same ? 1 : 0;
                    TestContext.Current.TestOutputHelper!.WriteLine(report + "; finer step: " + finer);
                }
            }
            catch (InvalidRequestException refusal)
            {
                Assert.Equal("SlantRangeMetres", refusal.Field);
            }
        }

        Assert.InRange(places, 200, 300);
        Assert.InRange(passed, 10, 100);
        Assert.InRange(same, 0, passed / 10);
    }

    private const string Same = "the same place found; those before it are closer together still";

    // The same ground in a grid 16 times as fine, which makes the step as fine: the step alone was the reason. The search
    // sees more of the nearer places then, or that the nearest cannot be known because data are missing there.
    private static string Finer(float[] line, double range, List<Piece> pieces, int before)
    {
        try
        {
            double found = East(GroundSearch.Find(Ground(east => HeightAt(line, east), Spacing / 16), Radar, Azimuth, range));
            Assert.True(IsNearest(pieces, found, Spacing / 16, out int now), $"finer step: {found} found of {string.Join(", ", pieces.SelectMany(piece => piece.Places))}");
            return now < before ? $"{found} found" : Same;
        }
        catch (InvalidRequestException refusal)
        {
            Assert.Contains("no data", refusal.Message, StringComparison.Ordinal);
            return refusal.Message;
        }
    }
}
