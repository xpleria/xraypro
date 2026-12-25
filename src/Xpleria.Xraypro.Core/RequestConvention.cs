using System.Globalization;
using Xpleria.Xraypro.Shared;

namespace Xpleria.Xraypro.Core;

/// <summary>
/// The one place that interprets the inputs of a request. The products take a resolved
/// <see cref="Scan"/> or <see cref="SarArea"/> and never see the inputs.
/// </summary>
public sealed class RequestConvention
{
    private RequestConvention()
    {
    }

    /// <summary>The library's convention.</summary>
    public static RequestConvention Default { get; } = new();

    /// <summary>Resolves the inputs of a scan.</summary>
    /// <exception cref="InvalidRequestException">An input is missing or impossible.</exception>
    public Resolved<Scan> ToScan(ScanInputs inputs, ScanDefaults defaults, PlatformState radar)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(radar);
        radar.Check(nameof(radar));
        var notices = new List<Notice>();

        double direction = Require.Given(inputs.CentreDirectionDegrees, nameof(inputs.CentreDirectionDegrees));
        Require.Finite(direction, nameof(inputs.CentreDirectionDegrees));
        double azimuth = Azimuth(direction, inputs.DirectionReference, radar);

        double angle = Require.Given(inputs.SectorAngleDegrees, nameof(inputs.SectorAngleDegrees));
        Scan.CheckOpening(angle, nameof(inputs.SectorAngleDegrees));
        double beam = Require.Given(inputs.SectorBeamWidthDegrees, nameof(inputs.SectorBeamWidthDegrees));
        Scan.CheckOpening(beam, nameof(inputs.SectorBeamWidthDegrees));
        if (beam > angle)
        {
            notices.Add(new Notice("beam.wider-than-sector", "The sector is narrower than the beam, so there is one spoke only."));
        }

        double elevation = inputs.CentreElevationDegrees ?? defaults.CentreElevationDegrees;
        double opening = inputs.ElevationOpeningDegrees ?? defaults.ElevationOpeningDegrees ?? Math.Min(beam, 180);
        if (inputs.CentreElevationDegrees is null || inputs.ElevationOpeningDegrees is null)
        {
            notices.Add(new Notice("input.defaulted", string.Create(
                CultureInfo.InvariantCulture, $"Elevation angles that were not given were filled in: centre {elevation:0.###}, opening {opening:0.###} degrees.")));
        }

        Scan.CheckElevation(elevation, opening,
            nameof(inputs.CentreElevationDegrees), nameof(inputs.ElevationOpeningDegrees));

        double minimum = inputs.MinimumRangeMetres ?? 0;
        if (!(minimum >= 0 && double.IsFinite(minimum)))
        {
            throw new InvalidRequestException(nameof(inputs.MinimumRangeMetres), "a range of 0 or more is expected.");
        }

        double maximum = MaximumRange(inputs.MaximumRangeMetres, radar, notices);
        if (minimum >= maximum)
        {
            throw new InvalidRequestException(nameof(inputs.MinimumRangeMetres), "a range below the farthest is expected.");
        }

