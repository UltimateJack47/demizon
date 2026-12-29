using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CryptoHelper;
using Demizon.Contracts.Gallery;
using Demizon.Dal.Entities;
using Demizon.Tests.Unit.Infrastructure;
using File = Demizon.Dal.Entities.File;

namespace Demizon.Tests.Unit;

/// <summary>
/// Kdo se dostane k fotce člena přes HTTP. Kritéria: <c>docs/features/profilovky/README.md</c>.
/// </summary>
[Collection("WebHost")]
public class MemberPhotosApiTests : IAsyncLifetime
{
    private CalendarApiFactory _factory = null!;
    private int _internalId;
    private int _publicId;
    private int _onlyInternalId;
    private int _galleryId;

    public Task InitializeAsync()
    {
        _factory = new CalendarApiFactory();
        using var db = _factory.NewContext();
        var internalPhoto = Photo(isPublic: false);
        var publicPhoto = Photo(isPublic: true);
        var onlyInternal = Photo(isPublic: false);
        var gallery = Photo(isPublic: true);
        db.Members.AddRange(
            Member("ma-obe", internalPhoto, publicPhoto),
            Member("jen-interni", onlyInternal));
        db.Files.Add(gallery);
        db.SaveChanges();
        (_internalId, _publicId, _onlyInternalId, _galleryId) =
            (internalPhoto.Id, publicPhoto.Id, onlyInternal.Id, gallery.Id);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static Member Member(string login, params File[] photos) => new()
    {
        Name = login, Surname = "Test", Login = login, PasswordHash = PasswordHasher.HashPassword("heslo-1234"),
        Gender = Gender.Female, IsVisible = true, Photos = [.. photos],
    };

    private static File Photo(bool isPublic) => new()
    {
        Path = "db-stored", FileExtension = ".jpg", ContentType = "image/jpeg", FileSize = 3,
        Data = [1, 2, 3], ThumbnailData = [1], IsPublic = isPublic,
    };

    private static string ImageUrl(int id) => $"/api/files/{id}/image";

    /// <summary>AC-5.</summary>
    [Theory]
    [InlineData("full")]
    [InlineData("thumb")]
    public async Task Interni_fotku_dostane_jen_prihlaseny(string size)
    {
        using var anonymous = _factory.CreateClient();
        using var member = _factory.CreateClient();
        member.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.MemberToken());

        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymous.GetAsync($"{ImageUrl(_internalId)}?size={size}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"{ImageUrl(_publicId)}?size={size}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"{ImageUrl(_internalId)}?size={size}")).StatusCode);
    }

    /// <summary>AC-6.</summary>
    [Fact]
    public async Task Verejna_galerie_fotky_clenu_nema()
    {
        using var client = _factory.CreateClient();

        var gallery = await client.GetFromJsonAsync<List<GalleryPhotoDto>>("/api/files/gallery");
        var page = await client.GetStringAsync("/Photos");

        Assert.Equal([_galleryId], gallery!.Select(p => p.Id));
        Assert.Contains(ImageUrl(_galleryId), page);
        Assert.DoesNotContain(ImageUrl(_publicId), page);
    }

    /// <summary>AC-1. Interní fotka tam není ani pro přihlášeného.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stranka_clenu_ukazuje_jen_verejne_fotky(bool signedIn)
    {
        using var client = _factory.CreateClient();
        if (signedIn)
        {
            await client.PostAsync("/ProcessLogin", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Login"] = CalendarApiFactory.MemberLogin,
                ["Password"] = CalendarApiFactory.MemberPassword,
            }));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ImageUrl(_internalId))).StatusCode);
        }

        var page = await client.GetStringAsync("/Members");

        Assert.Contains("ma-obe", page);
        Assert.Contains("jen-interni", page);
        Assert.Contains(ImageUrl(_publicId), page);
        Assert.DoesNotContain(ImageUrl(_internalId), page);
        Assert.DoesNotContain(ImageUrl(_onlyInternalId), page);
    }
}
