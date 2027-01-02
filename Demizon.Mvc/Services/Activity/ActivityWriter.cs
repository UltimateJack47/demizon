using Demizon.Dal;
using Demizon.Dal.Entities;

namespace Demizon.Mvc.Services.Activity;

/// <summary>Writes the queue of <see cref="ActivityJournal"/> to the database in batches.</summary>
public sealed class ActivityWriter(
    ActivityJournal journal,
    IServiceScopeFactory scopeFactory,
    ILogger<ActivityWriter> logger) : BackgroundService
{
    private const int BatchSize = 200;
    private const int MaxAttempts = 3;

    // Shortened by tests only.
    internal TimeSpan Period { get; init; } = TimeSpan.FromSeconds(1);
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ActivityScope.IsMuted = true;
        List<ActivityEntry> batch = [];

        try
        {
            while (await journal.Queue.WaitToReadAsync(stoppingToken))
            {
                // Lets a batch gather, one write per second instead of one per click.
                await Task.Delay(Period, stoppingToken);

                batch = TakeBatch();
                for (var attempt = 1; !await TrySaveAsync(batch) && attempt < MaxAttempts; attempt++)
                    await Task.Delay(RetryDelay, stoppingToken);
                batch = [];
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The application is stopping and the rest is written below, without waiting for a broken database.
        }

        if (batch.Count == 0)
            batch = TakeBatch();
        while (batch.Count > 0 && await TrySaveAsync(batch))
            batch = TakeBatch();
    }

    private List<ActivityEntry> TakeBatch()
    {
        List<ActivityEntry> batch = [];
        while (batch.Count < BatchSize && journal.Queue.TryRead(out var entry))
            batch.Add(entry);
        return batch;
    }

    private async Task<bool> TrySaveAsync(List<ActivityEntry> batch)
    {
        if (journal.TakeDropped() is > 0 and var dropped)
            logger.LogWarning("Activity journal cannot keep up, {Count} oldest entries were dropped.", dropped);

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
            // A failed attempt may have given them keys already.
            foreach (var entry in batch)
                entry.Id = 0;
            db.ActivityEntries.AddRange(batch);
            await db.SaveChangesAsync();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Writing {Count} activity entries failed.", batch.Count);
            return false;
        }
    }
}
