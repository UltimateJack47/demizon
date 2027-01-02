using Demizon.Dal.Entities;

namespace Demizon.Mvc.Services.Activity;

/// <summary>Everything logged as an error goes to the activity journal too, with the member it happened to.</summary>
public sealed class ActivityLoggerProvider(ActivityJournal journal) : ILoggerProvider
{
    /// <summary>
    /// Each of these only announces a failure that is logged again with its whole story: the first by the exception
    /// handler in Program.cs, the second (SQL, in a debug build even with the values) by whoever ran the query.
    /// </summary>
    private static readonly HashSet<string> Repeated =
    [
        "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware",
        "Microsoft.EntityFrameworkCore.Database.Command",
    ];

    public ILogger CreateLogger(string categoryName) => new JournalLogger(journal, categoryName);

    public void Dispose()
    {
    }

    private sealed class JournalLogger(ActivityJournal journal, string category) : ILogger
    {
        private readonly bool _isEnabled = journal.Enabled && !Repeated.Contains(category);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            _isEnabled && logLevel is LogLevel.Error or LogLevel.Critical && !ActivityScope.IsMuted;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            // The template, not the message: some messages carry a device token, a push endpoint or a path with a token.
            var template = (state as IEnumerable<KeyValuePair<string, object?>>)?
                .FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string;
            var name = exception?.GetType().Name ?? category[(category.LastIndexOf('.') + 1)..];
            var text = exception?.Message ?? formatter(state, null);

            var scope = ActivityScope.Current;
            var entry = (scope ?? new ActivityScope(ActivitySource.Server)).NewEntry(ActivityKind.Error, name, text);
            entry.ErrorCode = scope?.Code;
            entry.Details = $"{category}: {template}\n{exception}".TrimEnd();
            journal.Record(entry);
        }
    }
}
