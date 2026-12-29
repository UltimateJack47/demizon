using System.Data.Common;
using Demizon.Dal;
using Demizon.Dal.Interceptors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Demizon.Tests.Integration.Infrastructure;

/// <summary>
/// Souborová SQLite ve WAL režimu, každý kontext má vlastní spojení jako v produkci. Na rozdíl od
/// <see cref="DatabaseFixture"/> (jedno sdílené spojení) jde nad ní ověřit souběh a zamykání.
/// </summary>
public sealed class FileDatabase : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"demizon-file-{Guid.NewGuid():N}.sqlite");

    public FileDatabase()
    {
        using var db = NewContext();
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public DemizonContext NewContext(params IInterceptor[] extraInterceptors) =>
        new(new DbContextOptionsBuilder<DemizonContext>()
            .UseSqlite($"Data Source={_path};Pooling=False")
            .UseLazyLoadingProxies()
            .AddInterceptors([
                new SqliteBusyTimeoutInterceptor(),
                new AuditSaveChangesInterceptor(new TestCurrentUserAccessor("tester")),
                .. extraInterceptors,
            ])
            .Options);

    /// <summary>Kontext, který na zámek čeká jen vteřinu.</summary>
    public DemizonContext NewImpatientContext() =>
        new(new DbContextOptionsBuilder<DemizonContext>()
            .UseSqlite($"Data Source={_path};Pooling=False;Default Timeout=1")
            .UseLazyLoadingProxies()
            .Options);

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(_path + suffix);
    }
}

/// <summary>Jednou zavolá <paramref name="action"/> po provedení prvního dotazu, který vyhoví podmínce.</summary>
public sealed class AfterQueryInterceptor(Func<string, bool> matches, Func<Task> action) : DbCommandInterceptor
{
    private bool _done;

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (!_done && matches(command.CommandText))
        {
            _done = true;
            await action();
        }

        return result;
    }
}

/// <summary>Shodí uložení, dokud je <see cref="Fail"/> zapnuté.</summary>
public sealed class FailSaveInterceptor : SaveChangesInterceptor
{
    public bool Fail { get; set; } = true;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        Fail ? throw new InvalidOperationException("simulované selhání uložení") : ValueTask.FromResult(result);
}