        var sector = new Sector(azimuth, angle, elevation, opening, minimum, maximum);
        return new Resolved<Scan>(Scan.Create(sector, beam), notices);
    }

    /// <summary>Places the area of a radar image on a given ground height.</summary>
    /// <param name="inputs">The request's inputs.</param>
    /// <param name="radar">The radar.</param>
    /// <param name="groundHeightMetres">Height of the reference surface above mean sea level.</param>
    /// <exception cref="InvalidRequestException">An input is missing or the geometry is impossible.</exception>
    public Resolved<SarArea> ToSarArea(SarInputs inputs, PlatformState radar, double groundHeightMetres)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(radar);
        radar.Check(nameof(radar));
        Require.Finite(groundHeightMetres, nameof(groundHeightMetres));
        CheckFinite(inputs);

        double? direction = inputs.CentreDirectionDegrees is double given
            ? Azimuth(given, inputs.DirectionReference, radar)
            : null;

        GeoPoint target;
        string placedBy;
        if (inputs.Polygon is not null)
        {
            (target, placedBy) = (inputs.Polygon.Centre, nameof(inputs.Polygon));
        }
        else if (inputs.CentrePoint is GeoPoint point)
        {
            point.Check(nameof(inputs.CentrePoint));
            (target, placedBy) = (point, nameof(inputs.CentrePoint));
        }
        else
        {
            double range = Require.Given(inputs.SlantRangeMetres, nameof(inputs.SlantRangeMetres));
            double along = direction
                ?? throw new InvalidRequestException(nameof(inputs.CentreDirectionDegrees), "a value is expected.");
            (target, placedBy) = (AtSlantRange(radar, groundHeightMetres, range, along), nameof(inputs.SlantRangeMetres));
        }

        CheckAbove(radar, groundHeightMetres);
        GeoQuad.CheckLatitude(target, placedBy);
        GroundPath toTarget = Geodesy.Between(radar.Below, target);
        if (toTarget.DistanceMetres <= 0)
        {
            throw new InvalidRequestException(placedBy, "an area beside the point below the aircraft is expected.");
        }

        // The anchor is the given point, or the polygon's own centre: known before the ground height.
        LocalFrame atAnchor = GeoQuad.Flat(target);
        LocalPoint nadir = Nadir(atAnchor, radar);
        double look = Angles.NormalizeAzimuth(Wgs84.ToDegrees(Math.Atan2(-nadir.EastMetres, -nadir.NorthMetres)));
        double orientation = Angles.NormalizeAzimuth(inputs.OrientationDegrees ?? look - 90);
        (GeoPoint centre, double width, double length, GeoQuad corners) =
            Rectangle(inputs, target, groundHeightMetres, orientation, placedBy);

        CheckNearEdge(atAnchor, nadir, corners, look, placedBy);
        CheckRegion(radar, corners, placedBy);
        CheckAnchor(corners, target, placedBy);

        bool bySlantRange = inputs.Polygon is null && inputs.CentrePoint is null;
        SarGeometry geometry = Path(radar, atAnchor, look, target, groundHeightMetres);
        var area = new SarArea
        {
            Corners = corners,
            Polygon = inputs.Polygon,
            Centre = centre,
            OrientationDegrees = orientation,
            RequestedOrientationDegrees = Requested(inputs.OrientationDegrees),
            LookDirectionDegrees = look,
            SlantRangeMetres = SlantRange(
                Abeam(atAnchor, radar, geometry.PathDirectionDegrees, centre).Radar, centre, groundHeightMetres),
            RequestedSlantRangeMetres = inputs.SlantRangeMetres,
            DirectionDifferenceDegrees = bySlantRange || direction is null
                ? null
                : Angles.Difference(direction.Value, toTarget.StartAzimuthDegrees),
            LengthMetres = length,
            WidthMetres = width,
            Series = new SarSeries
            {
                Geometry = geometry,
                Scene = new SceneSettings(),
            },
        };
        return new Resolved<SarArea>(area);
    }

    /// <summary>
    /// Places a further image of a series: radar, path and reference height come from the series,
    /// and the area is seen at a right angle to the path.
    /// </summary>
    /// <param name="inputs">A centre point or a polygon; a slant range or a direction is refused.</param>
    /// <param name="series">The series of an earlier area.</param>
    /// <exception cref="InvalidRequestException">An input or the series is missing or impossible.</exception>
    public Resolved<SarArea> ToSarArea(SarInputs inputs, SarSeries series)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(series);
        SarGeometry geometry = Checked(series);
        PlatformState radar = geometry.Radar;
        double ground = geometry.ReferenceHeightMetres;
        CheckFinite(inputs);

        const string Refused = "not used in a series; give a point or a polygon.";
        if (inputs.SlantRangeMetres is not null)
        {
            throw new InvalidRequestException(nameof(inputs.SlantRangeMetres), Refused);
        }

        if (inputs.CentreDirectionDegrees is not null)
        {
            throw new InvalidRequestException(nameof(inputs.CentreDirectionDegrees), Refused);
        }

        GeoPoint target;
        string placedBy;
        if (inputs.Polygon is not null)
        {
            (target, placedBy) = (inputs.Polygon.Centre, nameof(inputs.Polygon));
        }
        else
        {
            target = inputs.CentrePoint
                ?? throw new InvalidRequestException(nameof(inputs.CentrePoint), "a value is expected.");
            target.Check(nameof(inputs.CentrePoint));
            placedBy = nameof(inputs.CentrePoint);
        }

        GeoQuad.CheckLatitude(target, placedBy);
        CheckAbove(radar, ground);
        LocalFrame atAnchor = GeoQuad.Flat(geometry.Anchor);
        double path = geometry.PathDirectionDegrees;
        double look = Angles.NormalizeAzimuth(geometry.LooksRight ? path + 90 : path - 90);
        double orientation = Angles.NormalizeAzimuth(inputs.OrientationDegrees ?? look - 90);
        (GeoPoint centre, double width, double length, GeoQuad corners) =
            Rectangle(inputs, target, ground, AtPlace(atAnchor, target, orientation), placedBy);

        (LocalPoint station, PlatformState there) = Abeam(atAnchor, radar, path, centre);

        CheckNearEdge(atAnchor, station, corners, look, placedBy);
        CheckRegion(radar, corners, placedBy);
        CheckAnchor(corners, geometry.Anchor, placedBy);

        return new Resolved<SarArea>(new SarArea
        {
            Corners = corners,
            Polygon = inputs.Polygon,
            Centre = centre,
            OrientationDegrees = orientation,
            RequestedOrientationDegrees = Requested(inputs.OrientationDegrees),
            LookDirectionDegrees = look,
            SlantRangeMetres = SlantRange(there, centre, ground),
            LengthMetres = length,
            WidthMetres = width,
            Series = series,
        });
    }

    private static double? Requested(double? orientation) =>
        orientation is double degrees ? Angles.NormalizeAzimuth(degrees) : null;

    private static void CheckFinite(SarInputs inputs)
    {
        Require.Finite(inputs.OrientationDegrees, nameof(inputs.OrientationDegrees));
        Require.Finite(inputs.SlantRangeMetres, nameof(inputs.SlantRangeMetres));
        Require.Finite(inputs.SwathWidthMetres, nameof(inputs.SwathWidthMetres));
        Require.Finite(inputs.CentreDirectionDegrees, nameof(inputs.CentreDirectionDegrees));
        Require.Finite(inputs.AlongTrackLengthMetres, nameof(inputs.AlongTrackLengthMetres));
        if (inputs.Polygon is not null && inputs.CentrePoint is not null)
        {
            throw new InvalidRequestException(nameof(inputs.CentrePoint), "a point or a polygon is expected, not both.");
        }
    }

    // A series is stored by the application, so it is checked each time it is used.
    private static SarGeometry Checked(SarSeries series)
    {
        const string Field = "series";
        SarGeometry geometry = series.Geometry ?? throw new InvalidRequestException(Field, "a geometry is expected.");
        if (series.Scene is null || series.Scene.Profiles.IsDefault || series.Scene.DataVersions.IsDefault)
        {
            throw new InvalidRequestException(Field, "scene settings are expected.");
        }

        PlatformState radar = geometry.Radar ?? throw new InvalidRequestException(Field, "a radar is expected.");
        radar.Check(Field);
        geometry.Anchor.Check(Field);
        Require.Finite(geometry.PathDirectionDegrees, Field);
        Require.Finite(geometry.ReferenceHeightMetres, Field);
        Require.Finite(geometry.PathSpeedMetresPerSecond, Field);
        if (geometry.PathSpeedMetresPerSecond < 0)
        {
            throw new InvalidRequestException(Field, "a path speed of 0 or more is expected.");
        }

        return geometry;
    }

    // A float still resolves 1 mm that far from the anchor.
    private static void CheckAnchor(GeoQuad corners, GeoPoint anchor, string field)
    {
        double farthest = corners.Corners.Max(corner => Geodesy.Between(anchor, corner).DistanceMetres);
        if (farthest > 14_000)
        {
            throw new InvalidRequestException(field, "every corner within 14 km of the anchor is expected.");
        }
    }

    private static double Azimuth(double direction, DirectionReference? reference, PlatformState radar) => reference switch
    {
        DirectionReference.TrueNorth => Angles.NormalizeAzimuth(direction),
        DirectionReference.AircraftNose when radar.HeadingDegrees is double heading =>
            Angles.NormalizeAzimuth(Angles.NormalizeAzimuth(direction) + heading),
        DirectionReference.AircraftNose => throw new InvalidRequestException(
            nameof(DirectionReference), "the heading is not known; state the direction from true north."),
        _ => throw new InvalidRequestException(nameof(DirectionReference), "state true north or aircraft nose."),
    };

    private static double MaximumRange(double? requested, PlatformState radar, List<Notice> notices)
    {
        const string Field = nameof(ScanInputs.MaximumRangeMetres);
        double? maximum = requested is double value ? Require.Positive(value, Field) : null;
        if (radar.RegionRadiusMetres is not double radius)
        {
            return maximum ?? throw new InvalidRequestException(Field, "a value is expected; there is no region.");
        }

        double edge = RegionEdge.SlantRangeMetres(radius, radar.Position.HeightMetres);
        if (maximum is null)
        {
            return edge;
        }

        if (maximum > edge)
        {
            notices.Add(new Notice("range.clipped-to-region", string.Create(CultureInfo.InvariantCulture, $"The range ends at the edge of the aircraft's region, {edge:0} m away.")));
            return edge;
        }

        return maximum.Value;
    }

    private static double SlantRange(PlatformState radar, GeoPoint point, double heightMetres)
    {
        EarthCentred a = Wgs84.ToEarthCentred(
            radar.Position.LatitudeDegrees, radar.Position.LongitudeDegrees, radar.Position.HeightMetres);
        EarthCentred b = Wgs84.ToEarthCentred(point.LatitudeDegrees, point.LongitudeDegrees, heightMetres);
        return Math.Sqrt(Square(a.X - b.X) + Square(a.Y - b.Y) + Square(a.Z - b.Z));
    }

    private static double Square(double value) => value * value;

    // Design page "SAR image formation", "Ground range on the curved Earth".
    private static GeoPoint AtSlantRange(PlatformState radar, double ground, double range, double azimuth)
    {
        const string Field = nameof(SarInputs.SlantRangeMetres);
        double height = radar.Position.HeightMetres;
        if (!(range > Math.Abs(height - ground)) || height <= ground)
        {
            throw new InvalidRequestException(Field, "a range longer than the height of the radar above the ground is expected.");
        }

        double rho = Geodesy.RadiusOfCurvatureMetres(radar.Below, azimuth);

        double squared = (Square(range) - Square(height - ground)) / (4 * (rho + height) * (rho + ground));
        if (squared >= 1)
        {
            throw new InvalidRequestException(Field, "a range that reaches the ground is expected.");
        }

        double onEllipsoid = 2 * rho * Math.Asin(Math.Sqrt(squared));
        return Geodesy.From(radar.Below, azimuth, onEllipsoid).Point;
    }

    private static (GeoPoint Centre, double Width, double Length, GeoQuad Corners) Rectangle(
        SarInputs inputs, GeoPoint target, double ground, double orientation, string placedBy)
    {
        LocalFrame frame = GeoQuad.Flat(target, ground);
        (double sin, double cos) = Trigonometry.SinCos(Wgs84.ToRadians(orientation));
        double width;
        double length;
        double right = 0;
        double up = 0;
        string widthField = placedBy;
        string lengthField = placedBy;
        if (inputs.Polygon is null)
        {
            width = Require.Positive(
                Require.Given(inputs.SwathWidthMetres, nameof(inputs.SwathWidthMetres)), nameof(inputs.SwathWidthMetres));
            length = Require.Positive(inputs.AlongTrackLengthMetres ?? width, nameof(inputs.AlongTrackLengthMetres));
            widthField = nameof(inputs.SwathWidthMetres);
            lengthField = inputs.AlongTrackLengthMetres is null ? widthField : nameof(inputs.AlongTrackLengthMetres);

            // No longer side fits with every corner within 14 km of the anchor.
            const string TooLong = "a side of at most 28 km is expected.";
            if (width > 28_000)
            {
                throw new InvalidRequestException(widthField, TooLong);
            }

            if (length > 28_000)
            {
                throw new InvalidRequestException(lengthField, TooLong);
            }
        }
        else
        {
            double minRight = double.MaxValue, maxRight = double.MinValue;
            double minUp = double.MaxValue, maxUp = double.MinValue;
            foreach (GeoPoint corner in inputs.Polygon.Corners)
            {
                LocalPoint local = frame.ToLocal(new GeoPosition(
                    corner.LatitudeDegrees, corner.LongitudeDegrees, ground, VerticalReference.MeanSeaLevel));
                double r = (local.EastMetres * cos) - (local.NorthMetres * sin);
                double u = (local.EastMetres * sin) + (local.NorthMetres * cos);
                (minRight, maxRight) = (Math.Min(minRight, r), Math.Max(maxRight, r));
                (minUp, maxUp) = (Math.Min(minUp, u), Math.Max(maxUp, u));
            }

            (width, length) = (maxRight - minRight, maxUp - minUp);
            (right, up) = ((minRight + maxRight) / 2, (minUp + maxUp) / 2);
        }

        GeoPoint At(double r, double u)
        {
            GeoPosition position = frame.ToGeographic(new LocalPoint((r * cos) + (u * sin), (u * cos) - (r * sin), 0));
            return new GeoPoint(position.LatitudeDegrees, position.LongitudeDegrees);
        }

        GeoQuad corners;
        try
        {
            corners = new GeoQuad(
                At(right - (width / 2), up + (length / 2)),
                At(right + (width / 2), up + (length / 2)),
                At(right + (width / 2), up - (length / 2)),
                At(right - (width / 2), up - (length / 2)));
        }
        catch (InvalidRequestException refused)
        {
            // A side under a metre is the cause; otherwise the place of the area is.
            string field = Math.Min(width, length) >= 1 ? placedBy : width <= length ? widthField : lengthField;
            throw new InvalidRequestException(field, $"no area can be built from it: {refused.Message}");
        }

        return (At(right, up), width, length, corners);
    }

    // The radar of an image stands on the straight path, abeam of the picture's centre.
    private static (LocalPoint Station, PlatformState Radar) Abeam(
        LocalFrame atAnchor, PlatformState radar, double path, GeoPoint centre)
    {
        LocalPoint nadir = Nadir(atAnchor, radar);
        LocalPoint middle = atAnchor.ToLocal(new GeoPosition(
            centre.LatitudeDegrees, centre.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        (double sin, double cos) = Trigonometry.SinCos(Wgs84.ToRadians(path));
        double along = ((middle.EastMetres - nadir.EastMetres) * sin) + ((middle.NorthMetres - nadir.NorthMetres) * cos);
        var station = new LocalPoint(
            nadir.EastMetres + (along * sin), nadir.NorthMetres + (along * cos), nadir.UpMetres);
        GeoPosition abeam = atAnchor.ToGeographic(station);
        return (station, radar with
        {
            Position = new GeoPosition(
                abeam.LatitudeDegrees, abeam.LongitudeDegrees, radar.Position.HeightMetres, radar.Position.Reference),
        });
    }

    // The point below the radar, in the anchor's frame.
    private static LocalPoint Nadir(LocalFrame atAnchor, PlatformState radar) => atAnchor.ToLocal(new GeoPosition(
        radar.Position.LatitudeDegrees, radar.Position.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));

    // A direction counted at the anchor, counted at another place: north turns between them.
    private static double AtPlace(LocalFrame atAnchor, GeoPoint place, double azimuth)
    {
        (double sin, double cos) = Trigonometry.SinCos(Wgs84.ToRadians(azimuth));
        LocalVector there = atAnchor.ToGeographicDirection(place, new LocalVector(sin, cos, 0));
        return Angles.NormalizeAzimuth(Wgs84.ToDegrees(Math.Atan2(there.East, there.North)));
    }

    // The near edge must lie beyond the point below the aircraft, seen along the look direction.
    private static void CheckNearEdge(
        LocalFrame atAnchor, LocalPoint nadir, GeoQuad corners, double look, string field)
    {
        (double sin, double cos) = Trigonometry.SinCos(Wgs84.ToRadians(look));
        foreach (GeoPoint corner in corners.Corners)
        {
            LocalPoint local = atAnchor.ToLocal(new GeoPosition(
                corner.LatitudeDegrees, corner.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
            if (((local.EastMetres - nadir.EastMetres) * sin) + ((local.NorthMetres - nadir.NorthMetres) * cos) <= 0)
            {
                throw new InvalidRequestException(field, "a near edge beyond the point below the aircraft is expected.");
            }
        }
    }

    private static void CheckAbove(PlatformState radar, double ground)
    {
        if (!(radar.Position.HeightMetres > ground))
        {
            throw new InvalidRequestException(nameof(radar), "a radar above the ground is expected.");
        }
    }

    private static void CheckRegion(PlatformState radar, GeoQuad corners, string field)
    {
        if (radar.RegionRadiusMetres is double radius)
        {
            double farthest = corners.Corners.Max(radar.GroundDistanceMetres);
            if (farthest > radius)
            {
                throw new InvalidRequestException(
                    field, string.Create(
                        CultureInfo.InvariantCulture,
                        $"an area inside the region is expected; it is exceeded by {Math.Ceiling(farthest - radius):0} m."));
            }
        }
    }

    // Design pages "SAR pipeline" and "Moving vehicles": the path lies at a right angle to the look
    // direction, in the sense closer to the course; if both are equally close, the radar looks right.
    private static SarGeometry Path(
        PlatformState radar, LocalFrame atAnchor, double look, GeoPoint anchor, double ground)
    {
        double? speed = radar.GroundSpeedMetresPerSecond;
        bool looksRight = true;
        if (radar.Velocity is Velocity velocity)
        {
            // The course counts from north at the anchor, like the look direction.
            LocalVector local = atAnchor.ToLocalDirection(radar.Below, velocity.Vector);
            double course = Wgs84.ToDegrees(Math.Atan2(local.East, local.North));
            looksRight = speed == 0 || Math.Abs(Angles.Difference(course, look - 90)) <= 90 + 1e-9;
        }

        double path = Angles.NormalizeAzimuth(looksRight ? look - 90 : look + 90);
        return new SarGeometry(radar, path, looksRight, anchor, ground, speed);
    }
}
