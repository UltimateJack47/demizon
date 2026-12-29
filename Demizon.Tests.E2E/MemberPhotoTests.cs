using CryptoHelper;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>Fotky členů očima člena, admina a návštěvníka webu. Kritéria: <c>docs/features/profilovky/</c>.</summary>
public class MemberPhotoTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string Password = "e2e-fotky-heslo";
    private const string Internal = "Interní fotka";
    private const string Public = "Veřejná fotka";

    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 15_000 };

    /// <summary>Poměr stran je pokaždé jiný, takže z rozměrů načteného obrázku je poznat, která fotka to je.</summary>
    private static FilePayload Jpeg(int width, int height)
    {
        using var image = new Image<Rgb24>(width, height, new Rgb24(155, 26, 26));
        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream);
        return new FilePayload { Name = "foto.jpg", MimeType = "image/jpeg", Buffer = stream.ToArray() };
    }

    private (int Id, string Login) SeedMember()
    {
        var login = $"foto-{Guid.NewGuid():N}"[..16];
        using var db = Fixture.App.NewContext();
        var member = new Member
        {
            Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(Password), Gender = Gender.Female, IsVisible = true,
        };
        db.Members.Add(member);
        db.SaveChanges();
        return (member.Id, login);
    }

    private List<bool> StoredPhotos(int memberId)
    {
        using var db = Fixture.App.NewContext();
        return db.Files.Where(f => f.MemberId == memberId).Select(f => f.IsPublic).ToList().Order().ToList();
    }

    private ILocator Slot(string label) =>
        Page.GetByRole(AriaRole.Group, new PageGetByRoleOptions { Name = label, Exact = true });

    /// <summary>MudFileUpload po každém výběru přidá nový input a starý nechá v DOM, platí poslední.</summary>
    private ILocator FileInput(string label) => Slot(label).Locator("input[type=file]").Last;

    private async Task UploadAsync(string label, FilePayload file)
    {
        await FileInput(label).SetInputFilesAsync(file);
        await Expect(Page.GetByText($"{label} uložena.").First).ToBeVisibleAsync(Slow);
    }

    private Task OpenProfileAsync() =>
        Page.GotoAsync("/Admin/Profile", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

    /// <summary>Karta člena na veřejné stránce, v čerstvém nepřihlášeném prohlížeči.</summary>
    private static async Task<ILocator> OpenPublicCardAsync(IBrowserContext context, string login)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync("/Members", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var card = page.Locator(".demi-member-card", new PageLocatorOptions { HasText = login });
        await card.ScrollIntoViewIfNeededAsync();
        return card;
    }

    /// <summary>naturalWidth je 0, dokud se obrázek opravdu nenačte.</summary>
    private static async Task ExpectLoadedAsync(ILocator image, int width, int height)
    {
        await Expect(image).ToHaveJSPropertyAsync("naturalWidth", width, new() { Timeout = 10_000 });
        await Expect(image).ToHaveJSPropertyAsync("naturalHeight", height);
    }

    [Fact]
    public async Task Clen_si_nahraje_obe_fotky_a_verejnost_vidi_jen_verejnou()
    {
        var (id, login) = SeedMember();
        await LoginAsync(login, Password);
        await OpenProfileAsync();
        await Expect(Slot(Public)).ToContainTextAsync("Uvidí ji kdokoli na internetu.");

        await UploadAsync(Internal, Jpeg(150, 100));
        await UploadAsync(Public, Jpeg(100, 150));

        await ExpectLoadedAsync(Slot(Internal).Locator("img"), 150, 100);
        await ExpectLoadedAsync(Slot(Public).Locator("img"), 100, 150);
        Assert.Equal([false, true], StoredPhotos(id));

        // Uložení profilu fotky nechá.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Uložit změny" }).ClickAsync();
        await Expect(Page.GetByText("Profil uložen.")).ToBeVisibleAsync(Slow);
        Assert.Equal([false, true], StoredPhotos(id));

        await using var anonymous = await Fixture.NewContextAsync();
        await ExpectLoadedAsync((await OpenPublicCardAsync(anonymous, login)).Locator("img"), 100, 150);

        // Přihlášeným se na detailu ukáže interní.
        await Page.GotoAsync($"/Members/Detail/{id}", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await ExpectLoadedAsync(Page.GetByRole(AriaRole.Img, new PageGetByRoleOptions { Name = login }), 150, 100);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Clen_jen_s_interni_fotkou_ma_na_webu_siluetu()
    {
        var (_, login) = SeedMember();
        await LoginAsync(login, Password);
        await OpenProfileAsync();
        await UploadAsync(Internal, Jpeg(150, 100));

        await using var anonymous = await Fixture.NewContextAsync();
        var card = await OpenPublicCardAsync(anonymous, login);

        await Expect(card.Locator(".demi-member-avatar")).ToBeVisibleAsync();
        await Expect(card.Locator("img")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Clen_fotku_vymeni_a_odebere_a_druha_zustane()
    {
        var (id, login) = SeedMember();
        await LoginAsync(login, Password);
        await OpenProfileAsync();
        await UploadAsync(Internal, Jpeg(150, 100));
        await UploadAsync(Public, Jpeg(100, 150));

        await UploadAsync(Public, Jpeg(120, 120));
        await ExpectLoadedAsync(Slot(Public).Locator("img"), 120, 120);
        Assert.Equal([false, true], StoredPhotos(id));

        await Slot(Public).GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Odebrat" }).ClickAsync();
        await Page.Locator(".mud-dialog")
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Odebrat" }).ClickAsync();
        await Expect(Page.GetByText("Veřejná fotka odebrána.")).ToBeVisibleAsync(Slow);

        await Expect(Slot(Public).Locator("img")).ToHaveCountAsync(0);
        await ExpectLoadedAsync(Slot(Internal).Locator("img"), 150, 100);
        Assert.Equal([false], StoredPhotos(id));
    }

    [Fact]
    public async Task Neplatny_soubor_ohlasi_duvod_a_fotka_zustane()
    {
        var (id, login) = SeedMember();
        await LoginAsync(login, Password);
        await OpenProfileAsync();
        await UploadAsync(Internal, Jpeg(150, 100));

        await FileInput(Internal).SetInputFilesAsync(new FilePayload
        {
            Name = "foto.jpg", MimeType = "image/jpeg", Buffer = "tohle neni obrazek"u8.ToArray(),
        });
        await Expect(Page.GetByText("Soubor není platný obrázek.")).ToBeVisibleAsync(Slow);

        // Nad limitem 25 MB: důvod přijde hned, soubor se ze stránky vůbec nečte.
        await FileInput(Internal).SetInputFilesAsync(new FilePayload
        {
            Name = "velka.jpg", MimeType = "image/jpeg", Buffer = new byte[26 * 1024 * 1024],
        });
        await Expect(Page.GetByText("Soubor přesahuje limit 25 MB na soubor.")).ToBeVisibleAsync(Slow);

        await ExpectLoadedAsync(Slot(Internal).Locator("img"), 150, 100);
        Assert.Equal([false], StoredPhotos(id));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Admin_nastavi_fotku_jinemu_clenovi()
    {
        var (id, login) = SeedMember();
        await LoginAsAdminAsync();
        await Page.GotoAsync("/Admin/Members", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        // Detail, úprava, smazání.
        await Page.Locator("tr", new PageLocatorOptions { HasText = $"{login}@demizon.test" })
            .GetByRole(AriaRole.Button).Nth(1).ClickAsync();

        await UploadAsync(Public, Jpeg(100, 150));
        // Uložení formuláře člena fotku nechá.
        await Page.Locator(".mud-dialog")
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Upravit" }).ClickAsync();
        await Expect(Page.GetByText("Člen byl upraven.")).ToBeVisibleAsync(Slow);

        Assert.Equal([true], StoredPhotos(id));
        await using var anonymous = await Fixture.NewContextAsync();
        await ExpectLoadedAsync((await OpenPublicCardAsync(anonymous, login)).Locator("img"), 100, 150);
        Assert.Empty(RelevantConsoleErrors);
    }

    /// <summary>AC-6: ve správě fotek by šla interní fotka jedním přepínačem zveřejnit.</summary>
    [Fact]
    public async Task Sprava_fotek_fotky_clenu_nema()
    {
        var (memberId, _) = SeedMember();
        int photoId, galleryId;
        await using (var db = Fixture.App.NewContext())
        {
            var photo = StoredPhoto(memberId);
            var gallery = StoredPhoto(memberId: null);
            db.Files.AddRange(photo, gallery);
            await db.SaveChangesAsync();
            (photoId, galleryId) = (photo.Id, gallery.Id);
        }

        await LoginAsync(AppHost.ContentManagerLogin, AppHost.ContentManagerPassword);
        await Page.GotoAsync("/Admin/Photos", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        await Expect(Page.Locator($"img[src*='/api/files/{galleryId}/']")).ToHaveCountAsync(1);
        await Expect(Page.Locator($"img[src*='/api/files/{photoId}/']")).ToHaveCountAsync(0);
    }

    private static Dal.Entities.File StoredPhoto(int? memberId)
    {
        var data = Jpeg(20, 20).Buffer;
        return new Dal.Entities.File
        {
            MemberId = memberId, Path = "db-stored", FileExtension = ".jpg", ContentType = "image/jpeg",
            FileSize = data.Length, Data = data, ThumbnailData = data,
        };
    }
}
