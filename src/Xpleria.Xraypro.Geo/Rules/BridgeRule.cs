using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Rules;

// bridge/1 of the design: a taut line over the supports, built from the lowest layer up.
internal static class BridgeRule
{
    private const string Method = "bridge/1";
    private const double Thickness = 1;
    private const double SampleStep = 1;
    private const double ThinnestDeck = 0.3;
    private const double EndReach = 10;
    private const double EndStep = 0.3;
    private const double EndTurnDegrees = 45;

    private readonly record struct Spot(double East, double North);

    private sealed record Chain(string Id, int Layer, List<GeoPoint> Points, double Width, MapWayKind Kind, string Class);

    private sealed record Deck(Spot[] Line, double[] Along, double Width, int Layer, double Clearance, (double S, double Up)[] Profile)
    {
        public double TopAt(double s)
        {
            for (int i = 1; i < Profile.Length; i++)
            {
                if (s <= Profile[i].S || i == Profile.Length - 1)
                {
                    (double s0, double u0) = Profile[i - 1];
                    (double s1, double u1) = Profile[i];
                    return s1 > s0 ? u0 + ((u1 - u0) * Math.Clamp((s - s0) / (s1 - s0), 0, 1)) : u1;
                }
            }

            return Profile[0].Up;
        }
    }

    // Where the deck passes over something: from, to, the lowest allowed height of its top and the
    // height of what lies below. A fixed support is never lowered: its height is mapped or is a deck.
    private readonly record struct Support(double From, double To, double Top, double Surface, bool Fixed);

