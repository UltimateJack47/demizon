using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit.Fakes;

/// <summary>Zapamatuje si, co se zalogovalo, aby šlo ověřit, že chyba nezmizela beze stopy.</summary>
public sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<Exception> Exceptions { get; } = new();

    public ConcurrentQueue<(LogLevel Level, string Text)> Messages { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Messages.Enqueue((logLevel, formatter(state, exception)));
        if (exception is not null)
            Exceptions.Enqueue(exception);
    }
}
