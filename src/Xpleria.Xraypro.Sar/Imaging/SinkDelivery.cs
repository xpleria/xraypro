using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Hands one image to a sink and keeps the order of the calls, whatever goes wrong. One instance serves one image.
/// </summary>
internal sealed class SinkDelivery
{
    private readonly ISarImageSink _sink;
    private readonly SarImageHeader _header;
    private readonly Action<int, Memory<byte>>? _markOutside;
    private readonly ImageFinish? _finish;
    private float[] _intensity = [];
    private byte[] _mask = [];

    /// <param name="sink">Takes the image.</param>
    /// <param name="header">Given with the first row.</param>
    /// <param name="markOutside">Sets the pixels of a row that lie outside the polygon to <see cref="SarPixelState.Outside"/>.</param>
    /// <param name="finish">Makes the image from the rows of a wider picture; null if they are the image.</param>
    public SinkDelivery(
        ISarImageSink sink, SarImageHeader header, Action<int, Memory<byte>>? markOutside = null, ImageFinish? finish = null)
    {
        _sink = sink;
        _header = header;
        _markOutside = markOutside;
        _finish = finish;
    }

    /// <summary>Whether the sink was called. From then on the image cannot start again.</summary>
    public bool HasBegun { get; private set; }

    /// <summary>Makes an image and completes it, or breaks it off.</summary>
    /// <param name="render">Makes the image with the given receiver of rows. When it ends, nothing may run any more.</param>
    /// <param name="info">Called after the last row.</param>
    /// <param name="ct">Cancels the image.</param>
    public Task<ProductInfo> RunAsync(
        Func<BlockRenderer.Deliver, CancellationToken, Task> render, Func<ProductInfo> info, CancellationToken ct) =>
        CompleteAsync(stop => render(WriteAsync, stop), info, ct);

    /// <summary>Hands over an image that is made as a whole first, and completes it or breaks it off.</summary>
    /// <param name="make">Makes the image. When it ends, nothing may run any more.</param>
    /// <param name="info">Called after the last row.</param>
    /// <param name="ct">Cancels the image.</param>
    public Task<ProductInfo> RunWholeAsync(
        Func<CancellationToken, Task<TurnedImage>> make, Func<ProductInfo> info, CancellationToken ct) =>
        CompleteAsync(
            async stop =>
            {
                TurnedImage image = await make(stop).ConfigureAwait(false);
                for (int row = 0; row < image.Rows; row += BlockRenderer.UsualRows)
                {
                    stop.ThrowIfCancellationRequested();
                    int rows = Math.Min(BlockRenderer.UsualRows, image.Rows - row);
                    await WriteAsync(image, row, rows, stop).ConfigureAwait(false);
                }
            },
            info, ct);

    private async Task<ProductInfo> CompleteAsync(
        Func<CancellationToken, Task> write, Func<ProductInfo> info, CancellationToken ct)
    {
        try
        {
            await write(ct).ConfigureAwait(false);
            ProductInfo result = info();
            ct.ThrowIfCancellationRequested();
            await _sink.CompleteAsync(result, ct).ConfigureAwait(false);
            return result;
        }
        catch (Exception reason) when (HasBegun)
        {
            try
            {
                await _sink.AbortAsync(reason).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The caller needs the first reason, not what followed from it.
            }

            throw;
        }
    }

    private async ValueTask WriteAsync(IPixelRows sums, int firstRow, int rows, CancellationToken ct)
    {
        if (_finish is not null)
        {
            (firstRow, rows) = await _finish.TakeAsync(sums, firstRow, rows, ct).ConfigureAwait(false);
            sums = _finish;
            if (rows == 0)
            {
                return;
            }
        }

        if (!HasBegun)
        {
            HasBegun = true;
            await _sink.BeginAsync(_header, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        int count = checked(rows * sums.Columns);
        if (_intensity.Length < count)
        {
            _intensity = new float[count];
            _mask = new byte[count];
        }

        for (int i = 0; i < rows; i++)
        {
            int start = i * sums.Columns;
            sums.Read(firstRow + i, _intensity.AsSpan(start, sums.Columns), _mask.AsSpan(start, sums.Columns));
            if (_markOutside is not null)
            {
                _markOutside(firstRow + i, _mask.AsMemory(start, sums.Columns));
                for (int k = start; k < start + sums.Columns; k++)
                {
                    if (_mask[k] == (byte)SarPixelState.Outside)
                    {
                        _intensity[k] = 0;
                    }
                }
            }
        }

        await _sink.WriteRowsAsync(firstRow, _intensity.AsMemory(0, count), _mask.AsMemory(0, count), ct).ConfigureAwait(false);
    }
}

/// <summary>Collects the rows of an image in memory.</summary>
internal sealed class ImageCollector : ISarImageSink
{
    private SarImageHeader? _header;
    private float[] _intensity = [];
    private byte[] _mask = [];

    /// <summary>The image, once it is complete.</summary>
    public SarImage? Image { get; private set; }

    /// <summary>
    /// Lets the image take the place of the picture it is made from. The picture is at least as large in both directions,
    /// and its rows are read in order before the same rows of the image come. So nothing is lost that is still needed.
    /// </summary>
    public void Reuse((float[] Values, byte[] States) picture) => (_intensity, _mask) = picture;

    public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
    {
        _header = header;
        int count = checked(header.Rows * header.Columns);
        if (_intensity.Length < count)
        {
            (_intensity, _mask) = (new float[count], new byte[count]);
        }

        return default;
    }

    public ValueTask WriteRowsAsync(
        int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
    {
        int start = firstRow * _header!.Columns;
        intensity.CopyTo(_intensity.AsMemory(start));
        mask.CopyTo(_mask.AsMemory(start));
        return default;
    }

    public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct)
    {
        int count = _header!.Rows * _header.Columns;
        Image = new SarImage(_header, _intensity.AsMemory(0, count), _mask.AsMemory(0, count), info);
        return default;
    }

    public ValueTask AbortAsync(Exception reason)
    {
        (_intensity, _mask) = ([], []);
        return default;
    }
}
