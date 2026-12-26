using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Where an image lies on the ground, and what around it must be loaded and traced.</summary>
public sealed class ImagePlacementTests
{
    private static readonly GeoPoint Target = new(50, 9);

    private static PlatformState Radar(double distance, double height, double azimuth = 90) => new(
        Above(Geodesy.From(Target, azimuth + 180, distance).Point, height), null, null, DateTimeOffset.UnixEpoch);

    private static GeoPosition Above(GeoPoint point, double height) =>
        new(point.LatitudeDegrees, point.LongitudeDegrees, height, VerticalReference.MeanSeaLevel);

    private static SarArea Area(SarInputs inputs, double distance = 10000, double height = 3000, double ground = 0) =>
        RequestConvention.Default.ToSarArea(inputs, Radar(distance, height), ground).Value;

    private static SarInputs At(GeoPoint point, double width, double? length = null, double? orientation = null) => new()
    {
        CentrePoint = point, SwathWidthMetres = width, AlongTrackLengthMetres = length, OrientationDegrees = orientation,
    };

    private static double Apart(GeoPoint a, GeoPoint b) => Geodesy.Between(a, b).DistanceMetres;

    [Theory]
    [InlineData(RangeProjection.Ground, null)]
    [InlineData(RangeProjection.Ground, 33.0)]
    [InlineData(RangeProjection.Slant, null)]
    public void APixelLeadsToItsPlaceAndBack(RangeProjection projection, double? orientation)
    {
        // Also far beside the anchor, where the Earth's surface has fallen away by 8 m.
        SarSeries series = Area(At(Target, 500), ground: 300).Series;
        foreach (double beside in new[] { 0.0, 10000 })
        {
            SarArea area = RequestConvention.Default.ToSarArea(
                At(Geodesy.From(Target, 0, beside).Point, 500, 700, orientation), series).Value;
            ImageGrid grid = ImagePlacement.Create(area, 0.5, projection).Grid;
            foreach (PixelPosition position in new PixelPosition[] { new(0, 0), new(700.5, 499.5), new(1400, 1000), new(-60, 1100) })
            {
                PixelPosition back = grid.ToPixel(grid.ToGeographic(position));
                Assert.InRange((back.Row - position.Row) * 0.5, -0.001, 0.001);
                Assert.InRange((back.Column - position.Column) * 0.5, -0.001, 0.001);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10000)]
    [InlineData(-13000)]
    public void AColumnInSlantRangeIsTheDistanceOnTheRealEarth(double beside)
    {
        // Core measures the distance on the ellipsoid, the image calculates with a sphere.
        SarSeries series = Area(At(Target, 500), ground: 300).Series;
        GeoPoint centre = Geodesy.From(Target, beside >= 0 ? 0 : 180, Math.Abs(beside)).Point;
        SarArea area = RequestConvention.Default.ToSarArea(At(centre, 500), series).Value;
        ImageGrid grid = ImagePlacement.Create(area, 0.5, RangeProjection.Slant).Grid;
        double start = (grid.ToPixel(Geodesy.From(Target, 90, 1).Point).Column * 0.5) - RangeOf(area, Geodesy.From(Target, 90, 1).Point);
        double column = grid.ToPixel(area.Centre).Column * 0.5;
        Assert.InRange(column - start - area.SlantRangeMetres, -0.06, 0.06);
    }

    // Distance from the radar's true position to a place abeam of it at the reference height.
    private static double RangeOf(SarArea area, GeoPoint place)
    {
        var frame = new LocalFrame(Above(place, area.Series.Geometry.ReferenceHeightMetres));
        LocalPoint radar = frame.ToLocal(area.Series.Geometry.Radar.Position);
        return Math.Sqrt((radar.EastMetres * radar.EastMetres) + (radar.NorthMetres * radar.NorthMetres) + (radar.UpMetres * radar.UpMetres));
    }

    [Theory]
    [InlineData(100, 0.5, 200)]
    [InlineData(100.3, 0.5, 202)]
    [InlineData(99.7, 0.7, 144)]
    public void ThePointStaysTheExactCentre(double width, double spacing, int pixels)
    {
        foreach (double? orientation in new double?[] { null, 0, 30 })
        {
            ImagePlacement placement = ImagePlacement.Create(
                Area(At(Target, width, orientation: orientation)), spacing, RangeProjection.Ground);
            Assert.Equal((pixels, pixels), (placement.Grid.Rows, placement.Grid.Columns));
            Assert.InRange(Apart(placement.Grid.Corners.Centre, Target), 0, 0.001);
            Assert.InRange(placement.CentreShiftMetres, 0, 0.001);
        }
    }

    [Fact]
    public void ImagesOfASeriesShareTheirPixels()
    {
        SarArea first = Area(At(Target, 200));
        ImageGrid one = ImagePlacement.Create(first, 0.5, RangeProjection.Ground).Grid;

        // 200 m further along the path: the squares touch in one line of corners.
        SarArea next = RequestConvention.Default.ToSarArea(At(Geodesy.From(Target, 0, 200).Point, 200), first.Series).Value;
        ImageGrid other = ImagePlacement.Create(next, 0.5, RangeProjection.Ground).Grid;
        Assert.Equal((400, 400), (other.Rows, other.Columns));
        PixelPosition shared = other.ToPixel(one.ToGeographic(new PixelPosition(0, 0)));
        Assert.Equal(400, shared.Row, 4);
        Assert.Equal(0, shared.Column, 4);

        // Any other centre moves by at most half a pixel each way, and all of the area is covered.
        foreach (double away in new[] { 3000.13, 7777.777, 9999.9 })
        {
            GeoPoint centre = Geodesy.From(Target, 20, away).Point;
            SarArea area = RequestConvention.Default.ToSarArea(At(centre, 200), first.Series).Value;
            ImagePlacement placement = ImagePlacement.Create(area, 0.5, RangeProjection.Ground);
            Assert.InRange(placement.CentreShiftMetres, 0, 0.354);
            Assert.Equal(placement.CentreShiftMetres, Apart(placement.Grid.Corners.Centre, centre), 2);
            PixelPosition corner = placement.Grid.ToPixel(one.ToGeographic(new PixelPosition(0, 0)));
            Assert.Equal(Math.Round(corner.Row), corner.Row, 4);
            Assert.Equal(Math.Round(corner.Column), corner.Column, 4);
            Assert.All(area.Corners.Corners, place =>
            {
                PixelPosition at = placement.Grid.ToPixel(place);
                Assert.InRange(at.Row, -0.11, placement.Grid.Rows + 0.11);
                Assert.InRange(at.Column, -0.11, placement.Grid.Columns + 0.11);
            });
        }
    }

    [Fact]
    public void TheKnownDistancesOfASlantRangeImage()
    {
        // Radar 100 m high, swath from 80 to 120 m on the ground: 128.062 to 156.205 m, the point at 141.421 m.
        SarArea area = Area(At(Target, 40, 20), 100, 100);
        ImageGrid grid = ImagePlacement.Create(area, 0.1, RangeProjection.Slant).Grid;
        Assert.Equal(282, grid.Columns);
        double centre = grid.ToPixel(Target).Column;
        double near = grid.ToPixel(Geodesy.From(Target, 270, 20).Point).Column;
        double far = grid.ToPixel(Geodesy.From(Target, 90, 20).Point).Column;
        Assert.Equal(141.421 - 128.062, (centre - near) * 0.1, 2);
        Assert.Equal(156.205 - 141.421, (far - centre) * 0.1, 2);

        // An edge may lie up to a tenth of a pixel outside.
        Assert.InRange(near, -0.1, 1);
        Assert.InRange(far, 281, 282.1);
        Assert.InRange(centre, 134, 135);
    }

    [Fact]
    public void ThePictureIsATurnedMapAndNotMirrored()
    {
        ImageGrid north = ImagePlacement.Create(Area(At(Target, 100, orientation: 0)), 0.5, RangeProjection.Ground).Grid;
        PixelPosition east = north.ToPixel(Geodesy.From(Target, 90, 20).Point);
        PixelPosition up = north.ToPixel(Geodesy.From(Target, 0, 20).Point);
        Assert.Equal((100, 140), (Math.Round(east.Row, 2), Math.Round(east.Column, 2)));
        Assert.Equal((60, 100), (Math.Round(up.Row, 2), Math.Round(up.Column, 2)));

        // In the radar's own grid the columns run away from it.
        ImageGrid own = ImagePlacement.Create(Area(At(Target, 100)), 0.5, RangeProjection.Ground).Grid;
        Assert.InRange(own.ToPixel(Geodesy.From(Target, 90, 20).Point).Column, 139.99, 140.01);
        Assert.InRange(own.ToPixel(Geodesy.From(Target, 180, 20).Point).Row, 139.9, 140.1);
    }

    [Fact]
    public void WhatCannotBeSeenWellIsRefusedWithADistanceThatWorks()
    {
        InvalidRequestException Refusal(SarArea area, double spacing = 0.5, RangeProjection projection = RangeProjection.Ground) =>
            Assert.Throws<InvalidRequestException>(() => ImagePlacement.Create(area, spacing, projection));

        // 10 degrees from the vertical are 528.99 m at 3,000 m of height.
        InvalidRequestException steep = Refusal(Area(At(Target, 200), 600));
        Assert.Equal("Area", steep.Field);
        Assert.Contains(" 529 m or more", steep.Message, StringComparison.Ordinal);
        ImagePlacement.Create(Area(At(Target, 200), 631), 0.5, RangeProjection.Ground);

        // 85 degrees at 500 m: 5,715.0 m on a flat Earth, 5,744.6 m on the round one.
        InvalidRequestException flat = Refusal(Area(At(Target, 200), 6000, 500));
        Assert.Equal("Area", flat.Field);
        Assert.Contains(" 5744 m or less", flat.Message, StringComparison.Ordinal);
        ImagePlacement.Create(Area(At(Target, 200), 5640, 500), 0.5, RangeProjection.Ground);

        Assert.Equal("OrientationDegrees", Refusal(Area(At(Target, 200, orientation: 0)), 0.5, RangeProjection.Slant).Field);
        Assert.Equal("Projection", Refusal(Area(At(Target, 200)), 0.5, 0).Field);
        Assert.Equal("PixelSpacingMetres", Refusal(Area(At(Target, 200)), double.NaN).Field);

        // Finer than the rounding of a ray's place.
        Assert.Equal("PixelSpacingMetres", Refusal(Area(At(Target, 200)), 0.009).Field);
        Assert.Contains("0.01", Refusal(Area(At(Target, 200)), 1e-9).Message, StringComparison.Ordinal);

        // 12 km in pixels of 1 cm are 1.2 million; the size that is offered instead works.
        var large = Assert.Throws<RequestTooLargeException>(
            () => ImagePlacement.Create(Area(At(Target, 12000)), 0.01, RangeProjection.Ground));
        double fitting = large.FittingPixelSpacingMetres!.Value;
        Assert.InRange(fitting, 0.012, 0.01201);
        Assert.InRange(ImagePlacement.Create(Area(At(Target, 12000)), fitting, RangeProjection.Ground).Grid.Columns, 999_990, 1_000_000);
    }

    [Theory]
    [InlineData(RangeProjection.Ground, null)]
    [InlineData(RangeProjection.Ground, 30.0)]
    [InlineData(RangeProjection.Slant, null)]
    public void TheMaskFollowsThePolygon(RangeProjection projection, double? orientation)
    {
        // One corner points inwards, so some rows have two parts inside.
        GeoPoint On(double azimuth, double distance) => Geodesy.From(Target, azimuth, distance).Point;
        var polygon = new GeoQuad(On(0, 60), On(100, 50), On(10, 8), On(265, 45));
        SarArea area = Area(new SarInputs { Polygon = polygon, OrientationDegrees = orientation });
        ImagePlacement placement = ImagePlacement.Create(area, 0.9, projection);
        ImageGrid grid = placement.Grid;
        int inside = 0;
        for (int row = 0; row < grid.Rows; row++)
        {
            var mask = new byte[grid.Columns];
            placement.MarkOutside(polygon, row, mask, 7);
            for (int column = 0; column < grid.Columns; column++)
            {
                bool expected = polygon.Contains(grid.ToGeographic(new PixelPosition(row + 0.5, column + 0.5)));
                Assert.Equal(expected ? 0 : 7, mask[column]);
                inside += expected ? 1 : 0;
            }
        }

        Assert.InRange(inside, grid.Rows * grid.Columns / 10, grid.Rows * grid.Columns * 9 / 10);
    }

    [Theory]
    [InlineData(RangeProjection.Ground)]
    [InlineData(RangeProjection.Slant)]
    public async Task RaysReachEverythingThatAppearsInTheImage(RangeProjection projection)
    {
        // Hills and pits of 30 m and a tower behind the far edge that appears inside. More rays must change nothing.
        SceneMesh mesh = LineTracerTests.Mesh(
            (east, north) => 30 * Math.Sin(east / 23) * Math.Cos(north / 31), LineTracerTests.Box(41, 45, -10, 10, 60));
        ImageFrame frame = Flat(projection);
        ImageFrame aimed = SceneMargins.Aim(frame, mesh.LowestMetres, mesh.HighestMetres, ct: TestContext.Current.CancellationToken);
        ImageFrame wide = aimed with { NearMarginMetres = aimed.NearMarginMetres + 100, FarMarginMetres = aimed.FarMarginMetres + 150 };
        ImageFrame narrow = aimed with { NearMarginMetres = 0, FarMarginMetres = 0 };
        (RowSums sums, LineTracer tracer) = await LineTracerTests.Render(mesh, aimed);
        (RowSums more, LineTracer moreRays) = await LineTracerTests.Render(mesh, wide);
        (RowSums fewer, _) = await LineTracerTests.Render(mesh, narrow);
        Assert.True(moreRays.Rays > tracer.Rays);
        bool differs = false;
        for (int row = 0; row < frame.Rows; row++)
        {
            for (int column = 0; column < frame.Columns; column++)
            {
                Assert.Equal(more.Value(row, column), sums.Value(row, column));
                differs |= sums.Value(row, column) != fewer.Value(row, column);
            }
        }

        Assert.True(differs, "The margins must matter here, or the test shows nothing.");
    }

    [Fact]
    public async Task SlantRangeIsAsBrightAsGroundRange()
    {
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0);
        (RowSums ground, _) = await LineTracerTests.Render(mesh, Flat(RangeProjection.Ground));
        (RowSums slant, _) = await LineTracerTests.Render(mesh, Flat(RangeProjection.Slant));
        for (int column = 2; column < slant.Columns - 2; column++)
        {
            Assert.InRange(slant.Value(10, column) / ground.Value(10, 2 + (int)(column / 0.958)), 0.99, 1.01);
        }
    }

