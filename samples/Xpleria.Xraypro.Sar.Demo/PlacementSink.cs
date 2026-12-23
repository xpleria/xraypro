using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Demo;

/// <summary>Passes the image on and keeps what is known about its place.</summary>
internal sealed class PlacementSink(ISarImageSink next) : ISarImageSink
{
    public SarImageHeader? Header { get; private set; }

    public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
    {
        Header = header;
        return next.BeginAsync(header, ct);
    }

    public ValueTask WriteRowsAsync(
        int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct) =>
        next.WriteRowsAsync(firstRow, intensity, mask, ct);

    public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => next.CompleteAsync(info, ct);

    public ValueTask AbortAsync(Exception reason) => next.AbortAsync(reason);
}
