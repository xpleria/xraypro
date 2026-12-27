using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>A rectangle on the ground in the radar's directions, in metres from the frame's origin.</summary>
/// <param name="Near">Across of its edge towards the radar.</param>
/// <param name="Far">Across of the edge away from it.</param>
/// <param name="From">Along where it starts.</param>
/// <param name="To">Along where it ends.</param>
internal readonly record struct GroundPart(double Near, double Far, double From, double To);

/// <summary>
/// Lays the pixels of an image on a resolved area. The pixels lie at whole multiples of their size from the anchor
/// (in slant range from the radar), so all images of a series share one grid. The image is the smallest part of that
/// grid that covers the area.
/// </summary>
internal sealed class ImagePlacement
{
    /// <summary>Smallest angle between the beam and the vertical (start value).</summary>
    public const double SteepestDegrees = 10;

    /// <summary>Greatest angle between the beam and the vertical (start value).</summary>
    public const double FlattestDegrees = 85;

    // Metres on the ground and metres in the anchor's plane differ by 4 cm at 14 km. An area that is whole pixels wide
    // must not get another one from that.
    private const double Tolerance = 0.1;

    private const int MostPixelsOfASide = 1_000_000;

    // Rays are aimed with float numbers, which are 1 mm apart at 14 km.
    private const double SmallestPixel = 0.01;

    // Pixels around a turned picture. The four neighbours of a pixel's centre end at most 1.62 pixels outside it.
    private const int TurnedBorder = 2;

    private readonly ImageFrame _view;
    private readonly double _left;
    private readonly double _right;
    private readonly double _top;
    private readonly double _bottom;

    private ImagePlacement(
        ImageGrid grid, ImageFrame view, (double Left, double Right, double Top, double Bottom) covered, double centreShift)
    {
        Grid = grid;
        _view = view;
        (_left, _right, _top, _bottom) = covered;
        CentreShiftMetres = centreShift;
    }

    /// <summary>The pixels.</summary>
    public ImageGrid Grid { get; }

    /// <summary>
    /// Distance on the ground between the centre of the area and that of the picture; in slant range only its part
    /// along the path.
    /// </summary>
    public double CentreShiftMetres { get; }

    /// <summary>Places the image of an area.</summary>
    /// <exception cref="InvalidRequestException">The area cannot be seen well, or the projection does not fit.</exception>
    /// <exception cref="RequestTooLargeException">A side has too many pixels.</exception>
    public static ImagePlacement Create(SarArea area, double spacing, RangeProjection projection)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (!(spacing >= SmallestPixel && double.IsFinite(spacing)))
        {
            throw new InvalidRequestException("PixelSpacingMetres", "a finite number of 0.01 or more is expected.");
        }

        if (projection is not (RangeProjection.Ground or RangeProjection.Slant))
        {
            throw new InvalidRequestException("Projection", "ground or slant range is expected.");
        }

        bool slant = projection == RangeProjection.Slant;
        if (slant && area.RequestedOrientationDegrees is not null)
        {
            throw new InvalidRequestException(
                nameof(area.OrientationDegrees), "no orientation is expected in slant range; it exists in the radar's own grid only.");
        }

