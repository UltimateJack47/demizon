using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Demizon.Contracts.Auth;
using Demizon.Contracts.Members;
using Demizon.Core.Services.Authentication;
using Demizon.Dal;
using Demizon.Tests.Unit.Fakes;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit;

/// <summary>
/// A refresh token used again after it was exchanged signs the member out everywhere. Goes through HTTP, because
/// the revocation has to survive the transaction <c>TokenIssuer</c> opens around a rejected refresh.
/// </summary>
[Collection("WebHost")]
public class RefreshTokenReuseApiTests(AuthApiFactory factory)
{
    private const string Password = "stare-heslo";

    private readonly string _login = $"reuse-{Guid.NewGuid():N}"[..20];

    private int SeedMember() => factory.SeedMember(_login, Password);

    private async Task<TokenResponse> LoginAsync(string password = Password)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/token", new TokenRequest(_login, password));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private async Task<HttpResponseMessage> PostAsync(string path, TokenResponse tokens)
    {
        using var client = factory.CreateClient();
        return await client.PostAsJsonAsync(path, new RefreshRequest(tokens.RefreshToken));
    }

    private async Task<TokenResponse> RefreshAsync(TokenResponse tokens)
    {
        using var response = await PostAsync("/api/auth/refresh", tokens);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private async Task AssertRefreshRejectedAsync(TokenResponse tokens)
    {
        using var response = await PostAsync("/api/auth/refresh", tokens);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Moves every exchange of the member two minutes back, past the tolerated minute.</summary>
    private async Task AgeRotationsAsync(int memberId)
    {
        using var scope = factory.Services.CreateScope();
        var rotatedAt = DateTime.UtcNow.AddMinutes(-2);
        await scope.ServiceProvider.GetRequiredService<DemizonContext>().RefreshTokens
            .Where(t => t.MemberId == memberId && t.RotatedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RotatedAt, rotatedAt));
    }

    [Fact]
    public async Task Opakovane_pouziti_po_minute_odhlasi_vsechna_zarizeni_ale_jen_jednou()
    {
        var memberId = SeedMember();
        var stolen = await LoginAsync();
        var tablet = await LoginAsync();
        var alsoRotated = await LoginAsync();
        await RefreshAsync(alsoRotated);
        var phone = await RefreshAsync(stolen);
        await AgeRotationsAsync(memberId);

        await AssertRefreshRejectedAsync(stolen);

        await AssertRefreshRejectedAsync(phone);
        await AssertRefreshRejectedAsync(tablet);

        // Neither the same token nor another one exchanged earlier may end the session that follows.
        var signedInAgain = await LoginAsync();
        await AssertRefreshRejectedAsync(stolen);
        await AssertRefreshRejectedAsync(alsoRotated);
        await RefreshAsync(signedInAgain);
    }

    [Fact]
    public async Task Opakovane_pouziti_do_minuty_se_jen_odmitne()
    {
        SeedMember();
        var used = await LoginAsync();
        var tablet = await LoginAsync();
        var phone = await RefreshAsync(used);

        await AssertRefreshRejectedAsync(used);

        await RefreshAsync(phone);
        await RefreshAsync(tablet);
    }

    [Fact]
    public async Task Token_vymeneny_pred_zmenou_hesla_uz_nikoho_neodhlasi()
    {
        var memberId = SeedMember();
        var used = await LoginAsync();
        var phone = await RefreshAsync(used);
        await AgeRotationsAsync(memberId);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", phone.Token);
        using var change = await client.PutAsJsonAsync(
            "/api/members/me/password", new ChangePasswordRequest(Password, "nove-heslo"));
        change.EnsureSuccessStatusCode();
        var afterChange = (await change.Content.ReadFromJsonAsync<TokenResponse>())!;

        await AssertRefreshRejectedAsync(used);

        await RefreshAsync(afterChange);
    }

    [Fact]
    public async Task Odhlaseni_pojistku_nespusti_ani_s_vymenenym_tokenem()
    {
        var memberId = SeedMember();
        var signedOut = await LoginAsync();
        var rotated = await LoginAsync();
        var tablet = await RefreshAsync(rotated);
        (await PostAsync("/api/auth/logout", signedOut)).EnsureSuccessStatusCode();
        await AgeRotationsAsync(memberId);

        await AssertRefreshRejectedAsync(signedOut);
        (await PostAsync("/api/auth/logout", rotated)).EnsureSuccessStatusCode();

        await RefreshAsync(tablet);
    }

    [Fact]
    public async Task Soubezne_obnovy_stejnym_tokenem_vydaji_jeden_par_a_nikoho_neodhlasi()
    {
        SeedMember();
        var shared = await LoginAsync();
        var tablet = await LoginAsync();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => PostAsync("/api/auth/refresh", shared)));

        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        await RefreshAsync((await winner.Content.ReadFromJsonAsync<TokenResponse>())!);
        await RefreshAsync(tablet);
    }

    [Fact]
    public async Task Opakovane_pouziti_zaloguje_varovani_s_clenem_a_bez_tokenu()
    {
        var memberId = SeedMember();
        var log = new RecordingLogger<RefreshTokenService>();
        using var scope = factory.Services.CreateScope();
        var service = new RefreshTokenService(scope.ServiceProvider.GetRequiredService<DemizonContext>(), log);
        var token = await service.CreateAsync(memberId, expirationDays: 1);
        await service.ValidateAsync(token);

        await service.ValidateAsync(token);
        Assert.Empty(log.Messages);
        await service.ValidateAsync(token, DateTime.UtcNow.AddMinutes(2));

        var entry = Assert.Single(log.Messages);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains($"member {memberId} ", entry.Text);
        Assert.DoesNotContain(token[..8], entry.Text);
    }
}
