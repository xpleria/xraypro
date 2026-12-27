namespace Xpleria.Xraypro.Core.Tests;

public sealed class GroundMotionTests
{
    private static readonly LocalFrame Frame = new(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));

    // An even slope that rises to the east by 5 percent.
    private static double Rising(double east, double north) => 0.05 * east;

    [Theory]
    [InlineData(14, 0, 0.7)]
    [InlineData(-14, 0, -0.7)]
    [InlineData(0, 14, 0)]
    [InlineData(10, 10, 0.5)]
    [InlineData(36, 0, 1.8)]
    [InlineData(0, 0, 0)]
    public void AVehicleClimbsWithTheSlopeInTheDirectionItMoves(double east, double north, double climb)
    {
        Velocity velocity = GroundMotion.VelocityOn(Terrain(Rising), Vehicle(), State(east, north));

        Assert.Equal(climb, velocity.UpMetresPerSecond, 1e-3);
        Assert.Equal((east, north), (velocity.EastMetresPerSecond, velocity.NorthMetresPerSecond));
    }

    // It moves west and its front points east.
    [Fact]
    public void AReversingVehicleClimbsWhereItGoesNotWhereItLooks()
    {
        TargetState state = State(-2, 0) with { HeadingDegrees = 90 };

        Assert.Equal(-0.1, GroundMotion.VelocityOn(Terrain(Rising), Vehicle(), state).UpMetresPerSecond, 1e-3);
    }

    [Theory]
    [InlineData(20, 3)]
    [InlineData(-20, -3)]
    public void AClimbFromTheTerrainHasALimit(double east, double climb) => Assert.Equal(
        climb, GroundMotion.VelocityOn(Terrain((e, _) => 0.2 * e), Vehicle(), State(east, 0)).UpMetresPerSecond);

    // A step of 1 m under the vehicle rises over 2 m, but counts over 30 m.
    [Fact]
    public void TheSlopeIsTakenOverThirtyMetres()
    {
        Velocity velocity = GroundMotion.VelocityOn(Terrain((east, _) => east > 0 ? 1 : 0), Vehicle(), State(15, 0));

        Assert.Equal(0.5, velocity.UpMetresPerSecond, 1e-3);
    }

    [Fact]
    public void AClimbOfTheSourceStaysWithoutALimit()
    {
        TargetState state = State(14, 0) with { Velocity = new Velocity(14, 0, 5) };

        Assert.False(GroundMotion.ClimbsWithTerrain(Vehicle(), state));
        Assert.Equal(state.Velocity, GroundMotion.VelocityOn(Terrain(Rising), Vehicle(), state));
    }

    [Fact]
    public void WhatDoesNotDriveOnTheTerrainStaysLevel()
    {
        TerrainResult terrain = Terrain(Rising);
        TargetState state = State(14, 0);

        Assert.True(GroundMotion.ClimbsWithTerrain(Vehicle(), state));
        AssertLevel(Vehicle() with { StandsOnGround = false }, state);
        AssertLevel(Vehicle() with { Type = TargetType.Maritime }, state);
        AssertLevel(Vehicle(), state with { RoadLeavesTerrain = true });

        void AssertLevel(Target target, TargetState state)
        {
            Assert.False(GroundMotion.ClimbsWithTerrain(target, state));
            Assert.Equal(state.Velocity, GroundMotion.VelocityOn(terrain, target, state));
        }
    }

    // The grid ends 200 m from the middle. The corners are 2 m apart.
    [Theory]
    [InlineData(184, 0.7)]
    [InlineData(186, 0)]
    [InlineData(-184, 0.7)]
    [InlineData(-186, 0)]
    [InlineData(300, 0)]
    [InlineData(64, 0.7)]
    [InlineData(66, 0)]
    [InlineData(100, 0)]
    [InlineData(134, 0)]
    [InlineData(136, 0.7)]
    public void WithoutAHeightAheadOrBehindTheClimbIsZero(double atEast, double climb)
    {
        TerrainResult terrain = Terrain((east, north) => east is > 81 and < 119 ? double.NaN : Rising(east, north));

        Assert.Equal(climb, GroundMotion.VelocityOn(terrain, Vehicle(), State(14, 0, atEast)).UpMetresPerSecond, 1e-3);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "ground/2")]
    public void ASurfaceModelGivesNoClimb(bool surface, string? method)
    {
        TerrainResult terrain = Terrain(Rising, surface, method);

        Assert.False(GroundMotion.KnowsSlopes(terrain));
        Assert.True(GroundMotion.KnowsSlopes(Terrain(Rising)));
        Assert.Equal(0, GroundMotion.VelocityOn(terrain, Vehicle(), State(14, 0)).UpMetresPerSecond);
    }

    // There, level ground slopes by 1.6 percent against the plane of the frame.
    [Theory]
    [InlineData(36, 0)]
    [InlineData(0, 36)]
    public void LevelGroundFarFromTheOriginOfTheFrameIsLevel(double east, double north)
    {
        const double Far = 70_000;
        TerrainLayout layout = new(Far - 200, Far - 200, 2, 201, 201);
        var heights = new float[201 * 201];
        for (int i = 0; i < heights.Length; i++)
        {
            (double e, double n) = (Far - 200 + (i % 201 * 2), Far - 200 + (i / 201 * 2));
            double up = -Frame.ToGeographic(new LocalPoint(e, n, 0)).HeightMetres;
            for (int turn = 0; turn < 3; turn++)
            {
                up -= Frame.ToGeographic(new LocalPoint(e, n, up)).HeightMetres;
            }

            heights[i] = (float)up;
        }

        Assert.True(heights[0] < -700);
        var terrain = new TerrainResult(
            Frame, GroundGrid.Create(layout, heights, new VerticalDatum("test")), new TerrainOrigin("test", "1", null), CreditSet.None, []);

        Assert.Equal(0, GroundMotion.VelocityOn(terrain, Vehicle(), State(east, north, Far, Far)).UpMetresPerSecond, 1e-2);
    }

    private static Target Vehicle() => new(1, TargetType.Ground, new TargetSize(4, 2, 1.5), []) { StandsOnGround = true };

    private static TargetState State(double east, double north, double atEast = 0, double atNorth = 0)
    {
        GeoPoint place = Frame.ToGeographic(new LocalPoint(atEast, atNorth, 0)).Point;
        return new TargetState(
            new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel),
            new Velocity(east, north, 0), default, 0);
    }

    private static TerrainResult Terrain(Func<double, double, double> height, bool surface = false, string? method = null)
    {
        var builder = new TerrainGridBuilder(new TerrainLayout(-200, -200, 2, 201, 201), new VerticalDatum("test"));
        for (int row = 0; row < 201; row++)
        {
            for (int column = 0; column < 201; column++)
            {
                builder.Set(column, row, (float)height((column * 2) - 200, (row * 2) - 200));
            }
        }

        return new TerrainResult(
            Frame, surface ? builder.ToSurface() : builder.ToGround(), new TerrainOrigin("test", "1", method), CreditSet.None, []);
    }
}
