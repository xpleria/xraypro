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
    }

    [Fact]
    public void TwoCellsShareThePointsOfTheirEdge()
    {
        ImmutableArray<GeoPoint> coast = Line((-0.1, 0.1), (0.6, 0.1));
        SeaBuilder.Sea[] cells = SeaBuilder.Build(
            () => [coast], [new GeoBounds(0, 0, 0.25, 0.25), new GeoBounds(0, 0.25, 0.25, 0.5)], Extract);

        static double[] Edge(SeaBuilder.Sea sea) =>
            [.. Assert.Single(sea.Parts).Outline.Where(p => p.LongitudeDegrees == 0.25).Select(p => p.LatitudeDegrees).Order()];

        Assert.Equal(Edge(cells[0]), Edge(cells[1]));
        Assert.Equal(21, Edge(cells[0]).Length);
    }

    [Fact]
    public void ALongCoastWithBothEndsLostLeavesOnlyThoseCellsOpen()
    {
        // A coast going east, sea to the south, whose ends the extract has lost in the first and the last of five cells.
        ImmutableArray<GeoPoint> coast = Line((0.1, 0.5), (1.5, 0.5), (2.5, 0.6), (3.5, 0.4), (4.9, 0.5));
        GeoBounds[] cells = [.. Enumerable.Range(0, 5).Select(i => new GeoBounds(0, i, 1, i + 1))];

        SeaBuilder.Sea[] seas = SeaBuilder.Build(() => [coast], cells, new GeoBounds(-1, -1, 2, 6));

        foreach (int i in new[] { 0, 4 })
        {
            Assert.Empty(seas[i].Parts);
            Assert.Equal(1, seas[i].Undecided);
        }

        for (int i = 1; i < 4; i++)
        {
            Assert.True(Water(seas[i], i + 0.5, 0.1));
            Assert.False(Water(seas[i], i + 0.5, 0.9));
            Assert.Equal(0, seas[i].Undecided);
        }
    }

    private static SeaBuilder.Grid Settle(GeoBounds extract, params ImmutableArray<GeoPoint>[] coasts) =>
        SeaBuilder.Settle(() => SeaBuilder.Join(coasts), extract);

    [Fact]
    public void TheOpenSeaIsFoundFromOneIslandSeveralCellsAway()
    {
        SeaBuilder.Grid grid = Settle(
            new GeoBounds(0, 0, 1.25, 1.25),
            Line((0.1, 0.1), (0.15, 0.1), (0.15, 0.15), (0.1, 0.15), (0.1, 0.1)));

        Assert.Equal(SeaBuilder.CellState.Coast, grid.At(0, 0));
        Assert.Equal(24, grid.States.Count(state => state == SeaBuilder.CellState.Sea));
    }

    // Columns 0 to 2: a coast with the sea to the east in column 0, and one in column 2 with the land or the sea
    // to the west.
    [Fact]
    public void TwoNeighboursThatDifferLeaveTheCellOpen()
    {
        var box = new GeoBounds(0, 0, 0.25, 0.75);
        ImmutableArray<GeoPoint> west = Line((0.1, 0), (0.1, 0.25));

        SeaBuilder.Grid torn = Settle(box, west, Line((0.6, 0), (0.6, 0.25)));
        SeaBuilder.Grid agreed = Settle(box, west, Line((0.6, 0.25), (0.6, 0)));

        Assert.Equal(SeaBuilder.CellState.Unsettled, torn.At(0, 1));
        Assert.Equal(SeaBuilder.CellState.Sea, agreed.At(0, 1));
    }

    [Fact]
    public void ARiverWhoseNearBankIsMissingDoesNotFloodTheLandBesideItSilently()
    {
        // Column 0 holds the river. Its west bank is whole; the east bank, the one beside column 1, stops in the
        // third cell from the top.
        SeaBuilder.Grid grid = Settle(
            new GeoBounds(0, 0, 1, 0.5), Line((0.1, 0), (0.1, 1)), Line((0.15, 1), (0.15, 0.6)));

        Assert.Equal(SeaBuilder.CellState.Unsettled, grid.At(2, 0));
        Assert.Equal(SeaBuilder.CellState.Land, grid.At(3, 1));
        Assert.Equal(SeaBuilder.CellState.Unsettled, grid.At(2, 1));

        // The known limit: nothing but the far bank speaks for these.
        Assert.Equal(SeaBuilder.CellState.Sea, grid.At(0, 1));
    }

    [Fact]
    public void WhatNoSettledCellReachesGoesByTheNearestCoast()
    {
        // The one coast ends in the middle column, which therefore says nothing.
        var box = new GeoBounds(0, 0, 0.25, 0.75);

        SeaBuilder.Grid grid = Settle(box, Line((0.3, 0), (0.3, 0.2)));

        Assert.Equal(SeaBuilder.CellState.Unsettled, grid.At(0, 1));
        Assert.Equal(SeaBuilder.CellState.Land, grid.At(0, 0));
        Assert.Equal(SeaBuilder.CellState.Sea, grid.At(0, 2));
    }

    [Fact]
    public void WhereTheNearestPointOfTheCoastIsALooseEndTheCellIsOpen()
    {
        SeaBuilder.Grid grid = Settle(new GeoBounds(0, 0, 0.25, 0.75), Line((0.3, 0), (0.3, 0.05)));

        Assert.Equal(SeaBuilder.CellState.Unsettled, grid.At(0, 0));
    }

    [Fact]
    public void ALineManyTimesLongerThanACellIsFollowedInEveryPart()
    {
        // 1001 points, so that the runs the cells skip by are used.
        ImmutableArray<GeoPoint> coast = Line([.. Enumerable.Range(0, 1001).Select(i => (i * 0.01, 0.5))]);
        GeoBounds[] cells = [new(0, 3, 1, 4), new(0, 8, 1, 9), new(2, 5, 3, 6)];

        SeaBuilder.Sea[] seas = SeaBuilder.Build(() => [coast], cells, null);

        Assert.True(Water(seas[0], 3.5, 0.25));
        Assert.False(Water(seas[0], 3.5, 0.75));
        Assert.True(Water(seas[1], 8.5, 0.25));
        Assert.Empty(seas[2].Parts);
    }

    [Fact]
    public void ACoastAcrossTheLongitude180StaysInOnePiece()
    {
        var cell = new GeoBounds(0, 179, 1, 180);

        SeaBuilder.Sea sea = SeaBuilder.Build(
            [Line((179.5, -0.5), (179.5, 0.5), (-179.5, 0.5), (-179.5, 1.5))], cell, null);

        Assert.Equal(0, sea.Undecided);
        Assert.True(Water(sea, 179.75, 0.25));
        Assert.False(Water(sea, 179.25, 0.25));
        Assert.False(Water(sea, 179.75, 0.75));
    }
}
