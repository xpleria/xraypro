using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Echoes that come back over two surfaces, a wall and the ground in front of it.</summary>
public sealed class DoubleReflectionTests
{
    // The known answer: radar 100 m high, wall 100 m away.
    private const double Foot = 141.4213562373095;

    // Pixels of 0.1 m from 10 m in front of the wall to 10 m behind it, 4 m along the path.
    private static readonly ImageFrame Near = new()
    {
        LookDirectionDegrees = 90, RadarAcrossMetres = -100, RadarHeightMetres = 100, ReferenceHeightMetres = 0,
        StartAcrossMetres = -10.05, StartAlongMetres = -2, Columns = 200, Rows = 40, SpacingMetres = 0.1,
        NearMarginMetres = 10, FarMarginMetres = 30, ReflectionMetres = 100,
    };

    private static ImageFrame Without(ImageFrame frame) => frame with { ReflectionMetres = 0 };

    // The wall is the west side of a box.
    private static Solid Wall(float top = 10, float half = 40) => LineTracerTests.Box(0, 20, -half, half, top);

    /// <summary>What the reflections add to each pixel.</summary>
    private static async Task<double[,]> Added(SceneMesh mesh, ImageFrame frame)
    {
        (RowSums with, _) = await LineTracerTests.Render(mesh, frame);
        (RowSums without, _) = await LineTracerTests.Render(mesh, Without(frame));
        var added = new double[frame.Rows, frame.Columns];
        for (int row = 0; row < frame.Rows; row++)
        {
            for (int column = 0; column < frame.Columns; column++)
            {
                added[row, column] = (with.Raw(row, column) - without.Raw(row, column)) / RowSums.Scale;
            }
        }

        return added;
    }

    private static double Sum(double[,] values) => values.Cast<double>().Sum();

    [Fact]
    public async Task TheCornerAppearsAtItsFoot()
    {
        // Every height of the wall leads to nearly the same distance: 141.421 m from the foot, 141.640 m from 10 m up.
        double[,] added = await Added(LineTracerTests.Mesh((_, _) => 0, Wall()), Near);
        int first = (int)Near.Column(Math.Sqrt((Foot * Foot) - 10000) - 100);
        int last = (int)Near.Column(Math.Sqrt((141.640 * 141.640) - 10000) - 100);
        Assert.Equal((100, 103), (first, last));
        for (int row = 0; row < Near.Rows; row++)
        {
            for (int column = 0; column < Near.Columns; column++)
            {
                Assert.True(added[row, column] > 0 == (column >= first && column <= last), $"row {row}, column {column}");
            }
        }
    }

    [Fact]
    public async Task ItsEnergyCountsOnce()
    {
        double[,] added = await Added(LineTracerTests.Mesh((_, _) => 0, Wall()), Near);
        Assert.InRange(Sum(added) / Expected(_ => true), 0.98, 1.02);
    }

    // Each part of the wall sends back what the beam brings to it: q of the wall x q of the ground x area across the
    // beam. The area is the line's width x range x angle, from the foot to 10 m up. A part counts if the way back is
    // free from the place on the ground, given by its distance from the wall.
    private static double Expected(Func<double, bool> free)
    {
        double expected = 0;
        const int Parts = 10000;
        for (int i = 0; i < Parts; i++)
        {
            double up = (i + 0.5) * 10 / Parts;
            double square = 10000 + ((100 - up) * (100 - up));
            double angle = 100 / square * 10 / Parts;

            // The ray that comes back is parallel to the first one; the radar lies a little beside it.
            double ground = 100 - (up * 100 / (100 - up));
            if (!free(100 - ground))
            {
                continue;
            }

            double cosine = ((100 * ground) + ((100 - up) * 100)) / (Math.Sqrt(square) * Math.Sqrt((ground * ground) + 10000));
            expected += 0.8 * 0.3 * Near.Rows * 0.1 * Math.Sqrt(square) * angle * Math.Pow(cosine, 60) / (0.1 * 0.1);
        }

        return expected;
    }

