using Gadbad.Faults;

namespace Gadbad.Tests;

public class PathPatternTests
{
    [Theory]
    [InlineData("/**", "/", true)]
    [InlineData("/**", "/anything/at/all", true)]
    [InlineData("/api/orders", "/api/orders", true)]
    [InlineData("/api/orders", "/API/Orders", true)]
    [InlineData("/api/orders", "/api/orders/7", false)]
    [InlineData("/api/orders/**", "/api/orders", true)]
    [InlineData("/api/orders/**", "/api/orders/7/items", true)]
    [InlineData("/api/orders/**", "/api/orders-old", false)]
    [InlineData("/orders/*/track", "/orders/7/track", true)]
    [InlineData("/orders/*/track", "/orders/7/8/track", false)]
    [InlineData("/**/track", "/orders/7/8/track", true)]
    [InlineData("/file.json", "/fileXjson", false)]
    [InlineData("/a+(b)", "/a+(b)", true)]
    public void Matches_paths(string pattern, string path, bool expected) =>
        Assert.Equal(expected, new PathPattern(pattern).Matches(path));
}
