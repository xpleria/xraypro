using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using static Xpleria.Xraypro.Sar.Tests.Imaging.LineTracerTests;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Known answers for the shape of things in the image. The radar is 3,000 m high and 10 km from the origin.</summary>
public sealed class ImageShapeTests
{
    // Where a point appears on the ground scale, counted from the origin.
    private static double Appears(double across, double up, double radarUp = 3000, double toRadar = 10000) =>
        Math.Sqrt(Math.Pow(toRadar + across, 2) + Math.Pow(radarUp - up, 2) - (radarUp * radarUp)) - toRadar;

    private static double ShadowEnd(double across, double up) => ((10000 + across) * 3000 / (3000 - up)) - 10000;

    private static int[] DarkColumns(RowSums sums, int row) =>
        [.. Enumerable.Range(0, sums.Columns).Where(column => !sums.IsLit(row, column))];

    private static int[] DarkRows(RowSums sums) =>
        [.. Enumerable.Range(0, sums.Rows).Where(row => DarkColumns(sums, row).Length > 0)];

    // One box 5 m high, 8 to 20 m east and 14 to 22 m north. Rows and far edge are worked out by hand: looking east,
    // the rows run south; looking west, north; looking north, east; looking south, west.
    [Theory]
    [InlineData(90, 16, 32, 20)]
    [InlineData(270, 88, 104, -8)]
    [InlineData(0, 76, 100, 22)]
    [InlineData(180, 20, 44, -14)]
    public async Task TheImageIsTurnedWithTheViewAndNeverMirrored(double look, int firstRow, int endRow, double farEdge)
    {
        (RowSums sums, _) = await Render(
            Mesh((_, _) => 0, Box(8, 20, 14, 22, 5)), Frame with { LookDirectionDegrees = look });
        Assert.Equal(Enumerable.Range(firstRow, endRow - firstRow), DarkRows(sums));
        foreach (int row in DarkRows(sums))
        {
            int[] dark = DarkColumns(sums, row);
            Assert.InRange(dark[0] - Frame.Column(Appears(farEdge, 5)), -0.05, 1.05);
            Assert.InRange(Frame.Column(ShadowEnd(farEdge, 5)) - (dark[^1] + 1), -0.05, 1.05);
        }
    }

    [Fact]
    public async Task TheFrontWallOfAThinBoxFillsPartOfTheStrip()
    {
        // 2 m deep: the wall's foot appears behind the roof's far edge, and 69.11 m stay dark.
        (RowSums sums, _) = await Render(Mesh((_, _) => 0, Box(-2, 0, -10, 10, 20)), Frame);
        int[] dark = DarkColumns(sums, 60);
        Assert.Equal(dark.Length - 1, dark[^1] - dark[0]);
        Assert.InRange(dark.Length * 0.5, 69.11 - 1, 69.12);
    }

    [Fact]
    public async Task AWallIsFoundOnEveryLineAndAPostOnOneAtMost()
    {
        (RowSums level, _) = await Render(Mesh((_, _) => 0), Frame);
        (RowSums wall, _) = await Render(Mesh((_, _) => 0, Box(0, 0.1f, -10, 10, 1)), Frame);
        Assert.Equal(Enumerable.Range(40, 40), DarkRows(wall));

        // Lines lie at 0.125 m, 0.375 m and so on; looking east, 0.1 m wide posts are met by one of them or by none.
        foreach ((float south, int rows) in new[] { (-0.17f, 1), (-0.3f, 0) })
        {
            (RowSums post, _) = await Render(Mesh((_, _) => 0, Box(0, 0.1f, south, south + 0.1f, 5)), Frame);
            Assert.Equal(rows, Enumerable.Range(0, post.Rows).Count(row =>
                Enumerable.Range(0, post.Columns).Any(column => post.Value(row, column) < 0.9 * level.Value(row, column))));
        }
    }

    [Fact]
    public async Task ABoxInFrontOfTheImageThrowsItsShadowInside()
    {
        // The box ends where its shadow ends 1 m inside the image, 66 m before the near edge.
        float farEdge = (float)((9941.0 * 2980 / 3000) - 10000);
        (RowSums sums, _) = await Render(
            Mesh((_, _) => 0, Box(farEdge - 20, farEdge, -10, 10, 20)), Frame with { NearMarginMetres = 0 });
        Assert.Equal([0, 1], DarkColumns(sums, 60));
        Assert.Empty(DarkColumns(sums, 10));

        // Control: a scene loaded without a margin lacks the box and its shadow.
        (RowSums without, _) = await Render(Mesh((_, _) => 0), Frame with { NearMarginMetres = 0 });
        Assert.Empty(DarkColumns(without, 60));
    }

