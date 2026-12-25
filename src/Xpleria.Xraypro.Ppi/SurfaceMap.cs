using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Ppi;

/// <summary>
/// What stands and lies on the terrain, in square cells: the material of the ground, and the top of an object. A cell
/// takes what covers its centre. Cells lie at whole multiples of their size from the frame's origin.
/// </summary>
internal sealed class SurfaceMap
{
    // A round object covers a share of its length and width.
    private const double MastShare = 0.04;

    private readonly double _west;
    private readonly double _south;
    private readonly double _cell;
    private readonly int _columns;
    private readonly int _rows;
    private readonly byte[] _ground;

    // Material + 1 of the object in a cell, 0 for none, and its top: up in the frame, or above the ground for a
    // built-up area, which follows the terrain.
    private readonly byte[] _object;
    private readonly float[] _top;

    // Bridge decks lie above other things and hide next to nothing, so they are kept apart.
    private readonly byte[]? _deck;
    private readonly float[]? _deckUp;

    /// <summary>Draws the scene as far as the given distance from the origin.</summary>
    public SurfaceMap(Scene scene, double cell, double reach, CancellationToken ct)
    {
        TerrainLayout layout = scene.Terrain.Layout;
        double east = layout.WestMetres + ((layout.Columns - 1) * layout.SpacingMetres);
        double north = layout.SouthMetres + ((layout.Rows - 1) * layout.SpacingMetres);
        _cell = cell;
        _west = Math.Floor(Math.Max(layout.WestMetres, -reach) / cell) * cell;
        _south = Math.Floor(Math.Max(layout.SouthMetres, -reach) / cell) * cell;
        _columns = Math.Max(1, (int)Math.Ceiling((Math.Min(east, reach) - _west) / cell));
        _rows = Math.Max(1, (int)Math.Ceiling((Math.Min(north, reach) - _south) / cell));
        _ground = new byte[_columns * _rows];
        _object = new byte[_ground.Length];
        _top = new float[_ground.Length];

        foreach (SurfacePatch patch in scene.Surfaces)
        {
            ct.ThrowIfCancellationRequested();
            float height = patch.MeanObjectHeightMetres ?? 0;
            Fill(patch.Outline, patch.Holes, at =>
            {
                _ground[at] = (byte)patch.Class;
                _object[at] = height > 0 ? Mark(SurfaceClass.BuiltUp) : (byte)0;
                _top[at] = height;
            });
        }

        foreach (Solid solid in scene.Solids)
        {
            ct.ThrowIfCancellationRequested();

            // A sloping roof counts with the middle of its height.
            float top = solid.TopUpMetres.Value
                - (solid.Roof.Value == RoofShape.Flat ? 0 : solid.RoofHeightMetres.Value / 2);
            Fill(solid.Outline, solid.Holes, at => Stand(at, SurfaceClass.Roof, top));
            if (IsThin(solid))
            {
                Trace(solid.Outline, at => Stand(at, SurfaceClass.Roof, top));
            }
        }

        foreach (Prop prop in scene.Props)
        {
            ct.ThrowIfCancellationRequested();
            Stand(scene.Frame, prop);
        }

        if (scene.Bridges.Length > 0)
        {
            _deck = new byte[_ground.Length];
            _deckUp = new float[_ground.Length];
            foreach (BridgeDeck deck in scene.Bridges)
            {
                ct.ThrowIfCancellationRequested();
                ImmutableArray<DeckSection> sections = deck.Sections.Value;
                for (int i = 1; i < sections.Length; i++)
                {
                    float up = (sections[i - 1].UpMetres + sections[i].UpMetres) / 2;
                    Fill([sections[i - 1].Left, sections[i - 1].Right, sections[i].Right, sections[i].Left], [], at =>
                    {
                        if (_deck[at] == 0 || _deckUp[at] < up)
                        {
                            _deck[at] = Mark(deck.Class);
                            _deckUp[at] = up;
                        }
                    });
                }
            }
        }
    }

