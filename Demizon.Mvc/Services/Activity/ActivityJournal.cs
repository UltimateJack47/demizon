using System.Threading.Channels;
using Demizon.Common.Configuration;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.Extensions.Options;

namespace Demizon.Mvc.Services.Activity;

/// <summary>
/// Queue of the activity journal. Recording never waits and never fails; when <see cref="ActivityWriter"/> cannot keep
/// up, the oldest entries are dropped. It has no logger on purpose, the log itself writes here.
/// </summary>
public sealed class ActivityJournal
{
    /// <summary>An entry with a full stack trace takes about 20 kB, so at most some 40 MB.</summary>
    internal const int Capacity = 2000;

    /// <summary>
    /// Anyone on the internet can cause an anonymous failure. Without a limit a bot would push the members' entries out of
    /// the queue and fill the disk.
    /// </summary>
    internal const int AnonymousPerHour = 100;

    private readonly Lock _anonymousLock = new();
    private long _anonymousHour;
    private int _anonymousCount;

    private readonly Channel<ActivityEntry> _queue;
    private readonly TimeProvider _clock;
    private int _dropped;

    public ActivityJournal(IOptions<ActivitySettings> settings, TimeProvider clock)
    {
        Enabled = settings.Value.Enabled;
        _clock = clock;
        _queue = Channel.CreateBounded<ActivityEntry>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
    }

    public bool Enabled { get; }

    internal ChannelReader<ActivityEntry> Queue => _queue.Reader;

    public void Record(ActivityEntry entry)
    {
        if (!Enabled || !IsWithinAnonymousLimit(entry))
            return;

        if (entry.At == default)
            entry.At = _clock.GetUtcNow().UtcDateTime;
        entry.Name = Fit(entry.Name, DemizonContext.ActivityNameMaxLength)!;
        entry.Text = Fit(entry.Text, DemizonContext.ActivityTextMaxLength);
        entry.Details = Fit(entry.Details, DemizonContext.ActivityDetailsMaxLength);
        entry.Session = Fit(entry.Session, DemizonContext.ActivityCodeMaxLength);
        entry.Client = Fit(entry.Client, DemizonContext.ActivityClientMaxLength);
        _queue.Writer.TryWrite(entry);
    }

    private bool IsWithinAnonymousLimit(ActivityEntry entry)
    {
        if (entry is not { MemberId: null, Source: not ActivitySource.Server, Kind: ActivityKind.Request or ActivityKind.Error })
            return true;

        lock (_anonymousLock)
        {
            var hour = _clock.GetUtcNow().Ticks / TimeSpan.TicksPerHour;
            if (hour != _anonymousHour)
                (_anonymousHour, _anonymousCount) = (hour, 0);
            if (++_anonymousCount <= AnonymousPerHour)
                return true;
            if (_anonymousCount > AnonymousPerHour + 1)
                return false;
        }

        Record(new ActivityEntry
        {
            Source = ActivitySource.Server, Kind = ActivityKind.Error, Name = nameof(ActivityJournal),
            Text = $"Nepřihlášení mají přes {AnonymousPerHour} záznamů za hodinu, další se do konce hodiny neukládají.",
        });
        return false;
    }

    /// <summary>What a signed-in member did or saw in the current circuit. Anonymous visitors are not recorded.</summary>
    public void RecordMember(ActivityKind kind, string name, string? text = null)
    {
        if (ActivityScope.Current is { MemberId: not null } scope)
            Record(scope.NewEntry(kind, name, text));
    }

    /// <summary>How many entries were dropped since the last call.</summary>
    internal int TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

    private static string? Fit(string? value, int maxLength)
    {
        if (value is null)
            return null;

        // PostgreSQL refuses both a zero character and half of a surrogate pair.
        value = value.Replace("\0", "");
        if (value.Length <= maxLength)
            return value;
        return value[..(char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength)];
    }
}
