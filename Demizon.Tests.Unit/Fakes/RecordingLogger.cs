using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit.Fakes;

/// <summary>Zapamatuje si zalogované výjimky, aby šlo ověřit, že chyba nezmizela beze stopy.</summary>
public sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<Exception> Exceptions { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (exception is not null)
            Exceptions.Enqueue(exception);
    }
}