    /// <summary>What is at a place of the frame.</summary>
    public Spot At(double east, double north)
    {
        int column = (int)Math.Clamp(Math.Floor((east - _west) / _cell), 0, _columns - 1);
        int row = (int)Math.Clamp(Math.Floor((north - _south) / _cell), 0, _rows - 1);
        int at = (row * _columns) + column;
        byte deck = _deck is null ? (byte)0 : _deck[at];
        return new Spot(
            (SurfaceClass)_ground[at],
            _object[at] == 0 ? null : (SurfaceClass)(_object[at] - 1), _top[at],
            deck == 0 ? null : (SurfaceClass)(deck - 1), deck == 0 ? 0 : _deckUp![at]);
    }

    private static byte Mark(SurfaceClass material) => (byte)((byte)material + 1);

    private void Stand(int at, SurfaceClass material, float top)
    {
        // A built-up area has its height above the ground: a single object there takes its place.
        if (_object[at] == 0 || _object[at] == Mark(SurfaceClass.BuiltUp) || _top[at] < top)
        {
            _object[at] = Mark(material);
            _top[at] = top;
        }
    }

    // A tree, car or mast covers a cell if the centre lies in its ellipse or box. Most are smaller than a cell, so
    // many of them cover the right share of the ground, and a single one shows by chance.
    private void Stand(LocalFrame frame, Prop prop)
    {
        GeoPoint place = prop.Position;
        LocalPoint foot = frame.ToLocal(new GeoPosition(
            place.LatitudeDegrees, place.LongitudeDegrees, prop.BaseHeightMetres!.Value, VerticalReference.MeanSeaLevel));
        (SurfaceClass material, double length, double width, double height) = prop.Kind switch
        {
            PropKind.Tree => (SurfaceClass.Tree, prop.LengthMetres, prop.WidthMetres, prop.HeightMetres),
            PropKind.Car => (SurfaceClass.Metal, prop.LengthMetres, prop.WidthMetres, prop.HeightMetres),
            PropKind.Windmill => (SurfaceClass.Concrete, prop.LengthMetres, prop.WidthMetres, 0.75 * prop.HeightMetres),
            _ => (SurfaceClass.Metal, MastShare * prop.HeightMetres, MastShare * prop.HeightMetres, prop.HeightMetres),
        };
        (double sin, double cos) = Trigonometry.SinCos(prop.OrientationDegrees * Math.PI / 180);
        double reach = Math.Max(length, width);
        (int firstColumn, int endColumn) = Range(foot.EastMetres - reach, foot.EastMetres + reach, _west, _columns);
        (int firstRow, int endRow) = Range(foot.NorthMetres - reach, foot.NorthMetres + reach, _south, _rows);
        for (int row = firstRow; row < endRow; row++)
        {
            for (int column = firstColumn; column < endColumn; column++)
            {
                double east = _west + ((column + 0.5) * _cell) - foot.EastMetres;
                double north = _south + ((row + 0.5) * _cell) - foot.NorthMetres;
                double ahead = 2 * ((east * sin) + (north * cos)) / length;
                double across = 2 * ((east * cos) - (north * sin)) / width;
                if (prop.Kind == PropKind.Car
                    ? Math.Abs(ahead) <= 1 && Math.Abs(across) <= 1
                    : (ahead * ahead) + (across * across) <= 1)
                {
                    Stand((row * _columns) + column, material, (float)(foot.UpMetres + height));
                }
            }
        }
    }

    // A wall or a narrow building could fall between the centres of the cells and hide nothing.
    private bool IsThin(Solid solid)
    {
        double area = 0, around = 0;
        PlanePoint before = solid.Outline[^1];
        foreach (PlanePoint point in solid.Outline)
        {
            double east = point.EastMetres - before.EastMetres, north = point.NorthMetres - before.NorthMetres;
            area += ((double)before.EastMetres * point.NorthMetres) - ((double)point.EastMetres * before.NorthMetres);
            around += Math.Sqrt((east * east) + (north * north));
            before = point;
        }

        // Of a long strip this is the width, of a square half the side.
        return Math.Abs(area) / around < 0.75 * _cell;
    }

