using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>What a sink sees of an image, also of one that fails.</summary>
public sealed class SinkDeliveryTests
{
    private const int Rows = 12;
    private static readonly GeoPoint Target = new(50, 9);

    private static readonly ProductInfo Info = new()
    {
        Time = DateTimeOffset.UnixEpoch, Seeds = [], LibraryVersion = "test", Radar = null,
        Credits = CreditSet.None, Profiles = [], Notices = [],
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SarArea Area(SarInputs inputs)
    {
        GeoPoint below = Geodesy.From(Target, 270, 10000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        return RequestConvention.Default.ToSarArea(inputs, radar, 0).Value;
    }

    private static (ImagePlacement Placement, SarImageHeader Header) Place(SarArea area, double spacing)
    {
        ImagePlacement placement = ImagePlacement.Create(area, spacing, RangeProjection.Ground);
        return (placement, new SarImageHeader
        {
            Placement = placement.Describe(area), Grid = placement.Grid, Credits = CreditSet.None, Notices = [],
        });
    }

    /// <summary>Writes down every call and fails in one of them.</summary>
    private sealed class Recorder(string? failing = null, Action<string>? before = null) : ISarImageSink
    {
        private int _inside;

        public List<string> Calls { get; } = [];

        public Exception? Reason { get; private set; }

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct) => Call("begin");

        public ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct) =>
            Call($"rows {firstRow}");

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => Call("complete");

        public ValueTask AbortAsync(Exception reason)
        {
            Reason = reason;
            return Call("abort");
        }

        private async ValueTask Call(string name)
        {
            Assert.Equal(1, Interlocked.Increment(ref _inside));
            Calls.Add(name);
            await Task.Yield();
            Interlocked.Decrement(ref _inside);
            before?.Invoke(name);
            if (failing is not null && failing.Split(',').Contains(name))
            {
                throw new IOException(name);
            }
        }
    }

    private sealed class Work(Action<int> trace) : IBlockTracer
    {
        public long Rays => 0;

        public Task TraceAsync(
            RowSums sums, DistantContributions elsewhere, int firstRow, int rows, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            trace(firstRow);
            return Task.CompletedTask;
        }
    }

    /// <summary>Keeps the first pixel of every row, and whether the distant part had ended when the row came.</summary>
    private sealed class FirstColumn(Func<bool> collected) : ISarImageSink
    {
        public List<(float Value, bool Collected)> Values { get; } = [];

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct) => default;

        public ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            Assert.Equal(Values.Count, firstRow);
            int columns = 1000;
            for (int start = 0; start < intensity.Length; start += columns)
            {
                Values.Add((intensity.Span[start], collected()));
            }

            return default;
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => default;

