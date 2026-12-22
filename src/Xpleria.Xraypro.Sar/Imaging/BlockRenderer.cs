using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Traces rows of an image. One instance works for one thread at a time.</summary>
internal interface IBlockTracer
{
    /// <summary>Rays traced so far.</summary>
    long Rays { get; }

    /// <summary>Traces some rows.</summary>
    /// <param name="sums">Takes what lands in these rows.</param>
    /// <param name="elsewhere">Takes what lands in others.</param>
    /// <param name="firstRow">First row; negative if it lies before the image.</param>
    /// <param name="rows">Number of rows.</param>
    /// <param name="ct">Cancels the work.</param>
    Task TraceAsync(RowSums sums, DistantContributions elsewhere, int firstRow, int rows, CancellationToken ct);
}

/// <summary>
/// Works on an image in blocks of rows, several at a time, and hands the finished rows over in order. The sums are
/// integers, so the result depends neither on the number of threads nor on the size of the blocks.
/// </summary>
internal sealed class BlockRenderer
{
    /// <summary>Rows of a block (start value).</summary>
    public const int UsualRows = 64;

    // Blocks beyond the working threads, so that a thread finds work while the oldest block is not finished.
    private const int Spare = 2;

    private readonly Func<IBlockTracer> _tracer;
    private readonly int _threads;
    private readonly int _blockRows;
    private readonly int _reach;
    private readonly Func<DistantContributions, CancellationToken, Task<long>>? _distant;
    private readonly long _mostDistantBytes;
    private readonly SemaphoreSlim? _cores;