        SarGeometry geometry = area.Series.Geometry;
        var frame = new LocalFrame(new GeoPosition(
            geometry.Anchor.LatitudeDegrees, geometry.Anchor.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        ImageFrame view = View(area, frame, spacing);

        // A grid of one cell of 1 m at the anchor turns the corners into the picture's plane.
        var plain = new ImageGrid(frame, view, RangeProjection.Ground, area.OrientationDegrees, 1, 0, 0, 1, 1);
        (double Right, double Down)[] corners = [.. area.Corners.Corners.Select(plain.ToPlane)];
        double left = corners.Min(corner => corner.Right);
        double right = corners.Max(corner => corner.Right);
        (double firstRow, int rows) = Whole(corners.Min(c => c.Down), corners.Max(c => c.Down), spacing, "Rows");
        (double top, double bottom) = (firstRow * spacing, (firstRow + rows) * spacing);
        double firstColumn;
        int columns;
        if (slant)
        {
            LinePlane[] planes = [.. Lines(top, bottom).Select(view.Plane)];
            (firstColumn, columns) = Whole(
                planes.Min(plane => plane.RangeTo(left)), planes.Max(plane => plane.RangeTo(right)), spacing, "Columns");
            (left, right) = Across(view, top, bottom, firstColumn * spacing, (firstColumn + columns) * spacing);
        }
        else
        {
            (firstColumn, columns) = Whole(left, right, spacing, "Columns");
            (left, right) = (firstColumn * spacing, (firstColumn + columns) * spacing);
        }

        var grid = new ImageGrid(
            frame, view, projection, area.OrientationDegrees, spacing, firstRow, firstColumn, rows, columns);
        (double centreRight, double centreDown) = grid.ToPlane(area.Centre);
        double shiftDown = ((top + bottom) / 2) - centreDown;
        double shiftRight = slant ? 0 : ((left + right) / 2) - centreRight;
        var placement = new ImagePlacement(
            grid, view, (left, right, top, bottom), Math.Sqrt((shiftDown * shiftDown) + (shiftRight * shiftRight)));
        placement.CheckAngles();
        return placement;
    }

    /// <summary>
    /// The same picture with more pixels on every side, for a filter that reads beyond the edge. The angles are checked
    /// less strictly there, because nobody sees these pixels.
    /// </summary>
    /// <exception cref="InvalidRequestException">The border reaches the point below the radar or the horizon.</exception>
    public ImagePlacement Widened(int pixels)
    {
        if (pixels == 0)
        {
            return this;
        }

        double spacing = Grid.PixelSpacingMetres;
        (double firstRow, double firstColumn) = (Grid.FirstRow - pixels, Grid.FirstColumn - pixels);
        (int rows, int columns) = (Grid.Rows + (2 * pixels), Grid.Columns + (2 * pixels));
        (double top, double bottom) = (firstRow * spacing, (firstRow + rows) * spacing);
        (double left, double right) = (firstColumn * spacing, (firstColumn + columns) * spacing);
        if (Grid.Projection == RangeProjection.Slant)
        {
            (left, right) = Across(_view, top, bottom, left, right);
        }

        var wide = new ImagePlacement(
            Grid.With(firstRow, firstColumn, rows, columns), _view, (left, right, top, bottom), CentreShiftMetres);
        (double near, double far, double from, double to) = wide.Seen(wide.BorderMetres);
        foreach (LinePlane plane in Lines(from, to).Select(_view.Plane))
        {
            if (!(plane.FromVerticalDegrees(near) >= SteepestDegrees / 2 && far <= plane.HorizonAcross(0.95)))
            {
                throw new InvalidRequestException(nameof(SarRequest.ResolutionMetres), string.Create(
                    CultureInfo.InvariantCulture,
                    $"the filter needs {pixels * spacing:0.###} m around the image, which reaches the point below the radar or the horizon; a finer resolution is expected."));
            }
        }

        return wide;
    }

    /// <summary>What the result says about its place.</summary>
    /// <param name="area">The area this was created from.</param>
    public SarPlacement Describe(SarArea area)
    {
        // In slant range the point asked for stays where it is across; only whole rows move it.
        (double right, _) = Grid.ToPlane(area.Centre);
        right = Grid.Projection == RangeProjection.Slant ? right : (_left + _right) / 2;
        double down = (_top + _bottom) / 2;
        (double sine, double cosine) = Trigonometry.SinCos((_view.LookDirectionDegrees - Grid.OrientationDegrees) * Math.PI / 180);
        double across = (right * sine) - (down * cosine);
        double along = (right * cosine) + (down * sine);
        return new SarPlacement
        {
            Corners = Grid.Corners,
            Centre = Grid.ToGeographic(right, down),
            OrientationDegrees = Grid.OrientationDegrees,
            LookDirectionDegrees = Grid.LookDirectionDegrees,
            SlantRangeMetres = _view.Plane(along).RangeTo(across),
            RequestedSlantRangeMetres = area.RequestedSlantRangeMetres,
            DirectionDifferenceDegrees = area.DirectionDifferenceDegrees,
            CentreShiftMetres = CentreShiftMetres,
            Series = area.Series,
        };
    }

    /// <summary>The area the picture covers on the ground, made wider by a border on every side.</summary>
    public GeoQuad Outline(double border) => new(
        Grid.ToGeographic(_left - border, _top - border), Grid.ToGeographic(_right + border, _top - border),
        Grid.ToGeographic(_right + border, _bottom + border), Grid.ToGeographic(_left - border, _bottom + border));

    /// <summary>True if the picture does not lie in the radar's own grid.</summary>
    public bool IsTurned =>
        Math.Abs(Math.IEEERemainder(Grid.OrientationDegrees - _view.LookDirectionDegrees + 90, 360)) > 1e-9;

    /// <summary>How far beyond the picture the radar's grid is needed.</summary>
    public double BorderMetres => IsTurned ? TurnedBorder * Grid.PixelSpacingMetres : 0;

    /// <summary>What must be loaded so that everything that affects the picture is there.</summary>
    /// <param name="lowest">Lowest ground in and around the area, above mean sea level.</param>
    /// <param name="highest">Highest top in and around it.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="border">Border that finished pixels need.</param>
    public GeoBounds Loaded(double lowest, double highest, double reflection, double border) =>
        Bounds(Needed(lowest, highest, reflection, border));

    /// <summary>
    /// Where a moving vehicle can be whose echo appears in the picture. The echo is displaced along the path. In the middle
    /// of the exposure it appears nearer to the radar than its vehicle, or as far away; before and after that it can also
    /// appear farther away. It holds what must be loaded.
    /// </summary>
    /// <param name="lowest">Lowest ground, as for <see cref="Loaded"/>.</param>
    /// <param name="highest">Highest top.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="border">Border that finished pixels need.</param>
    /// <param name="speed">Greatest speed of a vehicle over ground.</param>
    /// <param name="climb">Greatest speed of a vehicle up or down.</param>
    /// <param name="pathSpeed">Speed of the radar along its path.</param>
    /// <param name="seconds">Duration of the exposure.</param>
    /// <param name="mostDisplacement">Greatest displacement that is drawn, as a share of the distance from the path.</param>
    /// <param name="room">Room for the size of a vehicle: a part of it can be in the picture when its middle is not.</param>
    public GeoBounds Search(
        double lowest, double highest, double reflection, double border, double speed, double climb, double pathSpeed,
        double seconds, double mostDisplacement, double room)
    {
        GroundPart loaded = Needed(lowest, highest, reflection, border);
        double far = loaded.Far - _view.RadarAcrossMetres;
        double near = Math.Max(0, loaded.Near - _view.RadarAcrossMetres);
        double height = _view.RadarHeightMetres - lowest;
        double share = speed / pathSpeed;

        // What the climb adds to the displacement, seen from the greatest height above the ground.
        double steep = height * climb / pathSpeed;

        // How far the radar can be from a vehicle along the path, at the ends of the exposure.
        double late = (pathSpeed + speed) * seconds / 2;

        // Two bounds, one from the speed and one from the greatest displacement. The smaller one counts.
        double reach = Behind(mostDisplacement, height, 0);
        if (share < 1)
        {
            reach = Math.Min(reach, Behind(share, late, steep));
        }

        // An echo appears farther away the more its displacement makes up for the radar's own way along the path.
        double left = Math.Max(0, late - Displacement(near));
        double before = Math.Sqrt(Math.Max(0, (near * near) - (late * late) + (left * left)));
        double beside = (2 * speed * seconds) + Displacement(reach) + room;
        return Bounds(new GroundPart(
            Math.Min(loaded.Near, _view.RadarAcrossMetres + Math.Max(0, before - room)), _view.RadarAcrossMetres + reach + room,
            loaded.From - beside, loaded.To + beside));

        // Greatest displacement of the echo of a vehicle this far from the path on the ground.
        double Displacement(double across) => Math.Min(
            (share * Math.Sqrt((across * across) + (late * late))) + steep,
            mostDisplacement * Math.Sqrt((across * across) + (height * height)));

        // Farthest place y on the ground whose echo can reach the far edge, if the displacement is at most
        // d = part * sqrt(y^2 + beside^2) + more: the greatest solution of y^2 - d^2 - 2 * late * d = far^2.
        double Behind(double part, double beside, double more)
        {
            double rest = 1 - (part * part);
            double slope = (late + more) * part;
            double root = (slope + Math.Sqrt((slope * slope) + (rest * ((far * far) + (beside * beside) + (more * ((2 * late) + more)))))) / rest;
            return Math.Sqrt((root * root) - (beside * beside));
        }
    }

    /// <summary>A place on the ground with everything in front of it that can hide it from the radar.</summary>
    /// <param name="place">The place.</param>
    /// <param name="lowest">Lowest ground there, above mean sea level.</param>
    /// <param name="highest">Highest top between it and the radar.</param>
    public GroundPart WithFront(in GroundPart place, double lowest, double highest)
    {
        LinePlane plane = _view.Plane((place.From + place.To) / 2);

        // Nothing beyond the point below the radar hides anything, but the place itself can reach beyond it.
        return place with
        {
            Near = highest > lowest ? Math.Min(place.Near, plane.AcrossBefore(place.Near, lowest, highest)) : place.Near,
        };
    }

    /// <summary>The corners of a part of the ground.</summary>
    public GeoQuad Corners(in GroundPart part) => new(
        At(part.Near, part.From), At(part.Far, part.From), At(part.Far, part.To), At(part.Near, part.To));

    /// <summary>The bounds of a part of the ground.</summary>
    public GeoBounds Bounds(GroundPart part)
    {
        (double first, double last, double start, double end) = (part.Near, part.Far, part.From, part.To);
        var points = new List<GeoPoint>();
        for (int i = 0; i <= 4; i++)
        {
            for (int k = 0; k <= 4; k++)
            {
                points.Add(At(first + (i / 4.0 * (last - first)), start + (k / 4.0 * (end - start))));
            }
        }

        // A parallel of latitude is not a straight line: an edge of 100 km can reach 15 m beyond the points above.
        double middle = points[0].LongitudeDegrees;
        foreach (Func<double, GeoPoint> side in new Func<double, GeoPoint>[]
        {
            share => At(first + (share * (last - first)), start), share => At(first + (share * (last - first)), end),
            share => At(first, start + (share * (end - start))), share => At(last, start + (share * (end - start))),
        })
        {
            points.Add(Greatest(side, point => point.LatitudeDegrees));
            points.Add(Greatest(side, point => -point.LatitudeDegrees));
            points.Add(Greatest(side, point => Math.IEEERemainder(point.LongitudeDegrees - middle, 360)));
            points.Add(Greatest(side, point => -Math.IEEERemainder(point.LongitudeDegrees - middle, 360)));
        }

        return GeoBounds.From(points);

        // Halves in on the greatest value along a side, which has at most one between its ends.
        static GeoPoint Greatest(Func<double, GeoPoint> side, Func<GeoPoint, double> value)
        {
            (double low, double high) = (0, 1);
            for (int i = 0; i < 30; i++)
            {
                double third = (high - low) / 3;
                (low, high) = value(side(low + third)) < value(side(high - third)) ? (low + third, high) : (low, high - third);
            }

            return side((low + high) / 2);
        }
    }

    /// <summary>
    /// The image in the radar's own grid, with rays for the lowest and the highest place of a scene. For a turned
    /// picture it is the part of the radar's grid around it, and each line has only the rays that the picture needs.
    /// </summary>
    /// <param name="lowest">Lowest height in the scene's frame.</param>
    /// <param name="highest">Greatest height in the scene's frame.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="tops">
    /// Gives the greatest height of each line, as in <see cref="ImageFrame.Tops"/>. Then no line has more rays behind the
    /// image than its own height needs. Null means the greatest height of the scene for all.
    /// </param>
    /// <param name="ct">Cancels the work.</param>
    public ImageFrame ToFrame(
        double lowest, double highest, double reflection = 0, Func<ImageFrame, double[]>? tops = null, CancellationToken ct = default)
    {
        if (IsTurned)
        {
            return Around(lowest, highest, reflection, tops, ct);
        }

        ImageFrame frame = _view with
        {
            StartAcrossMetres = _left,
            WidthMetres = _right - _left,
            StartRangeMetres = Grid.Projection == RangeProjection.Slant ? Range(0) : null,
            StartAlongMetres = _top,
            Columns = Grid.Columns,
            Rows = Grid.Rows,
            ReflectionMetres = reflection,
        };
        frame = SceneMargins.Aim(frame, lowest, highest, ct);
        if (tops is null)
        {
            return frame;
        }

        double[] heights = tops(frame);
        int border = frame.BorderRows * ImageFrame.Density;
        var sections = new (int First, int End)[heights.Length];
        for (int i = 0; i < sections.Length; i++)
        {
            sections[i] = (0, SceneMargins.Section(frame, i - border, _left, _right, lowest, heights[i]).End);
        }

        return frame with { Sections = sections, Tops = heights };

        double Range(double column) => _view.Plane(_top).RangeTo(Grid.ToPlane(new PixelPosition(0, column)).Right);
    }

    /// <summary>Marks the pixels of a row whose centre lies outside a polygon.</summary>
    public void MarkOutside(GeoQuad polygon, int row, Span<byte> mask, byte value)
    {
        double down = Grid.ToPlane(new PixelPosition(row + 0.5, 0)).Down;
        (double Right, double Down)[] corners = [.. polygon.Corners.Select(Grid.ToPlane)];
        var crossings = new List<double>(4);
        for (int i = 0; i < corners.Length; i++)
        {
            (double Right, double Down) a = corners[i];
            (double Right, double Down) b = corners[(i + 1) % corners.Length];
            if (a.Down > down != b.Down > down)
            {
                double right = a.Right + ((b.Right - a.Right) * (down - a.Down) / (b.Down - a.Down));
                crossings.Add(Grid.Column(right, down));
            }
        }

        crossings.Sort();
        int next = 0;
        for (int i = 0; i <= crossings.Count; i += 2)
        {
            // From the end of one part inside to the start of the next.
            int start = i < crossings.Count ? First(crossings[i], mask.Length) : mask.Length;
            mask[next..Math.Max(next, start)].Fill(value);
            next = i < crossings.Count ? Math.Max(start, First(crossings[i + 1], mask.Length)) : next;
        }

        // The first pixel whose centre is not before a column coordinate.
        static int First(double column, int count) => (int)Math.Clamp(Math.Ceiling(column - 0.5), 0, count);
    }

    // The part of the radar's grid around a turned picture. Its pixels too are whole multiples from the anchor.
    private ImageFrame Around(
        double lowest, double highest, double reflection, Func<ImageFrame, double[]>? tops, CancellationToken ct)
    {
        double spacing = Grid.PixelSpacingMetres;
        (double near, double far, double from, double to) = Seen(BorderMetres);
        (double firstRow, double firstColumn) = (Math.Floor(from / spacing), Math.Floor(near / spacing));
        ImageFrame frame = SceneMargins.Aim(
            _view with
            {
                StartAcrossMetres = firstColumn * spacing,
                StartAlongMetres = firstRow * spacing,
                Columns = (int)(Math.Ceiling(far / spacing) - firstColumn),
                Rows = (int)(Math.Ceiling(to / spacing) - firstRow),
                ReflectionMetres = reflection,
            },
            lowest, highest, ct);

        double[]? heights = tops?.Invoke(frame);

        // A line also needs the rays whose reflections land in the lines around it.
        int border = frame.BorderRows * ImageFrame.Density;
        var starts = new double[frame.Lines];
        var ends = new double[frame.Lines];
        for (int line = 0; line < frame.Lines; line++)
        {
            if (line % 4096 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            (starts[line], ends[line]) = Covered(frame.Line(line).Along) ?? (double.PositiveInfinity, double.NegativeInfinity);
        }

        var least = new SlidingLeast(starts, 1);
        var greatest = new SlidingLeast(ends, -1);
        var sections = new (int First, int End)[frame.Lines + (2 * border)];
        for (int i = 0; i < sections.Length; i++)
        {
            if (i % 4096 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            int line = i - border;
            double start = least.Next(line - border, line + border);
            double end = -greatest.Next(line - border, line + border);
            sections[i] = start < end ? SceneMargins.Section(frame, line, start, end, lowest, heights?[i] ?? highest) : (0, 0);
        }

        return frame with { Sections = sections, Tops = heights };
    }

    // The least value, times a sign, in a window that only moves forward. It keeps the places that can still become the
    // least, in growing order of their values, so each place comes in and goes out once, however wide the window is.
    private sealed class SlidingLeast(double[] values, int sign)
    {
        private readonly int[] _places = new int[values.Length];
        private int _first;
        private int _end;
        private int _next;

        /// <summary>The least value from a place to another, both included; infinite if the window holds none.</summary>
        public double Next(int from, int to)
        {
            for (; _next <= to && _next < values.Length; _next++)
            {
                while (_end > _first && sign * values[_places[_end - 1]] >= sign * values[_next])
                {
                    _end--;
                }

                _places[_end++] = _next;
            }

            while (_first < _end && _places[_first] < from)
            {
                _first++;
            }

            return _first < _end ? sign * values[_places[_first]] : double.PositiveInfinity;
        }
    }

    // The part of a line that a turned picture covers with its border, null if it covers none.
    private (double Near, double Far)? Covered(double along)
    {
        double border = BorderMetres;
        (double sine, double cosine) = Trigonometry.SinCos((_view.LookDirectionDegrees - Grid.OrientationDegrees) * Math.PI / 180);
        (double near, double far) = (double.NegativeInfinity, double.PositiveInfinity);
        Cut(sine, along * cosine, _left - border, _right + border);
        Cut(-cosine, along * sine, _top - border, _bottom + border);
        return near < far ? (near, far) : null;

        // Keeps what lies between two parallel edges: low <= across * slope + offset <= high.
        void Cut(double slope, double offset, double low, double high)
        {
            if (slope == 0)
            {
                far = offset >= low && offset <= high ? far : double.NegativeInfinity;
                return;
            }

            (double a, double b) = ((low - offset) / slope, (high - offset) / slope);
            (near, far) = (Math.Max(near, Math.Min(a, b)), Math.Min(far, Math.Max(a, b)));
        }
    }

    // The extent of a series' path and surface, without an image yet.
    private static ImageFrame View(SarArea area, LocalFrame frame, double spacing)
    {
        SarGeometry geometry = area.Series.Geometry;
        LocalPoint radar = frame.ToLocal(geometry.Radar.Position);
        (double sine, double cosine) = Trigonometry.SinCos(area.LookDirectionDegrees * Math.PI / 180);
        return new ImageFrame
        {
            LookDirectionDegrees = area.LookDirectionDegrees,
            RadarAcrossMetres = (radar.EastMetres * sine) + (radar.NorthMetres * cosine),
            RadarHeightMetres = geometry.Radar.Position.HeightMetres,
            ReferenceHeightMetres = geometry.ReferenceHeightMetres,
            EarthRadiusMetres = Geodesy.RadiusOfCurvatureMetres(geometry.Anchor, area.LookDirectionDegrees),
            StartAcrossMetres = 0,
            StartAlongMetres = 0,
            Columns = 1,
            Rows = 1,
            SpacingMetres = spacing,
        };
    }

    private static (double First, int Count) Whole(double from, double to, double spacing, string side)
    {
        double first = Math.Floor((from / spacing) + Tolerance);
        double count = Math.Max(1, Math.Ceiling((to / spacing) - Tolerance) - first);
        if (count <= MostPixelsOfASide)
        {
            return (first, (int)count);
        }

        // Two pixels fewer, because both ends are rounded outwards.
        double fitting = (to - from) / (MostPixelsOfASide - 2);
        throw new RequestTooLargeException(string.Create(
            CultureInfo.InvariantCulture,
            $"{side}: {count:0} pixels; at most {MostPixelsOfASide} are possible, with pixels of {fitting:0.######} m or more."))
        {
            FittingPixelSpacingMetres = fitting,
        };
    }

    // The part of the ground between two distances from the radar. On a curved Earth the same place across has a slightly
    // different distance on every line.
    private static (double Left, double Right) Across(ImageFrame view, double top, double bottom, double near, double far)
    {
        LinePlane[] planes = [.. Lines(top, bottom).Select(view.Plane)];
        return (planes.Min(plane => plane.AcrossAt(near)), planes.Max(plane => plane.AcrossAt(far)));
    }

    // Both edges and, where it lies between them, the line through the anchor: there the surface is highest.
    private static double[] Lines(double top, double bottom) => top < 0 && bottom > 0 ? [top, 0, bottom] : [top, bottom];

    // The picture with its border in the radar's coordinates: across from near to far, along from first to last.
    private (double Near, double Far, double From, double To) Seen(double border)
    {
        (double sine, double cosine) = Trigonometry.SinCos((_view.LookDirectionDegrees - Grid.OrientationDegrees) * Math.PI / 180);
        (double Across, double Along)[] corners =
            [.. from right in new[] { _left - border, _right + border }
                from down in new[] { _top - border, _bottom + border }
                select ((right * sine) - (down * cosine), (right * cosine) + (down * sine))];
        return (corners.Min(c => c.Across), corners.Max(c => c.Across), corners.Min(c => c.Along), corners.Max(c => c.Along));
    }

    // The ground that affects the picture. The second surface of a double reflection can lie in front of the first, and
    // what hides it still further.
    private GroundPart Needed(double lowest, double highest, double reflection, double border)
    {
        (double nearEdge, double farEdge, double from, double to) = Seen(border);
        (double near, double far) = (0, 0);
        foreach (double edge in new[] { from, to })
        {
            (double before, double behind) = SceneMargins.Around(
                _view.Plane(edge), nearEdge, farEdge, _view.ReferenceHeightMetres, lowest, highest);
            (near, far) = (Math.Max(near, before), Math.Max(far, behind));
        }

        return new GroundPart(nearEdge - near - reflection, farEdge + far, from - reflection, to + reflection);
    }

    private GeoPoint At(double across, double along)
    {
        (double sine, double cosine) = Trigonometry.SinCos((_view.LookDirectionDegrees - Grid.OrientationDegrees) * Math.PI / 180);
        return Grid.ToGeographic((across * sine) + (along * cosine), -(across * cosine) + (along * sine));
    }

    private void CheckAngles()
    {
        (double near, double far, double from, double to) = Seen(0);
        LinePlane[] planes = [.. Lines(from, to).Select(_view.Plane)];
        double steepest = planes.Min(plane => plane.FromVerticalDegrees(near));
        double flattest = planes.Max(plane => plane.FromVerticalDegrees(far));
        if (steepest < SteepestDegrees)
        {
            throw Refused(steepest, "near", $"at least {SteepestDegrees}", Math.Ceiling(Distance(SteepestDegrees)), "or more");
        }

        if (!(flattest <= FlattestDegrees))
        {
            throw Refused(flattest, "far", $"at most {FlattestDegrees}", Math.Floor(Distance(FlattestDegrees)), "or less");
        }

        static InvalidRequestException Refused(double angle, string edge, string limit, double distance, string side) =>
            new("Area", string.Create(
                CultureInfo.InvariantCulture,
                $"the beam is {angle:0.0} degrees from the vertical at the {edge} edge; {limit} are expected, that is {distance:0} m {side} from the point below the radar."));
    }

    // Distance on the ground at which the beam has an angle from the vertical.
    private double Distance(double degrees)
    {
        double angle = degrees * Math.PI / 180;
        double surface = _view.EarthRadiusMetres + _view.ReferenceHeightMetres;
        double sine = Math.Sin(angle) * (_view.EarthRadiusMetres + _view.RadarHeightMetres) / surface;
        return surface * (Math.Asin(Math.Min(1, sine)) - angle);
    }
}
