using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

public sealed class NodeGridTests
{
    // Page 35: at most 0.5 mm in height on slopes up to 45 degrees, where 1 mm sideways is 1 mm in height.
    [Theory]
    [InlineData(0.5, 32)]
    [InlineData(0.5, 0)]
    [InlineData(47.65, 32)]
    [InlineData(47.65, 0)]
    [InlineData(70, 32)]
    [InlineData(70, 0)]
    [InlineData(83, 32)]
    [InlineData(83, 0)]
    [InlineData(-47.65, 0)]
    public void NodesKeepWithinHalfAMillimetreUpTo14Km(double latitude, int zone)
    {
        var frame = new LocalFrame(new GeoPosition(latitude, 9.5, 450, VerticalReference.MeanSeaLevel));
        var plane = new SourcePlane(zone == 0 ? ElevationCrs.Wgs84 : ElevationCrs.Utm(zone, true));
        var nodes = new NodeGrid(frame, plane);
        var random = new Random(1);
        NodeGrid.Block? last = null;

        for (int i = 0; i < 4000; i++)
        {
            double east = (random.NextDouble() - 0.5) * 20_000, north = (random.NextDouble() - 0.5) * 20_000;
            // Every other place in the middle of a block and between two levels, where the error is largest.
            if (i % 2 == 0)
            {
                east = (Math.Floor(east / NodeGrid.GroundMetres) + 0.5) * NodeGrid.GroundMetres;
                north = (Math.Floor(north / NodeGrid.GroundMetres) + 0.5) * NodeGrid.GroundMetres;
            }

            double up = i % 2 == 0 ? (random.Next(-1, 9) + 0.5) * NodeGrid.LevelMetres : (random.NextDouble() * 9500) - 500;

            (double x, double y, double height) = nodes.Above(east, north, ref last).At(up);
            (double exactX, double exactY, double exactHeight) = nodes.Exact(east, north, up);

            (double mx, double my) = plane.MetresPerUnit(exactY);
            double sideways = double.Hypot((x - plane.Near(exactX, x)) * mx, (y - exactY) * my);
            Assert.True(
                Math.Abs(height - exactHeight) + sideways <= 0.5e-3,
                $"east {east} north {north} up {up}: height {height - exactHeight}, sideways {sideways}");
        }
    }
}
