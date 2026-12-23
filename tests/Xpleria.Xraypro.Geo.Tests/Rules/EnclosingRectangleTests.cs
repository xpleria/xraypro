using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;
using Xpleria.Xraypro.Shared;
using Xunit;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

/// <summary>A building gets the same rectangle, and with it the same roof, in every scene that shows it.</summary>
public sealed class EnclosingRectangleTests
{
    // Frames around the building, up to 3 km away, so that rounding and the turn of north differ.
    private static IEnumerable<ImmutableArray<PlanePoint>> InFrames((double Latitude, double Longitude)[] outline)
    {
        var random = new Random(4);
        for (int i = 0; i < 400; i++)
        {
            var frame = new LocalFrame(new GeoPosition(
                outline[0].Latitude + (0.05 * (random.NextDouble() - 0.5)),
                outline[0].Longitude + (0.08 * (random.NextDouble() - 0.5)), 400, VerticalReference.MeanSeaLevel));
            yield return
            [
                .. outline.Select(p => frame.ToLocal(new GeoPosition(p.Latitude, p.Longitude, 400, VerticalReference.MeanSeaLevel)))
                    .Select(p => new PlanePoint((float)p.EastMetres, (float)p.NorthMetres)),
            ];
        }
    }

    private static readonly (double East, double North)[] Triangle = [(0, 0), (14, 0), (5, 12)];

    private static (double East, double North)[] Box(double wide, double deep) => [(0, 0), (wide, 0), (wide, deep), (0, deep)];

    private static (double Latitude, double Longitude)[] OnEarth((double East, double North)[] corners, int first = 0)
    {
        var frame = new LocalFrame(new GeoPosition(47.65, 9.48, 400, VerticalReference.MeanSeaLevel));
        return
        [
            .. corners.Skip(first).Concat(corners.Take(first)).Select(c => frame.ToGeographic(new LocalPoint(c.East, c.North, 0)))
                .Select(p => (p.LatitudeDegrees, p.LongitudeDegrees)),
        ];
    }

    private static void SameInAllFrames((double Latitude, double Longitude)[] outline, double shorter)
    {
        var heights = new List<double>();
        var directions = new List<double>();
        foreach (ImmutableArray<PlanePoint> plan in InFrames(outline))
        {
            EnclosingRectangle found = EnclosingRectangle.Around(plan);
            Assert.Equal(shorter, found.ShorterMetres, 0.01);
            directions.Add(((Math.Atan2(found.AcrossNorth, found.AcrossEast) * 180 / Math.PI) + 361) % 180);
            MapBuilding building = new() { Id = new("test"), Area = new() { Outer = [] }, Roof = RoofShape.Gabled };
            heights.Add(HeightRule.Apply(building, "house", plan, 0, "test", new NoticeCounts()).RoofHeightMetres.Value);
        }

        Assert.InRange(heights.Max() - heights.Min(), 0, 0.001);

        // North itself turns by up to 0.03 degrees between these frames.
        Assert.InRange(directions.Max() - directions.Min(), 0, 0.1);
    }

    // Sides of 13, 14 and 15 m. The rectangle on each of them has 168 m², with shorter sides of 12.92, 12 and 11.2 m.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RectanglesOfTheSameAreaGiveTheSameRoofInEveryFrame(int first) => SameInAllFrames(OnEarth(Triangle, first), 11.2);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ASquareFacingNorthGivesTheSameRoofInEveryFrame(int first) => SameInAllFrames(OnEarth(Box(12, 12), first), 12);

    [Fact]
    public void ARectangleFacingNorthGivesTheSameRoofInEveryFrame() => SameInAllFrames(OnEarth(Box(9, 14)), 9);

    [Fact]
    public void TheDirectionIsThatOfTheShorterSide()
    {
        EnclosingRectangle found = EnclosingRectangle.Around([new(5, 5), new(15, 5), new(15, 25), new(5, 25)]);
        Assert.Equal((10.0, 20.0), (found.ShorterMetres, found.LongerMetres));
        Assert.Equal((1.0, 0.0), (Math.Abs(found.AcrossEast), Math.Abs(found.AcrossNorth)));
    }
}
