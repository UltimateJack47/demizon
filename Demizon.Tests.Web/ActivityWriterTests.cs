using Demizon.Common.Configuration;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Activity;
using Demizon.Mvc.Services.Activity;
using Demizon.Mvc.Services.Authentication;
using Demizon.Tests.Web.Fakes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Demizon.Tests.Web;

/// <summary>Fronta a zapisovač deníku bez hosta.</summary>
public class ActivityWriterTests
{
    private static ActivityJournal Journal() => new(Options.Create(new ActivitySettings()), TimeProvider.System);

    private static ActivityEntry Entry(string name) => new() { Kind = ActivityKind.Click, Name = name };

    [Fact]
    public void Plna_fronta_zahodi_nejstarsi_a_spocita_je()
    {
        var journal = Journal();
        for (var i = 0; i < ActivityJournal.Capacity + 5; i++)
            journal.Record(Entry($"{i}"));

        Assert.Equal(5, journal.TakeDropped());
        Assert.Equal(0, journal.TakeDropped());
        Assert.True(journal.Queue.TryRead(out var oldest));
        Assert.Equal("5", oldest.Name);
    }

    /// <summary>Zapisovač i databáze pod ním chybu logují. Kdyby se vrátila do deníku, točilo by se to donekonečna.</summary>
    [Fact]
    public async Task Nedostupna_databaze_zapisovac_nezastavi_a_chyba_se_nevrati_do_deniku()
    {
        var journal = Journal();
        using var loggers = LoggerFactory.Create(b => b.AddProvider(new ActivityLoggerProvider(journal)));
        var scopes = new BrokenDatabase(loggers.CreateLogger("Microsoft.EntityFrameworkCore.Update"));
        var logger = new RecordingLogger<ActivityWriter>();
        using var writer = new ActivityWriter(journal, scopes, logger) { Period = TimeSpan.Zero, RetryDelay = TimeSpan.Zero };
        await writer.StartAsync(CancellationToken.None);

        journal.Record(Entry("první"));
        await scopes.WaitForAttemptsAsync(3);
        // Po třech pokusech se dávka zahodí a další má zase svoje tři.
        journal.Record(Entry("druhá"));
        await scopes.WaitForAttemptsAsync(6);
        await writer.StopAsync(CancellationToken.None);

        Assert.Equal(6, scopes.Attempts);
        Assert.Equal(0, journal.Queue.Count);
        Assert.Equal(6, logger.Messages.Count(m => m.Level == LogLevel.Warning));

        // Stejný logger mimo zapisovač do deníku píše.
        loggers.CreateLogger("Cokoli").LogError("chyba");
        Assert.Equal(1, journal.Queue.Count);
    }

    [Fact]
    public async Task Zahozene_zaznamy_se_objevi_v_logu()
    {
        var journal = Journal();
        for (var i = 0; i < ActivityJournal.Capacity + 7; i++)
            journal.Record(Entry($"{i}"));
        var scopes = new BrokenDatabase(new RecordingLogger<ActivityWriter>());
        var logger = new RecordingLogger<ActivityWriter>();
        using var writer = new ActivityWriter(journal, scopes, logger) { Period = TimeSpan.Zero, RetryDelay = TimeSpan.Zero };

        await writer.StartAsync(CancellationToken.None);
        await scopes.WaitForAttemptsAsync(1);
        await writer.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Messages, m => m.Text == "Activity journal cannot keep up, 7 oldest entries were dropped.");
    }

    [Fact]
    public void Dlouhe_hodnoty_se_zkrati_a_nerozdeli_znak()
    {
        var journal = Journal();
        var entry = Entry(new string('a', 199) + "😀");
        entry.Text = "před\0po";
        entry.Details = new string('b', 9000);

        journal.Record(entry);

        Assert.Equal(new string('a', 199), entry.Name);
        Assert.Equal("předpo", entry.Text);
        Assert.Equal(8000, entry.Details.Length);
        Assert.Equal(DateTimeKind.Utc, entry.At.Kind);
    }

    [Theory]
    [InlineData("/m/{Token}", "Token", "qrTokenTajny1234", "/m/{Token}")]
    [InlineData("/Events/Detail/{Id:int}/Program", "Id", 12, "/Events/Detail/12/Program")]
    [InlineData("/Admin/Costumes/Items/{Code}", "Code", "K-001", "/Admin/Costumes/Items/K-001")]
    [InlineData("api/costumes/members/by-qr/{token}", "token", "qrTokenTajny1234", "/api/costumes/members/by-qr/{token}")]
    [InlineData("/Admin/Costumes", null, null, "/Admin/Costumes")]
    public void Z_cesty_se_ulozi_jen_bezpecne_hodnoty(string template, string? name, object? value, string expected)
    {
        var values = name is null ? [] : new Dictionary<string, object?> { [name] = value };

        Assert.Equal(expected, ActivityPath.Describe(template, values));
    }

    [Theory]
    [InlineData("/Admin/Neexistuje", "/Admin/Neexistuje")]
    [InlineData("/m/qrTokenTajny1234/neco", "/m/…/neco")]
    [InlineData(null, "/")]
    public void Neznama_adresa_neprozradi_dlouhou_cast(string? path, string expected) =>
        Assert.Equal(expected, ActivityPath.DescribeUnknown(path));

    /// <summary>AC-8. Že to platí i v běžící aplikaci, hlídá E2E.</summary>
    [Fact]
    public void Stranka_deniku_je_jen_pro_admina()
    {
        var authorize = Assert.Single(typeof(ListActivity).GetCustomAttributes(typeof(AuthorizeAttribute), true));

        Assert.Equal(RoleNames.Admin, ((AuthorizeAttribute)authorize).Roles);
    }

    private sealed class BrokenDatabase(ILogger databaseLogger) : IServiceScopeFactory
    {
        private int _attempts;

        public int Attempts => _attempts;

        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref _attempts);
            var error = new InvalidOperationException("database is locked");
            databaseLogger.LogError(error, "An exception occurred in the database while saving changes.");
            throw error;
        }

        public async Task WaitForAttemptsAsync(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (_attempts < count)
            {
                Assert.True(DateTime.UtcNow < deadline, $"Zapisovač to zkusil jen {_attempts}×.");
                await Task.Delay(10);
            }
        }
    }
}
