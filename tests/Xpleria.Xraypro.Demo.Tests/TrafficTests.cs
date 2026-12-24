using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Demo.Tests;

public sealed class TrafficTests
{
    [Fact]
    public void WithoutASettingTheTrafficIsTheUsualOne()
    {
        Assert.Equal(new WorldOptions { Seed = 1 }, DemoApp.WorldSettings(null));
    }

    [Fact]
    public void TheSettingIsTheNumberOfGroundVehiclesPerSquareKilometre()
    {
        Assert.Equal(
            new WorldOptions { Seed = 1, GroundTargetsPerSquareKilometre = 0.5 }, DemoApp.WorldSettings("0.5"));
    }

    [Theory]
    [InlineData("many")]
    [InlineData("-1")]
    [InlineData("6")]
    [InlineData("NaN")]
    [InlineData("0,5")]
    public void AWrongValueStopsTheStartInPlainWords(string value)
    {
        InvalidRequestException error =
            Assert.Throws<InvalidRequestException>(() => DemoApp.Create(["--traffic", value]));

        Assert.Contains("--traffic takes the ground vehicles", error.Message, StringComparison.Ordinal);
    }
}
