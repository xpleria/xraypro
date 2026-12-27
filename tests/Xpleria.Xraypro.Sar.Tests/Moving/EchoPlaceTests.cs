using Xpleria.Xraypro.Sar.Moving;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

/// <summary>The known answers of the design page on moving vehicles.</summary>
public class EchoPlaceTests
{
    private const double Height = 3000;
    private const double Ground = 10_000;
    private const double PathSpeed = 100;

    [Theory]
    [InlineData(0, 0, 0, 0, 0, 0, 0)]
    [InlineData(0, 10, 0, -1000, -50.13, 2.00, 0.20)]
    [InlineData(0, -10, 0, 1000, -50.13, 2.00, 0.20)]
    [InlineData(10, 0, 0, 0, 0, 38.00, 0.08)]
    [InlineData(-10, 0, 0, 0, 0, 42.00, 0.13)]
    public void AVehicleLandsAndSmearsAsCalculatedByHand(
        double ahead, double across, double braking, double shift, double nearer, double smear, double smearAcross)
    {
        (double[] along, double[] ground) = Places(ahead, across, braking);

        Assert.Equal(shift, along[along.Length / 2], 0.005);
        Assert.Equal(nearer, ground[ground.Length / 2], 0.005);
        Assert.Equal(smear, along.Max() - along.Min(), 0.005);
        Assert.Equal(smearAcross, ground.Max() - ground.Min(), 0.005);
    }

    [Fact]
    public void ABrakingVehicleNearlyDissolves()
    {
        (double[] along, double[] ground) = Places(0, 10, 1);

        Assert.Equal(-1000, along[along.Length / 2], 0.005);
        Assert.Equal(-50.13, ground[ground.Length / 2], 0.005);
        Assert.Equal(198, along.Max() - along.Min(), 0.5);
        Assert.Equal(19.9, ground.Max() - ground.Min(), 0.05);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0.3)]
    [InlineData(1)]
    public void AStandingPointBesideTheMiddleLandsInItsTruePlace(double offset)
    {
        var point = new PathVector(7.5, Ground, 2 - Height);

        EchoPlace echo = EchoPlace.At(point, default, PathSpeed, offset);

        Assert.Equal(7.5, echo.Ahead, 1e-9);
        Assert.Equal(Math.Sqrt((point.Across * point.Across) + (point.Up * point.Up)), echo.Range, 1e-9);
    }

    // Along the path, and on the ground from the vehicle's place at the centre time.
    private static (double[] Along, double[] Ground) Places(double ahead, double across, double braking)
    {
        Exposure exposure = Exposure.Of(2);
        var along = new double[exposure.Moments];
        var ground = new double[exposure.Moments];
        for (int i = 0; i < exposure.Moments; i++)
        {
            double t = exposure.Offset(i);
            var point = new PathVector(ahead * t, Ground + (across * t) - (braking * t * t / 2), -Height);
            var velocity = new PathVector(ahead, across - (braking * t), 0);
            EchoPlace echo = EchoPlace.At(point, velocity, PathSpeed, t);
            along[i] = echo.Ahead;
            ground[i] = Math.Sqrt((echo.Range * echo.Range) - (Height * Height)) - Ground;
        }

        return (along, ground);
    }
}
