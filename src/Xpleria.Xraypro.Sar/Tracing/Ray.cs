using System.Numerics;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>A ray in metres in the scene's local frame: east, north, up.</summary>
/// <param name="Origin">Where the ray starts.</param>
/// <param name="MinimumDistance">Hits count only beyond this distance; at least 0.</param>
/// <param name="Direction">Direction of length 1, within one part in a million.</param>
/// <param name="MaximumDistance">Hits count only before this distance; finite.</param>
public readonly record struct Ray(Vector3 Origin, float MinimumDistance, Vector3 Direction, float MaximumDistance);