    public static IReadOnlyList<BridgeDeck> Build(
        MapData data, Func<GeoPoint, PlanePoint> toPlane, Func<PlanePoint, double?> groundUp,
        string sourceId, NoticeCounts counts, Action<string>? trace = null)
    {
        Spot Plane(GeoPoint point)
        {
            PlanePoint p = toPlane(point);
            return new Spot(p.EastMetres, p.NorthMetres);
        }

        double? Ground(Spot p) => groundUp(new PlanePoint((float)p.East, (float)p.North));

        static string Say(FormattableString text) => FormattableString.Invariant(text);

        List<Chain> chains = Join(data.Ways.Where(w => w.Bridge && !w.Tunnel && w.Kind != MapWayKind.Waterway));
        var outlines = data.BridgeOutlines.OrderBy(o => o.Id.Value, StringComparer.Ordinal)
            .Select(o => (Outline: o, Ring: o.Area.Outer.Select(Plane).ToArray())).ToArray();

        // One outline is one deck: the longest chain in it carries it, the others lie on it.
        var outlineOf = new Dictionary<Chain, int>();
        var carried = new HashSet<Chain>();
        for (int i = 0; i < outlines.Length; i++)
        {
            Chain[] inside = [.. chains.Where(c => !outlineOf.ContainsKey(c) && !carried.Contains(c)
                    && Contains(outlines[i].Ring, Middle([.. c.Points.Select(Plane)])))
                .OrderByDescending(c => Length([.. c.Points.Select(Plane)])).ThenBy(c => c.Id, StringComparer.Ordinal)];
            if (inside.Length > 0)
            {
                outlineOf[inside[0]] = i;
                carried.UnionWith(inside.Skip(1));
            }
        }

        if (outlines.Length > outlineOf.Count)
        {
            counts.Add(
                "bridge.outline-without-way", "bridge outlines without a way marked as a bridge were left out",
                outlines.Length - outlineOf.Count);
        }

        var lowerWays = data.Ways.Where(w => !w.Bridge && !w.Tunnel)
            .OrderBy(w => w.Id.Value, StringComparer.Ordinal)
            .Select(w => (Way: w, Line: w.Line.Select(Plane).ToArray())).ToArray();
        var water = data.Water.OrderBy(w => w.Id.Value, StringComparer.Ordinal)
            .Select(w => (w.Id, Rings: w.Islands.Prepend(w.Outline).Select(ring => ring.Select(Plane).ToArray()).ToArray()))
            .ToArray();

        var built = new List<Deck>();
        var result = new List<BridgeDeck>();
        int estimated = 0;
        foreach (Chain chain in chains.OrderBy(c => c.Layer).ThenBy(c => c.Id, StringComparer.Ordinal))
        {
            if (carried.Contains(chain))
            {
                continue;
            }

            Spot[] line = Distinct([.. chain.Points.Select(Plane)]);
            if (line.Length < 2 || Length(line) < 0.1)
            {
                counts.Add("bridge.degenerate", "bridges without a length were left out");
                continue;
            }

            if (Ground(line[0]) is not double start || Ground(line[^1]) is not double end)
            {
                counts.Add("bridge.no-ground", "bridges without ground at an end were left out");
                continue;
            }

            var joined = new HashSet<GeoPoint>(chain.Points);
            double mappedStart = start, mappedEnd = end;
            bool path = IsPath(chain.Class);
            (Spot[] before, start) = Lengthening(data.Ways, chain.Points[0], line[1], chain.Kind, path, start, Plane, Ground, joined);
            (Spot[] after, end) = Lengthening(data.Ways, chain.Points[^1], line[^2], chain.Kind, path, end, Plane, Ground, joined);
            line = Distinct([.. before.Reverse(), .. line, .. after]);
            double[] along = Distances(line);
            double length = along[^1];

            MapBridgeOutline? outline = outlineOf.TryGetValue(chain, out int index) ? outlines[index].Outline : null;
            var supports = new List<Support>();
            if (trace is not null)
            {
                trace(Say($"deck {chain.Id}: {chain.Kind}/{chain.Class}, layer {chain.Layer}, length {length:F1} m, width {chain.Width:F1} m, ground at the ends {start:F2} and {end:F2}, mapped height {outline?.HeightMetres}"));
                Outward(data.Ways, chain.Points[0], "start", Plane, Ground, trace);
                Outward(data.Ways, chain.Points[^1], "end", Plane, Ground, trace);
                AtNode(data.Ways, chain.Points[0], "start", trace);
                AtNode(data.Ways, chain.Points[^1], "end", trace);
                trace(Say($"  lengthened to {length:F1} m, ends at {start:F2} and {end:F2}"));
            }

            foreach ((MapWay way, Spot[] lower) in lowerWays)
            {
                if (way.Layer >= chain.Layer)
                {
                    continue;
                }

                double width = SurfaceRule.Width(way).Width;
                double clearance = way.Kind != MapWayKind.Waterway && way.MaxPhysicalHeightMetres is double tagged
                    ? tagged : Clearance(way.Kind, way.Class);
                for (int j = 1; j < lower.Length; j++)
                {
                    // A way that joins the bridge does not pass under it.
                    if (joined.Contains(way.Line[j - 1]) || joined.Contains(way.Line[j]))
                    {
                        continue;
                    }

                    foreach ((double s, double sine, Spot at, Spot direction) in Crossings(line, along, lower[j - 1], lower[j]))
                    {
                        double half = width / 2 / Math.Max(sine, 0.2);
                        double reach = chain.Width / 2 / Math.Max(sine, 0.2);
                        // The centre line of the lower way below the deck; of a waterway the water.
                        bool wet = way.Kind == MapWayKind.Waterway;
                        double? under = Below(Ground, at, direction, reach, wet);
                        if (under is double h)
                        {
                            bool measured = !wet && way.MaxPhysicalHeightMetres.HasValue;
                            supports.Add(new Support(s - half, s + half, h + clearance + Thickness, h, measured));
                            trace?.Invoke(Say($"  support {way.Kind}/{way.Class} {way.Id.Value}, layer {way.Layer}: {s - half:F1} to {s + half:F1} m, ground used {h:F2}, ground at the crossing {Ground(at):F2}, clearance {clearance:F1}, top {h + clearance + Thickness:F2}"));
                        }
                    }
                }
            }

            foreach ((FeatureId body, Spot[][] rings) in water)
            {
                foreach ((double from, double to) in Wet(line, along, rings))
                {
                    // The level of standing water, the lowest ground of other water.
                    double? lowest = null;
                    for (double s = from; ; s = Math.Min(to, s + SampleStep))
                    {
                        if (Ground(At(line, along, s)) is double h)
                        {
                            lowest = Math.Min(lowest ?? h, h);
                        }

                        if (s >= to)
                        {
                            break;
                        }
                    }

                    if (lowest is double level)
                    {
                        supports.Add(new Support(from, to, level + 3 + Thickness, level, false));
                        trace?.Invoke(Say($"  support water {body.Value}: {from:F1} to {to:F1} m, ground used {level:F2}, clearance 3.0, top {level + 3 + Thickness:F2}"));
                    }
                }
            }

            foreach (Deck below in built.Where(d => d.Layer < chain.Layer))
            {
                for (int j = 1; j < below.Line.Length; j++)
                {
                    foreach ((double s, double sine, Spot at, _) in Crossings(line, along, below.Line[j - 1], below.Line[j]))
                    {
                        double half = below.Width / 2 / Math.Max(sine, 0.2);
                        double middle = below.Along[j - 1] + Distance(below.Line[j - 1], at);
                        double reach = chain.Width / 2 / Math.Max(sine, 0.2);
                        double top = Math.Max(below.TopAt(middle - reach), below.TopAt(middle + reach));
                        top = Math.Max(top, below.TopAt(middle));
                        foreach ((double S, double Up) point in below.Profile)
                        {
                            top = point.S >= middle - reach && point.S <= middle + reach ? Math.Max(top, point.Up) : top;
                        }

                        supports.Add(new Support(s - half, s + half, top + below.Clearance + Thickness, top, true));
                        trace?.Invoke(Say($"  support deck below, layer {below.Layer}: {s - half:F1} to {s + half:F1} m, its top {top:F2}, clearance {below.Clearance:F1}, top {top + below.Clearance + Thickness:F2}"));
                    }
                }
            }

            (double S, double Up)[] profile;
            bool mapped = outline?.HeightMetres is > 0;
            if (mapped)
            {
                double under = Footprint.Lowest(
                    [.. outlines[index].Ring.Select(c => new PlanePoint((float)c.East, (float)c.North))], [], groundUp)
                    ?? mappedStart;
                // From the ends as mapped: the lengthened ones lie higher.
                double top = Math.Min(under, Math.Min(mappedStart, mappedEnd)) + outline!.HeightMetres!.Value;
                double first = supports.Count == 0 ? length / 2 : Math.Clamp(supports.Min(s => s.From), 0, length);
                double last = supports.Count == 0 ? length / 2 : Math.Clamp(supports.Max(s => s.To), 0, length);
                var points = new List<(double, double)> { (0, first <= 0 ? top : start), (first, top), (last, top), (length, last >= length ? top : end) };
                profile = [.. points.Distinct()];
            }
            else
            {
                double first = start, final = end;
                foreach (Support support in supports.Where(s => s.Fixed))
                {
                    first = support.From <= 0 && support.To >= 0 ? Math.Max(first, support.Top) : first;
                    final = support.From <= length && support.To >= length ? Math.Max(final, support.Top) : final;
                }

                if (first > start + 1e-6)
                {
                    counts.Add("bridge.step", "bridge ends were lifted above the road that leads to them");
                }

                if (final > end + 1e-6)
                {
                    counts.Add("bridge.step", "bridge ends were lifted above the road that leads to them");
                }

                var points = new List<(double S, double Up)> { (0, first), (length, final) };
                foreach (Support support in supports)
                {
                    double from = Math.Max(0, support.From), to = Math.Min(length, support.To);
                    if (from > to)
                    {
                        continue;
                    }

                    if (support.Fixed)
                    {
                        points.Add((from, support.Top));
                        points.Add((to, support.Top));
                        continue;
                    }

                    // An assumed clearance gives way to the greatest slope from both ends. Between the
                    // places where that limit bends, the lower of the two is straight.
                    double slope = GreatestSlope(chain.Kind, chain.Class);
                    double[] bends =
                    [
                        from, to, (support.Top - first) / slope, length - ((support.Top - final) / slope),
                        (final - first + (slope * length)) / (2 * slope),
                    ];
                    foreach (double s in bends.Where(s => s >= from && s <= to))
                    {
                        double chord = first + ((final - first) * s / length);
                        double limit = Math.Max(chord, Math.Min(first + (slope * s), final + (slope * (length - s))));
                        points.Add((s, Math.Min(support.Top, limit)));
                    }
                }

                profile = Hull(points);
                estimated++;
            }

            var deck = new Deck(line, along, chain.Width, chain.Layer, Clearance(chain.Kind, chain.Class), profile);

            // A lowered deck gets thinner where its underside would reach what lies below.
            double thickness = Thickness;
            bool reduced = false;
            foreach (Support support in supports)
            {
                double from = Math.Max(0, support.From), to = Math.Min(length, support.To);
                if (from <= to)
                {
                    double top = Math.Min(deck.TopAt(from), deck.TopAt(to));
                    reduced |= top < support.Top - 1e-6;
                    thickness = Math.Min(thickness, Math.Max(ThinnestDeck, top - support.Surface));
                }
            }

            if (reduced)
            {
                counts.Add("bridge.clearance-short", "bridge decks leave less room than the clearance");
            }

            trace?.Invoke("  profile " + string.Join(", ", profile.Select(p => Say($"{p.S:F1} m: {p.Up:F2}")))
                + Say($"; thickness {thickness:F2}"));
            built.Add(deck);
            result.Add(new BridgeDeck
            {
                Id = new FeatureId(chain.Id),
                Sections = new Sourced<ImmutableArray<DeckSection>>(
                    Sections(deck, outline is null ? null : outlines[index].Ring),
                    mapped ? ValueOrigin.Tagged : ValueOrigin.Estimated, Method, sourceId, null),
                ThicknessMetres = new Sourced<float>((float)thickness, ValueOrigin.Estimated, Method, sourceId, null),
                Class = SurfaceRule.WayClass(new MapWay { Id = new FeatureId(chain.Id), Kind = chain.Kind, Class = chain.Class, Line = [] }),
            });
        }

        if (estimated > 0)
        {
            counts.Add("bridge.estimated", "bridge decks have an estimated height", estimated);
        }

        return [.. result.OrderBy(d => d.Id!.Value.Value, StringComparer.Ordinal)];
    }

