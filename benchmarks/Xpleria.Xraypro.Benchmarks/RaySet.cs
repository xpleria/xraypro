using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>The kinds of rays that an image needs.</summary>
public enum RayKind
{
    /// <summary>From the radar to the ground, in the order of an image line.</summary>
    First,

    /// <summary>From the hits of the first rays, mirrored at the surface.</summary>
    Reflected,

    /// <summary>From the hits of the reflected rays to the radar; only asks whether the way is free.</summary>
    Return,
}

/// <summary>Batches of rays spread evenly over an image with pixels of 0.5 m, seen from 3,000 m above and 10 km away.</summary>
internal static class RaySet
{
    public const int BatchSize = 32_768;
    public const int Batches = 32;

    private const double RadarHeight = 3000;
    private const double RadarDistance = 10_000;
    private const double Spacing = 0.25;
    private const float Reach = 500;

    /// <summary>Distance from a surface at which the next ray starts, in metres.</summary>
    private const float Gap = 0.01f;

    public static async Task<Ray[]> CreateAsync(Town town, IRayScene scene, RayKind kind)
    {
        Ray[] first = FirstRays(town);
        if (kind == RayKind.First)
        {
            return first;
        }

        Ray[] reflected = await FollowAsync(town, scene, first, (ray, _, normal) => Vector3.Reflect(ray.Direction, normal));
        return kind == RayKind.Reflected
            ? reflected
            : await FollowAsync(town, scene, reflected, (_, start, _) => Radar(start.Y) - start);
    }

    /// <summary>Starts a ray at the hit of each given ray. The function gets the ray, the start and the normal.</summary>
    private static async Task<Ray[]> FollowAsync(
        Town town, IRayScene scene, Ray[] before, Func<Ray, Vector3, Vector3, Vector3> direction)
    {
        var hits = new RayHit[before.Length];
        await scene.TraceAsync(before, hits, RayQuery.Nearest, CancellationToken.None);
        int last = Array.FindIndex(hits, hit => !hit.IsMiss);
        var rays = new Ray[before.Length];
        for (int i = 0; i < rays.Length; i++)
        {
            // A ray that hit nothing has no successor; the hit before it is used again.
            last = hits[i].IsMiss ? last : i;
            Ray ray = before[last];
            Vector3 normal = Normal(town.Geometry, hits[last].PrimitiveId);
            normal = Vector3.Dot(normal, ray.Direction) > 0 ? -normal : normal;
            Vector3 start = ray.Origin + hits[last].Distance * ray.Direction + Gap * normal;
            rays[i] = new Ray(start, 0, Vector3.Normalize(direction(ray, start, normal)), Reach);
        }

        return rays;
    }

    /// <summary>The radar at the time of the image line at this position.</summary>
    private static Vector3 Radar(float north) => new(-(float)RadarDistance, north, (float)RadarHeight);

    private static Ray[] FirstRays(Town town)
    {
        int perLine = (int)(town.Side / Spacing);
        var rays = new Ray[Batches * BatchSize];
        for (int i = 0; i < rays.Length; i++)
        {
            int batch = i / BatchSize;
            long number = (long)batch * perLine / Batches * perLine + i % BatchSize;
            double north = (number / perLine + 0.5) * Spacing - town.Side / 2.0;
            double across = RadarDistance + (number % perLine + 0.5) * Spacing - town.Side / 2.0;
            double length = Math.Sqrt(across * across + RadarHeight * RadarHeight);

            // The ray starts where it comes below the highest top, as the design asks.
            double entry = (RadarHeight - Town.Top) / RadarHeight;
            var origin = new Vector3((float)(across * entry - RadarDistance), (float)north, Town.Top);
            var direction = new Vector3((float)(across / length), 0, (float)(-RadarHeight / length));
            rays[i] = new Ray(origin, 0, Vector3.Normalize(direction), Reach);
        }

        return rays;
    }

    private static Vector3 Normal(RayGeometry geometry, uint primitive)
    {
        uint triangles = (uint)geometry.Indices.Length / 3;
        Vector3 a, b, c;
        if (primitive < triangles)
        {
            ReadOnlySpan<uint> corners = geometry.Indices.Span.Slice((int)(3 * primitive), 3);
            a = geometry.Vertices.Span[(int)corners[0]];
            b = geometry.Vertices.Span[(int)corners[1]];
            c = geometry.Vertices.Span[(int)corners[2]];
        }
        else
        {
            HeightField field = geometry.Terrain!;
            int cell = (int)((primitive - triangles) / 2);
            int row = cell / field.Columns, column = cell % field.Columns;
            bool lower = (primitive - triangles) % 2 == 0;
            a = Corner(field, row, column);
            b = lower ? Corner(field, row, column + 1) : Corner(field, row + 1, column + 1);
            c = lower ? Corner(field, row + 1, column + 1) : Corner(field, row + 1, column);
        }

        return Vector3.Normalize(Vector3.Cross(b - a, c - a));
    }

    private static Vector3 Corner(HeightField field, int row, int column) => new(
        field.Origin.X + column * field.Spacing,
        field.Origin.Y + row * field.Spacing,
        field.Heights.Span[row * (field.Columns + 1) + column]);
}
