using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class FirstImage
{
    public static async Task<SarImage> RunAsync()
    {
        #region example
        // Level ground of 2 x 2 km around a place, with one building of 20 x 20 m, 15 m high.
        var place = new GeoPoint(50, 9);
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-1000, -1000, 1000, 3, 3), new float[9], new VerticalDatum("example")),
            Credits = CreditSet.None,
        };
        parts.Solids.Add(new Solid
        {
            Outline = [new(-10, -10), new(10, -10), new(10, 10), new(-10, 10)],
            BaseUpMetres = 0,
            TopUpMetres = Assumed(15f),
            Roof = Assumed(RoofShape.Flat),
            RoofHeightMetres = Assumed(0f),
        });
        var imager = new SarImager(new FixedSceneSource(Scene.Create(parts)));

        // The radar is 10 km to the west, 3 km high.
        GeoPoint below = Geodesy.From(place, 270, 10_000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        // An image of 200 x 200 m with pixels of 0.5 m.
        Resolved<SarArea> area = await imager.ResolveAsync(
            new SarInputs { CentrePoint = place, SwathWidthMetres = 200 }, radar);
        SarImage image = await imager.RenderAsync(new SarRequest { Area = area.Value, PixelSpacingMetres = 0.5 });

        await using FileStream file = File.Create("first-image.png");
        await PngWriter.WriteAsync(image, file);

        // Every value says where it comes from; these are made up.
        static Sourced<T> Assumed<T>(T value) => new(value, ValueOrigin.Estimated, "example", "example", null);
        #endregion

        return image;
    }
}