    private static double GreatestSlope(MapWayKind kind, string type) => kind switch
    {
        MapWayKind.Railway or MapWayKind.Tram => 0.03,
        _ => IsPath(type) ? 0.20 : 0.10,
    };

    private static bool IsPath(string type) =>
        type is "footway" or "path" or "steps" or "cycleway" or "bridleway" or "pedestrian";

    // A mapped end often lies on the slope of the embankment. Where the ground along the continuing way
    // rises above it, the deck reaches to the highest of that ground. Returns the added line, from the end
    // outward, and the height of the new end.
    private static (Spot[] Added, double Up) Lengthening(
        ImmutableArray<MapWay> ways, GeoPoint end, Spot previous, MapWayKind kind, bool isPath, double up,
        Func<GeoPoint, Spot> plane, Func<Spot, double?> ground, HashSet<GeoPoint> joined)
    {
        // The continuing way is the one that turns least; of equal ones the smaller id. A deck that is not
        // a path does not continue along a path.
        Spot at0 = plane(end);
        (double Turn, Spot[] Path, GeoPoint[] Points)? next = null;
        foreach (MapWay way in ways.Where(w => !w.Bridge && !w.Tunnel && w.Kind == kind && (isPath || !IsPath(w.Class)))
            .OrderBy(w => w.Id.Value, StringComparer.Ordinal))
        {
            int at = way.Line.IndexOf(end);
            foreach (int step in new[] { -1, 1 })
            {
                if (at < 0 || at + step < 0 || at + step >= way.Line.Length)
                {
                    continue;
                }

                var points = new List<GeoPoint> { end };
                for (int i = at + step; i >= 0 && i < way.Line.Length; i += step)
                {
                    points.Add(way.Line[i]);
                }

                Spot[] line = [.. points.Select(plane)];
                Spot ahead = line.FirstOrDefault(p => p != at0, at0);
                double turn = Turn(previous, at0, ahead);
                if (ahead != at0 && turn <= EndTurnDegrees + 1e-6 && (next is not { } held || turn < held.Turn - 1e-6))
                {
                    next = (turn, line, [.. points]);
                }
            }
        }

        (double Up, double Distance, Spot[] Path, GeoPoint[] Points)? best = null;
        if (next is { } way0)
        {
            double[] along = Distances(way0.Path);
            for (double d = SampleStep; ; d += SampleStep)
            {
                double s = Math.Min(Math.Min(d, EndReach), along[^1]);
                if (ground(At(way0.Path, along, s)) is double h && h > up + EndStep
                    && (best is not { } held || h > held.Up + 1e-6))
                {
                    best = (h, s, way0.Path, way0.Points);
                }

                if (s >= EndReach || s >= along[^1])
                {
                    break;
                }
            }
        }

        if (best is not { } found)
        {
            return ([], up);
        }

        double[] distances = Distances(found.Path);
        var added = new List<Spot>();
        for (int i = 1; i < found.Path.Length && distances[i] < found.Distance; i++)
        {
            added.Add(found.Path[i]);
            joined.Add(found.Points[i]);
        }

        added.Add(At(found.Path, distances, found.Distance));
        return ([.. added], found.Up);
    }

