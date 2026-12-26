using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>
/// The margins against a direct search. The search knows only places on circles, straight lines and halving, none of the
/// formulas.
/// </summary>
public sealed class SceneMarginsTests
{
    private const double Earth = 6371000;

    private static ImageFrame View(double radar, double distance, double reference = 0, double earth = Earth) => new()
    {
        LookDirectionDegrees = 90, RadarAcrossMetres = -distance, RadarHeightMetres = radar, ReferenceHeightMetres = reference,
        EarthRadiusMetres = earth, StartAcrossMetres = 0, StartAlongMetres = 0, Columns = 100, Rows = 1, SpacingMetres = 0.5,
    };

    private static (double Near, double Far) Around(ImageFrame view, double near, double far, double lowest, double highest) =>
        SceneMargins.Around(view.Plane(0), near, far, view.ReferenceHeightMetres, lowest, highest);

    [Fact]
    public void TheKnownAnswersOnAFlatScene()
    {
        // The box whose shadow ends at the near edge, and the top behind the far edge.
        double end = 10000.0 * 3000 / 2980;
        ImageFrame view = View(3000, 0, earth: double.PositiveInfinity);
        Assert.Equal(67.11, Around(view, end, 11000, 0, 20).Near, 2);
        Assert.Equal(5.98, Around(view, 9000, 10000, 0, 20).Far, 2);

        // Ground 20 m below the reference surface, without a top: 35 m at 30 degrees from the vertical, 130 m at 10.
        Assert.Equal(35, Around(view, 3000 * Math.Tan(Math.PI / 6), 9000, -20, -20).Near, 0);
        Assert.Equal(130, Around(view, 3000 * Math.Tan(Math.PI / 18), 9000, -20, -20).Near, 0);

        // No place is that far down: everything as far as the point below the radar.
        Assert.Equal(100, Around(view, 100, 200, -20, 0).Near);

        // A top as high as the radar, or higher, can shadow from everywhere.
        Assert.Equal(9000, Around(view, 9000, 10000, 0, 3000).Near);
        Assert.Equal(9000, Around(view, 9000, 10000, 0, 4000).Near);
    }

    [Fact]
    public void TheKnownAnswersOnTheCurvedEarth()
    {
        // The distance counts on the ground, so the radar's own across is that of the point below it, raised.
        static ImageFrame Below(double radar, double distance) =>
            View(radar, (Earth + radar) * Math.Sin(distance / Earth));

        Assert.Equal(63.2, Around(Below(3000, 1732.05), 0, 500, -20, 30).Near, 1);
        Assert.Equal(1086, Around(Below(10000, 100000), 0, 500, 0, 100).Near, 0);
        Assert.Equal(67.32, Around(Below(3000, 10000.0 * 3000 / 2980), 0, 500, 0, 20).Near, 2);
    }

    [Fact]
    public void AHigherTopNeverNeedsASmallerMargin()
    {
        // On a flat scene a top at the radar's height reaches farthest: sqrt(505^2 + 100^2) - 505 = 9.81 m.
        ImageFrame flat = View(100, 0, earth: double.PositiveInfinity);
        Assert.Equal(9.81, Around(flat, 490, 505, 0, 100).Far, 2);
        Assert.Equal(9.81, Around(flat, 490, 505, 0, 200).Far, 2);

        // On the curved Earth it is one a little lower. The search tries every height up to the highest.
        const double Radar = 3000;
        const double Distance = 40000;
        const double End = 400;
        (double Across, double Up) sensor = Place(0, -Distance / Earth, Radar);
        ImageFrame view = View(Radar, -sensor.Across);
        double far = Place(0, End / Earth, 0).Across;
        double range = Apart(sensor, Place(0, End / Earth, 0));
        double last = End / Earth;
        for (int top = 0; top <= 6000; top += 5)
        {
            last = Math.Max(last, Halve(-Distance / Earth, 0.01, angle => Apart(sensor, Place(0, angle, top)) - range));
            Assert.InRange(Around(view, 0, far, 0, top).Far - (Place(0, last, 0).Across - far), -0.001, 0.001);
        }
    }

    // A place in the plane of a line by its angle at the Earth's centre and its height above sea level.
    private static (double Across, double Up) Place(double along, double angle, double height)
    {
        double radius = Math.Sqrt(((Earth + height) * (Earth + height)) - (along * along));
        return (radius * Math.Sin(angle), (radius * Math.Cos(angle)) - Earth);
    }

