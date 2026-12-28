using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar;

/// <summary>What a pixel of an image shows. The mask of an image holds one of these for each pixel.</summary>
public enum SarPixelState : byte
{
    /// <summary>Ground or an object that the radar sees.</summary>
    Lit = 0,

    /// <summary>Nothing the radar sees lies there.</summary>
    Shadow = 1,

    /// <summary>Outside the polygon of the request. The intensity is 0.</summary>
    Outside = 2,
}

/// <summary>Where a finished image lies and from where it is seen.</summary>
public sealed record SarPlacement
{
    /// <summary>Outer corners of the picture: upper left, upper right, lower right, lower left.</summary>
    public required GeoQuad Corners { get; init; }

    /// <summary>Centre of the picture on the ground; in slant range not the middle column.</summary>
    public required GeoPoint Centre { get; init; }

    /// <summary>Direction of the upper edge, clockwise from true north.</summary>
    public required double OrientationDegrees { get; init; }

    /// <summary>Direction from the radar to the area, at the area.</summary>
    public required double LookDirectionDegrees { get; init; }

    /// <summary>Calculated distance from the radar to the centre.</summary>
    public required double SlantRangeMetres { get; init; }

    /// <summary>Slant range of the request, if one was given.</summary>
    public double? RequestedSlantRangeMetres { get; init; }

    /// <summary>Requested minus calculated slant range.</summary>
    public double? SlantRangeDifferenceMetres => RequestedSlantRangeMetres - SlantRangeMetres;

    /// <summary>Requested minus calculated direction at the radar.</summary>
    public double? DirectionDifferenceDegrees { get; init; }

    /// <summary>How far the centre moved so that the pixels fit those of the series.</summary>
    public double CentreShiftMetres { get; init; }

    /// <summary>Pass it on when the next area is resolved, and the images match.</summary>
    public required SarSeries Series { get; init; }
}

/// <summary>What is known about an image before its first row.</summary>
public sealed record SarImageHeader
{
    /// <summary>Number of rows.</summary>
    public int Rows => Grid.Rows;

    /// <summary>Number of columns.</summary>
    public int Columns => Grid.Columns;

    /// <summary>Where the image lies.</summary>
    public required SarPlacement Placement { get; init; }

    /// <summary>Converts between pixels and places.</summary>
    public required ImageGrid Grid { get; init; }

    /// <summary>Credits of all data used.</summary>
    public required CreditSet Credits { get; init; }

    /// <summary>Limits of the result known so far.</summary>
    public required IReadOnlyList<Notice> Notices { get; init; }

    /// <summary>
    /// Time over which the echoes of moving vehicles are collected, around the time of the image. Null if the image cannot
    /// have any: without a source of vehicles, or if the aircraft is slower than 20 m/s or its speed is not known.
    /// </summary>
    public double? ExposureSeconds { get; init; }

    /// <summary>
    /// Name of the tracer that makes the image, for example <c>processor/1</c>. A <see cref="SarImager"/> always sets it.
    /// </summary>
    public string? Tracer { get; init; }
}

/// <summary>
/// Takes an image row by row. The calls never overlap: <see cref="BeginAsync"/> once, directly before the first row,
/// then the rows in order and without gaps, then <see cref="CompleteAsync"/> once. If the image fails after
/// <see cref="BeginAsync"/> was called, <see cref="AbortAsync"/> is called once instead. If it fails before, there is no
/// call at all.
/// </summary>
public interface ISarImageSink
{
    /// <summary>The first row is ready.</summary>
    ValueTask BeginAsync(SarImageHeader header, CancellationToken ct);

    /// <summary>Takes some rows. The memory is used again once the task has completed.</summary>
    /// <param name="firstRow">The first of them.</param>
    /// <param name="intensity">Values, row after row.</param>
    /// <param name="mask">A <see cref="SarPixelState"/> for each value.</param>
    /// <param name="ct">Cancelled when the image is given up.</param>
    ValueTask WriteRowsAsync(int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct);

    /// <summary>All rows were written.</summary>
    ValueTask CompleteAsync(ProductInfo info, CancellationToken ct);

    /// <summary>The image is broken off, also if this sink was the reason. An exception from here is not passed on.</summary>
    ValueTask AbortAsync(Exception reason);
}

/// <summary>A whole image in memory.</summary>
public sealed class SarImage : IRadarProduct
{
    internal SarImage(SarImageHeader header, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, ProductInfo info)
    {
        Placement = header.Placement;
        Grid = header.Grid;
        Intensity = intensity;
        Mask = mask;
        Info = info;
        ExposureSeconds = header.ExposureSeconds;
        Tracer = header.Tracer!;
    }

    /// <summary>Where the image lies.</summary>
    public SarPlacement Placement { get; }

    /// <summary>Converts between pixels and places; it also has the size.</summary>
    public ImageGrid Grid { get; }

    /// <summary>Values, row after row.</summary>
    public ReadOnlyMemory<float> Intensity { get; }

    /// <summary>A <see cref="SarPixelState"/> for each value.</summary>
    public ReadOnlyMemory<byte> Mask { get; }

    /// <inheritdoc/>
    public ProductInfo Info { get; }

    /// <inheritdoc cref="SarImageHeader.ExposureSeconds"/>
    public double? ExposureSeconds { get; }

    /// <summary>
    /// Name of the tracer that made the image, for example <c>processor/1</c>. It is the processor's if that took over from
    /// another one, see <see cref="SarOptions.FallBackToProcessor"/>.
    /// </summary>
    public string Tracer { get; }
}