    // Degrees by which the line from a over b to c turns at b.
    private static double Turn(Spot a, Spot b, Spot c)
    {
        double east = b.East - a.East, north = b.North - a.North;
        double nextEast = c.East - b.East, nextNorth = c.North - b.North;
        return Math.Abs(Math.Atan2((east * nextNorth) - (north * nextEast), (east * nextEast) + (north * nextNorth)))
            * 180 / Math.PI;
    }

    // For a measuring run: everything mapped at an end of a bridge.
    private static void AtNode(ImmutableArray<MapWay> ways, GeoPoint end, string which, Action<string> trace) =>
        trace($"  at the {which}: " + string.Join(", ", ways.Where(w => w.Line.Contains(end)).Select(w =>
            FormattableString.Invariant(
                $"{w.Kind}/{w.Class} {w.Id.Value} layer {w.Layer}{(w.Bridge ? " bridge" : "")}{(w.Tunnel ? " tunnel" : "")}"))));

    // For a measuring run: the ground outward along every way that goes on from an end of a bridge.
    private static void Outward(
        ImmutableArray<MapWay> ways, GeoPoint end, string which, Func<GeoPoint, Spot> plane,
        Func<Spot, double?> ground, Action<string> trace)
    {
        foreach (MapWay way in ways.Where(w => !w.Bridge && !w.Tunnel && w.Kind != MapWayKind.Waterway))
        {
            int at = way.Line.IndexOf(end);
            foreach (int step in new[] { -1, 1 })
            {
                if (at < 0 || at + step < 0 || at + step >= way.Line.Length)
                {
                    continue;
                }

                var line = new List<Spot> { plane(end) };
                for (int i = at + step; i >= 0 && i < way.Line.Length; i += step)
                {
                    line.Add(plane(way.Line[i]));
                }

                Spot[] path = Distinct([.. line]);
                if (path.Length < 2)
                {
                    continue;
                }

                double[] along = Distances(path);
                IEnumerable<string> found = new double[] { 5, 10, 20, 30 }.Where(d => d <= along[^1])
                    .Select(d => FormattableString.Invariant($"{d} m: {ground(At(path, along, d)):F2}"));
                trace($"  outward at the {which} along {way.Kind}/{way.Class} {way.Id.Value}: {string.Join(", ", found)}");
            }
        }
    }

