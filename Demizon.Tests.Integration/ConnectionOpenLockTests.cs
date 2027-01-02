using System.Diagnostics;
using Demizon.Dal;
using Demizon.Dal.Interceptors;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Tests.Integration;

/// <summary>
/// In WAL mode a reader never waits for a writer. Opening a connection must not take the write lock, otherwise every
/// page would stop for as long as somebody else writes.
/// </summary>
public sealed class ConnectionOpenLockTests
{
    [Fact]
    public async Task Cteni_na_novem_spojeni_necka_na_dlouhy_zapis()
    {
        using var file = new FileDatabase();
        await using var writer = file.NewContext();
        await using var writing = await writer.Database.BeginTransactionAsync();
        writer.Members.Add(TestData.Member(login: "rozepsany"));
        await writer.SaveChangesAsync();

        var elapsed = Stopwatch.StartNew();
        await using var reader = file.NewContext();
        var visible = await reader.Members.CountAsync();

        Assert.Equal(0, visible);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(4), $"Čtení čekalo {elapsed.Elapsed.TotalSeconds:F1} s.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nova_databaze_ma_auto_vacuum_incremental(bool migrations)
    {
        var path = Path.Combine(Path.GetTempPath(), $"demizon-vacuum-{Guid.NewGuid():N}.sqlite");
        try
        {
            var options = new DbContextOptionsBuilder<DemizonContext>()
                .UseSqlite($"Data Source={path};Pooling=False")
                .AddInterceptors(new SqliteBusyTimeoutInterceptor())
                .Options;
            await using (var db = new DemizonContext(options))
            {
                if (migrations)
                    await db.Database.MigrateAsync();
                else
                    await db.Database.EnsureCreatedAsync();
            }

            // Without the interceptor, so that the value comes from the file.
            await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA auto_vacuum;";
            Assert.Equal(2L, await command.ExecuteScalarAsync());
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                File.Delete(path + suffix);
        }
    }
}
