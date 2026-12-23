using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tests.Imaging;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>The reflected part of an image is the difference of two images, with and without reflections.</summary>
public sealed class ReflectedPartTests
{
    [Fact]
    public async Task WithoutAWallThatReflectsBothImagesAreTheSame()
    {
        // A box of 20 x 20 m, square to the beam, in the middle of 60 x 60 m of uneven ground. It reflects only in its own rows.
        SarImage direct = await Render(0);
        SarImage whole = await Render(100);
        Assert.Equal((60, 60), (whole.Grid.Rows, whole.Grid.Columns));
        Assert.Equal((whole.Grid.Rows, whole.Grid.Columns), (direct.Grid.Rows, direct.Grid.Columns));
        Assert.Equal(whole.Grid.Corners.Corners, direct.Grid.Corners.Corners);
        int brighter = 0;
        for (int row = 0; row < whole.Grid.Rows; row++)
        {
            for (int column = 0; column < whole.Grid.Columns; column++)
            {
                int i = (row * whole.Grid.Columns) + column;
                float reflected = whole.Intensity.Span[i] - direct.Intensity.Span[i];
                if (row is < 18 or > 41)
                {
                    Assert.True(reflected == 0, $"{reflected} in row {row}, column {column}");
                }

                Assert.True(reflected >= 0, $"{reflected} in row {row}, column {column}");
                brighter += reflected > 1 ? 1 : 0;
            }
        }

        Assert.InRange(brighter, 18, 80);
    }

    private static async Task<SarImage> Render(double reflection)
    {
        var target = new GeoPoint(50, 9);
        GeoPoint below = Geodesy.From(target, 270, 3000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = target, SwathWidthMetres = 60 }, radar, 0).Value;
        var heights = new float[41 * 41];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = (float)(0.5 * Math.Sin(i));
        }

        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)), Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-500, -500, 25, 41, 41), heights, new VerticalDatum("test")),
        };
        parts.Solids.Add(LineTracerTests.Box(-10, 10, -10, 10, 10));
        var imager = new SarImager(
            new FixedSceneSource(Scene.Create(parts)), options: SarImagerTests.Plain with { MaxReflectionMetres = reflection });
        return await imager.RenderAsync(
            new SarRequest { Area = area, PixelSpacingMetres = 1, ResolutionMetres = 0 }, TestContext.Current.CancellationToken);
    }
}
