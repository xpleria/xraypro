using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

public sealed class GeometryTests
{
    [Fact]
    public void Ray_and_hit_have_the_planned_sizes()
    {
        Assert.Equal(32, System.Runtime.CompilerServices.Unsafe.SizeOf<Ray>());
        Assert.Equal(16, System.Runtime.CompilerServices.Unsafe.SizeOf<RayHit>());
    }

    [Fact]
    public void Faulty_triangles_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new RayGeometry(new Vector3[3], new uint[] { 0, 1 }));
        Assert.Throws<ArgumentException>(() => new RayGeometry(new Vector3[3], new uint[] { 0, 1, 3 }));
        Assert.Throws<ArgumentException>(() => new RayGeometry(new Vector3[] { new(0, float.NaN, 0) }, default));
    }

    [Fact]
    public void Faulty_terrain_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new HeightField(default, 1, 2, 2, new float[8]));
        Assert.Throws<ArgumentException>(() => new HeightField(default, 1, 1, 1, new float[] { 0, 0, 0, float.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() => new HeightField(new(float.NaN, 0), 1, 1, 1, new float[4]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HeightField(default, 0, 1, 1, new float[4]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HeightField(default, 1, 0, 1, new float[2]));
    }
}
