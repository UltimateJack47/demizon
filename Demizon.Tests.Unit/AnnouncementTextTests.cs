using Demizon.Mvc.Services.Announcements;

namespace Demizon.Tests.Unit;

/// <summary>Mobil má stejné pravidlo (<c>demizon_flutter/test/text_links_test.dart</c>), změna tady patří i tam.</summary>
public class AnnouncementTextTests
{
    [Theory]
    [InlineData("")]
    [InlineData("bez odkazu")]
    [InlineData("https://demizon.cz", "https://demizon.cz")]
    [InlineData("Přihláška: http://a.cz/x?y=1&z=2#c do pátku", "http://a.cz/x?y=1&z=2#c")]
    [InlineData("HTTPS://A.cz", "HTTPS://A.cz")]
    [InlineData("Koukni na https://a.cz/x.", "https://a.cz/x")]
    [InlineData("https://a.cz/x, https://b.cz; konec", "https://a.cz/x", "https://b.cz")]
    [InlineData("Opravdu https://a.cz/x?!", "https://a.cz/x")]
    [InlineData("(viz https://a.cz/x)", "https://a.cz/x")]
    [InlineData("(viz https://a.cz/x).", "https://a.cz/x")]
    [InlineData("[https://a.cz/x], „https://b.cz“", "https://a.cz/x", "https://b.cz")]
    [InlineData("https://cs.wikipedia.org/wiki/Verbuňk_(tanec)", "https://cs.wikipedia.org/wiki/Verbuňk_(tanec)")]
    [InlineData("(https://cs.wikipedia.org/wiki/Verbuňk_(tanec))", "https://cs.wikipedia.org/wiki/Verbuňk_(tanec)")]
    [InlineData("https://a.cz\nhttps://b.cz", "https://a.cz", "https://b.cz")]
    [InlineData("<a href=\"https://a.cz\">x</a>", "https://a.cz")]
    [InlineData("čhttps://a.cz", "https://a.cz")]
    [InlineData("https:// a http://. nic")]
    [InlineData("javascript:alert(1) ftp://a.cz mailto:a@b.cz www.a.cz tel:123 xhttps://a.cz")]
    public void Odkaz_je_jen_adresa_http_a_https_bez_interpunkce_na_konci(string text, params string[] links)
    {
        var parts = AnnouncementText.Split(text);

        Assert.Equal(links, parts.Where(p => p.IsLink).Select(p => p.Text));
        Assert.Equal(text, string.Concat(parts.Select(p => p.Text)));
    }
}
