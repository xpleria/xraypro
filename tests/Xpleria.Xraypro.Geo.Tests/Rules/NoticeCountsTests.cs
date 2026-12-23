using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

public sealed class NoticeCountsTests
{
    [Theory]
    [InlineData(1, "Some map details were ignored as unreadable (1 value).")]
    [InlineData(2, "Some map details were ignored as unreadable (2 values).")]
    public void TheWordingFollowsTheNumber(int rejected, string expected)
    {
        var notices = new NoticeCounts();
        for (int i = 0; i < rejected; i++)
        {
            Assert.Null(MapTagValues.Height("12 ft", notices));
        }

        Assert.Equal(expected, Assert.Single(notices.ToNotices()).Text);
    }

    [Theory]
    [InlineData("osm:way/10", "osm:way/9")]
    [InlineData("osm:way/9", "osm:way/10")]
    public void TheExampleIsTheSmallestIdentifierInAnyOrder(string first, string second)
    {
        var notices = new NoticeCounts();
        notices.Add("a", "{0} things", "{0} thing", example: first);
        notices.Add("a", "{0} things", "{0} thing");
        notices.Add("a", "{0} things", "{0} thing", example: second);

        Assert.Equal("3 things, for example osm:way/10.", Assert.Single(notices.ToNotices()).Text);
    }
}
