using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar;

/// <summary>What the columns of an image count.</summary>
public enum RangeProjection
{
    /// <summary>Equal metres on the ground.</summary>
    Ground = 1,

    /// <summary>Equal metres of distance from the radar.</summary>
    Slant = 2,
}

/// <summary>A place in an image. (0, 0) is the outer corner of the first pixel, whose centre lies at (0.5, 0.5).</summary>
/// <param name="Row">Downwards.</param>
/// <param name="Column">To the right.</param>
public readonly record struct PixelPosition(double Row, double Column);

/// <summary>
/// Where the pixels of an image lie on the ground. Places are those of the reference surface; what stands above it
/// appears nearer to the radar.
/// </summary>
public sealed class ImageGrid
{
    private readonly LocalFrame _frame;
    private readonly double _sine;
    private readonly double _cosine;
    private readonly double _firstRow;
    private readonly double _firstColumn;
    private readonly ImageFrame _view;

    /// <param name="frame">Frame at the anchor, height 0.</param>
    /// <param name="view">The radar's path and the reference surface; its image extent is not used.</param>
    /// <param name="projection">What the columns count.</param>
    /// <param name="orientationDegrees">Direction of the upper edge from north at the anchor.</param>
    /// <param name="spacing">Size of a pixel.</param>
    /// <param name="firstRow">Whole pixels from the anchor to the upper edge, downwards.</param>
    /// <param name="firstColumn">Whole pixels from the anchor to the left edge, or from the radar in slant range.</param>
    /// <param name="rows">Number of rows.</param>
    /// <param name="columns">Number of columns.</param>
    internal ImageGrid(
        LocalFrame frame, ImageFrame view, RangeProjection projection, double orientationDegrees, double spacing,
        double firstRow, double firstColumn, int rows, int columns)
    {
        _frame = frame;
        _view = view;
        (_sine, _cosine) = Trigonometry.SinCos(orientationDegrees * Math.PI / 180);
        _firstRow = firstRow;
        _firstColumn = firstColumn;
        Projection = projection;
        OrientationDegrees = orientationDegrees;
        PixelSpacingMetres = spacing;
        Rows = rows;
        Columns = columns;
        Corners = new GeoQuad(
            ToGeographic(new PixelPosition(0, 0)), ToGeographic(new PixelPosition(0, columns)),
            ToGeographic(new PixelPosition(rows, columns)), ToGeographic(new PixelPosition(rows, 0)));
    }

    /// <summary>Number of rows.</summary>
    public int Rows { get; }

    /// <summary>Number of columns.</summary>
    public int Columns { get; }

    /// <summary>Size of a pixel.</summary>
    public double PixelSpacingMetres { get; }

    /// <summary>Whole pixels from the anchor to the upper edge, downwards.</summary>
    internal double FirstRow => _firstRow;

    /// <summary>Whole pixels from the anchor to the left edge, or from the radar in slant range.</summary>
    internal double FirstColumn => _firstColumn;

    /// <summary>What the columns count.</summary>
    public RangeProjection Projection { get; }

    /// <summary>Direction of the upper edge, clockwise from north at the anchor of the series.</summary>
    public double OrientationDegrees { get; }

    /// <summary>Direction from the radar to the area, clockwise from north at the anchor.</summary>
    public double LookDirectionDegrees => _view.LookDirectionDegrees;

    /// <summary>Height of the reference surface above mean sea level.</summary>
    public double ReferenceHeightMetres => _view.ReferenceHeightMetres;

    /// <summary>Outer corners of the picture: upper left, upper right, lower right, lower left.</summary>
    public GeoQuad Corners { get; }

    /// <summary>The place on the reference surface that a position in the image shows. It may lie outside the image.</summary>
    /// <exception cref="InvalidRequestException">The position is not finite.</exception>
    public GeoPoint ToGeographic(PixelPosition position)
    {
        (double right, double down) = ToPlane(position);
        return ToGeographic(right, down);
    }

    /// <summary>Where a place on the reference surface appears. It may lie outside the image.</summary>
    /// <exception cref="InvalidRequestException">The place is not usable.</exception>
    public PixelPosition ToPixel(GeoPoint point)
    {
        (double right, double down) = ToPlane(point);
        return new PixelPosition((down / PixelSpacingMetres) - _firstRow, Column(right, down));
    }

    /// <summary>Another part of the same grid.</summary>
    internal ImageGrid With(double firstRow, double firstColumn, int rows, int columns) =>
        new(_frame, _view, Projection, OrientationDegrees, PixelSpacingMetres, firstRow, firstColumn, rows, columns);

    /// <summary>Metres to the right of and below the anchor, in the picture's orientation.</summary>
    internal (double Right, double Down) ToPlane(GeoPoint point)
    {
        LocalPoint local = _frame.ToLocal(new GeoPosition(
            point.LatitudeDegrees, point.LongitudeDegrees, ReferenceHeightMetres, VerticalReference.MeanSeaLevel));
        return (
            (local.EastMetres * _cosine) - (local.NorthMetres * _sine),
            -(local.EastMetres * _sine) - (local.NorthMetres * _cosine));
    }

    /// <summary>Column of a place given in the picture's plane.</summary>
    internal double Column(double right, double down) =>
        ((Projection == RangeProjection.Slant ? _view.Plane(down).RangeTo(right) : right) / PixelSpacingMetres) - _firstColumn;

    /// <summary>The place of a position in the picture's plane.</summary>
    internal (double Right, double Down) ToPlane(PixelPosition position)
    {
        double down = (_firstRow + position.Row) * PixelSpacingMetres;
        double right = (_firstColumn + position.Column) * PixelSpacingMetres;
        return (Projection == RangeProjection.Slant ? _view.Plane(down).AcrossAt(right) : right, down);
    }

    /// <summary>The place on the reference surface above or below a point of the picture's plane.</summary>
    internal GeoPoint ToGeographic(double right, double down)
    {
        double east = (right * _cosine) - (down * _sine);
        double north = -(right * _sine) - (down * _cosine);

        // The surface falls away from the plane by the distance squared over the Earth's diameter; what is left is small.
        double up = ReferenceHeightMetres - (((east * east) + (north * north)) / (2 * 6371000.0));
        GeoPosition place = _frame.ToGeographic(new LocalPoint(east, north, up));
        for (int i = 0; i < 4; i++)
        {
            up += ReferenceHeightMetres - place.HeightMetres;
            place = _frame.ToGeographic(new LocalPoint(east, north, up));
        }

        return place.Point;
    }
}
