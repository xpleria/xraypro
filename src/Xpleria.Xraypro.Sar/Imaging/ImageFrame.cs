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

    // A start is a whole number of ray distances except for the rounding of its calculation.
    private const double Rounding = 1e-6;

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

    /// <summary>
    /// Whether the last ray passes below the highest place of the scene where it would appear at the far edge. Such a
    /// top can then be missing there.
    /// </summary>
    public bool CutsTops { get; init; }

    /// <summary>Greatest distance between the two surfaces of a double reflection; 0 leaves them out.</summary>
    public double ReflectionMetres { get; init; }

    /// <summary>
    /// How many rows away from its own line a double reflection can land. It lands in the middle between its two
    /// surfaces. As many rows are traced before and after the image.
    /// </summary>
    public int BorderRows => (int)Math.Ceiling(ReflectionMetres / 2 / SpacingMetres);

    /// <summary>Lines of the whole image.</summary>
    public int Lines => Rows * Density;

    /// <summary>Distance of the lines.</summary>
    public double LineSpacingMetres => SpacingMetres / Density;

    /// <summary>
    /// First rays of a line. They point to whole multiples of their distance. The first and the last lie one to two
    /// distances outside the image with its margins: a ray meets the ground up to some millimetres beside its target, and
    /// one aimed at the edge itself would leave a part of the last pixel out.
    /// </summary>
    public int RaysPerLine => (int)(Math.Ceiling(
        ((StartAcrossMetres + WidthMetres + FarMarginMetres) / LineSpacingMetres) - Rounding) - FirstRay) + 2;

    // Number of the first ray, counted from the origin. Each ray is calculated from one whole number, so it is the same
    // to the last bit in every image of a series, wherever the image starts.
    private double FirstRay => Math.Floor(((StartAcrossMetres - NearMarginMetres) / LineSpacingMetres) + Rounding) - 1;

    /// <summary>
    /// First ray of every line and the one after its last, if the picture needs only a part of each line; null means
    /// all rays. A line may have none. The list starts with the lines of the rows before the image.
    /// </summary>
    public (int First, int End)[]? Sections { get; init; }

    /// <summary>First ray of a line and the one after its last.</summary>
    public (int First, int End) RaysOf(int line) => Sections is null ? (0, RaysPerLine) : Sections[line + (BorderRows * Density)];

    /// <summary>
    /// Greatest height that the first rays of each line can meet, see <see cref="LineTops"/>; null means that of the whole
    /// scene. The list starts with the lines of the rows before the image.
    /// </summary>
    public double[]? Tops { get; init; }

    /// <summary>Across of the place on the reference surface that a first ray points to.</summary>
    public double TargetAcross(int ray) => (FirstRay + ray) * LineSpacingMetres;

    /// <summary>Column coordinate of a place in a ground-range image; pixel j reaches from j to j + 1.</summary>
    public double Column(double across) => (across - StartAcrossMetres) / SpacingMetres;

    /// <summary>Column coordinate of what lies at a distance from the radar.</summary>
    public double Column(in LinePlane plane, double range) => StartRangeMetres is double start
        ? (range - start) / SpacingMetres
        : Column(plane.AcrossAt(range));

    /// <summary>
    /// Area of a column's pixel on the reference surface, for every echo in it. In slant range it is that of the pixel's
    /// middle.
    /// </summary>
    public double PixelArea(in LinePlane plane, int column) => SpacingMetres * SpacingMetres
        * (StartRangeMetres is double start ? plane.GroundPerRange(start + ((column + 0.5) * SpacingMetres)) : 1);

    /// <summary>The plane of a line. Like the rays, the lines of a series are the same to the last bit.</summary>
    public LinePlane Line(int line) =>
        Plane((Math.Round(StartAlongMetres / LineSpacingMetres, 6) + line + 0.5) * LineSpacingMetres);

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

    /// <summary>
    /// Where a height above sea level has this distance from the radar. The answer is the across of the place on the
    /// reference surface above or below it. Without such a place it is the point below the radar.
    /// </summary>
    public double AcrossAt(double range, double height)
    {
        if (double.IsInfinity(_earth))
        {
            return RadarAcross + Math.Sqrt(Math.Max(0, Square(range) - Square(RadarUp - height)));
        }

        return AcrossAtShell(range, Shell(height));
    }

    /// <summary>
    /// The farthest place that has this distance from the radar at any height up to the highest. On a flat scene that is
    /// at the radar's own height, on the curved Earth where the beam runs level; still higher places are nearer again.
    /// </summary>
    public double FarthestAt(double range, double highest)
    {
        if (double.IsInfinity(_earth))
        {
            return AcrossAt(range, Math.Min(highest, RadarUp));
        }

        double level = Math.Sqrt(Math.Max(0, Square(_toCentre) - Square(range)));
        return AcrossAtShell(range, Math.Min(Shell(highest), level));
    }

    /// <summary>
    /// Follows the beam from a place back towards the radar until it is at a greater height. A height that the beam does
    /// not reach gives the point below the radar.
    /// </summary>
    /// <param name="across">Across of the place on the reference surface.</param>
    /// <param name="height">Height of the place above sea level.</param>
    /// <param name="higher">The greater height.</param>
    public double AcrossBefore(double across, double height, double higher)
    {
        if (double.IsInfinity(_earth))
        {
            return higher >= RadarUp ? RadarAcross : across - ((across - RadarAcross) * (higher - height) / (RadarUp - height));
        }

        double shell = Shell(height);
        double top = Shell(higher);
        double turn = Math.Asin(across / _surface);
        if (top >= _toCentre)
        {
            return _surface * Math.Sin(_radarTurn);
        }

        // Seen from the Earth's centre, a straight line at radius r is turned by acos(nearest / r) from its nearest point.
        double half = Math.Sin((turn - _radarTurn) / 2);
        double length = Math.Sqrt(Square(_toCentre - shell) + (4 * _toCentre * shell * half * half));
        double nearest = _toCentre * shell * Math.Sin(turn - _radarTurn) / length;
        double back = Math.Acos(Math.Min(1, nearest / top)) - Math.Acos(Math.Min(1, nearest / shell));
        return _surface * Math.Sin(Math.Max(_radarTurn, turn - back));
    }

    /// <summary>
    /// Where a ray meets the reference surface that passes a place at a distance and a height; null if it does not.
    /// </summary>
    /// <param name="range">Distance of the place from the radar.</param>
    /// <param name="up">Height of the place in the scene's frame.</param>
    public double? AimAt(double range, double up)
    {
        double down = RadarUp - up;
        if (down <= 0)
        {
            return null;
        }

        double away = Math.Sqrt(Math.Max(0, Square(range) - Square(down)));
        if (double.IsInfinity(_earth))
        {
            return RadarAcross + (away * (RadarUp - _reference) / down);
        }

        // The first point of the ray on the circle around (0, -earth).
        double length = Math.Sqrt(Square(away) + Square(down));
        double middle = ((down * (RadarUp + _earth)) - (away * RadarAcross)) / length;
        double rest = Square(middle) - ((_toCentre - _surface) * (_toCentre + _surface));
        return rest < 0 ? null : RadarAcross + (away / length * (middle - Math.Sqrt(rest)));
    }

    /// <summary>A share of the way from the point below the radar to the horizon.</summary>
    public double HorizonAcross(double share) => double.IsInfinity(_earth)
        ? double.PositiveInfinity
        : _surface * Math.Sin(_radarTurn + (share * Math.Acos(Math.Min(1, _surface / _toCentre))));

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

    private double AcrossAtShell(double range, double shell)
    {
        double sine = Math.Sqrt(Math.Max(0, (Square(range) - Square(_toCentre - shell)) / (4 * _toCentre * shell)));
        return _surface * Math.Sin(_radarTurn + (2 * Math.Asin(Math.Min(1, sine))));
    }

    // Radius of the circle in which this plane cuts a height above sea level.
    private double Shell(double height) => Math.Sqrt(Square(_earth + height) - Square(Along));

    private static double Square(double value) => value * value;
}
