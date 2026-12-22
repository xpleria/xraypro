using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// Coast lines have the land on their left. Points are written as (east, north) in a cell from 0 to 1 degree.
public sealed class SeaBuilderTests
{
    private static readonly GeoBounds Cell = new(0, 0, 1, 1);
    private static readonly GeoBounds Extract = new(-0.2, -0.2, 1.2, 1.2);

    private static ImmutableArray<GeoPoint> Line(params (double East, double North)[] points) =>
        [.. points.Select(p => new GeoPoint(p.North, p.East))];

    private static SeaBuilder.Sea Sea(params ImmutableArray<GeoPoint>[] coasts) => SeaBuilder.Build(coasts, Cell, Extract);

    private static bool Water(SeaBuilder.Sea sea, double east, double north) => sea.Parts.Any(part =>
        Inside(part.Outline, east, north) && !part.Islands.Any(island => Inside(island, east, north)));

    private static bool Inside(ImmutableArray<GeoPoint> ring, double x, double y)
    {
        bool inside = false;
        for (int i = 0; i < ring.Length; i++)
        {
            GeoPoint a = ring[i], b = ring[(i + 1) % ring.Length];
            if ((a.LatitudeDegrees > y) != (b.LatitudeDegrees > y)
                && x < a.LongitudeDegrees + ((y - a.LatitudeDegrees) / (b.LatitudeDegrees - a.LatitudeDegrees)
                    * (b.LongitudeDegrees - a.LongitudeDegrees)))
            {
                inside = !inside;
            }
        }

        return inside;
    }

    [Fact]
    public void ACoastGoingNorthHasTheSeaToTheEast()
    {
        SeaBuilder.Sea sea = Sea(Line((0.5, -0.5), (0.5, 1.5)));

        Assert.Single(sea.Parts);
        Assert.True(Water(sea, 0.75, 0.5));
        Assert.False(Water(sea, 0.25, 0.5));
    }

    [Fact]
    public void ACoastInSeveralWaysIsOneAndMayTurnBackToTheSameSide()
    {
        // A headland from the west: in along the south, round, and out again to the west.
        SeaBuilder.Sea sea = Sea(Line((0.6, 0.3), (0.6, 0.7), (-0.5, 0.7)), Line((-0.5, 0.3), (0.6, 0.3)));

        Assert.False(Water(sea, 0.3, 0.5));
        Assert.True(Water(sea, 0.8, 0.5));
        Assert.True(Water(sea, 0.3, 0.9));
        Assert.True(Water(sea, 0.3, 0.1));
        Assert.Equal(0, sea.Undecided);
    }

    [Fact]
    public void TwoCoastsLeaveAStrait()
    {
        SeaBuilder.Sea sea = Sea(Line((0.3, -0.5), (0.3, 1.5)), Line((0.7, 1.5), (0.7, -0.5)));

        Assert.True(Water(sea, 0.5, 0.5));
        Assert.False(Water(sea, 0.1, 0.5));
        Assert.False(Water(sea, 0.9, 0.5));
    }

    [Fact]
    public void AnIslandInTheOpenSeaAndOneBesideACoast()
    {
        ImmutableArray<GeoPoint> island = Line((0.6, 0.4), (0.8, 0.4), (0.8, 0.6), (0.6, 0.6), (0.6, 0.4));

        foreach (SeaBuilder.Sea sea in new[] { Sea(island), Sea(island, Line((0.2, -0.5), (0.2, 1.5))) })
        {
            Assert.False(Water(sea, 0.7, 0.5));
            Assert.True(Water(sea, 0.5, 0.5));
            Assert.Single(Assert.Single(sea.Parts).Islands);
        }
    }

    [Fact]
    public void ARingWithTheSeaInsideIsWaterAndTheRestIsLand()
    {
        SeaBuilder.Sea sea = Sea(Line((0.6, 0.4), (0.6, 0.6), (0.8, 0.6), (0.8, 0.4), (0.6, 0.4)));

        Assert.True(Water(sea, 0.7, 0.5));
        Assert.False(Water(sea, 0.3, 0.5));
    }

    [Fact]
    public void ACellWithoutACoastIsSeaOrLandByTheNearestOneInLine()
    {
        Assert.True(Water(Sea(Line((-0.5, -0.9), (-0.5, 1.9))), 0.5, 0.5));
        Assert.False(Water(Sea(Line((-0.5, 1.9), (-0.5, -0.9))), 0.5, 0.5));
        Assert.False(Water(Sea(Line((1.9, 1.5), (-0.9, 1.5))), 0.5, 0.5));
        Assert.Empty(Sea().Parts);
    }

    [Fact]
    public void ACoastCutByTheExtractIsClosedAlongItsEdge()
    {
        var extract = new GeoBounds(0.2, 0, 0.8, 1);

        SeaBuilder.Sea sea = SeaBuilder.Build([Line((0.5, -0.5), (0.5, 1.5))], Cell, extract);

        Assert.True(Water(sea, 0.75, 0.5));
        Assert.False(Water(sea, 0.75, 0.9));
        Assert.False(Water(sea, 0.75, 0.1));
    }

    [Fact]
    public void WhereACoastEndsInsideTheExtractTheCellIsLandAndCounted()
    {
        SeaBuilder.Sea sea = Sea(Line((0.5, -0.5), (0.5, 0.5)));

        Assert.Empty(sea.Parts);
        Assert.Equal(1, sea.Undecided);

        // A cell that the line does not reach is still decided by it.
        SeaBuilder.Sea east = SeaBuilder.Build([Line((-0.1, -0.5), (-0.1, 0.5))], Cell, Extract);
        Assert.True(Water(east, 0.5, 0.1));
        Assert.Equal(0, east.Undecided);
    }

    [Fact]
    public void TwoCellsShareThePointsOfTheirEdge()
    {
        ImmutableArray<GeoPoint> coast = Line((-0.1, -0.5), (-0.1, 1.5));
        SeaBuilder.Sea[] cells = SeaBuilder.Build(
            () => [coast], [new GeoBounds(0, 0, 0.25, 0.25), new GeoBounds(0, 0.25, 0.25, 0.5)], Extract);

        static double[] Edge(SeaBuilder.Sea sea) =>
            [.. Assert.Single(sea.Parts).Outline.Where(p => p.LongitudeDegrees == 0.25).Select(p => p.LatitudeDegrees).Order()];

        Assert.Equal(Edge(cells[0]), Edge(cells[1]));
        Assert.Equal(51, Edge(cells[0]).Length);
    }

    [Fact]
    public void ACoastAcrossTheLongitude180StaysInOnePiece()
    {
        var cell = new GeoBounds(0, 179, 1, 180);

        SeaBuilder.Sea sea = SeaBuilder.Build(
            [Line((179.5, -0.5), (179.5, 0.5), (-179.5, 0.5), (-179.5, 1.5))], cell, null);

        Assert.Equal(1, sea.Undecided);
        sea = SeaBuilder.Build([Line((179.5, -0.5), (179.5, 1.5))], cell, new GeoBounds(-0.4, 178, 1.4, -178));
        Assert.True(Water(sea, 179.75, 0.5));
        Assert.False(Water(sea, 179.25, 0.5));
    }
}
