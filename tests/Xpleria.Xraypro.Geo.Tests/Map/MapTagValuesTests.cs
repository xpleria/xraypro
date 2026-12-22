using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class MapTagValuesTests
{
    [Theory]
    [InlineData("12.5", 12.5)]
    [InlineData("12.5 m", 12.5)]
    [InlineData("12'6\"", 3.81)]
    [InlineData("1000", 1000)]
    public void HeightAcceptsDocumentedFormats(string value, double expected)
    {
        var notices = new NoticeCounts();
        Assert.Equal(expected, MapTagValues.Height(value, notices)!.Value, 8);
        Assert.Empty(notices.ToNotices());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1000.1")]
    [InlineData("-1")]
    [InlineData("12 ft")]
    [InlineData("12'12\"")]
    [InlineData("NaN")]
    [InlineData("1,2")]
    public void InvalidHeightIsSkippedAndCounted(string value)
    {
        var notices = new NoticeCounts();
        Assert.Null(MapTagValues.Height(value, notices));
        Assert.Equal(1, notices.Count("map.tag.invalid"));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("200", 200)]
    public void LevelsAcceptsWholeNumbersInRange(string value, int expected)
    {
        var notices = new NoticeCounts();
        Assert.Equal(expected, MapTagValues.Levels(value, notices));
        Assert.Empty(notices.ToNotices());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("201")]
    [InlineData("1.5")]
    [InlineData("one")]
    public void InvalidLevelsAreSkippedAndCounted(string value)
    {
        var notices = new NoticeCounts();
        Assert.Null(MapTagValues.Levels(value, notices));
        Assert.Equal(1, notices.Count("map.tag.invalid"));
    }

    [Fact]
    public void MissingValuesAreNotCounted()
    {
        var notices = new NoticeCounts();
        Assert.Null(MapTagValues.Height(null, notices));
        Assert.Null(MapTagValues.Levels(null, notices));
        Assert.Empty(notices.ToNotices());
    }
}
