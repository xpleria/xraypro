using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

public sealed class XyzTileReaderTests
{
    [Fact]
    public void ReadsUnorderedGappyGridSouthToNorth()
    {
        using var input = new StringReader("11 21 4\n10 20 1\n11 20 2\n10 22 5\n11 22 6\n");
        var raster = XyzTileReader.Read(input, TestContext.Current.CancellationToken);
        Assert.Equal(2, raster.Columns);
        Assert.Equal(3, raster.Rows);
        Assert.Equal(10, raster.SouthWestX);
        Assert.Equal(20, raster.SouthWestY);
        Assert.Equal(1, raster.SpacingX);
        Assert.Equal(1, raster.SpacingY);
        Assert.Equal(1, raster.Heights[0]);
        Assert.True(float.IsNaN(raster.Heights[2]));
        Assert.Equal(4, raster.Heights[3]);
        Assert.Equal(6, raster.Heights[5]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1 2 bad")]
    [InlineData("1 2 3\n1 2 4")]
    [InlineData("1 2 3.00000001\n1 2 3.00000002\n2 3 4")]
    [InlineData("0 0 1\n1 1 1\n2.5 2 1")]
    public void RefusesInvalidFiles(string text)
    {
        using var input = new StringReader(text);
        Assert.Throws<DataUnavailableException>(() => XyzTileReader.Read(input, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AGappyGridNeedsNoNeighbouringColumns()
    {
        using var input = new StringReader("0 0 1\n2 0 2\n5 0 3\n0 1 4\n");

        var raster = XyzTileReader.Read(input, TestContext.Current.CancellationToken);

        Assert.Equal((6, 2), (raster.Columns, raster.Rows));
        Assert.Equal(1, raster.SpacingX);
        Assert.True(float.IsNaN(raster.Heights[1]));
    }
}
