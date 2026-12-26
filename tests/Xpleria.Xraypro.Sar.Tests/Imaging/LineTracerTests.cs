using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Appearance;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

public sealed class LineTracerTests
{
    // The known answers: radar 3,000 m high, far edge of a 20 m high box 10,000 m away.
    private const double ShadowEnd = 10000.0 * 3000 / 2980;
    private static readonly double RoofEnd = Math.Sqrt((10000.0 * 10000) + (2980.0 * 2980) - (3000.0 * 3000));

    internal static readonly SurfaceBrightness Brightness = new(new VisualBrightness());

    // Rows of 0.5 m from -30 to 30 m along, columns from 60 m before the box's far edge to 140 m behind it.
    internal static readonly ImageFrame Frame = new()
    {
        LookDirectionDegrees = 90,
        RadarAcrossMetres = -10000,
        RadarHeightMetres = 3000,
        ReferenceHeightMetres = 0,
        StartAcrossMetres = -60,
        StartAlongMetres = -30,
        Columns = 400,
        Rows = 120,
        SpacingMetres = 0.5,
        NearMarginMetres = 10,
        FarMarginMetres = 10,
    };

    private static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);

    internal static Solid Box(float west, float east, float south, float north, float top) => new()
    {
        Outline = [new(west, south), new(east, south), new(east, north), new(west, north)],
        Holes = [],
        BaseUpMetres = -1,
        TopUpMetres = From(top),
        Roof = From(RoofShape.Flat),
        RoofHeightMetres = From(0f),
    };

    internal static SceneMesh Mesh(Func<double, double, double> height, params Solid[] solids) =>
        Mesh(4, height, solids);

    internal static SceneMesh Mesh(double spacing, Func<double, double, double> height, params Solid[] solids)
    {
        int corners = (int)(800 / spacing) + 1;
        var layout = new TerrainLayout(-400, -400, spacing, corners, corners);
        var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
        for (int row = 0; row < layout.Rows; row++)
        {
            for (int column = 0; column < layout.Columns; column++)
            {
                builder.Set(column, row, (float)height(
                    layout.WestMetres + (column * layout.SpacingMetres), layout.SouthMetres + (row * layout.SpacingMetres)));
            }
        }

        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = builder.ToGround(),
            Credits = CreditSet.None,
        };
        foreach (Solid solid in solids)
        {
            parts.Solids.Add(solid);
        }

        return SceneMesh.Create(Scene.Create(parts), 0.5, TestContext.Current.CancellationToken);
    }

    internal static async Task<(RowSums Sums, LineTracer Tracer)> Render(
        SceneMesh mesh, ImageFrame frame, int batch = 32768, int mostHalvings = LineTracer.MostHalvings)
    {
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, CancellationToken.None);
        var sums = new RowSums(0, frame.Rows, frame.Columns);
        var tracer = new LineTracer(mesh, scene, frame, LineTracerTests.Brightness, batch, mostHalvings);
        await tracer.TraceAsync(sums, CancellationToken.None);
        return (sums, tracer);
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(6371000)]
    public void ADistanceLeadsBackToItsPlace(double earth)
    {
        ImageFrame frame = Frame with { EarthRadiusMetres = earth, ReferenceHeightMetres = 400 };
        foreach (int line in new[] { -40000, 0, 40000 })
        {
            LinePlane plane = frame.Line(line);
            foreach (double across in new[] { -8000.0, -1, 0, 5000, 14000 })
            {
                double up = plane.SurfaceUp(across);
                double range = Math.Sqrt(Math.Pow(across - plane.RadarAcross, 2) + Math.Pow(plane.RadarUp - up, 2));
                Assert.Equal(across, plane.AcrossAt(range), 5);
                Assert.Equal(across, plane.RadarAcross + (range * Math.Sin(plane.AngleTo(across))), 5);
            }
        }
    }

    [Fact]
    public async Task TheOuterPixelsAreWholeFarFromTheAnchor()
    {
        // Level ground needs no margins. 10 km from the anchor the rounding moves a ray by up to 1 mm, so in many lines
        // one aimed at the edge itself falls short, and a pixel of 10 cm would miss up to 1 % that a wider image has.
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(9000, 3000, 100, 9, 9), new float[81], new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        SceneMesh mesh = SceneMesh.Create(Scene.Create(parts), 0.5, TestContext.Current.CancellationToken);
        ImageFrame frame = Frame with
        {
            LookDirectionDegrees = 70, RadarAcrossMetres = 0, StartAcrossMetres = 10000, StartAlongMetres = -2,
            Columns = 100, Rows = 40, SpacingMetres = 0.1, NearMarginMetres = 0, FarMarginMetres = 0,
        };
        (RowSums sums, _) = await Render(mesh, frame);
        (RowSums wider, _) = await Render(mesh, frame with { StartAcrossMetres = 9998, Columns = 140 });
        for (int row = 0; row < frame.Rows; row++)
        {
            foreach (int column in new[] { 0, 1, 98, 99 })
            {
                Assert.InRange(sums.Value(row, column) / wider.Value(row, column + 20), 0.99999, 1.00001);
            }
        }
    }

    [Fact]
    public void OneMoreRayLiesOutsideEachEnd()
    {
        double ray = Frame.LineSpacingMetres;
        double end = Frame.StartAcrossMetres + Frame.WidthMetres + Frame.FarMarginMetres;
        Assert.InRange(Frame.StartAcrossMetres - Frame.NearMarginMetres - Frame.TargetAcross(0), ray - 1e-9, (2 * ray) + 1e-9);
        Assert.InRange(Frame.TargetAcross(Frame.RaysPerLine - 1) - end, ray - 1e-9, (2 * ray) + 1e-9);

        // The same for the part of a line that a turned picture needs. Its ends lie between two rays.
        (double near, double far) = (10 + (0.4 * ray), 20 + (0.4 * ray));
        (int first, int after) = SceneMargins.Section(Frame, 3, near, far, 0, 0);
        Assert.InRange(near - Frame.TargetAcross(first), ray, 2 * ray);
        Assert.InRange(Frame.TargetAcross(after - 1) - far, ray, 2 * ray);
    }

    [Fact]
    public async Task LevelGroundHasTheValueOfItsClassInEveryPixel()
    {
        (RowSums sums, LineTracer tracer) = await Render(Mesh((_, _) => 0), Frame);
        for (int row = 0; row < sums.Rows; row++)
        {
            for (int column = 0; column < sums.Columns; column++)
            {
                double distance = 10000 - 60 + ((column + 0.5) * 0.5);
                double cosine = 3000 / Math.Sqrt((distance * distance) + (3000.0 * 3000));
                double expected = cosine * LineTracerTests.Brightness.PerArea(SurfaceClass.UnknownGround, cosine);
                Assert.InRange(sums.Value(row, column) / expected, 0.98, 1.02);
            }
        }

        // Nothing had to be halved.
        Assert.Equal((long)Frame.Lines * Frame.RaysPerLine, tracer.Rays);
    }

    [Fact]
    public async Task ABoxHidesTheKnownLengthOfGround()
    {
        // The hidden ground itself, found with single rays from the radar's plane.
        SceneMesh mesh = Mesh((_, _) => 0, Box(-20, 0, -10, 10, 20));
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, CancellationToken.None);
        var rays = new Ray[20000];
        var hits = new RayHit[rays.Length];
        for (int i = 0; i < rays.Length; i++)
        {
            // From the ground every 5 mm towards the radar.
            var from = new System.Numerics.Vector3(0.0025f + (i * 0.005f), 0, 0.001f);
            var to = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(-10000, 0, 3000) - from);
            rays[i] = new Ray(from, 0, to, 1000);
        }

        await scene.TraceAsync(rays, hits, RayQuery.AnyHit, CancellationToken.None);
        Assert.Equal(ShadowEnd - 10000, hits.Count(hit => !hit.IsMiss) * 0.005, 1);
    }

    [Fact]
    public async Task TheDarkStripInTheImageHasTheKnownLength()
    {
        (RowSums sums, _) = await Render(Mesh((_, _) => 0, Box(-20, 0, -10, 10, 20)), Frame);
        Assert.Equal(73.10, ShadowEnd - RoofEnd, 2);
        for (int row = 42; row < 78; row++)
        {
            int[] dark = [.. Enumerable.Range(0, sums.Columns).Where(column => !sums.IsLit(row, column))];
            Assert.Equal(dark.Length - 1, dark[^1] - dark[0]);
            double begin = -60 + (dark[0] * 0.5);
            double end = -60 + ((dark[^1] + 1) * 0.5);

            // Lit pixels are dark in part at most, so the strip loses less than a pixel at each end.
            Assert.InRange(begin - (RoofEnd - 10000), -0.02, 0.52);
            Assert.InRange((ShadowEnd - 10000) - end, -0.02, 0.52);
        }

        // Beside the box there is no shadow.
        Assert.All(Enumerable.Range(0, sums.Columns), column => Assert.True(sums.IsLit(35, column) && sums.IsLit(85, column)));
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(14, true)]
    [InlineData(16, true)]
    public async Task GroundFallingAwayHasNoDarkPixels(double degrees, bool halved)
    {
        double slope = Math.Tan(degrees * Math.PI / 180);
        (RowSums sums, LineTracer tracer) = await Render(Mesh((east, _) => -slope * east), Frame);
        for (int row = 0; row < sums.Rows; row++)
        {
            for (int column = 0; column < sums.Columns; column++)
            {
                Assert.True(sums.IsLit(row, column), $"row {row}, column {column}");
            }
        }

        Assert.Equal(halved, tracer.Rays > (long)Frame.Lines * Frame.RaysPerLine);
    }

    [Fact]
    public async Task TwoSurfacesInOnePlaneLeaveNoGapAndCostLittle()
    {
        // Two overlapping boxes of equal height, and one that ends level with the ground, which lies in its plane.
        Solid[] boxes = [Box(-20, 0, -10, 10, 20), Box(-15, 5, -8, 12, 20), Box(-40, 60, -25, -14, 0)];
        SceneMesh mesh = Mesh((_, _) => 0, boxes);
        (RowSums sums, LineTracer tracer) = await Render(mesh, Frame);
        // The front wall's echo lies over the roof's as far as the wall's foot, 20 m before the origin.
        double roofTo = Math.Sqrt((10005.0 * 10005) + (2980.0 * 2980) - (3000.0 * 3000)) - 10000;
        double cosine = 2980 / Math.Sqrt((10000.0 * 10000) + (2980.0 * 2980));
        double roof = cosine * LineTracerTests.Brightness.PerArea(SurfaceClass.Roof, cosine);
        for (int row = 46; row < 75; row++)
        {
            for (int column = (int)Frame.Column(-20) + 2; column < (int)Frame.Column(roofTo) - 1; column++)
            {
                Assert.InRange(sums.Value(row, column) / roof, 0.95, 1.05);
            }
        }

        for (int row = 12; row < 30; row++)
        {
            for (int column = 0; column < sums.Columns; column++)
            {
                Assert.True(sums.IsLit(row, column));
            }
        }

        // Three edges at most on a line, at 6 halvings each side of the edge.
        Assert.True(tracer.Rays < Frame.Lines * (Frame.RaysPerLine + 60L), $"{tracer.Rays} rays");
    }

    [Theory]
    [InlineData(499.85, 0)]
    [InlineData(499.95, 0)]
    [InlineData(500, 0)]
    [InlineData(1000.05, 0)]
    [InlineData(500, 0.01)]
    public async Task GroundWhereTwoLayersMeetHasNoGap(double height, double slope)
    {
        SceneMesh mesh = Mesh((east, _) => height + (slope * (east - 100)), Box(-390, -380, -390, -380, 1300));
        ImageFrame frame = SceneMargins.Aim(Frame with { Rows = 10 }, height - 2, height + 3, ct: TestContext.Current.CancellationToken);
        (RowSums sums, _) = await Render(mesh, frame);
        for (int row = 0; row < sums.Rows; row++)
        {
            for (int column = 0; column < sums.Columns; column++)
            {
                // What has the pixel's distance lies nearer there than on the reference surface, and is stretched.
                double across = 10000 - 60 + ((column + 0.5) * 0.5);
                double range = Math.Sqrt((across * across) + (3000.0 * 3000));
                double place = Math.Sqrt((range * range) - ((3000 - height) * (3000 - height)));
                double cosine = (3000 - height) / range;
                double expected = across / place * cosine * LineTracerTests.Brightness.PerArea(SurfaceClass.UnknownGround, cosine);
                Assert.True(sums.IsLit(row, column), $"row {row}, column {column}");
                Assert.True(slope != 0 || sums.Value(row, column) / expected is > 0.97 and < 1.03, $"row {row}, column {column}");
            }
        }
    }

    [Theory]
    [InlineData(0, 3000)]
    [InlineData(498.95, 3000)]
    [InlineData(499.05, 3000)]
    [InlineData(499.95, 3000)]
    [InlineData(500, 3000)]
    [InlineData(0, 700)]
    [InlineData(0, 1000)]
    public async Task AMastElsewhereChangesNoBit(double ground, double radar)
    {
        // Uneven ground, and a box for edges. The mast adds layers above, or none if the radar is lower than they are.
        Func<double, double, double> height = (e, n) => ground + (0.04 * Math.Sin(e / 9) * Math.Cos(n / 13));
        float above = ground == 0 ? 40 : 0.02f;
        Solid box = Box(90, 110, -10, 10, (float)ground + above);
        ImageFrame frame = SceneMargins.Aim(Frame with { RadarHeightMetres = radar }, ground - 1, ground + above + 1, ct: TestContext.Current.CancellationToken);
        (RowSums without, _) = await Render(Mesh(height, box), frame);
        foreach (float top in new[] { 501, 1200, 2700 })
        {
            (RowSums with, _) = await Render(Mesh(height, box, Box(0, 6, 380, 386, top)), frame);
            for (int row = 0; row < with.Rows; row++)
            {
                for (int column = 0; column < with.Columns; column++)
                {
                    Assert.Equal(without.Raw(row, column), with.Raw(row, column));
                }
            }
        }
    }

    [Fact]
    public async Task TheBatchSizeChangesNothingAndLimitsWhatWaits()
    {
        // Uneven ground that falls away, so that much is halved.
        SceneMesh mesh = Mesh((e, n) => (-0.2 * e) + (0.5 * Math.Sin(e / 9) * Math.Cos(n / 13)), Box(-20, 0, -10, 10, 20));
        (RowSums whole, LineTracer tracer) = await Render(mesh, Frame);
        Assert.True(tracer.Rays > (long)Frame.Lines * Frame.RaysPerLine * 11 / 10, $"{tracer.Rays} rays");
        foreach (int batch in new[] { 2, 7, 500 })
        {
            (RowSums other, LineTracer small) = await Render(mesh, Frame, batch);
            Assert.Equal(tracer.Rays, small.Rays);
            Assert.True(small.MostWaiting <= 3.5 * batch, $"{small.MostWaiting} pairs waited, batch {batch}");
            for (int row = 0; row < whole.Rows; row++)
            {
                for (int column = 0; column < whole.Columns; column++)
                {
                    Assert.Equal(whole.Raw(row, column), other.Raw(row, column));
                }
            }
        }
    }

    [Fact]
    public void EnergyIsSharedByOverlapAndNoneIsLost()
    {
        var sums = new RowSums(3, 2, 4);
        sums.Add(4, 0.5, 2.5, 8);
        Assert.Equal([2.0, 4, 2, 0], Enumerable.Range(0, 4).Select(column => sums.Value(4, column)));
        Assert.False(sums.IsLit(4, 3));
        Assert.False(sums.IsLit(3, 1));

        sums.Add(3, 3, 3, 5);
        sums.Add(3, 5, 3, 2);
        sums.Add(3, -4, 0, 9);
        sums.Add(3, 4, 4, 9);
        sums.Add(3, 0, 0, 1);
        Assert.Equal([1.0, 0, 0, 6], Enumerable.Range(0, 4).Select(column => sums.Value(3, column)));
    }

    [Fact]
    public async Task AWallThatBeginsNearerThanASlantImageKeepsItsBrightness()
    {
        // Radar 3,000 m above a wall that is 565.5 m away, in front of it a deep pit. Two rays meet the wall, at 2,884 and
        // at 3,082 m, and the image starts at 3,000 m. The middle of the two is nearer than any level ground.
        SceneMesh mesh = Mesh(
            (east, _) => east < -35 ? -700 : 0, Box(-34.5f, -25, -300, 300, 700) with { BaseUpMetres = -600 });
        ImageFrame frame = Frame with
        {
            RadarAcrossMetres = -600, StartAcrossMetres = -80, StartAlongMetres = -80, Columns = 1, Rows = 2, SpacingMetres = 80,
            StartRangeMetres = 3000, NearMarginMetres = 0, FarMarginMetres = 0,
        };
        (RowSums sums, _) = await Render(mesh, frame);

        // Energy: echo x length of the wall along the path x (range x angle); the angle is distance x range / (range^2 x up).
        double up = Math.Sqrt((3040.0 * 3040) - (565.5 * 565.5));
        double metresOnGround = 3040 / Math.Sqrt((3040.0 * 3040) - (3000.0 * 3000));
        double expected = LineTracerTests.Brightness.PerArea(SurfaceClass.Concrete, 565.5 / 3040) * 80 * (80 * 565.5 / up)
            / (80 * 80 * metresOnGround);
        Assert.InRange(sums.Value(0, 0), 0.9 * expected, 1.1 * expected);
        Assert.InRange(sums.Value(1, 0), 0.9 * expected, 1.1 * expected);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(100, true)]
    public async Task TwoDecksInOnePlaneAreJoinedOnlyWhereTheyMeet(double half, bool meet)
    {
        // Radar 100 m high, decks around 900 and 1,100 m away in one sloping plane. One ray meets the middle of the first
        // deck, the next ray the middle of the second. The ground is so deep that it appears behind the image.
        ImageFrame frame = Frame with
        {
            RadarAcrossMetres = -1000, RadarHeightMetres = 100, EarthRadiusMetres = double.PositiveInfinity,
            StartAcrossMetres = -150, StartAlongMetres = -5, Columns = 300, Rows = 10, SpacingMetres = 1,
        };
        int ray = (int)((140 - frame.TargetAcross(0)) / 0.5);
        double near = 100 - (900 * 100 / (1000 + frame.TargetAcross(ray)));
        double far = 100 - (1100 * 100 / (1000 + frame.TargetAcross(ray + 1)));
        float Up(double east) => (float)(near + ((far - near) * (east + 100) / 200));
        BridgeDeck Deck(double from, double to) => new()
        {
            Class = SurfaceClass.Asphalt, ThicknessMetres = From(1f),
            Sections = From<ImmutableArray<DeckSection>>(
            [
                new(new((float)from, 20), new((float)from, -20), Up(from)), new(new((float)to, 20), new((float)to, -20), Up(to)),
            ]),
        };
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-400, -400, 800, 2, 2), [-1000, -1000, -1000, -1000], new VerticalDatum("test")),
            Credits = CreditSet.None,
        };
        parts.Bridges.Add(Deck(-100 - 2, -100 + half));
        parts.Bridges.Add(Deck(100 - half, 100 + 2));
        SceneMesh mesh = SceneMesh.Create(Scene.Create(parts), 0.5, TestContext.Current.CancellationToken);
        (RowSums sums, _) = await Render(mesh, frame);

        // A place in the plane has the column of the place on the reference surface at the same distance.
        int Column(double east) => (int)frame.Column(
            Math.Sqrt(((1000 + east) * (1000 + east)) + ((100 - Up(east)) * (100 - Up(east))) - (100 * 100)) - 1000);
        for (int row = 0; row < sums.Rows; row++)
        {
            // The front of the first deck, and what the second shows of its own above it.
            Assert.True(sums.IsLit(row, Column(-102)), $"row {row}, first front");
            Assert.True(sums.IsLit(row, Column(98)), $"row {row}, second front");
            for (int column = Column(-98) + 2; column < Column(98) - 1; column++)
            {
                Assert.True(meet == sums.IsLit(row, column), $"row {row}, column {column}");
            }
        }
    }
}
