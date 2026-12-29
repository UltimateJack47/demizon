using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Demizon.Contracts.Dances;
using Demizon.Contracts.Gallery;
using Demizon.Core.Services.Authentication;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using File = Demizon.Dal.Entities.File;

namespace Demizon.Tests.Unit;

/// <summary>
/// Co je mimo veřejný web (skrytý tanec, neveřejná fotka), má vidět člen s cookie i s JWT, ale nikdo cizí.
/// </summary>
[Collection("WebHost")]
public class DanceVisibilityApiTests : IAsyncLifetime
{
    private const string HiddenDance = "Skryty-verbunk";
    private const string VisibleDance = "Verejny-verbunk";
    private const string HiddenVideo = "Skryte-video";
    private const string VisibleVideo = "Verejne-video";

    private CalendarApiFactory _factory = null!;
    private int _hiddenDanceId;
    private int _visibleDanceId;
    private int _privatePhotoId;
    private int _publicPhotoId;

    public Task InitializeAsync()
    {
        _factory = new CalendarApiFactory();
        using var db = _factory.NewContext();
        var privatePhoto = Photo("private", isPublic: false);
        var publicPhoto = Photo("public", isPublic: true);
        var document = Photo("noty.pdf", isPublic: false);
        document.Kind = FileKind.Document;
        document.ContentType = "application/pdf";
        var hidden = new Dance { Name = HiddenDance, IsVisible = false, Files = [privatePhoto, publicPhoto, document] };
        var visible = new Dance
        {
            Name = VisibleDance, IsVisible = true,
            Videos = [Video(HiddenVideo, isVisible: false), Video(VisibleVideo, isVisible: true)],
        };
        db.Dances.AddRange(hidden, visible);
        db.SaveChanges();
        _hiddenDanceId = hidden.Id;
        _visibleDanceId = visible.Id;
        _privatePhotoId = privatePhoto.Id;
        _publicPhotoId = publicPhoto.Id;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static File Photo(string path, bool isPublic) => new()
    {
        Path = path, FileExtension = ".jpg", ContentType = "image/jpeg", FileSize = 3,
        Data = [1, 2, 3], ThumbnailData = [1], IsPublic = isPublic,
    };

    private static VideoLink Video(string name, bool isVisible) => new()
    {
        Name = name, Url = $"https://example.test/{name}", Year = 2026, IsVisible = isVisible,
    };

    private HttpClient ClientWithToken(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // ------------------------------------------------------------- tance

    [Fact]
    public async Task Clen_dostane_skryty_tanec_v_seznamu_i_v_detailu_s_prilohami()
    {
        using var client = ClientWithToken(_factory.MemberToken());

        var dances = await client.GetFromJsonAsync<List<DanceDto>>("/api/dances");
        var detail = await client.GetAsync($"/api/dances/{_hiddenDanceId}");
        var photos = await client.GetFromJsonAsync<List<GalleryPhotoDto>>($"/api/dances/{_hiddenDanceId}/photos");
        var documents = await client.GetFromJsonAsync<List<DanceDocumentDto>>($"/api/dances/{_hiddenDanceId}/documents");

        Assert.Equal([HiddenDance, VisibleDance], dances!.Select(d => d.Name));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(2, photos!.Count);
        Assert.Single(documents!);
    }

    [Fact]
    public async Task Verejny_web_skryty_tanec_neukaze()
    {
        using var client = _factory.CreateClient();

        var page = await client.GetStringAsync("/Dances");

        Assert.Contains(VisibleDance, page);
        Assert.DoesNotContain(HiddenDance, page);
    }

    [Fact]
    public async Task Clen_dostane_u_tance_i_skryte_video()
    {
        using var client = ClientWithToken(_factory.MemberToken());

        var detail = await client.GetFromJsonAsync<DanceDto>($"/api/dances/{_visibleDanceId}");
        var list = await client.GetFromJsonAsync<List<DanceDto>>("/api/dances");

        Assert.Equal([HiddenVideo, VisibleVideo], detail!.Videos.Select(v => v.Name).Order());
        Assert.Equal([HiddenVideo, VisibleVideo],
            list!.Single(d => d.Id == _visibleDanceId).Videos.Select(v => v.Name).Order());
    }

    [Theory]
    [InlineData("/Dances")]
    [InlineData("/Videos")]
    public async Task Verejny_web_skryte_video_neukaze(string path)
    {
        using var client = _factory.CreateClient();

        var page = await client.GetStringAsync(path);

        Assert.Contains(VisibleVideo, page);
        Assert.DoesNotContain(HiddenVideo, page);
    }

    // ------------------------------------------------------------- fotky

    [Theory]
    [InlineData("full")]
    [InlineData("thumb")]
    public async Task Neverejna_fotka_s_JWT_projde_a_nesmi_do_sdilene_cache(string size)
    {
        using var client = ClientWithToken(_factory.MemberToken());

        var response = await client.GetAsync($"/api/files/{_privatePhotoId}/image?size={size}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.Private);
        Assert.False(response.Headers.CacheControl.Public);
        Assert.Equal(TimeSpan.FromDays(1), response.Headers.CacheControl.MaxAge);
    }

    [Fact]
    public async Task Neverejna_fotka_s_cookie_projde()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.PostAsync("/ProcessLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Login"] = CalendarApiFactory.MemberLogin,
            ["Password"] = CalendarApiFactory.MemberPassword,
        }));

        var response = await client.GetAsync($"/api/files/{_privatePhotoId}/image");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Anonym_vidi_jen_verejnou_fotku()
    {
        using var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/files/{_publicPhotoId}/image")).StatusCode);
        // Bez no-store by prohlížeč fotku tajil i po přihlášení.
        foreach (var id in new[] { _privatePhotoId, 4242 })
        {
            var hidden = await client.GetAsync($"/api/files/{id}/image");
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.Equal("no-store", hidden.Headers.CacheControl!.ToString());
        }
    }

    /// <summary>
    /// 401, ne 404: mobilní klient na 401 obnoví token a požadavek zopakuje. Token tu přestal platit změnou rolí.
    /// </summary>
    [Fact]
    public async Task Neplatny_token_na_neverejnou_fotku_vrati_401()
    {
        using var client = ClientWithToken(_factory.MemberToken());
        await using (var db = _factory.NewContext())
        {
            db.Members.Include(m => m.Roles).Single(m => m.Id == _factory.MemberId).Roles.Clear();
            db.SaveChanges();
        }

        var response = await client.GetAsync($"/api/files/{_privatePhotoId}/image");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }
}
