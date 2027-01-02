using System.Security.Cryptography;
using Demizon.Dal.Entities;

namespace Demizon.Mvc.Services.Activity;

/// <summary>
/// Who and what the running code works for: one HTTP request or one Blazor circuit. It flows with the execution context,
/// so a logged error finds the member without an HttpContext, which a circuit does not have.
/// </summary>
public sealed class ActivityScope(ActivitySource source)
{
    private const int CodeLength = 6;

    // Without 0/O and 1/I/L, the code gets read out over the phone.
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    private static readonly AsyncLocal<ActivityScope?> Ambient = new();
    private static readonly AsyncLocal<bool> Muted = new();

    public static ActivityScope? Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }

    /// <summary>Set by the journal writer: what fails while writing the journal must not be written to it.</summary>
    public static bool IsMuted
    {
        get => Muted.Value;
        set => Muted.Value = value;
    }

    public ActivitySource Source { get; } = source;

    /// <summary>Shown to the user with an error. A circuit uses it as its session, a request only for its errors.</summary>
    public string Code { get; private set; } = RandomNumberGenerator.GetString(CodeAlphabet, CodeLength);

    public int? MemberId { get; set; }

    public string? Session { get; set; }

    public string? Client { get; set; }

    /// <summary>Why the API refused the request, in the words the client got.</summary>
    public string? ResponseText { get; set; }

    /// <summary>The page already shows this code in its error bar, so the circuit has to take it over.</summary>
    public void UseCode(string code) => Session = Code = code;

    public ActivityEntry NewEntry(ActivityKind kind, string name, string? text = null) => new()
    {
        MemberId = MemberId, Source = Source, Kind = kind, Name = name, Text = text, Session = Session, Client = Client,
    };
}