    [Fact]
    public async Task ACoarserImageHoldsTheSameEnergy()
    {
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, Wall());
        double fine = Sum(await Added(mesh, Near)) * 0.01;
        ImageFrame coarse = Near with { StartAcrossMetres = -10, Columns = 40, Rows = 8, SpacingMetres = 0.5 };
        Assert.InRange(Sum(await Added(mesh, coarse)) * 0.25 / fine, 0.95, 1.05);
    }

    [Fact]
    public async Task ASlantPixelDividesReflectionsByTheAreaAtItsMiddle()
    {
        // Radar 100 m up and 33 m from the wall, so its foot is 105.3 m away: near the edge of the pixel from 105 to
        // 110 m. Both images trace the same rays; on the ground a pixel has 25 m2.
        ImageFrame ground = Near with
        {
            RadarAcrossMetres = -33, StartAcrossMetres = -10, StartAlongMetres = -10, Columns = 8, Rows = 4, SpacingMetres = 5,
        };
        ImageFrame slant = ground with { StartRangeMetres = 105, WidthMetres = ground.WidthMetres };
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, Wall(top: 30));
        double energy = Sum(await Added(mesh, ground)) * 25;
        double[,] added = await Added(mesh, slant);
        Assert.True(energy > 0);
        double inFirst = Enumerable.Range(0, slant.Rows).Sum(row => added[row, 0]);
        Assert.Equal(Sum(added), inFirst, 9);

        // 107.5 m lies 39.45 m away on the ground, so a metre of distance covers 2.725 m there.
        double area = 25 * 107.5 / Math.Sqrt((107.5 * 107.5) - (100 * 100));
        Assert.InRange(area, 68.1, 68.2);
        Assert.InRange(inFirst * area / energy, 0.9999, 1.0001);
    }

    [Fact]
    public async Task AWallTurnedAwayFades()
    {
        // Seen from 45 degrees above. A wall turned by an angle sends the echo beside the radar.
        double before = double.PositiveInfinity;
        foreach (double turn in new[] { 0.0, 5, 10, 30 })
        {
            (double sine, double cosine) = Math.SinCos(turn * Math.PI / 180);
            PlanePoint[] corners = [.. new[] { (0.0, -40.0), (20, -40), (20, 40), (0, 40) }.Select(
                p => new PlanePoint((float)((p.Item1 * cosine) - (p.Item2 * sine)), (float)((p.Item1 * sine) + (p.Item2 * cosine))))];
            Solid wall = Wall() with { Outline = [.. corners] };
            double sum = Sum(await Added(LineTracerTests.Mesh((_, _) => 0, wall), Near));
            Assert.True(sum < 0.9 * before, $"{sum} at {turn} degrees, {before} before");
            Assert.Equal(turn < 30, sum > 0);
            before = sum;
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    public async Task AWallTurnedSidewaysOrAwayGivesNoMirrorEcho(double turn)
    {
        // The wall's face turns about its own foot: at 90 degrees it is seen edge-on, at 180 it looks away from the
        // radar. Neither gives an echo over the ground where the unturned face gives its own.
        (double sine, double cosine) = Math.SinCos(turn * Math.PI / 180);
        PlanePoint[] corners = [.. new[] { (0.0, -40.0), (20, -40), (20, 40), (0, 40) }.Select(
            p => new PlanePoint((float)((p.Item1 * cosine) - (p.Item2 * sine)), (float)((p.Item1 * sine) + (p.Item2 * cosine))))];
        Solid wall = Wall() with { Outline = [.. corners] };
        Assert.Equal(0, Sum(await Added(LineTracerTests.Mesh((_, _) => 0, wall), Near)));
    }

    [Fact]
    public async Task WhatHidesTheWayBackEndsTheEcho()
    {
        // A bar 30 m in front of the wall, 22 to 25 m above the ground. The beam passes above it to the wall, and its own
        // echoes land before the image. It hides the radar from a part of the ground.
        Solid bar = LineTracerTests.Box(-30.1f, -30, -40, 40, 25) with { BaseUpMetres = 22 };
        double expected = Expected(ground => Height(ground, 30) > 25 || Height(ground, 30.1) < 22);
        Assert.InRange(expected / Expected(_ => true), 0.65, 0.75);
        Assert.InRange(Sum(await Added(LineTracerTests.Mesh((_, _) => 0, Wall(), bar), Near)) / expected, 0.98, 1.02);

        // Height of the way back at a distance from the wall.
        static double Height(double ground, double distance) => 100 * (distance - ground) / (100 - ground);
    }

    [Fact]
    public async Task ASurfaceBeyondTheGreatestDistanceGivesNothing()
    {
        // From 10 m up the way to the ground is 14 m long, so with 7 m the lower half of the wall is left.
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, Wall());
        double whole = Sum(await Added(mesh, Near));
        double half = Sum(await Added(mesh, Near with { ReflectionMetres = 7 }));
        Assert.InRange(half / whole, 0.45, 0.6);
    }

    [Fact]
    public async Task WhereTheImageBeginsChangesNoEcho()
    {
        // A steep bank from 0 to 4 m sends the beam level to a slope 60 m in front of it, and from there it returns. That
        // echo is 13 m farther away than the bank, at 17 m, although the first ray would reach the ground at 1.4 m. An
        // image that begins at 10 m does not trace that ray, so no image may show the echo.
        SceneMesh mesh = LineTracerTests.Mesh((east, _) => east switch
        {
            < -70 => 0, < -66 => 6.4, < -62 => 3.7, < -58 => 1, < -2 => -1.7, < 2 => 0, _ => 9.75,
        });
        ImageFrame wide = SceneMargins.Aim(
            Near with { StartAcrossMetres = -10, Columns = 80, Rows = 8, SpacingMetres = 0.5 }, mesh.LowestMetres, mesh.HighestMetres, ct: TestContext.Current.CancellationToken);
        ImageFrame late = SceneMargins.Aim(
            wide with { StartAcrossMetres = 10, Columns = 40 }, mesh.LowestMetres, mesh.HighestMetres, ct: TestContext.Current.CancellationToken);
        (RowSums first, _) = await LineTracerTests.Render(mesh, wide);
        (RowSums second, _) = await LineTracerTests.Render(mesh, late);
        for (int row = 0; row < late.Rows; row++)
        {
            for (int column = 0; column < late.Columns; column++)
            {
                Assert.Equal(first.Raw(row, column + 40), second.Raw(row, column));
            }
        }
    }

    [Theory]
    [InlineData(1, 64, 32768)]
    [InlineData(6, 5, 700)]
    [InlineData(16, 64, 2)]
    public async Task BlocksThreadsAndImagesBesideChangeNoBit(int threads, int blockRows, int batch)
    {
        // Turned walls on uneven ground, so that echoes land in other rows and some come from lines beside the image.
        SceneMesh mesh = Uneven();
        ImageFrame frame = LineTracerTests.Frame with { StartAlongMetres = -20, Rows = 80, Columns = 160, ReflectionMetres = 100 };
        (RowSums whole, LineTracer tracer) = await LineTracerTests.Render(mesh, frame);
        ImageFrame part = frame with { StartAlongMetres = -8, Rows = 30 };
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, CancellationToken.None);
        foreach (ImageFrame image in new[] { frame, part })
        {
            int skipped = image == part ? 24 : 0;
            var renderer = new BlockRenderer(
                () => new LineTracer(mesh, scene, image, LineTracerTests.Brightness, batch), threads, blockRows, image.BorderRows);
            long rays = await renderer.RenderAsync(
                image.Rows, image.Columns,
                (sums, first, rows, _) =>
                {
                    for (int row = first; row < first + rows; row++)
                    {
                        for (int column = 0; column < image.Columns; column++)
                        {
                            Assert.Equal(whole.Raw(row + skipped, column), sums.Raw(row, column));
                            Assert.Equal(whole.IsLit(row + skipped, column), sums.IsLit(row, column));
                        }
                    }

                    return default;
                },
                TestContext.Current.CancellationToken);
            Assert.True(image == part ? rays < tracer.Rays : rays == tracer.Rays);
        }
    }

    [Fact]
    public async Task EchoesLandInOtherRowsAndComeFromBesideTheImage()
    {
        // Otherwise the test above would show nothing: without the lines beside the image some energy is missing.
        SceneMesh mesh = Uneven();
        ImageFrame part = LineTracerTests.Frame with { StartAlongMetres = -8, Rows = 30, Columns = 160, ReflectionMetres = 100 };
        (RowSums whole, _) = await LineTracerTests.Render(mesh, part);
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, CancellationToken.None);
        var alone = new RowSums(0, part.Rows, part.Columns);
        var elsewhere = new DistantContributions(part.Rows, long.MaxValue);
        await new LineTracer(mesh, scene, part, LineTracerTests.Brightness, 32768).TraceAsync(
            alone, elsewhere, 0, part.Rows, TestContext.Current.CancellationToken);
        Assert.True(Total(alone) < Total(whole));

        static double Total(RowSums sums) =>
            Enumerable.Range(0, sums.Rows).Sum(row => Enumerable.Range(0, sums.Columns).Sum(column => sums.Value(row, column)));
    }

    [Fact]
    public async Task AMastElsewhereChangesNoBit()
    {
        ImageFrame frame = LineTracerTests.Frame with { Rows = 60, StartAlongMetres = -15, ReflectionMetres = 100 };
        (RowSums without, _) = await LineTracerTests.Render(Uneven(), frame);
        (RowSums with, _) = await LineTracerTests.Render(Uneven(LineTracerTests.Box(0, 6, 380, 386, 1200)), frame);
        for (int row = 0; row < with.Rows; row++)
        {
            for (int column = 0; column < with.Columns; column++)
            {
                Assert.Equal(without.Raw(row, column), with.Raw(row, column));
            }
        }
    }

    // Three houses turned by a few degrees.
    private static SceneMesh Uneven(params Solid[] more)
    {
        var houses = new List<Solid>(more);
        foreach ((double east, double north, double turn) in new[] { (-30.0, -14.0, 8.0), (-5, 0, -11), (-28, 13, 4) })
        {
            (double sine, double cosine) = Math.SinCos(turn * Math.PI / 180);
            houses.Add(LineTracerTests.Box(0, 1, 0, 1, 14) with
            {
                Outline = [.. new[] { (0.0, -6.0), (9, -6), (9, 6), (0, 6) }.Select(p => new PlanePoint(
                    (float)(east + (p.Item1 * cosine) - (p.Item2 * sine)), (float)(north + (p.Item1 * sine) + (p.Item2 * cosine))))],
            });
        }

        return LineTracerTests.Mesh((e, n) => 0.1 * Math.Sin(e / 9) * Math.Cos(n / 13), [.. houses]);
    }
}
