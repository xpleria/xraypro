using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Demo.Tests;

public sealed class SarRadarTests
{
    // Looking east with the place on the right means flying north; looking north means flying west.
    [Theory]
    [InlineData(90, 0, 100)]
    [InlineData(0, -100, 0)]
    public void TheRadarFliesPastWithThePlaceOnItsRight(double look, double east, double north)
    {
        PlatformState radar = SarJobs.Radar(new GeoPoint(47.65, 9.48), look, DateTimeOffset.UnixEpoch);

        Velocity velocity = Assert.NotNull(radar.Velocity);
        Assert.Equal(east, velocity.EastMetresPerSecond, 6);
        Assert.Equal(north, velocity.NorthMetresPerSecond, 6);
        Assert.Equal(0, velocity.UpMetresPerSecond);
    }
}