    /// <param name="tracer">Makes a tracer; called at most once for each thread.</param>
    /// <param name="threads">Blocks traced at the same time.</param>
    /// <param name="blockRows">Rows of a block.</param>
    /// <param name="reach">
    /// How many rows away from its own a contribution may land. As many rows are traced before and after the image.
    /// </param>
    /// <param name="distant">
    /// Traces what may land farther away, before the first block, and returns the number of its rays.
    /// </param>
    /// <param name="mostDistantBytes">Memory that contributions to other blocks may take.</param>
    /// <param name="cores">Taken by each block while it is traced, if other work shares the cores.</param>
    public BlockRenderer(
        Func<IBlockTracer> tracer, int threads, int blockRows = UsualRows, int reach = 0,
        Func<DistantContributions, CancellationToken, Task<long>>? distant = null, long mostDistantBytes = long.MaxValue,
        SemaphoreSlim? cores = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threads, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(blockRows, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(reach);
        _tracer = tracer;
        _threads = threads;
        _blockRows = blockRows;
        _reach = reach;
        _distant = distant;
        _mostDistantBytes = mostDistantBytes;
        _cores = cores;
    }

    /// <summary>Blocks that are traced but wait for others that may still add to them.</summary>
    public static long Held(double reach, int blockRows = UsualRows) => (long)Math.Ceiling(reach / blockRows);

    /// <summary>Takes finished rows. The sums are used again once the task has completed.</summary>
    /// <param name="sums">Holds the rows, and others that are not finished.</param>
    /// <param name="firstRow">First finished row.</param>
    /// <param name="rows">Number of finished rows.</param>
    /// <param name="ct">Cancelled when the image is given up.</param>
    public delegate ValueTask Deliver(RowSums sums, int firstRow, int rows, CancellationToken ct);

    /// <summary>
    /// Makes the image. The calls to <paramref name="deliver"/> never overlap. When this ends, also with an exception,
    /// nothing runs any more. Of several failures the first one is thrown.
    /// </summary>
    /// <returns>The number of rays.</returns>
    public async Task<long> RenderAsync(int rows, int columns, Deliver deliver, CancellationToken ct)
    {
        int held = (int)Held(_reach, _blockRows);
        int blocks = rows == 0 ? 0 : (int)(((long)rows + _blockRows - 1) / _blockRows) + (2 * held);
        int threads = Math.Clamp(blocks, 1, _threads);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var own = new SemaphoreSlim(threads);
        SemaphoreSlim free = _cores ?? own;
        var tracers = new ConcurrentBag<IBlockTracer>();
        var unused = new ConcurrentBag<RowSums>();
        var waiting = new ConcurrentQueue<(int Block, TaskCompletionSource<RowSums> Result)>();
        var results = new Queue<Task<RowSums>>();
        var work = new List<Task>();
        var distant = new DistantContributions(rows, _mostDistantBytes);
        long distantRays = 0;
        ExceptionDispatchInfo? failure = null;
        try
        {
            if (_distant is not null)
            {
                distantRays = await _distant(distant, stop.Token).ConfigureAwait(false);
            }

            int next = 0;
            var traced = new Queue<RowSums>();
            for (int block = 0; block < blocks; block++)
            {
                for (; next < blocks && results.Count < threads + Spare; next++)
                {
                    var result = new TaskCompletionSource<RowSums>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiting.Enqueue((next, result));
                    results.Enqueue(result.Task);
                    work.Add(Task.Run(TraceNextAsync, CancellationToken.None));
                }

                // A block that fails gives no result, but it cancels this wait.
                RowSums current = await results.Dequeue().WaitAsync(stop.Token).ConfigureAwait(false);
                work.RemoveAll(task => task.IsCompletedSuccessfully);
                traced.Enqueue(current);
                if (traced.Count > held)
                {
                    // No contribution of a later block reaches this one.
                    await HandOver(traced.Dequeue()).ConfigureAwait(false);
                }
            }

            // What is left lies behind the image.
        }
        catch (Exception reason)
        {
            await GiveUp(reason).ConfigureAwait(false);
        }

        await Task.WhenAll(work).ConfigureAwait(false);

        if (failure?.SourceException is OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
        }

        failure?.Throw();
        return distantRays + tracers.Sum(tracer => tracer.Rays);

        async Task TraceNextAsync()
        {
            try
            {
                await free.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    // Taken only now, so blocks start in order: the oldest never waits for a slot that a younger one holds.
                    if (!waiting.TryDequeue(out (int Block, TaskCompletionSource<RowSums> Result) next))
                    {
                        throw new InvalidOperationException("Every slot has a block.");
                    }

                    if (!tracers.TryTake(out IBlockTracer? tracer))
                    {
                        tracer = _tracer();
                    }

                    if (!unused.TryTake(out RowSums? sums))
                    {
                        sums = new RowSums(0, _blockRows, columns);
                    }

                    // The image starts with a block of its own, so its rows are handed over in whole blocks.
                    int start = (next.Block - held) * _blockRows;
                    sums.Restart(start);
                    int first = Math.Max(start, -_reach);
                    int end = Math.Min(start + _blockRows, rows + _reach);
                    if (first < end)
                    {
                        await tracer.TraceAsync(sums, distant, first, end - first, stop.Token).ConfigureAwait(false);
                    }

                    tracers.Add(tracer);
                    next.Result.SetResult(sums);
                }
                finally
                {
                    free.Release();
                }
            }
            catch (Exception reason)
            {
                await GiveUp(reason).ConfigureAwait(false);
            }
        }

        async ValueTask HandOver(RowSums sums)
        {
            stop.Token.ThrowIfCancellationRequested();
            int first = sums.FirstRow;
            int count = Math.Min(_blockRows, rows - first);
            if (first >= 0 && count > 0)
            {
                distant.MoveTo(sums, first, count);
                await deliver(sums, first, count, stop.Token).ConfigureAwait(false);
            }

            unused.Add(sums);
        }

        async Task GiveUp(Exception reason)
        {
            Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(reason), null);
            try
            {
                await stop.CancelAsync().ConfigureAwait(false);
            }
            catch (AggregateException)
            {
                // Someone who asked to be told of the end failed. All others were told, and the first reason counts.
            }
        }
    }
}
