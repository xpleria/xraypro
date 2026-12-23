using System.Runtime.InteropServices;
using System.Text.Json;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.World.Props;
using static Xpleria.Xraypro.Geo.Tests.Scenes.MadePlace;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

public sealed class SceneThreadsTests
{
    private static MapData Place() => new()
    {
        Buildings =
        [
            .. from x in Enumerable.Range(-4, 9) from y in Enumerable.Range(-4, 5)
               select Building(FormattableString.Invariant($"osm:way/{((x + 4) * 10) + y + 5}"), 6 + ((x + y + 8) % 5),
                   Box((x * 30) - 8, (y * 30) - 6, (x * 30) + 8, (y * 30) + 6)),
        ],
        Areas =
        [
            new MapArea
            {
                Id = new FeatureId("osm:way/900"), Kind = MapAreaKind.LandCover, Class = SurfaceClass.Tree,
                Area = new MapPolygon { Outer = Box(-150, 40, 150, 90) },
            },
        ],
        Water = [new WaterBody(new FeatureId("osm:way/901"), WaterKind.Standing, Box(-120, 100, 120, 140))],
    };

    // As ground, and as a surface model from which the ground is estimated.
    [Theory]
    [InlineData(ElevationKind.Ground)]
    [InlineData(ElevationKind.Surface)]
    public async Task AWholeSceneHasTheSameBitsForAnyNumberOfThreads(ElevationKind kind)
    {
        string one = await Bits(1);

        Assert.Equal(one, await Bits(2));
        Assert.Equal(one, await Bits(-1));

        async Task<string> Bits(int threads)
        {
            var map = new MadeMap("map", Place());
            var source = new GeoSceneSource(
                map, [new Ground(Credit("heights"), (x, y) => 400 + (0.05 * x) + (3 * Math.Sin(x / 9) * Math.Cos(y / 11)), kind)],
                props: new PropSource(7, map))
            { Threads = threads };
            Scene scene = await source.GetSceneAsync(
                new SceneRequest
                {
                    Frame = new LocalFrame(new GeoPosition(48, 9, 400, VerticalReference.MeanSeaLevel)),
                    RequestedArea = SceneFootprint.FromQuad(new GeoQuad(At(-150, -150), At(150, -150), At(150, 150), At(-150, 150))),
                    LoadedArea = GeoBounds.From(Box(-180, -180, 180, 180)),
                    SmallestDetailMetres = 1,
                    Time = Noon,
                },
                TestContext.Current.CancellationToken);
            Assert.True(scene.Solids.Length > 40);
            Assert.NotEmpty(scene.Props);
            Assert.NotEmpty(scene.Surfaces);
            return string.Join('\n',
                Convert.ToHexString(MemoryMarshal.AsBytes(scene.Terrain.Heights.Span)),
                JsonSerializer.Serialize(scene.Solids), JsonSerializer.Serialize(scene.Surfaces),
                JsonSerializer.Serialize(scene.Props), JsonSerializer.Serialize(scene.Report.Notices),
                JsonSerializer.Serialize(scene.Credits));
        }
    }
}
