using Gadbad.Proxy;

namespace Gadbad.Tests;

public class HeaderRulesTests
{
    [Theory]
    [InlineData("http://api:500/x?y=1", "http://proxy/x?y=1")]
    [InlineData("http://api:500", "http://proxy")]
    [InlineData("http://api:5000/x", "http://api:5000/x")]
    [InlineData("/x", "/x")]
    public void Rewrites_only_redirects_to_the_same_api(string location, string expected)
    {
        var headers = HeaderRules.ForClient([KeyValuePair.Create("Location", location)], new Uri("http://api:500/base"), "http://proxy");

        Assert.Equal(expected, HeaderRules.Find(headers, "location"));
    }
}