    // The room above a way or a deck depends on what it carries.
    private static double Clearance(MapWayKind kind, string type) => kind switch
    {
        MapWayKind.Railway or MapWayKind.Tram => 6,
        MapWayKind.Waterway => 3,
        _ => type is "footway" or "path" or "steps" or "cycleway" or "bridleway" or "pedestrian" ? 2.5 : 4.5,
    };

    // Ways of one layer and kind that continue each other become one line. The result does not
    // depend on the order or the direction in which they are mapped.
    private static List<Chain> Join(IEnumerable<MapWay> ways)
    {
        MapWay[] sorted = [.. ways.Where(w => w.Line.Length >= 2).OrderBy(w => w.Id.Value, StringComparer.Ordinal)];
        var ends = new Dictionary<(GeoPoint, int, MapWayKind), List<MapWay>>();
        foreach (MapWay way in sorted)
        {
            foreach (GeoPoint point in new[] { way.Line[0], way.Line[^1] })
            {
                if (!ends.TryGetValue((point, way.Layer, way.Kind), out List<MapWay>? list))
                {
                    ends[(point, way.Layer, way.Kind)] = list = [];
                }

                list.Add(way);
            }
        }

        var used = new HashSet<MapWay>();
        var chains = new List<Chain>();
        foreach (MapWay seed in sorted)
        {
            if (!used.Add(seed))
            {
                continue;
            }

            var members = new List<MapWay> { seed };
            List<GeoPoint> points = [.. seed.Line];
            for (int side = 0; side < 2; side++)
            {
                while (ends[(points[^1], seed.Layer, seed.Kind)] is { Count: 2 } meeting
                    && meeting.Find(w => !used.Contains(w)) is { } next)
                {
                    used.Add(next);
                    members.Add(next);
                    points.AddRange((next.Line[0] == points[^1] ? next.Line : [.. next.Line.Reverse()]).Skip(1));
                }

                points.Reverse();
            }

            if ((points[^1].LatitudeDegrees, points[^1].LongitudeDegrees)
                .CompareTo((points[0].LatitudeDegrees, points[0].LongitudeDegrees)) < 0)
            {
                points.Reverse();
            }

            MapWay widest = members.OrderByDescending(w => SurfaceRule.Width(w).Width)
                .ThenBy(w => w.Id.Value, StringComparer.Ordinal).First();
            chains.Add(new Chain(
                members.Select(w => w.Id.Value).Min(StringComparer.Ordinal)!, seed.Layer, points,
                SurfaceRule.Width(widest).Width, widest.Kind, widest.Class));
        }

        return chains;
    }

