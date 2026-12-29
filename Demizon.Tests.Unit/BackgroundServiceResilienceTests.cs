using Demizon.Mvc.Services;
using Demizon.Mvc.Services.Notification;
using Demizon.Tests.Unit.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit;

/// <summary>
/// Výjimka, která z <see cref="BackgroundService"/> unikne, zastaví celý web.
/// První cyklus dřív běžel mimo <c>try</c>.
/// </summary>
public class BackgroundServiceResilienceTests
{
    [Fact]
    public Task Chyba_v_prvnim_cyklu_notifikaci_nezastavi_dalsi() => AssertSurvivesAsync<UnifiedNotificationService>(
        (scopes, logger) => new UnifiedNotificationService(scopes, logger)
        {
            InitialDelay = TimeSpan.Zero,
            Period = TimeSpan.FromMilliseconds(10),
        });

    [Fact]
    public Task Chyba_v_prvnim_cyklu_uklidu_nezastavi_dalsi() => AssertSurvivesAsync<DiskMaintenanceHostedService>(
        (scopes, logger) => new DiskMaintenanceHostedService(scopes, logger)
        {
            InitialDelay = TimeSpan.Zero,
            Period = TimeSpan.FromMilliseconds(10),
        });

    private static async Task AssertSurvivesAsync<T>(Func<IServiceScopeFactory, ILogger<T>, BackgroundService> create)
    {
        var scopes = new FailingScopeFactory();
        var logger = new RecordingLogger<T>();
        using var service = create(scopes, logger);

        await service.StartAsync(CancellationToken.None);
        // Kdyby výjimka unikla, skončí dřív ExecuteTask a await ji vyhodí.
        await await Task.WhenAny(service.ExecuteTask!, scopes.ThirdCycle.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(scopes.ThirdCycle.Task.IsCompleted);
        await service.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Exceptions, e => e is InvalidOperationException);
        Assert.Contains(logger.Exceptions, e => e is TaskCanceledException);
    }

    /// <summary>První cyklus spadne na chybě databáze, druhý na timeoutu HTTP (taky „zrušení“).</summary>
    private sealed class FailingScopeFactory : IServiceScopeFactory
    {
        private int _calls;

        public TaskCompletionSource ThirdCycle { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IServiceScope CreateScope()
        {
            var call = Interlocked.Increment(ref _calls);
            if (call == 3)
                ThirdCycle.TrySetResult();
            throw call == 2 ? new TaskCanceledException("timeout") : new InvalidOperationException("db");
        }
    }
}
