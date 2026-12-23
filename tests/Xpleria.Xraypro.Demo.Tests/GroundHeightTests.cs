using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Demo.Tests;

public sealed class GroundHeightTests
{
    [Fact]
    public async Task TheFirstSourceThatKnowsThePointGivesTheHeight()
    {
        double height = await DemoApp.GroundHeightAsync(
            [new Flat(float.NaN), new Flat(395), new Flat(500)], 47.65, 9.48, TestContext.Current.CancellationToken);

        Assert.Equal(395, height);
    }

    [Fact]
    public async Task WithoutAnyHeightTheGroundIsAtSeaLevel()
    {
        double height = await DemoApp.GroundHeightAsync(
            [new Flat(float.NaN)], 47.65, 9.48, TestContext.Current.CancellationToken);

        Assert.Equal(0, height);
    }

    private sealed class Flat(float height) : IElevationSource
    {
        public ElevationDescriptor Descriptor { get; } = new(
            null!, default, default!, 30, default!, null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct) =>
            ValueTask.FromResult(new ElevationGrid(
                Descriptor, bounds.WestDegrees, bounds.SouthDegrees, 0.001, 0.001, 2, 1, [height, height]));
    }
}