    // 80 m wide, 20 m along, 10 km from a radar 3,000 m high over a flat scene.
    private static ImageFrame Flat(RangeProjection projection)
    {
        double start = Math.Sqrt((9960.0 * 9960) + (3000.0 * 3000));
        double end = Math.Sqrt((10040.0 * 10040) + (3000.0 * 3000));
        bool slant = projection == RangeProjection.Slant;
        return LineTracerTests.Frame with
        {
            StartAcrossMetres = -40, StartAlongMetres = -10, Rows = 40, WidthMetres = 80,
            Columns = slant ? (int)((end - start) / 0.5) : 160,
            StartRangeMetres = slant ? start : null,
            NearMarginMetres = 0, FarMarginMetres = 0,
        };
    }

    [Fact]
    public void WhatIsLoadedHoldsTheAreaWithItsMargins()
    {
        foreach (double? orientation in new double?[] { null, 45 })
        {
            ImagePlacement placement = ImagePlacement.Create(
                Area(At(Target, 400, orientation: orientation)), 0.5, RangeProjection.Ground);
            GeoBounds loaded = placement.Loaded(-5, 20, 100, 3);
            Assert.All(placement.Outline(3).Corners, corner => Assert.True(loaded.Contains(corner)));

            // The radar looks east. Towards it 100 m for reflections and the shadow of 25 m, away from it the layover of
            // 20 m, 100 m along the path.
            double half = orientation is null ? 203 : 203 * Math.Sqrt(2);
            Assert.InRange(Apart(Target, new GeoPoint(50, loaded.WestDegrees)) - half, 179, 184);
            Assert.InRange(Apart(Target, new GeoPoint(50, loaded.EastDegrees)) - half, 5.7, 6);
            Assert.InRange(Apart(Target, new GeoPoint(loaded.NorthDegrees, 9)) - half, 99.9, 100.2);
            Assert.InRange(Apart(Target, new GeoPoint(loaded.SouthDegrees, 9)) - half, 99.9, 100.2);
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(90.0375)]
    [InlineData(89.9625)]
    [InlineData(269.9625)]
    [InlineData(0.0375)]
    public void WhatIsLoadedHoldsTheWholeEdgeOfAWideArea(double azimuth)
    {
        // The most northern place of an edge of 28 km lies between its corners. Turned by 0.0375 degrees it lies an eighth
        // of the edge from the middle, and 1.1 m north of any place at a quarter, half or three quarters of the edge.
        SarArea area = RequestConvention.Default.ToSarArea(
            At(Target, 27900, 1000), Radar(60000, 12000, azimuth), 0).Value;
        ImageGrid grid = ImagePlacement.Create(area, 10, RangeProjection.Ground).Grid;
        GeoBounds loaded = ImagePlacement.Create(area, 10, RangeProjection.Ground).Loaded(0, 0, 0, 0);
        const double Centimetre = 1e-7;
        for (int i = 0; i <= 1000; i++)
        {
            (double row, double column) = (i / 1000.0 * grid.Rows, i / 1000.0 * grid.Columns);
            foreach (PixelPosition place in new PixelPosition[] { new(0, column), new(grid.Rows, column), new(row, 0), new(row, grid.Columns) })
            {
                GeoPoint point = grid.ToGeographic(place);
                Assert.InRange(point.LatitudeDegrees, loaded.SouthDegrees - Centimetre, loaded.NorthDegrees + Centimetre);
                Assert.InRange(point.LongitudeDegrees, loaded.WestDegrees - Centimetre, loaded.EastDegrees + Centimetre);
            }
        }
    }

    [Fact]
    public void TheFrameForTheRaysLiesOnTheGrid()
    {
        SarSeries series = Area(At(Target, 400), ground: 120).Series;
        SarArea area = RequestConvention.Default.ToSarArea(At(Geodesy.From(Target, 10, 9000).Point, 300), series).Value;
        foreach (RangeProjection projection in new[] { RangeProjection.Ground, RangeProjection.Slant })
        {
            ImagePlacement placement = ImagePlacement.Create(area, 0.5, projection);
            ImageFrame frame = placement.ToFrame(100, 160, ct: TestContext.Current.CancellationToken);
            Assert.Equal((placement.Grid.Rows, placement.Grid.Columns), (frame.Rows, frame.Columns));

            // A place on the reference surface has the same column by its distance as by the grid.
            LinePlane plane = frame.Line(101);
            foreach (double across in new[] { frame.StartAcrossMetres, frame.StartAcrossMetres + 77 })
            {
                (double row, double column) = placement.Grid.ToPixel(placement.Grid.ToGeographic(across, plane.Along));
                Assert.Equal(50.75, row, 3);
                Assert.Equal(frame.Column(plane, plane.RangeTo(across)), column, 3);
            }
        }

    }

    [Theory]
    [InlineData(RangeProjection.Ground, 0.3)]
    [InlineData(RangeProjection.Ground, 0.7)]
    [InlineData(RangeProjection.Slant, 0.3)]
    public void ImagesOfASeriesHaveTheSameRaysToTheLastBit(RangeProjection projection, double spacing)
    {
        SarSeries series = Area(At(Target, 400), ground: 120).Series;
        ImageFrame one = Frame(Target, 100, 130);
        ImageFrame other = Frame(Geodesy.From(Target, 60, 77).Point, 40, 300);
        double[] rays = [.. Enumerable.Range(0, one.RaysPerLine).Select(one.TargetAcross)];
        double[] lines = [.. Enumerable.Range(0, one.Lines).Select(line => one.Line(line).Along)];
        Assert.InRange(Shared(rays, Enumerable.Range(0, other.RaysPerLine).Select(other.TargetAcross)), 100, rays.Length);
        Assert.InRange(Shared(lines, Enumerable.Range(0, other.Lines).Select(line => other.Line(line).Along)), 100, lines.Length);

        ImageFrame Frame(GeoPoint centre, double lowest, double highest) => ImagePlacement.Create(
            RequestConvention.Default.ToSarArea(At(centre, 300, 300), series).Value, spacing, projection).ToFrame(lowest, highest);

        // Every value of the second list that lies between the ends of the first must be in it.
        static int Shared(double[] first, IEnumerable<double> second)
        {
            var known = first.ToHashSet();
            double[] between = [.. second.Where(value => value >= first[0] && value <= first[^1])];
            Assert.All(between, value => Assert.Contains(value, known));
            return between.Length;
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(45)]
    [InlineData(100)]
    [InlineData(270)]
    public void ATurnedPictureTracesOnlyWhatItCovers(double orientation)
    {
        SarSeries series = Area(At(Target, 400), ground: 120).Series;
        SarArea area = RequestConvention.Default.ToSarArea(
            At(Geodesy.From(Target, 10, 9000).Point, 300, 150, orientation), series).Value;
        ImagePlacement placement = ImagePlacement.Create(area, 0.5, RangeProjection.Ground);

        // 9 km from the anchor the reference surface, 120 m high, lies 6.4 m lower in the frame.
        ImageFrame frame = placement.ToFrame(113, 114, ct: TestContext.Current.CancellationToken);
        double pixels = frame.Lines * 0.25 * frame.RaysPerLine * 0.25;
        double traced = frame.Sections!.Sum(part => (part.End - part.First) * 0.25) * 0.25;

        // The picture is 300 x 150 m. The border and the lower ground in front of each line add little.
        Assert.InRange(traced, 45000, 45000 * 1.25);
        Assert.True(orientation is not 45 || traced < 0.65 * pixels);
        Assert.Equal(0, frame.StartAcrossMetres % 0.5);
        Assert.Equal(0, frame.StartAlongMetres % 0.5);

        // Around each corner of the picture, the lines are traced two pixels further.
        double look = (placement.Grid.LookDirectionDegrees - placement.Grid.OrientationDegrees) * Math.PI / 180;
        foreach (PixelPosition corner in new PixelPosition[] { new(0, 0), new(0, 600), new(300, 600), new(300, 0), new(150, 300) })
        {
            (double right, double down) = placement.Grid.ToPlane(corner);
            double across = (right * Math.Sin(look)) - (down * Math.Cos(look));
            double along = (right * Math.Cos(look)) + (down * Math.Sin(look));
            int line = (int)((along - frame.StartAlongMetres) / 0.25);
            (int first, int end) = frame.RaysOf(line);
            Assert.InRange(across, frame.TargetAcross(first) + 0.9, frame.TargetAcross(end - 1) - 0.9);
        }
    }

    [Fact]
    public void EachLineOfATurnedPictureCoversWhatItsNeighboursNeed()
    {
        // Reflections up to 20 m need the lines of 10 m on both sides. Compared with a direct search among them.
        ImagePlacement placement = ImagePlacement.Create(Area(At(Target, 60, 30, 33)), 0.5, RangeProjection.Ground);
        ImageFrame plain = placement.ToFrame(0, 0, ct: TestContext.Current.CancellationToken);
        ImageFrame wide = placement.ToFrame(0, 0, 20, ct: TestContext.Current.CancellationToken);
        int more = (wide.BorderRows - plain.BorderRows) * ImageFrame.Density;
        Assert.InRange(more, 40, 44);
        int offset = (int)Math.Round((plain.TargetAcross(0) - wide.TargetAcross(0)) / (wide.TargetAcross(1) - wide.TargetAcross(0)));
        int plainBorder = plain.BorderRows * ImageFrame.Density;
        int lines = 0;
        for (int line = -plainBorder - more; line < plain.Lines + plainBorder + more; line++)
        {
            (int First, int End)[] near = [.. Enumerable.Range(line - more, (2 * more) + 1)
                .Where(other => other >= -plainBorder && other < plain.Lines + plainBorder)
                .Select(plain.RaysOf).Where(part => part.End > part.First)];
            (int first, int end) = wide.RaysOf(line);
            if (near.Length == 0)
            {
                Assert.Equal(first, end);
                continue;
            }

            lines++;
            Assert.Equal((near.Min(part => part.First) + offset, near.Max(part => part.End) + offset), (first, end));
        }

        Assert.InRange(lines, 200, 400);
    }

    [Fact]
    public void FarReflectionsDoNotMakeATurnedPictureSlowToPrepare()
    {
        // 11,000 lines, and 100,000 more on both sides: one by one that would be 2,300 million steps.
        ImagePlacement placement = ImagePlacement.Create(Area(At(Target, 40, 40, 45)), 0.01, RangeProjection.Ground);
        placement.ToFrame(0, 0, 10, ct: TestContext.Current.CancellationToken);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        placement.ToFrame(0, 0, 1000, ct: TestContext.Current.CancellationToken);

        // Step by step it took 17 s. On a busy machine 1.6 s were measured, alone less than 1 s.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Fact]
    public void WhatIsKeptForEachLineIsCounted()
    {
        // 108 x 999,000 pixels: 16 bytes for each of two million lines.
        ImagePlacement placement = ImagePlacement.Create(Area(At(Target, 2.16, 19_980)), 0.02, RangeProjection.Ground);
        Assert.InRange(placement.Grid.Rows, 998_990, 999_010);
        var limits = new SizeLimits(placement, false, null, true, 4, 32768, 100, long.MaxValue, long.MaxValue);
        long lines = placement.Widened(ImageFinish.Border(ImageFinish.UsualResolution)).ToFrame(0, 0, 100, ct: TestContext.Current.CancellationToken).Lines;
        var few = new SizeLimits(
            ImagePlacement.Create(Area(At(Target, 2.16, 20)), 0.02, RangeProjection.Ground),
            false, null, true, 4, 32768, 100, long.MaxValue, long.MaxValue);
        Assert.InRange(limits.LeastBytes - few.LeastBytes, 16 * (lines - 3000), long.MaxValue);
    }

    [Fact]
    public void ATurnedPictureMustFitIntoOneArrayWithItsBorder()
    {
        // 46,336 pixels on each side fit, but not with the 3 on each side that the filter needs.
        SarArea area = Area(At(Target, 11_584, 11_584, 30));
        SizeLimits Limits(double spacing) => new(
            ImagePlacement.Create(area, spacing, RangeProjection.Ground),
            false, null, true, 4, 32768, 100, long.MaxValue, long.MaxValue);
        SizeLimits limits = Limits(0.25);
        Assert.InRange(limits.Pixels, 2_147_000_000, Array.MaxLength);
        Assert.False(limits.Within(0));
        var refusal = Assert.Throws<RequestTooLargeException>(() => limits.Check(0));
        double fitting = refusal.FittingPixelSpacingMetres!.Value;
        Assert.Equal(limits.Fitting(0, 0), fitting);
        Assert.InRange(fitting, 0.25002, 0.25003);
        Limits(fitting).Check(0);
        Assert.True(Limits(fitting).Within(0));
    }

    [Theory]
    [InlineData(45.0)]
    [InlineData(null)]
    public void PreparingAPictureCanBeCancelled(double? orientation)
    {
        ImagePlacement placement = ImagePlacement.Create(Area(At(Target, 40, 40, orientation)), 0.01, RangeProjection.Ground);
        Assert.ThrowsAny<OperationCanceledException>(() => placement.ToFrame(0, 0, 1000, ct: new CancellationToken(true)));
    }
}