    private static double Apart((double Across, double Up) a, (double Across, double Up) b) =>
        Math.Sqrt(((a.Across - b.Across) * (a.Across - b.Across)) + ((a.Up - b.Up) * (a.Up - b.Up)));

    private static double Height(double along, double across, double up) =>
        Math.Sqrt((across * across) + (along * along) + ((up + Earth) * (up + Earth))) - Earth;

    // Where a growing function passes 0.
    private static double Halve(double from, double to, Func<double, double> growing)
    {
        for (int i = 0; i < 60; i++)
        {
            double middle = (from + to) / 2;
            (from, to) = growing(middle) < 0 ? (middle, to) : (from, middle);
        }

        return (from + to) / 2;
    }

    private static double Between(Random random, double from, double to) => from + ((to - from) * random.NextDouble());

    [Fact]
    public void WhatIsLoadedReachesJustAsFarAsASearchFinds()
    {
        var random = new Random(1);
        for (int i = 0; i < 1500; i++)
        {
            double radar = Between(random, 500, 15000);
            double along = Between(random, -40000, 40000);
            double reference = Between(random, 0, 300);
            double lowest = reference + Between(random, -300, 50);
            double highest = Math.Max(lowest, reference) + Between(random, 0, 0.6 * (radar - reference - 50));
            double from = Between(random, 0.2, 11) * (radar - reference) / Earth;

            // The near edge of the image is at the anchor or up to 10 km beside it.
            double edge = Between(random, -10000, 10000);
            double nearAngle = edge / Earth;
            double radarAngle = nearAngle - from;
            (double Across, double Up) sensor = Place(along, radarAngle, radar);
            ImageFrame view = View(radar, -sensor.Across, reference);
            double near = Place(along, nearAngle, reference).Across;
            double farAngle = nearAngle + (400 / Earth);
            double far = Place(along, farAngle, reference).Across;
            (double Near, double Far) margins = SceneMargins.Around(view.Plane(along), near, far, reference, lowest, highest);
            double nearRange = Apart(sensor, Place(along, nearAngle, reference));
            double farRange = Apart(sensor, Place(along, farAngle, reference));

            // The nearest place that appears at the near edge, for ground of several heights, and what can shadow it.
            double first = nearAngle;
            double last = farAngle;
            for (int step = 0; step <= 4; step++)
            {
                double ground = Math.Min(lowest, reference) + (step / 4.0 * (reference - Math.Min(lowest, reference)));
                double place = Halve(radarAngle, nearAngle + 0.01, angle => Apart(sensor, Place(along, angle, ground)) - nearRange);
                (double Across, double Up) seen = Place(along, place, ground);
                for (int k = 0; k <= 4; k++)
                {
                    double top = ground + (k / 4.0 * (highest - ground));
                    double share = Halve(0, 1, t => Height(
                        along, seen.Across + (t * (sensor.Across - seen.Across)), seen.Up + (t * (sensor.Up - seen.Up))) - top);
                    double across = seen.Across + (share * (sensor.Across - seen.Across));
                    double up = seen.Up + (share * (sensor.Up - seen.Up));
                    first = Math.Min(first, Math.Atan2(across, up + Earth));
                }

                double high = reference + (step / 4.0 * (highest - reference));
                last = Math.Max(last, Halve(radarAngle, farAngle + 0.05, angle => Apart(sensor, Place(along, angle, high)) - farRange));
            }

            Assert.InRange(margins.Near - (near - Place(along, first, reference).Across), -0.001, 0.001);
            Assert.InRange(margins.Far - (Place(along, last, reference).Across - far), -0.001, 0.001);
        }
    }

