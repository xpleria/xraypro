namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Where the image lies and from where it is seen. Coordinates are those of the scene's frame turned to the view:
/// "across" counts away from the radar, "along" 90 degrees clockwise from it, both in metres from the frame's origin.
/// Each image line is made in the vertical plane of one "along" value.
/// </summary>
internal sealed record ImageFrame
{
    /// <summary>First lines per row and first rays per pixel on level ground.</summary>
    public const int Density = 2;

    private readonly double? _width;

    /// <summary>Direction of view from north, clockwise.</summary>
    public required double LookDirectionDegrees { get; init; }

    /// <summary>The path of the radar: across, negative because it lies in front of the image.</summary>
    public required double RadarAcrossMetres { get; init; }

    /// <summary>Height of the path above sea level, the same at every line.</summary>
    public required double RadarHeightMetres { get; init; }

    /// <summary>Height of the reference surface above sea level.</summary>
    public required double ReferenceHeightMetres { get; init; }

    /// <summary>Radius of the Earth below the origin; infinite for a flat scene built by hand.</summary>
    public double EarthRadiusMetres { get; init; } = double.PositiveInfinity;

    /// <summary>Across of the image's near edge.</summary>
    public required double StartAcrossMetres { get; init; }

    /// <summary>Along of the image's upper edge.</summary>
    public required double StartAlongMetres { get; init; }

    /// <summary>Pixels from near to far.</summary>
    public required int Columns { get; init; }

    /// <summary>Pixels along the path.</summary>
    public required int Rows { get; init; }

    /// <summary>Side of a pixel: on the ground, in slant range its length along the beam.</summary>
    public required double SpacingMetres { get; init; }

    /// <summary>Slant range of the near edge if the columns count distance from the radar, else null.</summary>
    public double? StartRangeMetres { get; init; }

    /// <summary>Extent of the image across on the reference surface.</summary>
    public double WidthMetres
    {
        get => _width ?? Columns * SpacingMetres;
        init => _width = value;
    }

    /// <summary>How far in front of the image rays are aimed at the reference surface, to find lower ground.</summary>
    public double NearMarginMetres { get; init; }

    /// <summary>
    /// How far behind the image rays are aimed at the reference surface. A ray that meets a top aims beyond it, at the end
    /// of its shadow.
    /// </summary>
    public double FarMarginMetres { get; init; }

    /// <summary>Lines of the whole image.</summary>
    public int Lines => Rows * Density;

    /// <summary>Distance of the lines.</summary>
    public double LineSpacingMetres => SpacingMetres / Density;

    /// <summary>First rays of a line.</summary>
    public int RaysPerLine => (int)Math.Ceiling(
        (WidthMetres + NearMarginMetres + FarMarginMetres) / LineSpacingMetres) + 1;

    /// <summary>Across of the place on the reference surface that a first ray points to.</summary>
    public double TargetAcross(int ray) => StartAcrossMetres - NearMarginMetres + (ray * LineSpacingMetres);

    /// <summary>Column coordinate of a place in a ground-range image; pixel j reaches from j to j + 1.</summary>
    public double Column(double across) => (across - StartAcrossMetres) / SpacingMetres;

    /// <summary>Column coordinate of what lies at a distance from the radar.</summary>
    public double Column(in LinePlane plane, double range) => StartRangeMetres is double start
        ? (range - start) / SpacingMetres
        : Column(plane.AcrossAt(range));

    /// <summary>Area of a pixel on the reference surface.</summary>
    public double PixelArea(in LinePlane plane, double range) =>
        SpacingMetres * SpacingMetres * (StartRangeMetres is null ? 1 : plane.GroundPerRange(range));

    /// <summary>The plane of a line.</summary>
    public LinePlane Line(int line) => Plane(StartAlongMetres + ((line + 0.5) * LineSpacingMetres));

    /// <summary>The plane at a place along the path.</summary>
    public LinePlane Plane(double along) =>
        new(along, RadarAcrossMetres, RadarHeightMetres, ReferenceHeightMetres, EarthRadiusMetres);
}

/// <summary>The vertical plane of one image line, with the radar in it and the reference surface as a circle.</summary>
internal readonly struct LinePlane
{
    private readonly double _earth;
    private readonly double _reference;
    private readonly double _surface;
    private readonly double _toCentre;
    private readonly double _radarTurn;

    public LinePlane(double along, double radarAcross, double radarHeight, double referenceHeight, double earth)
    {
        Along = along;
        RadarAcross = radarAcross;
        _earth = earth;
        _reference = referenceHeight;
        if (double.IsInfinity(earth))
        {
            RadarUp = radarHeight;
            return;
        }

        // The Earth's centre is straight below the origin, so the plane cuts the surface in a circle around (0, -earth).
        RadarUp = Math.Sqrt(Square(earth + radarHeight) - Square(along) - Square(radarAcross)) - earth;
        _surface = Math.Sqrt(Square(earth + referenceHeight) - Square(along));
        _toCentre = Math.Sqrt(Square(radarAcross) + Square(RadarUp + earth));
        _radarTurn = Math.Asin(radarAcross / _toCentre);
    }

    /// <summary>Place of the plane along the path.</summary>
    public double Along { get; }

    /// <summary>Across of the radar.</summary>
    public double RadarAcross { get; }

    /// <summary>Height of the radar in the scene's frame.</summary>
    public double RadarUp { get; }

    /// <summary>Height of the reference surface in the scene's frame.</summary>
    public double SurfaceUp(double across) =>
        double.IsInfinity(_earth) ? _reference : Math.Sqrt(Square(_surface) - Square(across)) - _earth;

    /// <summary>Angle from straight down to a place on the reference surface, positive away from the radar.</summary>
    public double AngleTo(double across) => Math.Atan2(across - RadarAcross, RadarUp - SurfaceUp(across));

    /// <summary>
    /// Where the reference surface has this distance from the radar. A distance shorter than any on the surface gives
    /// the point below the radar, which lies before every permitted image.
    /// </summary>
    public double AcrossAt(double range)
    {
        if (double.IsInfinity(_earth))
        {
            return RadarAcross + Math.Sqrt(Math.Max(0, Square(range) - Square(RadarUp - _reference)));
        }

        double sine = Math.Sqrt(Math.Max(0, (Square(range) - Square(_toCentre - _surface)) / (4 * _toCentre * _surface)));
        return _surface * Math.Sin(_radarTurn + (2 * Math.Asin(Math.Min(1, sine))));
    }

    /// <summary>Distance from the radar to a place on the reference surface.</summary>
    public double RangeTo(double across) =>
        Math.Sqrt(Square(across - RadarAcross) + Square(RadarUp - SurfaceUp(across)));

    /// <summary>Angle at the radar between the beam to a place on the reference surface and the vertical.</summary>
    public double FromVerticalDegrees(double across) => (AngleTo(across) + _radarTurn) * 180 / Math.PI;

    /// <summary>Metres on the reference surface for each metre of slant range.</summary>
    public double GroundPerRange(double range)
    {
        if (double.IsInfinity(_earth))
        {
            return range / (AcrossAt(range) - RadarAcross);
        }

        double turn = Math.Asin(AcrossAt(range) / _surface) - _radarTurn;
        return range / (_toCentre * Math.Sin(turn));
    }

    private static double Square(double value) => value * value;
}
