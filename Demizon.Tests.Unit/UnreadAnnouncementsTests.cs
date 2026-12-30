using Demizon.Core.Services.Announcement;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Announcements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Unit;

/// <summary>Počet v menu: chyba ho jen schová a opožděné počítání nepřepíše novější číslo.</summary>
public sealed class UnreadAnnouncementsTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly HeldQueries _held = new();
    private readonly ServiceProvider _services;
    private readonly UnreadAnnouncements _unread;
    private readonly int _memberId;
    private readonly int _announcementId;

    public UnreadAnnouncementsTests()
    {
        _connection.Open();
        _services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<DemizonContext>(o => o.UseSqlite(_connection).AddInterceptors(_held))
            .AddTransient<AnnouncementService>()
            .BuildServiceProvider();
        _unread = new UnreadAnnouncements(
            _services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UnreadAnnouncements>.Instance);

        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
        db.Database.EnsureCreated();
        var member = new Member { Name = "Jana", Surname = "Nová", Login = "jana", Email = "jana@demizon.test", PasswordHash = "x" };
        var announcement = new Announcement { Title = "Sraz", Body = "V sedm." };
        db.AddRange(member, announcement, new Announcement { Title = "Hody", Body = "V neděli." });
        db.SaveChanges();
        (_memberId, _announcementId) = (member.Id, announcement.Id);
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Oznaceni_srovna_pocet_a_ohlasi_zmenu()
    {
        var reported = new List<int?>();
        _unread.Changed += () => reported.Add(_unread.Count);

        await _unread.RefreshAsync(_memberId);
        Assert.True((await _unread.MarkReadAsync(_announcementId, _memberId)).IsSuccess);
        Assert.True((await _unread.MarkAllReadAsync(_memberId)).IsSuccess);

        Assert.Equal([2, 1, 0], reported);
    }

    [Fact]
    public async Task Chyba_pocitani_neskonci_vyjimkou_a_pocet_schova()
    {
        await _unread.RefreshAsync(_memberId);
        Assert.Equal(2, _unread.Count);

        _held.Error = new InvalidOperationException("databáze nejede");
        await _unread.RefreshAsync(_memberId);

        Assert.Null(_unread.Count);
    }

    [Fact]
    public async Task Opozdene_pocitani_neprepise_novejsi_cislo()
    {
        var release = _held.HoldNext();
        var late = _unread.RefreshAsync(_memberId);

        await _unread.RefreshAsync(_memberId);
        _held.Error = new InvalidOperationException("opožděná chyba");
        release.SetResult();
        await late;

        Assert.Equal(2, _unread.Count);
    }

    /// <summary>Dotaz se dá zdržet nebo shodit.</summary>
    private sealed class HeldQueries : DbCommandInterceptor
    {
        private TaskCompletionSource? _next;

        public Exception? Error { get; set; }

        public TaskCompletionSource HoldNext() =>
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _next, null) is { } held)
                await held.Task;
            return Error is null ? result : throw Error;
        }
    }
}