    // Every cell that an outline runs through, in steps of a quarter of a cell.
    private void Trace(ImmutableArray<PlanePoint> ring, Action<int> set)
    {
        PlanePoint a = ring[^1];
        foreach (PlanePoint b in ring)
        {
            double east = b.EastMetres - a.EastMetres, north = b.NorthMetres - a.NorthMetres;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((east * east) + (north * north)) / (0.25 * _cell)));
            for (int i = 0; i < steps; i++)
            {
                double column = Math.Floor((a.EastMetres + (east * i / steps) - _west) / _cell);
                double row = Math.Floor((a.NorthMetres + (north * i / steps) - _south) / _cell);
                if (column >= 0 && row >= 0 && column < _columns && row < _rows)
                {
                    set(((int)row * _columns) + (int)column);
                }
            }

            a = b;
        }
    }

    // Even-odd filling, row by row: where the sides cross the line through the centres of a row.
    private void Fill(ImmutableArray<PlanePoint> outline, ImmutableArray<ImmutableArray<PlanePoint>> holes, Action<int> set)
    {
        var crossings = new List<(int Row, double East)>();
        Cross(outline);
        foreach (ImmutableArray<PlanePoint> hole in holes)
        {
            Cross(hole);
        }

        crossings.Sort();
        for (int i = 0; i + 1 < crossings.Count; i += 2)
        {
            int row = crossings[i].Row;
            (int first, int end) = Range(crossings[i].East, crossings[i + 1].East, _west, _columns);
            for (int column = first; column < end; column++)
            {
                set((row * _columns) + column);
            }
        }

        void Cross(ImmutableArray<PlanePoint> ring)
        {
            PlanePoint a = ring[^1];
            foreach (PlanePoint b in ring)
            {
                (PlanePoint low, PlanePoint high) = a.NorthMetres < b.NorthMetres ? (a, b) : (b, a);
                (int first, int end) = Range(low.NorthMetres, high.NorthMetres, _south, _rows);
                for (int row = first; row < end; row++)
                {
                    double north = _south + ((row + 0.5) * _cell);
                    double share = (north - low.NorthMetres) / ((double)high.NorthMetres - low.NorthMetres);
                    crossings.Add((row, low.EastMetres + (share * ((double)high.EastMetres - low.EastMetres))));
                }

                a = b;
            }
        }
    }

    // The cells whose centres lie from one place up to, but not including, another.
    private (int First, int End) Range(double from, double to, double edge, int count) => (
        (int)Math.Clamp(Math.Ceiling(((from - edge) / _cell) - 0.5), 0, count),
        (int)Math.Clamp(Math.Ceiling(((to - edge) / _cell) - 0.5), 0, count));

    /// <summary>What is at one place.</summary>
    /// <param name="Ground">Material of the ground.</param>
    /// <param name="Object">Material of the object on it, if any.</param>
    /// <param name="Top">Top of the object: up in the frame, for a built-up area above the ground.</param>
    /// <param name="Deck">Material of a bridge deck above, if any.</param>
    /// <param name="DeckUp">Its height, up in the frame.</param>
    internal readonly record struct Spot(
        SurfaceClass Ground, SurfaceClass? Object, float Top, SurfaceClass? Deck, float DeckUp)
    {
        /// <summary>What is seen from above.</summary>
        public SurfaceClass Upper => Object ?? Ground;

        /// <summary>What is seen from the side.</summary>
        public SurfaceClass Side => Object is SurfaceClass.Roof ? SurfaceClass.Concrete : Upper;

        /// <summary>The highest place, up in the frame, over ground of a height; never below the ground.</summary>
        public double Height(double ground) => Object switch
        {
            null => ground,
            SurfaceClass.BuiltUp => ground + Top,
            _ => Math.Max(ground, Top),
        };
    }
}
