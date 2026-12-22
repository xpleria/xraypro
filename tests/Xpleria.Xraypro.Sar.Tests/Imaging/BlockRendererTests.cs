using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Blocks of rows, worked on in parallel and handed over in order.</summary>
public sealed class BlockRendererTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Does what a test says for each block.</summary>
    private sealed class Scripted(Func<RowSums, DistantContributions, int, int, CancellationToken, Task> work) : IBlockTracer
    {
        public Scripted(Func<RowSums, int, int, CancellationToken, Task> work)
            : this((sums, _, first, rows, ct) => work(sums, first, rows, ct))
        {
        }

        public long Rays { get; private set; }

        public async Task TraceAsync(
            RowSums sums, DistantContributions elsewhere, int firstRow, int rows, CancellationToken ct)
        {
            Rays += rows;
            await work(sums, elsewhere, firstRow, rows, ct);
        }
    }

    [Theory]
    [InlineData(1, 64, 32768)]
    [InlineData(1, 7, 100)]
    [InlineData(3, 1, 32768)]
    [InlineData(8, 5, 1000)]
    [InlineData(16, 64, 2)]
    public async Task ThreadsBlocksAndBatchesDoNotChangeABit(int threads, int blockRows, int batch)
    {
        // Hills and a box, so that pairs are halved and contributions overlap.
        SceneMesh mesh = LineTracerTests.Mesh(
            (east, north) => 6 * Math.Sin(east / 9) * Math.Cos(north / 7), LineTracerTests.Box(-10, 10, -5, 5, 20));
        ImageFrame frame = LineTracerTests.Frame with
        {
            StartAcrossMetres = -30, StartAlongMetres = -10, Rows = 40, Columns = 120,
        };
        (RowSums expected, LineTracer whole) = await LineTracerTests.Render(mesh, frame);
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, Token);
        var renderer = new BlockRenderer(() => new LineTracer(mesh, scene, frame, LineTracerTests.Brightness, batch), threads, blockRows);
        int next = 0;
        long rays = await renderer.RenderAsync(
            frame.Rows, frame.Columns,
            (sums, first, rows, _) =>
            {
                Assert.Equal(next, first);
                for (; next < first + rows; next++)
                {
                    for (int column = 0; column < frame.Columns; column++)
                    {
                        Assert.Equal(expected.Raw(next, column), sums.Raw(next, column));
                        Assert.Equal(expected.IsLit(next, column), sums.IsLit(next, column));
                    }
                }

                return default;
            },
            Token);
        Assert.Equal(frame.Rows, next);
        Assert.Equal(whole.Rays, rays);
    }

    [Theory]
    [InlineData(1, 4, 4)]
    [InlineData(4, 4, 4)]
    [InlineData(4, 5, 3)]
    [InlineData(3, 1, 1)]
    [InlineData(6, 64, 10)]
    [InlineData(5, 3, 11)]
    [InlineData(2, 2, 30)]
    public async Task AContributionToAnotherRowArrivesOnce(int threads, int blockRows, int reach)
    {
        // Every row gives to itself and, with other weights, to the rows as far away as allowed. The rows beside the
        // image give as well, so in the image nothing is missing.
        const int Rows = 23;
        var renderer = new BlockRenderer(
            () => new Scripted(async (sums, elsewhere, first, rows, _) =>
            {
                Assert.InRange(first, -reach, Rows + reach - rows);
                for (int row = first; row < first + rows; row++)
                {
                    sums.Add(row, 0, 1, 1);
                    elsewhere.Add(row - reach, 1, 2, 0.5 * (row + 100));
                    elsewhere.Add(row + reach, 2, 3, 0.25 * (row + 100));
                    await Task.Yield();
                }
            }),
            threads, blockRows, reach);
        var found = new List<(double, double, double, bool, bool)>();
        await renderer.RenderAsync(
            Rows, 3,
            (sums, first, rows, _) =>
            {
                Assert.Equal(found.Count, first);
                for (int row = first; row < first + rows; row++)
                {
                    found.Add((sums.Value(row, 0), sums.Value(row, 1), sums.Value(row, 2), sums.IsLit(row, 1), sums.IsLit(row, 2)));
                }

                return default;
            },
            Token);
        Assert.Equal(Rows, found.Count);
        for (int row = 0; row < Rows; row++)
        {
            Assert.Equal((1, 0.5 * (row + reach + 100), 0.25 * (row - reach + 100), true, true), found[row]);
        }
    }

    [Theory]
    [InlineData(1, 64, 0)]
    [InlineData(4, 64, 10)]
    [InlineData(4, 5, 5)]
    [InlineData(3, 1, 1)]
    public async Task AContributionToADistantRowArrivesOnce(int threads, int blockRows, int reach)
    {
        // Every row gets 1 from its own block and two times 1/8 from the row 500 before it, in the same pixel. Several
        // threads add them, and some fall outside the image.
        const int Rows = 1003;
        const int Away = 500;
        bool collected = false;
        var renderer = new BlockRenderer(
            () => new Scripted((sums, first, rows, _) =>
            {
                Assert.True(Volatile.Read(ref collected));
                for (int row = first; row < first + rows; row++)
                {
                    sums.Add(row, 0, 1, 1);
                }

                return Task.CompletedTask;
            }),
            threads, blockRows, reach,
            async (distant, ct) =>
            {
                await Parallel.ForAsync(0, Rows, ct, async (row, _) =>
                {
                    await Task.Yield();
                    distant.Add(row + Away, 0, 1, 0.125);
                    distant.Add(row + Away, 0, 1, 0.125);
                    distant.Add(row - Rows, 0, 1, 0.25);
                });
                Volatile.Write(ref collected, true);
                return 7;
            });
        int next = 0;
        long rays = await renderer.RenderAsync(
            Rows, 2,
            (sums, first, rows, _) =>
            {
                Assert.Equal(next, first);
                for (; next < first + rows; next++)
                {
                    Assert.Equal(next < Away ? 1 : 1.25, sums.Value(next, 0));
                    Assert.False(sums.IsLit(next, 1));
                }

                return default;
            },
            Token);
        Assert.Equal(Rows, next);
        Assert.Equal(Rows + (2 * reach) + 7, rays);
    }

    [Fact]
    public void DistantContributionsAreHandedOverOnce()
    {
        var distant = new DistantContributions(3, long.MaxValue);
        distant.Add(0, 0, 1, 0.5);
        distant.Add(2, 0, 1, 0.25);
        var sums = new RowSums(0, 3, 1);
        distant.MoveTo(sums, 0, 2);
        Assert.Equal((0.5, 0.0, 0.0), (sums.Value(0, 0), sums.Value(1, 0), sums.Value(2, 0)));
        distant.MoveTo(sums, 0, 3);
        Assert.Equal((0.5, 0.0, 0.25), (sums.Value(0, 0), sums.Value(1, 0), sums.Value(2, 0)));
    }

    [Theory]
    [InlineData(1000, false)]
    [InlineData(100_000, true)]
    public async Task DistantContributionsKeepToTheirMemory(int most, bool fits)
    {
        // A thousand contributions to one row take 48 kB.
        int delivered = 0;
        var renderer = new BlockRenderer(
            () => new Scripted((_, _, _, _) => Task.CompletedTask), 2, 4,
            distant: (distant, _) =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    distant.Add(3, 0, 1, 0.001);
                    distant.Add(-1, 0, 1, 1);
                }

                return Task.FromResult(1000L);
            },
            mostDistantBytes: most);
        Task<long> image = renderer.RenderAsync(
            8, 1,
            (_, _, rows, _) =>
            {
                delivered += rows;
                return default;
            },
            Token);
        if (fits)
        {
            await image;
        }
        else
        {
            var refusal = await Assert.ThrowsAsync<Xpleria.Xraypro.Core.RequestTooLargeException>(() => image);
            Assert.Contains($"MaxMemoryBytes leaves {most}", refusal.Message, StringComparison.Ordinal);
        }

        Assert.Equal(fits ? 8 : 0, delivered);
    }

    [Fact]
    public async Task AFailureInTheDistantPartStartsNoBlock()
    {
        int calls = 0;
        var renderer = new BlockRenderer(
            () => new Scripted((_, _, _, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            }),
            4, 1, 0,
            async (_, _) =>
            {
                await Task.Yield();
                throw new RayTracerException("broken");
            });
        await Assert.ThrowsAsync<RayTracerException>(() => renderer.RenderAsync(
            100, 1,
            (_, _, _, _) =>
            {
                calls++;
                return default;
            },
            Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ASlowReceiverHoldsTheWorkBack()
    {
        int started = 0;
        using var begun = new SemaphoreSlim(0);
        var renderer = new BlockRenderer(
            () => new Scripted((_, _, _, _) =>
            {
                Interlocked.Increment(ref started);
                begun.Release();
                return Task.CompletedTask;
            }),
            threads: 3, blockRows: 1);
        int inside = 0;
        int delivered = 0;
        int seen = 0;
        await renderer.RenderAsync(
            60, 1,
            async (_, _, _, ct) =>
            {
                Assert.Equal(1, Interlocked.Increment(ref inside));

                // While this one is taken: as many as there are threads and spare places. All of them start, and no other
                // does.
                int expected = Math.Min(60, delivered + 3 + 2);
                for (; seen < expected; seen++)
                {
                    await begun.WaitAsync(ct);
                }

                Assert.Equal(expected, Volatile.Read(ref started));
                delivered++;
                Interlocked.Decrement(ref inside);
            },
            Token);
        Assert.Equal(60, delivered);
    }

    [Fact]
    public async Task BlocksStartInOrder()
    {
        // Each block waits for the one before it. If that one had no slot, this would never end.
        TaskCompletionSource[] done = [.. Enumerable.Range(0, 301).Select(_ => new TaskCompletionSource())];
        done[0].SetResult();
        var renderer = new BlockRenderer(
            () => new Scripted(async (_, first, _, ct) =>
            {
                await done[first].Task.WaitAsync(ct);
                await Task.Yield();
                done[first + 1].SetResult();
            }),
            4, 1);
        Assert.Equal(300, await renderer.RenderAsync(300, 1, (_, _, _, _) => default, Token));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task TheFirstFailureIsThrownAndNothingRunsOn(int threads)
    {
        int working = 0;
        int last = -1;
        var renderer = new BlockRenderer(
            () => new Scripted(async (_, first, _, ct) =>
            {
                Interlocked.Increment(ref working);
                try
                {
                    if (first == 9)
                    {
                        throw new RayTracerException("broken");
                    }

                    // Blocks after the broken one wait until they are told to stop.
                    await Task.Delay(first < 9 ? 0 : Timeout.Infinite, ct);
                }
                finally
                {
                    Interlocked.Decrement(ref working);
                }
            }),
            threads, blockRows: 1);
        var failure = await Assert.ThrowsAsync<RayTracerException>(() => renderer.RenderAsync(
            100, 1,
            (_, first, _, _) =>
            {
                last = first;
                return default;
            },
            Token));
        Assert.Equal("broken", failure.Message);
        Assert.Equal(0, Volatile.Read(ref working));
        Assert.InRange(last, -1, 8);
    }

    [Fact]
    public async Task ABlockThatEndsSlowlyIsWaitedFor()
    {
        // The caller may dispose the ray scene right after the failure, so no block may still use it.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderer = new BlockRenderer(
            () => new Scripted(async (_, first, _, ct) =>
            {
                if (first == 0)
                {
                    await started.Task;
                    throw new RayTracerException("broken");
                }

                await using CancellationTokenRegistration end = ct.Register(told.SetResult);
                started.SetResult();
                await mayEnd.Task;
            }),
            threads: 2, blockRows: 1);
        Task render = renderer.RenderAsync(2, 1, (_, _, _, _) => default, Token);
        await StaysOpen(render, told.Task);
        mayEnd.SetResult();
        await Assert.ThrowsAsync<RayTracerException>(() => render);
    }

    // The renderer has given up, but a block still runs. A renderer that did not wait would end within these turns.
    private static async Task StaysOpen(Task render, Task told)
    {
        await told.WaitAsync(Token);
        for (int turn = 0; turn < 1000; turn++)
        {
            Assert.False(render.IsCompleted);
            await Task.Yield();
        }
    }

    [Fact]
    public async Task MoreThreadsThanBlocksAreNoFault()
    {
        // Both numbers have no upper limit in the options of the imager.
        var renderer = new BlockRenderer(() => new Scripted((_, _, _, _) => Task.CompletedTask), int.MaxValue, 1);
        Assert.Equal(5, await renderer.RenderAsync(5, 1, (_, _, _, _) => default, Token));
        Assert.Equal(0, await renderer.RenderAsync(0, 1, (_, _, _, _) => default, Token));
    }

    [Fact]
    public async Task AFailureOfTheReceiverStopsTheWork()
    {
        int calls = 0;
        var renderer = new BlockRenderer(() => new Scripted((_, _, _, _) => Task.CompletedTask), 4, 1);
        await Assert.ThrowsAsync<IOException>(() => renderer.RenderAsync(
            100, 1, (_, _, _, _) => ++calls == 3 ? throw new IOException("full") : default, Token));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task AFailureWhileStoppingNeitherHidesTheFirstNorLeavesWorkBehind()
    {
        // The receiver asks to be told of the end, and fails when it is told.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderer = new BlockRenderer(
            () => new Scripted(async (_, first, _, ct) =>
            {
                if (first < 2)
                {
                    return;
                }

                await using CancellationTokenRegistration end = ct.Register(() => told.TrySetResult());
                started.TrySetResult();
                await mayEnd.Task;
            }),
            threads: 2, blockRows: 1);
        Task render = renderer.RenderAsync(
            4, 1,
            async (_, _, _, ct) =>
            {
                ct.Register(() => throw new InvalidOperationException("told"));
                await started.Task;
                throw new IOException("full");
            },
            Token);
        await StaysOpen(render, told.Task);
        mayEnd.SetResult();
        Assert.Equal("full", (await Assert.ThrowsAsync<IOException>(() => render)).Message);
    }

    [Fact]
    public async Task CancellingEndsWithTheTokenOfTheCaller()
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        int working = 0;
        int calls = 0;
        var renderer = new BlockRenderer(
            () => new Scripted(async (_, first, _, ct) =>
            {
                Interlocked.Increment(ref working);
                try
                {
                    await Task.Delay(first < 5 ? 0 : Timeout.Infinite, ct);
                }
                finally
                {
                    Interlocked.Decrement(ref working);
                }
            }),
            4, 1);
        var stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.RenderAsync(
            100, 1,
            async (_, _, _, _) =>
            {
                if (++calls == 3)
                {
                    await source.CancelAsync();
                }
            },
            source.Token));
        Assert.Equal(source.Token, stopped.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref working));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void ARowOfAnotherBlockIsRefused()
    {
        var sums = new RowSums(10, 2, 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => sums.Add(9, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => sums.Add(12, 0, 1, 1));
    }
}
