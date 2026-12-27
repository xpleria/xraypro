using System.Numerics;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Turns standing objects into a few flat surfaces. Length, width and height of the object are kept exactly; the
/// proportions within are invented.
/// </summary>
internal static class PropShapes
{
    /// <summary>Adds an object.</summary>
    /// <param name="builder">Takes the surfaces.</param>
    /// <param name="frame">Frame of the scene.</param>
    /// <param name="ground">The terrain the object stands on.</param>
    /// <param name="prop">The object.</param>
    /// <param name="name">Name for a refusal.</param>
    /// <exception cref="InvalidRequestException">It lies beyond any scene, or is larger.</exception>
    public static void Add(MeshBuilder builder, LocalFrame frame, TerrainGrid ground, Prop prop, string name)
    {
        GeoPoint at = prop.Position;
        LocalPoint foot = frame.ToLocal(new GeoPosition(
            at.LatitudeDegrees, at.LongitudeDegrees, prop.BaseHeightMetres!.Value, VerticalReference.MeanSeaLevel));
        Triangulation.CheckNear(
            nameof(Scene.Props), name, foot.EastMetres, foot.NorthMetres, foot.UpMetres,
            prop.LengthMetres, prop.WidthMetres, prop.HeightMetres);
        (double east, double north) = Trigonometry.SinCos(prop.OrientationDegrees * Math.PI / 180);
        LocalVector ahead = frame.ToLocalDirection(at, new LocalVector(east, north, 0));
        double length = Math.Sqrt((ahead.East * ahead.East) + (ahead.North * ahead.North));
        var body = new Body(
            builder, ground, foot, ahead.East / length, ahead.North / length, prop.LengthMetres, prop.WidthMetres, prop.HeightMetres);

        switch (prop.Kind)
        {
            case PropKind.Tree:
                AddTree(body);
                break;
            case PropKind.Car:
                AddVehicle(body);
                break;
            case PropKind.WindTurbine:
                AddTurbine(body);
                break;
            case PropKind.Windmill:
                AddWindmill(body);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(prop), prop.Kind, "An unknown kind of object.");
        }
    }

    /// <summary>Adds a vehicle in the shape of a parked car.</summary>
    /// <param name="builder">Takes the surfaces.</param>
    /// <param name="ground">The terrain it stands on.</param>
    /// <param name="foot">Middle of its underside in the scene's frame.</param>
    /// <param name="ahead">Its direction in the scene's frame, east and north, length 1.</param>
    /// <param name="size">Its size.</param>
    /// <returns>A height below which the ground hides it from every side. Its shape reaches farther down.</returns>
    /// <exception cref="InvalidRequestException">It lies beyond any scene, or is larger.</exception>
    public static double AddVehicle(
        MeshBuilder builder, TerrainGrid ground, LocalPoint foot, (double East, double North) ahead, TargetSize size)
    {
        Triangulation.CheckNear(
            nameof(Target.States), "a moving vehicle", foot.EastMetres, foot.NorthMetres, foot.UpMetres,
            size.LengthMetres, size.WidthMetres, size.HeightMetres);
        var body = new Body(
            builder, ground, foot, ahead.East, ahead.North, size.LengthMetres, size.WidthMetres, size.HeightMetres);
        AddVehicle(body);
        return Math.Min(foot.UpMetres, body.LowestGround());
    }

    private static void AddVehicle(in Body body) => body.Box(SurfaceClass.Metal, 1, -body.Sink, body.Height);

    // A trunk, and a crown of two pyramids with six sides, widest a little below the middle.
    private static void AddTree(in Body body)
    {
        body.Box(SurfaceClass.Tree, 0.1, -body.Sink, 0.35 * body.Height);
        body.Round(SurfaceClass.Tree, 6, 0, 0.2 * body.Height, 1, 0.45 * body.Height);
        body.Round(SurfaceClass.Tree, 6, 1, 0.45 * body.Height, 0, body.Height);
    }

    // Width is the rotor's diameter, height its highest point, length the depth of the housing.
    private static void AddTurbine(in Body body)
    {
        double radius = Math.Min(body.Width / 2, 0.45 * body.Height);
        double hub = body.Height - radius;
        double mast = 0.04 * hub;
        Body tower = body with { Length = mast, Width = mast };
        tower.Round(SurfaceClass.Metal, 8, 1, -tower.Sink, 0.6, hub);
        Body housing = body with { Width = mast };
        housing.Box(SurfaceClass.Metal, 1, hub - (mast / 2), hub + (mast / 2));
        body.Blades(3, 0.05 * radius, radius, hub, (body.Length / 2) + 0.1);
    }

    // Length and width are those of the tower, height is the highest point of the sails.
    private static void AddWindmill(in Body body)
    {
        double hub = 0.6 * body.Height;
        body.Round(SurfaceClass.Concrete, 8, 1, -body.Sink, 0.8, hub);
        body.Round(SurfaceClass.Roof, 8, 0.8, hub, 0, 0.75 * body.Height);
        body.Blades(4, 0.1 * body.Height, body.Height - hub, hub, (body.Length / 2) + 0.1);
    }

    /// <summary>The place, direction and size of an object.</summary>
    private readonly record struct Body(
        MeshBuilder Builder, TerrainGrid Ground, LocalPoint Foot, double AheadEast, double AheadNorth,
        double Length, double Width, double Height)
    {
        /// <summary>
        /// How far an object reaches into the ground, so that no gap opens below it on a slope: at least to the lowest
        /// corner of the terrain cells it stands on.
        /// </summary>
        public double Sink => Math.Max(0.25 * Math.Max(Length, Width), Foot.UpMetres - LowestGround());

        /// <summary>Adds a box over the given share of length and width.</summary>
        public void Box(SurfaceClass material, double share, double from, double to)
        {
            double ahead = share * Length / 2;
            double left = share * Width / 2;
            Span<(double Ahead, double Left)> plan = [(ahead, -left), (ahead, left), (-ahead, left), (-ahead, -left)];
            Shell(material, plan, plan, from, to);
        }

        /// <summary>Adds a round body between two heights that covers a share of length and width at each.</summary>
        public void Round(SurfaceClass material, int sides, double lowShare, double from, double highShare, double to)
        {
            // The corners reach the full length; the widest pair of them is stretched to the full width.
            double widest = 0;
            for (int i = 0; i < sides; i++)
            {
                widest = Math.Max(widest, Math.Sin(2 * Math.PI * i / sides));
            }

            Span<(double, double)> low = stackalloc (double, double)[sides];
            Span<(double, double)> high = stackalloc (double, double)[sides];
            for (int i = 0; i < sides; i++)
            {
                (double sine, double cosine) = Trigonometry.SinCos(2 * Math.PI * i / sides);
                (double ahead, double left) = (cosine * Length / 2, sine / widest * Width / 2);
                low[i] = (lowShare * ahead, lowShare * left);
                high[i] = (highShare * ahead, highShare * left);
            }

            Shell(material, low, high, from, to);
        }

        /// <summary>Adds flat blades around a hub, across the direction, the first one upright.</summary>
        public void Blades(int count, double width, double radius, double hub, double ahead)
        {
            for (int i = 0; i < count; i++)
            {
                (double sine, double cosine) = Trigonometry.SinCos(2 * Math.PI * i / count);
                Body body = this;
                Vector3 At(double side, double out_) => body.Place(
                    ahead, (side * cosine) - (out_ * sine), hub + (out_ * cosine) + (side * sine));
                Builder.Polygon(
                    SurfaceClass.Metal, At(-width / 2, 0), At(-width / 2, radius), At(width / 2, radius), At(width / 2, 0));
            }
        }

        /// <summary>Lowest corner of the terrain cells it stands on; infinite if none has a height.</summary>
        public double LowestGround()
        {
            TerrainLayout layout = Ground.Layout;
            double reach = Math.Sqrt((Length * Length) + (Width * Width)) / 2;
            (int west, int east) = Corners(Foot.EastMetres - layout.WestMetres, layout.Columns);
            (int south, int north) = Corners(Foot.NorthMetres - layout.SouthMetres, layout.Rows);
            ReadOnlySpan<float> heights = Ground.Heights.Span;
            double lowest = double.PositiveInfinity;
            for (int row = south; row <= north; row++)
            {
                for (int column = west; column <= east; column++)
                {
                    // False for NaN, a height without data.
                    float height = heights[(row * layout.Columns) + column];
                    lowest = height < lowest ? height : lowest;
                }
            }

            return lowest;

            (int First, int Last) Corners(double middle, int count) => (
                (int)Math.Clamp(Math.Floor((middle - reach) / layout.SpacingMetres), 0, count - 1),
                (int)Math.Clamp(Math.Ceiling((middle + reach) / layout.SpacingMetres), 0, count - 1));
        }

        // Walls between two rings of equal count, counter-clockwise seen from above, and the lid.
        private void Shell(
            SurfaceClass material, ReadOnlySpan<(double Ahead, double Left)> low,
            ReadOnlySpan<(double Ahead, double Left)> high, double from, double to)
        {
            Span<Vector3> lid = stackalloc Vector3[high.Length];
            for (int i = 0; i < low.Length; i++)
            {
                int next = i + 1 < low.Length ? i + 1 : 0;
                lid[i] = Place(high[i].Ahead, high[i].Left, to);
                Builder.Polygon(
                    material, Place(low[i].Ahead, low[i].Left, from), Place(low[next].Ahead, low[next].Left, from),
                    Place(high[next].Ahead, high[next].Left, to), lid[i]);
            }

            Builder.Polygon(material, lid);
        }

        private Vector3 Place(double ahead, double left, double up) => new(
            (float)(Foot.EastMetres + (ahead * AheadEast) - (left * AheadNorth)),
            (float)(Foot.NorthMetres + (ahead * AheadNorth) + (left * AheadEast)),
            (float)(Foot.UpMetres + up));
    }
}
