namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>What a ray hit. After <see cref="RayQuery.AnyHit"/> only <see cref="IsMiss"/> is valid.</summary>
/// <param name="Distance">Distance from the ray's origin in metres; positive infinity for a miss.</param>
/// <param name="PrimitiveId">Number of the triangle within its scene; triangles of the geometry first, then the terrain.</param>
/// <param name="U">Weight of the triangle's second corner.</param>
/// <param name="V">Weight of the triangle's third corner.</param>
public readonly record struct RayHit(float Distance, uint PrimitiveId, float U, float V)
{
    /// <summary>The <see cref="PrimitiveId"/> of a miss.</summary>
    public const uint None = uint.MaxValue;

    /// <summary>Whether the ray hit nothing.</summary>
    public bool IsMiss => PrimitiveId == None;

    internal static RayHit Miss => new(float.PositiveInfinity, None, 0, 0);
}
