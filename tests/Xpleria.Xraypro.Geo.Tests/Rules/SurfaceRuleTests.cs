using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

public sealed class SurfaceRuleTests
{
    [Theory]
    [InlineData("motorway", 12)]
    [InlineData("primary", 8)]
    [InlineData("residential", 5.5)]
    [InlineData("footway", 2)]
    [InlineData("primary_link", 5)]
    public void RoadWidthsFollowTable(string roadClass, double expected)
    {
        MapWay way = new() { Id = new("way"), Kind = MapWayKind.Road, Class = roadClass,
            Line = [new(0, 0), new(0, 10)] };
        SurfacePatch patch = Assert.Single(SurfaceRule.Build(new MapData { Ways = [way] }, Convert, new NoticeCounts()));
        Assert.Equal(expected, Math.Abs(patch.Outline[0].NorthMetres - patch.Outline[1].NorthMetres), 4);
        Assert.Equal(ValueOrigin.Estimated, patch.OutlineOrigin);
    }

    [Fact]
    public void BridgeAndTunnelAreNotGroundSurfaces()
    {
        MapWay bridge = new() { Id = new("bridge"), Kind = MapWayKind.Road, Class = "primary", Bridge = true, Line = [new(0, 0), new(0, 10)] };
        MapWay tunnel = new() { Id = new("tunnel"), Kind = MapWayKind.Road, Class = "primary", Tunnel = true, Line = [new(0, 0), new(0, 10)] };
        Assert.Empty(SurfaceRule.Build(new MapData { Ways = [bridge, tunnel] }, Convert, new NoticeCounts()));
    }

    [Theory]
    [InlineData(false, "1 built-up area is not used as such; only the buildings mapped in it are shown, for example town.")]
    [InlineData(true, "1 built-up area is not used as such, for example town.")]
    public void ABuiltUpAreaThatIsNotUsedIsSaid(bool onSurfaceModel, string expected)
    {
        MapArea town = new()
        {
            Id = new("town"), Kind = MapAreaKind.LandCover, Class = SurfaceClass.BuiltUp,
            Area = new() { Outer = [new(0, 0), new(0, 10), new(10, 10), new(10, 0)] },
        };
        var counts = new NoticeCounts();
        Assert.Empty(SurfaceRule.Build(new MapData { Areas = [town] }, Convert, counts, onSurfaceModel: onSurfaceModel));
        Assert.Equal(expected, Assert.Single(counts.ToNotices()).Text);
    }

    private static PlanePoint Convert(GeoPoint p) => new((float)p.LongitudeDegrees, (float)p.LatitudeDegrees);
}