    private static ImmutableArray<DeckSection> Sections(Deck deck, Spot[]? outline)
    {
        var places = new SortedSet<double>(deck.Along);
        places.UnionWith(deck.Profile.Select(p => p.S));
        var sections = new List<DeckSection>();
        double previous = double.NegativeInfinity;
        foreach (double s in places)
        {
            if (s - previous < 0.01)
            {
                if (s < deck.Along[^1])
                {
                    continue;
                }

                sections.RemoveAt(sections.Count - 1);
            }

            previous = s;
            Spot at = At(deck.Line, deck.Along, s);
            Spot before = At(deck.Line, deck.Along, s - 0.01), after = At(deck.Line, deck.Along, s + 0.01);
            double length = Distance(before, after);
            double nx = -(after.North - before.North) / length, ny = (after.East - before.East) / length;
            double left = deck.Width / 2, right = deck.Width / 2;
            if (outline is not null)
            {
                left = Reach(outline, at, nx, ny) ?? left;
                right = Reach(outline, at, -nx, -ny) ?? right;
            }

            sections.Add(new DeckSection(
                new PlanePoint((float)(at.East + (nx * left)), (float)(at.North + (ny * left))),
                new PlanePoint((float)(at.East - (nx * right)), (float)(at.North - (ny * right))),
                (float)deck.TopAt(s)));
        }

        return [.. sections];
    }

    // The distance to the outline from a point in a direction.
    private static double? Reach(Spot[] ring, Spot from, double dx, double dy)
    {
        double? nearest = null;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double ex = ring[i].East - ring[j].East, ey = ring[i].North - ring[j].North;
            double cross = (dx * ey) - (dy * ex);
            if (Math.Abs(cross) < 1e-12)
            {
                continue;
            }

            double wx = ring[j].East - from.East, wy = ring[j].North - from.North;
            double t = ((wx * ey) - (wy * ex)) / cross, u = ((wx * dy) - (wy * dx)) / cross;
            if (t > 0 && u >= 0 && u <= 1)
            {
                nearest = Math.Min(nearest ?? t, t);
            }
        }

