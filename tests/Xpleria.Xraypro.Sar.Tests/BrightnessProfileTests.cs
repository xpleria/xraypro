using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Appearance;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>How bright surfaces are, and an application's own values for it.</summary>
public sealed class BrightnessProfileTests
{
    private sealed class Own(Func<SurfaceClass, double, double> echo, double share = 0.5, string name = "own/1") : IBrightnessProfile
    {
        public string Name => name;

        public double EchoPerBeamArea(SurfaceClass material, double cosine) => echo(material, cosine);

        public double ReflectedShare(SurfaceClass material) => share;
    }

    [Fact]
    public void ValuesOutOfRangeAreRefusedWithTheirPlace()
    {
        Assert.Contains("of Metal at 60 degrees is 1001;", Refused(new Own(
            (material, cosine) => material == SurfaceClass.Metal && Math.Abs(cosine - 0.5) < 1e-4 ? 1001 : 1)), StringComparison.Ordinal);
        Assert.Contains("at 90 degrees", Refused(new Own((_, cosine) => cosine == 0 ? -0.1 : 1)), StringComparison.Ordinal);
        Assert.Contains("at 0 degrees is NaN", Refused(new Own((_, _) => double.NaN)), StringComparison.Ordinal);
        Assert.Contains("ReflectedShare of UnknownGround is 1.5;", Refused(new Own((_, _) => 1, 1.5)), StringComparison.Ordinal);
        Refused(new Own((_, _) => 1, name: " "));
        Refused(null!);

        static string Refused(IBrightnessProfile profile) => Assert.Throws<InvalidRequestException>(
            () => new SarImager(new Nothing(), options: new SarOptions { Brightness = profile })).Message;
    }

    [Fact]
    public void ValuesBetweenTheCheckedAnglesAreCutOff()
    {
        // The angles that are checked get 1, all others something that no sum could hold.
        double given = 1;
        var brightness = new SurfaceBrightness(new Own((_, _) => given));
        foreach ((double value, double kept) in new[] { (1e30, 1000), (-5, 0), (double.NaN, 0), (0.25, 0.25) })
        {
            given = value;
            Assert.Equal(kept, brightness.PerArea(SurfaceClass.Soil, 0.7));
        }
    }

    [Fact]
    public void DefaultSettingsAreEqual() => Assert.Equal(new SarOptions(), new SarOptions());

    [Fact]
    public async Task AnOwnProfileMakesTheImageAndIsRecorded()
    {
        // Echo and beam area are both even here, so three times the value gives three times the brightness.
        SarImage one = await Render(1);
        SarImage three = await Render(3);
        Assert.Contains("own/1", three.Info.Profiles);
        Assert.DoesNotContain(new VisualBrightness().Name, three.Info.Profiles);
        Assert.True(one.Intensity.Span[0] > 0);
        for (int i = 0; i < one.Intensity.Length; i++)
        {
            Assert.Equal(3 * one.Intensity.Span[i], three.Intensity.Span[i], 1e-5f);
        }

        static async Task<SarImage> Render(double value)
        {
            var target = new GeoPoint(50, 9);
            GeoPoint below = Geodesy.From(target, 270, 3000).Point;
            var radar = new PlatformState(
                new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
                null, null, DateTimeOffset.UnixEpoch);
            SarArea area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = target, SwathWidthMetres = 30 }, radar, 0).Value;
            Scene scene = Scene.Create(new SceneParts
            {
                Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)), Credits = CreditSet.None,
                Terrain = GroundGrid.Create(new TerrainLayout(-500, -500, 500, 3, 3), new float[9], new VerticalDatum("test")),
            });
            var imager = new SarImager(
                new FixedSceneSource(scene), options: SarImagerTests.Plain with { Brightness = new Own((_, _) => value) });
            return await imager.RenderAsync(
                new SarRequest { Area = area, PixelSpacingMetres = 0.5 }, TestContext.Current.CancellationToken);
        }
    }

    private sealed class Nothing : ISceneSource
    {
        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();
    }
}
