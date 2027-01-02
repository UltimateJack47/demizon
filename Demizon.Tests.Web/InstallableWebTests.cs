using System.Buffers.Binary;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Demizon.Mvc.Pages.Admin.Attendance;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Demizon.Tests.Web;

/// <summary>
/// The site can be added to the home screen. The client is never signed in: the phone downloads the manifest and the
/// icons without cookies. Redirects are off, a sign-in page would otherwise pass as the file.
/// </summary>
[Collection("WebHost")]
public class InstallableWebTests(AuthApiFactory factory)
{
    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<byte[]> GetAsync(HttpClient client, string url, string contentType)
    {
        using var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadAsByteArrayAsync();
    }

    /// <summary>Size and colour type from the PNG header. Types 4 and 6 have an alpha channel.</summary>
    private static (int Width, int Height, int ColorType) PngHeader(byte[] png)
    {
        Assert.Equal("PNG"u8.ToArray(), png[1..4]);
        return (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)), png[25]);
    }

    private static string LinkHref(string page, string rel) =>
        Regex.Match(page, $@"<link rel=""{rel}"" href=""([^""]+)""").Groups[1].Value;

    [Fact]
    public async Task Manifest_ma_povinne_udaje_a_existujici_ikony()
    {
        using var client = Client();
        var url = LinkHref(await client.GetStringAsync("/Login"), "manifest");

        var json = await GetAsync(client, url, "application/manifest+json");
        var manifest = JsonDocument.Parse(json).RootElement;

        Assert.Equal("standalone", manifest.GetProperty("display").GetString());
        Assert.Equal("Demižón", manifest.GetProperty("name").GetString());
        Assert.Equal(typeof(MemberAttendance).GetCustomAttribute<RouteAttribute>()!.Template,
            manifest.GetProperty("start_url").GetString());

        var icons = new List<string>();
        foreach (var icon in manifest.GetProperty("icons").EnumerateArray())
        {
            var (width, height, _) = PngHeader(await GetAsync(client, icon.GetProperty("src").GetString()!, "image/png"));
            Assert.Equal(icon.GetProperty("sizes").GetString(), $"{width}x{height}");
            icons.Add($"{width} {(icon.TryGetProperty("purpose", out var purpose) ? purpose.GetString() : "any")}");
        }

        Assert.Equal(["192 any", "512 any", "512 maskable"], icons);
    }

    [Fact]
    public async Task Ikona_pro_iPhone_ma_180_px_a_zadnou_pruhlednost()
    {
        using var client = Client();
        var url = LinkHref(await client.GetStringAsync("/Login"), "apple-touch-icon");

        var (width, height, colorType) = PngHeader(await GetAsync(client, url, "image/png"));

        Assert.Equal((180, 180), (width, height));
        Assert.DoesNotContain(colorType, new[] { 4, 6 });
    }

    [Theory]
    [InlineData("icon")]
    [InlineData("badge")]
    public async Task Service_worker_ukazuje_na_existujici_obrazek(string option)
    {
        using var client = Client();
        var script = await client.GetStringAsync("/service-worker.js");
        var url = Regex.Match(script, $@"\b{option}: '([^']+)'").Groups[1].Value;

        PngHeader(await GetAsync(client, url, "image/png"));
    }
}