    [Fact]
    public async Task ASlopeCostsWhatTheDesignSaysAndNeedsTheHalving()
    {
        // The rays reach up to 400 m on the slope, so the image and its targets are short.
        ImageFrame frame = Frame with { Columns = 100, NearMarginMetres = 0, FarMarginMetres = 50 };
        long first = (long)frame.Lines * frame.RaysPerLine;
        static SceneMesh Falling(double degrees)
        {
            double slope = Math.Tan(degrees * Math.PI / 180);
            return Mesh(0.5, (east, _) => -slope * east);
        }

        (_, LineTracer gentle) = await Render(Falling(5), frame);
        Assert.Equal(first, gentle.Rays);

        SceneMesh falling = Falling(14);
        (RowSums sums, LineTracer steep) = await Render(falling, frame);
        Assert.Empty(DarkRows(sums));
        Assert.InRange((double)steep.Rays / first, 3.9, 4.1);

        // Control: the same rays without halving leave holes that look like shadow.
        (RowSums holes, _) = await Render(falling, frame, mostHalvings: 0);
        Assert.Equal(frame.Rows, DarkRows(holes).Length);
    }

    [Fact]
    public async Task GroundFallingSteeperThanTheBeamIsAllShadow()
    {
        double slope = Math.Tan(17 * Math.PI / 180);
        (RowSums sums, _) = await Render(
            Mesh((east, _) => east < -100 ? 0 : -slope * (east + 100)), Frame with { NearMarginMetres = 60 });
        for (int row = 0; row < sums.Rows; row++)
        {
            Assert.Equal(sums.Columns, DarkColumns(sums, row).Length);
        }
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(24, false)]
    public async Task ASteepSlopeShowsItsTopBeforeItsFoot(double depth, bool layover)
    {
        // Ground rises 40 m from the origin over 8 m (78.7 degrees) or 24 m (59 degrees), then stays level.
        (RowSums sums, _) = await Render(
            Mesh((east, _) => 40 * Math.Clamp(east / depth, 0, 1)), Frame with { FarMarginMetres = 150 });
        double top = Appears(depth, 40);
        Assert.Equal(layover, top < 0);

        // The echo of the slope, and only that, is far brighter than level ground.
        double level = sums.Value(60, 10);
        int[] bright = [.. Enumerable.Range(0, sums.Columns).Where(column => sums.Value(60, column) > 10 * level)];
        Assert.InRange(bright[0] - Frame.Column(Math.Min(top, 0)), -1.05, 1.05);
        Assert.InRange(bright[^1] + 1 - Frame.Column(Math.Max(top, 0)), -1.05, 1.05);

        // Its brightness: the beam's area across its direction, pressed into the short stretch between top and foot.
        double beam = Math.Atan2(3000 - 20, 10000 + (depth / 2));
        double facing = Math.Cos(Math.Atan2(depth, 40) - beam);
        double across = Math.Sqrt((depth * depth) + 1600) * facing;
        double expected = across * LineTracerTests.Brightness.PerArea(SurfaceClass.UnknownGround, facing) * 0.5;
        double found = bright.Sum(column => sums.Value(60, column)) * 0.25;
        Assert.InRange(found / expected, 0.98, 1.05);
    }

    [Fact]
    public async Task ARoofNearerThanAnyGroundIsLeftOut()
    {
        // Radar 1,000 m high; a roof 20 m high where the ground lies at 10 degrees from the vertical is 995.74 m away.
        double away = 1000 * Math.Tan(10 * Math.PI / 180);
        ImageFrame frame = Frame with
        {
            RadarAcrossMetres = -away, RadarHeightMetres = 1000, StartAcrossMetres = 40, Columns = 100, NearMarginMetres = 80,
        };
        Assert.Equal(995.74, Math.Sqrt((980 * 980) + (away * away)), 2);
        (RowSums with, _) = await Render(Mesh((_, _) => 0, Box(-10, 10, -10, 10, 20)), frame);
        (RowSums without, _) = await Render(Mesh((_, _) => 0), frame);
        for (int column = 0; column < with.Columns; column++)
        {
            Assert.InRange(with.Value(60, column) / without.Value(60, column), 0.99, 1.01);
        }
    }
}