        return nearest;
    }

    // Upper convex hull, from the highest start to the highest end.
    private static (double S, double Up)[] Hull(List<(double S, double Up)> points)
    {
        var hull = new List<(double S, double Up)>();
        foreach ((double S, double Up) p in points.GroupBy(p => p.S).Select(g => (g.Key, g.Max(p => p.Up))).OrderBy(p => p.Key))
        {
            while (hull.Count >= 2
                && ((hull[^1].S - hull[^2].S) * (p.Up - hull[^2].Up)) - ((hull[^1].Up - hull[^2].Up) * (p.S - hull[^2].S)) >= -1e-9)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(p);
        }

        return [.. hull];
    }

    private static IEnumerable<(double S, double Sine, Spot At, Spot Direction)> Crossings(
        Spot[] line, double[] along, Spot a, Spot b)
    {
        double ex = b.East - a.East, ey = b.North - a.North, other = Math.Sqrt((ex * ex) + (ey * ey));
        for (int i = 1; i < line.Length; i++)
        {
            double dx = line[i].East - line[i - 1].East, dy = line[i].North - line[i - 1].North;
            double cross = (dx * ey) - (dy * ex), own = along[i] - along[i - 1];
            if (Math.Abs(cross) < 1e-9 || other <= 0 || own <= 0)
            {
                continue;
            }

            double wx = a.East - line[i - 1].East, wy = a.North - line[i - 1].North;
            double t = ((wx * ey) - (wy * ex)) / cross, u = ((wx * dy) - (wy * dx)) / cross;
            // Half open, so that a crossing through a vertex counts once.
            if (t >= 0 && (t < 1 || (i == line.Length - 1 && t <= 1)) && u >= 0 && u <= 1)
            {
                yield return (along[i - 1] + (t * own), Math.Abs(cross) / (own * other),
                    new Spot(a.East + (u * ex), a.North + (u * ey)), new Spot(ex / other, ey / other));
            }
        }
    }

    // The highest ground on the line through a place, for water the lowest.
    private static double? Below(Func<Spot, double?> ground, Spot at, Spot direction, double reach, bool lowest)
    {
        double? found = null;
        int steps = Math.Max(1, (int)Math.Ceiling(reach / SampleStep));
        for (int k = -steps; k <= steps; k++)
        {
            double d = reach * k / steps;
            if (ground(new Spot(at.East + (direction.East * d), at.North + (direction.North * d))) is double h)
            {
                found = found is not double held ? h : lowest ? Math.Min(held, h) : Math.Max(held, h);
            }
        }

        return found;
    }

    // The stretches of the line that lie on the water and not on an island.
    private static IEnumerable<(double From, double To)> Wet(Spot[] line, double[] along, Spot[][] rings)
    {
        var cuts = new SortedSet<double> { 0, along[^1] };
        foreach (Spot[] ring in rings)
        {
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                cuts.UnionWith(Crossings(line, along, ring[j], ring[i]).Select(c => c.S));
            }
        }

        double previous = 0;
        foreach (double cut in cuts.Skip(1))
        {
            Spot middle = At(line, along, (previous + cut) / 2);
            if (Contains(rings[0], middle) && !rings.Skip(1).Any(island => Contains(island, middle)))
            {
                yield return (previous, cut);
            }

            previous = cut;
        }
    }

    private static bool Contains(Spot[] ring, Spot p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            Spot a = ring[i], b = ring[j];
            if ((a.North > p.North) != (b.North > p.North)
                && p.East < ((b.East - a.East) * (p.North - a.North) / (b.North - a.North)) + a.East)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static Spot[] Distinct(Spot[] line) => [.. line.Where((p, i) => i == 0 || p != line[i - 1])];

    private static double Distance(Spot a, Spot b) =>
        Math.Sqrt(((a.East - b.East) * (a.East - b.East)) + ((a.North - b.North) * (a.North - b.North)));

    private static double[] Distances(Spot[] line)
    {
        var along = new double[line.Length];
        for (int i = 1; i < line.Length; i++)
        {
            along[i] = along[i - 1] + Distance(line[i - 1], line[i]);
        }

        return along;
    }

    private static double Length(Spot[] line) => Distances(line)[^1];

    private static Spot Middle(Spot[] line)
    {
        double[] along = Distances(line);
        return At(line, along, along[^1] / 2);
    }

    // Beyond an end the line goes on straight.
    private static Spot At(Spot[] line, double[] along, double s)
    {
        int i = 1;
        while (i < line.Length - 1 && along[i] < s)
        {
            i++;
        }

        double own = along[i] - along[i - 1];
        double t = own > 0 ? (s - along[i - 1]) / own : 0;
        return new Spot(
            line[i - 1].East + (t * (line[i].East - line[i - 1].East)),
            line[i - 1].North + (t * (line[i].North - line[i - 1].North)));
    }
}
