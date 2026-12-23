using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;
using Xunit;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

public sealed class HeightRuleTests
{
    private static readonly MapPolygon Area = new() { Outer = [] };
    private static ImmutableArray<PlanePoint> Rectangle(float w, float h) =>
        [new(0, 0), new(w, 0), new(w, h), new(0, h)];

    [Theory]
    [InlineData("house", 10, 14, 3, 12.5, ValueOrigin.Tagged, 12.5)]
    [InlineData("house", 10, 14, 3, 20.0, ValueOrigin.Tagged, 20.0)]
    [InlineData("house", 10, 14, 3, null, ValueOrigin.DerivedFromLevels, 12.5)]
    [InlineData("house", 10, 14, null, null, ValueOrigin.Estimated, 9.5)]
    [InlineData("office", 20, 30, 4, null, ValueOrigin.DerivedFromLevels, 14.0)]
    [InlineData("yes", 5, 5, null, null, ValueOrigin.Estimated, 3.0)]
    [InlineData("garage", 6, 10, null, null, ValueOrigin.Estimated, 3.0)]
    public void WorkedHeightExamples(string type, float w, float h, int? levels, double? tagged,
        ValueOrigin origin, double expected)
    {
        MapBuilding b = new() { Id = new("test"), Area = Area, Levels = levels, HeightMetres = tagged };
        HeightResult result = HeightRule.Apply(b, type, Rectangle(w, h), 0, "test", new NoticeCounts());
        Assert.InRange(result.TopUpMetres.Value, expected - 0.01, expected + 0.01);
        Assert.Equal(origin, result.TopUpMetres.Origin);
        Assert.Equal("height/1", result.TopUpMetres.Method);
        Assert.Null(result.TopUpMetres.StandardError);
    }

    [Fact]
    public void RoofHeightWithoutShapeImpliesGable()
    {
        MapBuilding b = new() { Id = new("test"), Area = Area, Levels = 2, RoofHeightMetres = 4 };
        HeightResult r = HeightRule.Apply(b, "house", Rectangle(10, 14), 0, "test", new NoticeCounts());
        Assert.Equal((10f, ValueOrigin.DerivedFromLevels), (r.TopUpMetres.Value, r.TopUpMetres.Origin));
        Assert.Equal(RoofShape.Gabled, r.Roof.Value);
        Assert.Equal(ValueOrigin.Estimated, r.Roof.Origin);
    }

    [Fact]
    public void TaggedRoofCanExceedHalfTaggedHeight()
    {
        MapBuilding b = new() { Id = new("test"), Area = Area, HeightMetres = 10, Roof = RoofShape.Gabled, RoofHeightMetres = 7 };
        HeightResult r = HeightRule.Apply(b, "house", Rectangle(10, 14), 0, "test", new NoticeCounts());
        Assert.Equal((10f, ValueOrigin.Tagged), (r.TopUpMetres.Value, r.TopUpMetres.Origin));
        Assert.Equal(7, r.RoofHeightMetres.Value);
    }

    [Fact]
    public void TaggedPartUndersideAndHeightAreRelativeToBase()
    {
        MapBuilding b = new() { Id = new("test"), Area = Area, HeightMetres = 9, MinHeightMetres = 6 };
        HeightResult r = HeightRule.Apply(b, "house", Rectangle(10, 14), 100, "test", new NoticeCounts());
        Assert.Equal((109f, ValueOrigin.Tagged), (r.TopUpMetres.Value, r.TopUpMetres.Origin));
        Assert.Equal(106, r.UndersideUpMetres!.Value.Value);
    }

    [Fact]
    public void TaggedHeightWinsOverUndersideFromLevels()
    {
        MapBuilding b = new() { Id = new("test"), Area = Area, HeightMetres = 5, MinLevel = 2 };
        NoticeCounts counts = new();
        HeightResult r = HeightRule.Apply(b, "house", Rectangle(10, 14), 0, "test", counts);
        Assert.Equal(2, r.UndersideUpMetres!.Value.Value);
        Assert.Equal(ValueOrigin.Estimated, r.UndersideUpMetres.Value.Origin);
        Assert.Equal(1, counts.Count("height.underside-adjusted"));
    }

    [Fact]
    public void RoofTagOverridesGarageDefault()
    {
        MapBuilding b = new() { Id = new("test"), Area = Area, Roof = RoofShape.Gabled };
        HeightResult r = HeightRule.Apply(b, "garage", Rectangle(6, 10), 0, "test", new NoticeCounts());
        Assert.Equal(RoofShape.Gabled, r.Roof.Value);
        Assert.Equal(ValueOrigin.Tagged, r.Roof.Origin);
        Assert.True(r.RoofHeightMetres.Value > 0);
    }
}
