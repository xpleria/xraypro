using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>
/// An invented town on rolling ground: terrain at 1 m with slopes of about 5 degrees (standard deviation), and 741
/// buildings per square kilometre with 42 triangles each. The centre of the area is the origin.
/// </summary>
internal sealed class Town
{
    /// <summary>No surface is higher.</summary>
    public const float Top = 60;

    private const int BuildingsPerSquareKilometre = 741;

    // Margins around the image as assumed in the design: 200 m towards the radar, 100 m on the other sides.
    private const int NearMargin = 200;
    private const int Margin = 100;

    private Town(int side, RayGeometry geometry)
    {
        Side = side;
        Geometry = geometry;
    }

    /// <summary>Side of the imaged square in metres.</summary>
    public int Side { get; }

    public RayGeometry Geometry { get; }

    public static Town Create(int side)
    {
        var random = new Random(1);
        int columns = side + NearMargin + Margin;
        int rows = side + 2 * Margin;
        var origin = new Vector2(-side / 2 - NearMargin, -side / 2 - Margin);
        var heights = new float[(rows + 1) * (columns + 1)];
        for (int row = 0; row <= rows; row++)
        {
            for (int column = 0; column <= columns; column++)
            {
                heights[row * (columns + 1) + column] =
                    Ground(origin.X + column, origin.Y + row) + 0.1f * (random.NextSingle() - 0.5f);
            }
        }

        var vertices = new List<Vector3>();
        var indices = new List<uint>();
        int count = (int)((long)BuildingsPerSquareKilometre * rows * columns / 1_000_000);
        for (int i = 0; i < count; i++)
        {
            var place = new Vector2(
                origin.X + 30 + random.NextSingle() * (columns - 60), origin.Y + 30 + random.NextSingle() * (rows - 60));
            float angle = random.NextSingle() * MathF.PI;
            var along = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var across = new Vector2(-along.Y, along.X);
            float foot = Ground(place.X, place.Y) - 2;
            AddHouse(vertices, indices, place, along, new(12, 9), foot, 8 + 4 * random.NextSingle(), 4);
            AddHouse(vertices, indices, place + 7 * across, across, new(6, 5), foot, 6, 2);
            AddHouse(vertices, indices, place + 14 * along, along, new(6, 3), foot, 4.5f, 0.5f);
        }

        return new Town(side, new RayGeometry(
            vertices.ToArray(), indices.ToArray(), new HeightField(origin, 1, rows, columns, heights)));
    }

    private static float Ground(float east, float north) =>
        12 * MathF.Sin(east / 100 + 0.5f) + 12 * MathF.Sin(north / 110) + 3 * MathF.Sin((east + north) / 45);

    /// <summary>Four walls, two gables and two roof faces: 14 triangles.</summary>
    private static void AddHouse(
        List<Vector3> vertices, List<uint> indices, Vector2 centre, Vector2 along, Vector2 size, float foot, float wall, float roof)
    {
        uint first = (uint)vertices.Count;
        Vector2 a = along * size.X / 2;
        Vector2 b = new Vector2(-along.Y, along.X) * size.Y / 2;
        Vector2[] corners = [centre - a - b, centre + a - b, centre + a + b, centre - a + b];
        vertices.AddRange(corners.Select(corner => new Vector3(corner, foot)));
        vertices.AddRange(corners.Select(corner => new Vector3(corner, foot + wall)));
        vertices.Add(new Vector3(centre - a, foot + wall + roof));
        vertices.Add(new Vector3(centre + a, foot + wall + roof));
        ReadOnlySpan<uint> faces =
        [
            0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
            4, 5, 9, 4, 9, 8, 6, 7, 8, 6, 8, 9, 5, 6, 9, 7, 4, 8,
        ];
        foreach (uint corner in faces)
        {
            indices.Add(first + corner);
        }
    }
}