        public ValueTask AbortAsync(Exception reason) => default;
    }

    [Fact]
    public async Task AContributionFor500RowsFartherOnReachesTheSinkOnce()
    {
        // Traced at row 200 with a weight of 1/4, for row 700.
        (_, SarImageHeader header) = Place(Area(new SarInputs { CentrePoint = Target, SwathWidthMetres = 1000 }), 1);
        Assert.Equal((1000, 1000), (header.Rows, header.Columns));
        bool collected = false;
        var renderer = new BlockRenderer(
            () => new Work(_ => { }), 3,
            distant: async (distant, _) =>
            {
                await Task.Yield();
                distant.Add(200 + 500, 0, 1, 0.25);
                Volatile.Write(ref collected, true);
                return 1;
            });
        var sink = new FirstColumn(() => Volatile.Read(ref collected));
        await new SinkDelivery(sink, header).RunAsync(
            (deliver, stop) => renderer.RenderAsync(header.Rows, header.Columns, deliver, stop), () => Info, Token);
        Assert.Equal(1000, sink.Values.Count);
        Assert.All(sink.Values, row => Assert.True(row.Collected));
        Assert.Equal((0.25f, true), sink.Values[700]);
        Assert.Equal(0.25f, sink.Values.Sum(row => row.Value));
    }

    // 12 rows in blocks of 4, traced by three threads.
    private static Task<ProductInfo> Run(ISarImageSink sink, Action<int> trace, CancellationToken ct)
    {
        (_, SarImageHeader header) = Place(Area(new SarInputs { CentrePoint = Target, SwathWidthMetres = Rows }), 1);
        Assert.Equal((Rows, Rows), (header.Rows, header.Columns));
        var renderer = new BlockRenderer(() => new Work(trace), 3, 4);
        return new SinkDelivery(sink, header).RunAsync(
            (deliver, stop) => renderer.RenderAsync(header.Rows, header.Columns, deliver, stop), () => Info, ct);
    }

    [Fact]
    public async Task ACompleteImageIsBegunOnceAndEndsOnce()
    {
        var sink = new Recorder();
        Assert.Same(Info, await Run(sink, _ => { }, Token));
        Assert.Equal(["begin", "rows 0", "rows 4", "rows 8", "complete"], sink.Calls);
    }

    [Theory]
    [InlineData("begin", "begin")]
    [InlineData("rows 4", "begin,rows 0,rows 4")]
    [InlineData("complete", "begin,rows 0,rows 4,rows 8,complete")]
    [InlineData("rows 0,abort", "begin,rows 0")]
    public async Task AFailingSinkIsAbortedOnceAndItsFirstFailureIsThrown(string failing, string calls)
    {
        var sink = new Recorder(failing);
        var failure = await Assert.ThrowsAsync<IOException>(() => Run(sink, _ => { }, Token));
        Assert.Equal(failing.Split(',')[0], failure.Message);
        Assert.Same(failure, sink.Reason);
        Assert.Equal([.. calls.Split(','), "abort"], sink.Calls);
    }

    [Fact]
    public async Task ATracerThatFailsBeforeTheFirstRowLeavesTheSinkAlone()
    {
        var sink = new Recorder();
        await Assert.ThrowsAsync<RayTracerException>(
            () => Run(sink, first => throw new RayTracerException($"broken {first}"), Token));
        Assert.Empty(sink.Calls);
    }

    [Fact]
    public async Task ATracerThatFailsLaterAbortsTheSink()
    {
        // The last block fails only after the first rows were taken.
        using var taken = new ManualResetEventSlim();
        var sink = new Recorder(before: name =>
        {
            if (name == "rows 0")
            {
                taken.Set();
            }
        });
        await Assert.ThrowsAsync<RayTracerException>(() => Run(
            sink,
            first =>
            {
                if (first == 8)
                {
                    taken.Wait(Token);
                    throw new RayTracerException("broken");
                }
            },
            Token));
        Assert.Equal("begin", sink.Calls[0]);
        Assert.Equal("abort", sink.Calls[^1]);
        Assert.Single(sink.Calls, "abort");
        Assert.DoesNotContain("complete", sink.Calls);
        Assert.IsType<RayTracerException>(sink.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("begin")]
    [InlineData("rows 4")]
    [InlineData("rows 8")]
    public async Task ACancelledImageIsAbortedOnlyIfItHasBegun(string during)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        if (during.Length == 0)
        {
            await source.CancelAsync();
        }

        var sink = new Recorder(before: name =>
        {
            if (name == during)
            {
                source.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(sink, _ => { }, source.Token));
        Assert.DoesNotContain("complete", sink.Calls);
        Assert.Equal(during.Length == 0 ? 0 : 1, sink.Calls.Count(call => call == "abort"));
        if (during.Length == 0)
        {
            Assert.Empty(sink.Calls);
        }
        else
        {
            // Nothing follows the call in which the image was given up.
            Assert.Equal([during, "abort"], sink.Calls.TakeLast(2));
        }
    }

    [Fact]
    public async Task ACollectedImageHasTheTracedValuesAndTheMaskOfThePolygon()
    {
        // A box and a polygon with slanted sides: lit pixels, shadow and outside all appear.
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, LineTracerTests.Box(-20, 0, -15, 15, 20));
        GeoPoint On(double azimuth, double distance) => Geodesy.From(Target, azimuth, distance).Point;
        var polygon = new GeoQuad(On(315, 70), On(60, 80), On(130, 85), On(230, 60));
        SarArea area = Area(new SarInputs { Polygon = polygon });
        (ImagePlacement placement, SarImageHeader header) = Place(area, 0.5);
        ImageFrame frame = placement.ToFrame(mesh.LowestMetres, mesh.HighestMetres, ct: Token);
        (RowSums expected, _) = await LineTracerTests.Render(mesh, frame);
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, Token);
        var renderer = new BlockRenderer(() => new LineTracer(mesh, scene, frame, LineTracerTests.Brightness, 32768), 4);
        var collector = new ImageCollector();
        var delivery = new SinkDelivery(
            collector, header, (row, mask) => placement.MarkOutside(polygon, row, mask.Span, (byte)SarPixelState.Outside));
        await delivery.RunAsync(
            (deliver, ct) => renderer.RenderAsync(frame.Rows, frame.Columns, deliver, ct), () => Info, Token);

        SarImage image = collector.Image!;
        Assert.Equal(frame.Rows * frame.Columns, image.Intensity.Length);
        var counts = new int[3];
        for (int row = 0; row < frame.Rows; row++)
        {
            for (int column = 0; column < frame.Columns; column++)
            {
                int at = (row * frame.Columns) + column;
                bool inside = polygon.Contains(image.Grid.ToGeographic(new PixelPosition(row + 0.5, column + 0.5)));
                SarPixelState state = !inside ? SarPixelState.Outside
                    : expected.IsLit(row, column) ? SarPixelState.Lit : SarPixelState.Shadow;
                Assert.Equal((byte)state, image.Mask.Span[at]);
                Assert.Equal(inside ? (float)expected.Value(row, column) : 0, image.Intensity.Span[at]);
                counts[(int)state]++;
            }
        }

        // The shadow is 67.11 m long and 30 m wide; not all of it lies inside.
        Assert.All(counts, count => Assert.InRange(count, 1000, image.Mask.Length));
    }

    [Fact]
    public void TheResultSaysWhereTheImageLies()
    {
        SarArea first = Area(new SarInputs { CentrePoint = Target, SwathWidthMetres = 200 });
        SarPlacement own = Place(first, 0.5).Header.Placement;
        Assert.InRange(Geodesy.Between(own.Centre, Target).DistanceMetres, 0, 0.001);
        Assert.InRange(own.SlantRangeMetres - first.SlantRangeMetres, -0.06, 0.06);
        Assert.Null(own.SlantRangeDifferenceMetres);

        // A turned image of the series, 5 km further along: another path position, the same rules.
        SarArea next = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Geodesy.From(Target, 3, 5000.3).Point, SwathWidthMetres = 200, OrientationDegrees = 40 },
            own.Series).Value;
        SarPlacement turned = Place(next, 0.5).Header.Placement;
        Assert.InRange(turned.SlantRangeMetres - next.SlantRangeMetres, -0.5, 0.5);
        Assert.InRange(turned.CentreShiftMetres, 0.001, 0.354);
        Assert.Equal(turned.CentreShiftMetres, Geodesy.Between(turned.Centre, next.Centre).DistanceMetres, 2);
        Assert.InRange(Geodesy.Between(turned.Centre, turned.Corners.Centre).DistanceMetres, 0, 0.001);
    }
}
