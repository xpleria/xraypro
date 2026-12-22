using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Props;

/// <summary>
/// Trees in woodland and mapped single trees, and parked cars in car parks and at roadsides. Which ones stand
/// where follows from the world seed and the map, not from the area or the time of a request.
/// </summary>
public sealed class PropSource : IPropExtentSource
{
    // Start values; the design gives none.
    private const int TreesPerCellSide = 12;
    private const double TreeShare = 0.8;
    private const double MappedTreeHeight = 10;
    private const double GreatestTreeHeight = 50;
    private const double StallWidth = 2.5;
    private const double RowDepth = 7;
    private const double ParkingShare = 0.6;
    private const double RoadsideStep = 6;
    private const double RoadsideShare = 0.1;
    private const double CarLength = 4.5;
    private const double CarWidth = 1.8;
    private const double CarHeight = 1.5;

    // From the design: no parked car this close to a road node, where a target can wait.
    private const double NodeClearance = 10;

    private const double Reach = 60;
    private const string Purpose = "props";

    private readonly ulong _seed;
    private readonly IMapSource _map;
    private readonly PhiloxKey _key;

    /// <summary>Creates the source.</summary>
    /// <param name="worldSeed">Seed of the world.</param>
    /// <param name="map">The map that says where woods, car parks, roads, buildings and water are.</param>
    public PropSource(ulong worldSeed, IMapSource map)
    {
        ArgumentNullException.ThrowIfNull(map);
        _seed = worldSeed;
        _map = map;
        _key = RandomKeys.ForPurpose(worldSeed, Purpose);
    }

    /// <summary>The most props one request returns; the answer then carries the notice <c>props.limit</c>.</summary>
    public int MaxProps { get; init; } = 200_000;

    /// <inheritdoc/>
    public IReadOnlyList<SeedUse> Seeds => [new SeedUse(Purpose, _seed)];

