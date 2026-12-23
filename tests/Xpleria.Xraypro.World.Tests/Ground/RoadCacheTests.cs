using Xpleria.Xraypro.World.Ground;

namespace Xpleria.Xraypro.World.Tests.Ground;

public sealed class RoadCacheTests
{
    [Fact]
    public void TheBytesStayWithinTheLimitAndTheOldestGoesFirst()
    {
        var cache = new RoadCache(100);
        var a = new CacheKey(0, 0, -1, 0);
        var b = new CacheKey(0, 0, -2, 0);
        var c = new CacheKey(0, 0, 0, 0);

        cache.Add(a, "a", 40);
        cache.Add(b, "b", 40);
        Assert.Equal("a", cache.Get(a));
        cache.Add(c, "c", 40);

        Assert.Equal(80, cache.Bytes);
        Assert.Null(cache.Get(b));
        Assert.Equal("a", cache.Get(a));
        cache.Add(a, "a", 90);
        Assert.Equal(90, cache.Bytes);
        Assert.Null(cache.Get(c));
    }
}
