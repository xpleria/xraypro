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
    private static TerrainResult Ground(Func<double, double> height)
    {
        var layout = new TerrainLayout(-600, -20, Spacing, 301, 11);
        var heights = new float[layout.Columns * layout.Rows];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = (float)height(layout.WestMetres + (i % layout.Columns * Spacing));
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

    [Fact]
    public void AnyGroundEndsWithAPlaceAtTheDistanceOrARefusal()
    {
        var random = new Random(11);
        int places = 0;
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
            }
            catch (InvalidRequestException refusal)
            {
                Assert.Equal("SlantRangeMetres", refusal.Field);
            }
        }

        Assert.InRange(places, 200, 300);
    }
}
