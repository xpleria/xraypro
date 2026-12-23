using Xpleria.Xraypro.Sar.Moving;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

public class ExposureTests
{
    [Theory]
    [InlineData(100, 10_440, 0.75, 2.16, 16)]
    [InlineData(200, 100_000, 0.5, 15.5, 32)]
    [InlineData(200, 200_000, 0.5, 31, 62)]
    public void TheDurationFollowsFromTheResolution(double speed, double range, double resolution, double seconds, int steps)
    {
        Exposure exposure = Exposure.Of(Exposure.SecondsFor(0.031, range, speed, resolution));

        Assert.Equal(seconds, exposure.Seconds, 0.005);
        Assert.Equal(steps, exposure.Steps);
        Assert.False(exposure.IsShortened);
    }

    [Fact]
    public void ALongExposureIsShortened()
    {
        double needed = Exposure.SecondsFor(0.031, 100_000, 20, 0.5);

        Assert.Equal(155, needed, 1e-9);
        Assert.Equal(new Exposure(32, 64, true), Exposure.Of(needed));
        Assert.Equal(new Exposure(32, 64, false), Exposure.Of(32));
    }

    [Fact]
    public void EveryExposureHasAMomentAtTheCentreTime()
    {
        for (double seconds = 0.05; seconds < 40; seconds += 0.05)
        {
            Exposure exposure = Exposure.Of(seconds);

            Assert.Equal(0, exposure.Offset(exposure.CentreMoment));
            Assert.InRange(exposure.Seconds / exposure.Steps, 0, 0.5);
            Assert.InRange(exposure.Steps, 16, 64);
        }
    }

    [Fact]
    public void TheMomentsLieEvenlyAroundTheCentreTime()
    {
        Exposure exposure = Exposure.Of(8);

        Assert.Equal(17, exposure.Moments);
        Assert.Equal(-4, exposure.Offset(0));
        Assert.Equal(0, exposure.Offset(8));
        Assert.Equal(0.5, exposure.Offset(9));
        Assert.Equal(4, exposure.Offset(16));
    }
}
