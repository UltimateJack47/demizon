using System.Net.Http.Headers;
using System.Text.Json;
using Demizon.Dal.Entities;
using Demizon.Tests.Unit.Infrastructure;

namespace Demizon.Tests.Unit;

/// <summary>Noty dostane přes API každý člen, na veřejném webu nejsou.</summary>
[Collection("WebHost")]
public class DanceNotationApiTests : IAsyncLifetime
{
    private const string Notation = "X:1\nT:Tajna-melodie\nK:G\nGABc|";

    private CalendarApiFactory _factory = null!;
    private int _withNotation;
    private int _withoutNotation;

    public Task InitializeAsync()
    {
        _factory = new CalendarApiFactory();
        using var db = _factory.NewContext();
        var with = new Dance { Name = "S-notami", IsVisible = true, Notation = Notation };
        var without = new Dance { Name = "Bez-not", IsVisible = true };
        db.Dances.AddRange(with, without);
        db.SaveChanges();
        (_withNotation, _withoutNotation) = (with.Id, without.Id);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Clen_dostane_noty_v_seznamu_i_v_detailu_a_bez_not_null()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.MemberToken());

        using var list = JsonDocument.Parse(await client.GetStringAsync("/api/dances"));
        var inList = list.RootElement.EnumerateArray().ToDictionary(d => d.GetProperty("id").GetInt32());

        foreach (var (id, expected) in new[] { (_withNotation, Notation), (_withoutNotation, null) })
        {
            using var detail = JsonDocument.Parse(await client.GetStringAsync($"/api/dances/{id}"));
            // GetProperty: chybějící pole by klient bez hodnoty nerozeznal od null.
            Assert.Equal(expected, detail.RootElement.GetProperty("notation").GetString());
            Assert.Equal(expected, inList[id].GetProperty("notation").GetString());
        }
    }

    [Fact]
    public async Task Verejny_web_noty_neukaze()
    {
        using var client = _factory.CreateClient();

        var page = await client.GetStringAsync("/Dances");

        Assert.Contains("S-notami", page);
        Assert.DoesNotContain("Tajna-melodie", page);
    }
}
