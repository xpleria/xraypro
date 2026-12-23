using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

public sealed class NoticeCountsTests
{
    [Theory]
    [InlineData(1, "1 map tag value could not be read")]
    [InlineData(2, "2 map tag values could not be read")]
    public void TheWordingFollowsTheNumber(int rejected, string expected)
    {
        var notices = new NoticeCounts();
        for (int i = 0; i < rejected; i++)
        {
            Assert.Null(MapTagValues.Height("12 ft", notices));
        }

        Assert.Equal(expected, Assert.Single(notices.ToNotices()).Text);
    }
}