    /// <inheritdoc/>
    public ValueTask<PropExtent> GetExtentAsync(GeoBounds area, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new PropExtent(GreatestTreeHeight, null));
    }

    /// <inheritdoc/>
    public async ValueTask<SourceResult<Prop>> GetPropsAsync(GeoBounds area, CancellationToken ct)
    {
        MapData data = await _map.GetFeaturesAsync(
            Grow(area, Reach),
            MapLayers.Buildings | MapLayers.Roads | MapLayers.Water | MapLayers.LandCover | MapLayers.Parking
            | MapLayers.Trees,
            ct).ConfigureAwait(false);

        var run = new Run(this, area, data, ct);
        run.MappedTrees();
        run.CarParks();
        run.Roadsides();
        run.Woodland();

        ImmutableArray<Notice> notices = data.Notices;
        if (run.Full)
        {
            notices = notices.Add(new Notice(
                "props.limit",
                FormattableString.Invariant($"only the first {MaxProps} trees and cars of the area were placed")));
        }

        return new SourceResult<Prop>(
            [.. run.Props], new CreditSet([_map.Descriptor.Credit, .. data.Credits]), notices);
    }

    private static GeoBounds Grow(GeoBounds area, double metres)
    {
        double north = metres / PropCells.MetresPerDegree;
        double south = Math.Max(-90, area.SouthDegrees - north), top = Math.Min(90, area.NorthDegrees + north);
        double east = metres / PropCells.MetresPerDegreeEast(Math.Max(Math.Abs(south), Math.Abs(top)));
        return Width(area) + (2 * east) >= 360
            ? new GeoBounds(south, -180, top, 180)
            : new GeoBounds(
                south, Wgs84.NormalizeLongitude(area.WestDegrees - east),
                top, Wgs84.NormalizeLongitude(area.EastDegrees + east));
    }

    private static double Width(GeoBounds area) => area.EastDegrees >= area.WestDegrees
        ? area.EastDegrees - area.WestDegrees
        : area.EastDegrees + 360 - area.WestDegrees;

    private static bool Drivable(MapWay way) => way.Kind == MapWayKind.Road && way.Class is not
        ("footway" or "path" or "steps" or "cycleway" or "bridleway" or "pedestrian" or "corridor" or "platform");

    // The widths the scene uses for its surfaces; this module may not reference the one that draws them.
    private static double WayWidth(MapWay way) =>
        way.WidthMetres is > 0 && double.IsFinite(way.WidthMetres.Value) ? way.WidthMetres.Value
        : way.Lanes is > 0 ? way.Lanes.Value * 3.25
        : way.Kind switch
        {
            MapWayKind.Tram => 3,
            MapWayKind.Railway => 4,
            MapWayKind.Waterway => way.Class switch { "river" or "canal" => 10, _ => 2 },
            _ when way.Class.EndsWith("_link", StringComparison.Ordinal) => 5,
            _ => way.Class switch
            {
                "motorway" => 12, "trunk" => 10, "primary" => 8, "secondary" => 7,
                "tertiary" => 6.5, "unclassified" or "residential" => 5.5,
                "living_street" or "pedestrian" => 5, "track" => 3, "cycleway" => 2.5,
                "footway" or "path" or "steps" or "bridleway" => 2, _ => 4,
            },
        };

    // One key for each map object, so that its trees or cars do not depend on the other objects.
    private PhiloxKey KeyOf(FeatureId id, uint kind)
    {
        ulong hash = 0xcbf29ce484222325;
        foreach (char character in id.Value)
        {
            hash = unchecked((hash ^ character) * 0x100000001b3);
        }

        return RandomKeys.Derive(_key, new PhiloxBlock((uint)hash, (uint)(hash >> 32), kind, 0));
    }

    private static double Unit(uint word) => word / 4294967296.0;

    // The state of one request.
    private sealed class Run
    {
        private readonly PropSource _source;
        private readonly GeoBounds _area;
        private readonly MapData _data;
        private readonly CancellationToken _ct;
        private readonly Cells<MapBuilding> _buildings;
        private readonly Cells<WaterBody> _water;
        private readonly Cells<MapWay> _ways;
        private readonly Cells<MapArea> _woods;
        private readonly Cells<MapArea> _parks;
        private readonly Cells<MapPoint> _trees;

        public Run(PropSource source, GeoBounds area, MapData data, CancellationToken ct)
        {
            (_source, _area, _data, _ct) = (source, area, data, ct);
            _buildings = new(area);
            foreach (MapBuilding building in data.Buildings)
            {
                _buildings.Add(building, building.Area.Outer, 10);
            }

            _water = new(area);
            foreach (WaterBody body in data.Water)
            {
                _water.Add(body, body.Outline, 10);
            }

            _ways = new(area);
            foreach (MapWay way in data.Ways.Where(w => !w.Tunnel))
            {
                _ways.Add(way, way.Line, Math.Max(NodeClearance, (WayWidth(way) / 2) + 5));
            }

            _woods = new(area);
            _parks = new(area);
            foreach (MapArea mapped in data.Areas.OrderBy(a => a.Id.Value, StringComparer.Ordinal))
            {
                if (mapped.Kind == MapAreaKind.Parking)
                {
                    _parks.Add(mapped, mapped.Area.Outer, 0);
                }
                else if (mapped.Kind == MapAreaKind.LandCover && mapped.Class == SurfaceClass.Tree)
                {
                    _woods.Add(mapped, mapped.Area.Outer, 0);
                }
            }

            _trees = new(area);
            foreach (MapPoint point in data.Points.Where(p => p.Kind == MapPointKind.Tree))
            {
                _trees.Add(point, [point.Position], 10);
            }
        }

        public List<Prop> Props { get; } = [];

        public bool Full { get; private set; }

        public void MappedTrees()
        {
            foreach (MapPoint point in _data.Points.Where(p => p.Kind == MapPointKind.Tree)
                .OrderBy(p => p.Id.Value, StringComparer.Ordinal))
            {
                double height = Math.Min(point.HeightMetres ?? MappedTreeHeight, GreatestTreeHeight);
                Add(new Prop
                {
                    Kind = PropKind.Tree,
                    Position = point.Position,
                    LengthMetres = 6,
                    WidthMetres = 6,
                    HeightMetres = height,
                    SizeOrigin = point.HeightMetres.HasValue ? ValueOrigin.Tagged : ValueOrigin.Estimated,
                    OrientationDegrees = 0,
                });
            }
        }

        public void CarParks()
        {
            foreach (MapArea park in _data.Areas.Where(a => a.Kind == MapAreaKind.Parking)
                .OrderBy(a => a.Id.Value, StringComparer.Ordinal))
            {
                if (Full)
                {
                    return;
                }

                _ct.ThrowIfCancellationRequested();
                ImmutableArray<GeoPoint> ring = park.Area.Outer;
                if (ring.Length < 3)
                {
                    continue;
                }

                // Rows run along the longest side.
                var near = Near.Of(ring[0]);
                (double X, double Y)[] corners = [.. ring.Select(near.To)];
                (double X, double Y) origin = corners[0], along = (1, 0);
                double longest = 0;
                for (int i = 0; i < corners.Length; i++)
                {
                    (double x, double y) = corners[(i + 1) % corners.Length];
                    double dx = x - corners[i].X, dy = y - corners[i].Y, length = Math.Sqrt((dx * dx) + (dy * dy));
                    if (length > longest)
                    {
                        (longest, origin, along) = (length, corners[i], (dx / length, dy / length));
                    }
                }

                (double X, double Y) across = (-along.Y, along.X);
                double[] u = [.. corners.Select(c => ((c.X - origin.X) * along.X) + ((c.Y - origin.Y) * along.Y))];
                double[] v = [.. corners.Select(c => ((c.X - origin.X) * across.X) + ((c.Y - origin.Y) * across.Y))];
                double heading = Heading(across.X, across.Y);
                PhiloxKey key = _source.KeyOf(park.Id, 1);
                for (int j = (int)Math.Floor(v.Min() / RowDepth); j <= (int)Math.Floor(v.Max() / RowDepth) && !Full; j++)
                {
                    for (int i = (int)Math.Floor(u.Min() / StallWidth); i <= (int)Math.Floor(u.Max() / StallWidth); i++)
                    {
                        if (Unit(Philox.Generate(key, new PhiloxBlock((uint)i, (uint)j, 0, 0)).Word0) >= ParkingShare)
                        {
                            continue;
                        }

                        double a = (i + 0.5) * StallWidth, b = (j + 0.5) * RowDepth;
                        GeoPoint at = near.At(
                            origin.X + (a * along.X) + (b * across.X), origin.Y + (a * along.Y) + (b * across.Y));
                        var here = Near.Of(at);
                        if (_area.Contains(at) && here.Inside(park.Area) && here.Distance(ring, true) >= 1
                            && Owner(_parks, at, here) == park && CarFits(at, here))
                        {
                            Add(Car(at, heading));
                        }
                    }
                }
            }
        }

        public void Roadsides()
        {
            foreach (MapWay way in _data.Ways
                .Where(w => w.Kind == MapWayKind.Road && !w.Bridge && !w.Tunnel
                    && w.Class is "residential" or "living_street" or "unclassified")
                .OrderBy(w => w.Id.Value, StringComparer.Ordinal))
            {
                if (Full)
                {
                    return;
                }

                _ct.ThrowIfCancellationRequested();
                PhiloxKey key = _source.KeyOf(way.Id, 2);
                double offset = (WayWidth(way) / 2) + (CarWidth / 2) + 0.3;
                double start = 0;
                int station = 0;
                for (int i = 1; i < way.Line.Length; i++)
                {
                    var near = Near.Of(way.Line[i - 1]);
                    (double x, double y) = near.To(way.Line[i]);
                    double length = Math.Sqrt((x * x) + (y * y));
                    for (; (station + 0.5) * RoadsideStep < start + length; station++)
                    {
                        double along = ((station + 0.5) * RoadsideStep) - start;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            PhiloxBlock draw = Philox.Generate(
                                key, new PhiloxBlock((uint)station, (uint)(side + 1), 0, 0));
                            if (Unit(draw.Word0) >= RoadsideShare)
                            {
                                continue;
                            }

                            GeoPoint at = near.At(
                                ((x * along) - (y * side * offset)) / length,
                                ((y * along) + (x * side * offset)) / length);
                            var here = Near.Of(at);
                            if (_area.Contains(at) && Owner(_parks, at, here) is null && CarFits(at, here))
                            {
                                Add(Car(at, Heading(x, y)));
                            }
                        }
                    }

                    start += length;
                }
            }
        }

        // Cell by cell, each wood on its own, so that only the cells with a wood are visited.
        public void Woodland()
        {
            foreach (((int band, int column), List<MapArea> woods) in _woods.All)
            {
                if (Full)
                {
                    return;
                }

                _ct.ThrowIfCancellationRequested();
                double south = PropCells.South(band), step = 360.0 / PropCells.Columns(band);
                double west = (column * step) - 180;
                foreach (MapArea wood in woods)
                {
                    PhiloxKey key = _source.KeyOf(wood.Id, 3);
                    for (int slot = 0; slot < TreesPerCellSide * TreesPerCellSide; slot++)
                    {
                        PhiloxBlock draw = Philox.Generate(
                            key, new PhiloxBlock((uint)band, (uint)column, (uint)slot, 0));
                        if (Unit(draw.Word0) >= TreeShare)
                        {
                            continue;
                        }

                        PhiloxBlock size = Philox.Generate(
                            key, new PhiloxBlock((uint)band, (uint)column, (uint)slot, 1));
                        double east = (slot % TreesPerCellSide) + 0.15 + (0.7 * Unit(draw.Word1));
                        double north = (slot / TreesPerCellSide) + 0.15 + (0.7 * Unit(draw.Word2));
                        var at = new GeoPoint(
                            south + (north / TreesPerCellSide * PropCells.BandDegrees),
                            Wgs84.NormalizeLongitude(west + (east / TreesPerCellSide * step)));
                        var here = Near.Of(at);
                        double crown = 4 + (4 * Unit(size.Word0));
                        if (_area.Contains(at) && Owner(_woods, at, here) == wood && TreeFits(at, here, crown / 2))
                        {
                            Add(new Prop
                            {
                                Kind = PropKind.Tree,
                                Position = at,
                                LengthMetres = crown,
                                WidthMetres = crown,
                                HeightMetres = 12 + (16 * Unit(size.Word1)),
                                SizeOrigin = ValueOrigin.Estimated,
                                OrientationDegrees = 0,
                            });
                        }
                    }
                }
            }
        }

        private static double Heading(double east, double north) =>
            (double.RadiansToDegrees(Math.Atan2(east, north)) + 360) % 360;

        private static Prop Car(GeoPoint at, double heading) => new()
        {
            Kind = PropKind.Car,
            Position = at,
            LengthMetres = CarLength,
            WidthMetres = CarWidth,
            HeightMetres = CarHeight,
            SizeOrigin = ValueOrigin.Estimated,
            OrientationDegrees = heading,
        };

        // Of the areas over one place, the first by identity gives it its trees or cars.
        private static MapArea? Owner(Cells<MapArea> areas, GeoPoint at, Near here) =>
            areas.At(at).FirstOrDefault(a => here.Inside(a.Area));

        private void Add(Prop prop)
        {
            if (!_area.Contains(prop.Position))
            {
                return;
            }

            if (Props.Count >= _source.MaxProps)
            {
                Full = true;
                return;
            }

            Props.Add(prop);
        }

        private bool InWater(GeoPoint at, Near here, double clearance) => _water.At(at).Any(body =>
            (here.Inside(body.Outline) && !body.Islands.Any(here.Inside))
            || here.Distance(body.Outline, true) < clearance
            || body.Islands.Any(island => here.Distance(island, true) < clearance));

        private bool CarFits(GeoPoint at, Near here)
        {
            if (_buildings.At(at).Any(b => here.Meets(b.Area, CarLength / 2)) || InWater(at, here, CarLength / 2))
            {
                return false;
            }

            foreach (MapWay way in _ways.At(at))
            {
                if (here.Distance(way.Line, false) < (WayWidth(way) / 2) + (CarWidth / 2))
                {
                    return false;
                }

                if (Drivable(way) && way.Line.Any(node =>
                {
                    (double x, double y) = here.To(node);
                    return (x * x) + (y * y) < NodeClearance * NodeClearance;
                }))
                {
                    return false;
                }
            }

            return true;
        }

        private bool TreeFits(GeoPoint at, Near here, double crownRadius) =>
            !_buildings.At(at).Any(b => here.Meets(b.Area, crownRadius))
            && !InWater(at, here, crownRadius)
            && !_parks.At(at).Any(p => here.Inside(p.Area))
            && !_ways.At(at).Any(w => here.Distance(w.Line, false) < (WayWidth(w) / 2) + 2.5)
            && !_trees.At(at).Any(t =>
            {
                (double x, double y) = here.To(t.Position);
                return (x * x) + (y * y) < 16;
            });
    }

    // The map objects near each cell of the requested area.
    private sealed class Cells<T>(GeoBounds area)
    {
        private readonly Dictionary<(int Band, int Column), List<T>> _cells = [];

        public IEnumerable<KeyValuePair<(int Band, int Column), List<T>>> All =>
            _cells.OrderBy(c => c.Key.Band).ThenBy(c => c.Key.Column);

        public IReadOnlyList<T> At(GeoPoint point)
        {
            int band = PropCells.Band(point.LatitudeDegrees);
            return _cells.TryGetValue((band, PropCells.Column(band, point.LongitudeDegrees)), out List<T>? found)
                ? found
                : [];
        }

        // Puts the object into every cell that its box, grown by the margin, touches.
        public void Add(T item, ImmutableArray<GeoPoint> points, double margin)
        {
            if (points.IsDefaultOrEmpty)
            {
                return;
            }

            double first = points[0].LongitudeDegrees, south = 90, north = -90, west = 0, east = 0;
            foreach (GeoPoint point in points)
            {
                double over = Math.IEEERemainder(point.LongitudeDegrees - first, 360);
                south = Math.Min(south, point.LatitudeDegrees);
                north = Math.Max(north, point.LatitudeDegrees);
                west = Math.Min(west, over);
                east = Math.Max(east, over);
            }

            double grown = margin / PropCells.MetresPerDegree;
            double sideways = margin / PropCells.MetresPerDegreeEast(Math.Max(Math.Abs(south), Math.Abs(north)));
            int low = PropCells.Band(Math.Max(south - grown, area.SouthDegrees));
            int high = PropCells.Band(Math.Min(north + grown, area.NorthDegrees));
            for (int band = low; band <= high; band++)
            {
                int columns = PropCells.Columns(band);
                (int asked, int askedCount) = PropCells.Span(band, area.WestDegrees, Width(area));
                (int from, int count) = PropCells.Span(band, first + west - sideways, east - west + (2 * sideways));
                for (int i = 0; i < count; i++)
                {
                    int column = (from + i) % columns;
                    if (PropCells.Modulo(column - asked, columns) >= askedCount)
                    {
                        continue;
                    }

                    if (!_cells.TryGetValue((band, column), out List<T>? list))
                    {
                        _cells.Add((band, column), list = []);
                    }

                    list.Add(item);
                }
            }
        }
    }
}
