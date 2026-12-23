using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

public sealed class RayEstimateTests
{
    // The beam falls by 0.3 m per metre, 16.7 degrees. Ground that falls away needs more rays, ground that rises none.
    [Theory]
    [InlineData(0)]
    [InlineData(0.2)]
    [InlineData(-0.1)]
    [InlineData(-0.2)]
    [InlineData(-0.25)]
    [InlineData(-0.28)]
    public async Task TheFactorOfASlopeIsThatOfItsRays(double rise)
    {
        // Terrain cells smaller than the distance of the hits, so that neighbours lie in different triangles.
        ImageFrame frame = LineTracerTests.Frame;
        SceneMesh mesh = LineTracerTests.Mesh(0.4, (east, _) => rise * east);
        (double factor, double greatest) = RayEstimate.SlopeFactor(
            mesh.Geometry.Terrain!, frame, TestContext.Current.CancellationToken);
        (_, LineTracer tracer) = await LineTracerTests.Render(mesh, frame);
        double measured = (double)tracer.Rays / ((long)frame.RaysPerLine * frame.Lines);

        // Rays that miss the terrain, 400 m to each side, cost no more than themselves.
        double farthest = 400 * (0.3 + rise) / 0.3;
        double near = frame.StartAcrossMetres - frame.NearMarginMetres;
        double far = frame.StartAcrossMetres + frame.WidthMetres + frame.FarMarginMetres;
        double share = (Math.Min(far, farthest) - Math.Max(near, -farthest)) / (far - near);
        Assert.InRange(1 + (share * (factor - 1)), measured * 0.7, measured * 1.4);
        Assert.True(greatest >= factor);

        // Below 8.2 degrees nothing is halved.
        Assert.Equal(rise > -0.14, factor == 1);
    }

    [Fact]
    public async Task AnImageStopsAtItsLastRay()
    {
        ImageFrame frame = LineTracerTests.Frame;
        SceneMesh mesh = LineTracerTests.Mesh((_, _) => 0, LineTracerTests.Box(-20, 0, -10, 10, 20));
        long rays = (await LineTracerTests.Render(mesh, frame)).Tracer.Rays;
        Assert.Equal(rays, await Limited(rays));
        await Assert.ThrowsAsync<RequestTooLargeException>(() => Limited(rays - 1));

        async Task<long> Limited(long most)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(mesh.Geometry, ct);
            var budget = new RayBudget(most, frame.Rows);
            return await new BlockRenderer(
                () => new LineTracer(mesh, scene, frame, LineTracerTests.Brightness, 4096, budget: budget), 7)
                .RenderAsync(frame.Rows, frame.Columns, (_, _, _, _) => default, ct);
        }
    }
}
