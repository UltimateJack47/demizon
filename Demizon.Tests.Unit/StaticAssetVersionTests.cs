using System.Text.RegularExpressions;
using Demizon.Tests.Unit.Infrastructure;

namespace Demizon.Tests.Unit;

/// <summary>
/// Vlastní css a js v <c>_Layout.cshtml</c> mají v adrese verzi podle obsahu, jinak by prohlížeč
/// po nasazení držel staré.
/// </summary>
[Collection("WebHost")]
public class StaticAssetVersionTests(AuthApiFactory factory)
{
    [Fact]
    public async Task Vlastni_css_a_js_maji_verzi_a_nactou_se()
    {
        using var client = factory.CreateClient();
        var page = await client.GetStringAsync("/Login");

        var own = Regex.Matches(page, @"(?:href|src)=""(/?(?:css|js)/[^""]+)""")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.Contains(own, url => url.Contains("css/site.css"));
        Assert.Contains(own, url => url.Contains("js/sign-in.js"));
        Assert.All(own, url => Assert.Matches(@"\?v=[\w-]{20,}$", url));
        foreach (var url in own)
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, $"{url}: {response.StatusCode}");
        }
    }
}