    [Fact]
    public void RaysReachJustAsFarAsASearchFinds()
    {
        var random = new Random(2);
        for (int i = 0; i < 1500; i++)
        {
            // The far edge within 85 degrees of the vertical, tops at most half as high as the radar.
            double radar = Between(random, 500, 15000);
            double distance = Between(random, 0.2, 7) * radar;
            ImageFrame view = View(radar, distance, Between(random, 0, 200)) with
            {
                StartAcrossMetres = Between(random, -200, 200), StartAlongMetres = Between(random, -30000, 30000),
            };
            double lowest = Between(random, -400, 0);
            double highest = Between(random, 0, radar / 2);
            ImageFrame aimed = SceneMargins.Aim(view, lowest, highest, ct: TestContext.Current.CancellationToken);
            double first = view.StartAcrossMetres;
            double last = first + view.WidthMetres;
            (double from, double to) = (first, last);
            foreach (int line in new[] { 0, 1 })
            {
                double along = view.Line(line).Along;
                (double Across, double Up) sensor = (view.RadarAcrossMetres, Halve(0, 2 * radar, up => Height(along, view.RadarAcrossMetres, up) - radar));
                double Surface(double across) => Halve(-5000, 5000, up => Height(along, across, up) - view.ReferenceHeightMetres);
                for (int step = 0; step <= 4; step++)
                {
                    double up = lowest + (step / 4.0 * (highest - lowest));
                    foreach (double edge in new[] { from, to })
                    {
                        double range = Apart(sensor, (edge, Surface(edge)));
                        if (range <= sensor.Up - up)
                        {
                            // Even straight below the radar this height is farther away. A height between just reaches it.
                            first = sensor.Across;
                            continue;
                        }

                        double across = Halve(sensor.Across, edge + range, x => Apart(sensor, (x, up)) - range);

                        // Along the ray until it is on the surface.
                        double stretch = Halve(0, 3, t => view.ReferenceHeightMetres - Height(
                            along, sensor.Across + (t * (across - sensor.Across)), sensor.Up + (t * (up - sensor.Up))));
                        double target = sensor.Across + (stretch * (across - sensor.Across));
                        first = Math.Min(first, target);
                        last = Math.Max(last, target);
                    }
                }
            }

            // Whole ray distances, never fewer than needed.
            Assert.InRange(aimed.NearMarginMetres - (from - first), -0.001, view.LineSpacingMetres + 0.001);
            Assert.InRange(aimed.FarMarginMetres - (last - to), -0.001, view.LineSpacingMetres + 0.001);
        }
    }

    [Fact]
    public async Task ATopFarAwayIsHitByRaysFromTheMargin()
    {
        // Radar 10,000 m high at 100 km. The top of a tower 98 m high appears inside, but the rays that meet it
        // point to places more than 900 m behind the image.
        const double Radar = 10000;
        ImageFrame view = View(Radar, (Earth + Radar) * Math.Sin(100000 / Earth)) with
        {
            StartAcrossMetres = -20, StartAlongMetres = -10, Columns = 80, Rows = 40,
        };
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, LineTracerTests.Box(22, 26, -8, 8, 98));
        ImageFrame aimed = SceneMargins.Aim(view, mesh.LowestMetres, mesh.HighestMetres, ct: TestContext.Current.CancellationToken);
        Assert.True(aimed.FarMarginMetres > 900);
        (RowSums sums, _) = await LineTracerTests.Render(mesh, aimed);
        (RowSums more, _) = await LineTracerTests.Render(mesh, aimed with { FarMarginMetres = aimed.FarMarginMetres + 300 });
        (RowSums fewer, _) = await LineTracerTests.Render(mesh, aimed with { FarMarginMetres = aimed.FarMarginMetres - 100 });
        bool lost = false;
        for (int row = 0; row < view.Rows; row++)
        {
            for (int column = 0; column < view.Columns; column++)
            {
                Assert.Equal(more.Value(row, column), sums.Value(row, column));
                lost |= fewer.Value(row, column) != sums.Value(row, column);
            }
        }

        Assert.True(lost, "The last 100 m of rays must matter here, or the test shows nothing.");
    }

    [Fact]
    public void TheLineThatNeedsMostGivesTheMargin()
    {
        // 10 m wide and 4 km long, visible ground 50 m below the reference surface. The Earth is curved along the image
        // too, so the line beside the radar needs a ray 0.7 m nearer than the first and the last line.
        ImageFrame whole = View(1000, 2000) with
        {
            StartAcrossMetres = -5, StartAlongMetres = -2000, Columns = 500, Rows = 200_000, SpacingMetres = 0.02,
        };
        ImageFrame middle = whole with { StartAlongMetres = -0.02, Rows = 2 };
        double needed = SceneMargins.Aim(middle, -50, -50, ct: TestContext.Current.CancellationToken).NearMarginMetres;
        Assert.InRange(needed, 119.6, 119.7);
        Assert.InRange(SceneMargins.Aim(whole, -50, -50, ct: TestContext.Current.CancellationToken).NearMarginMetres, needed, needed + 0.02);

        // The same if only the rows before the image come so far.
        ImageFrame beside = whole with { StartAlongMetres = 1000, Rows = 100, ReflectionMetres = 2000 };
        Assert.InRange(SceneMargins.Aim(beside, -50, -50, ct: TestContext.Current.CancellationToken).NearMarginMetres, needed, needed + 0.02);
    }
}
