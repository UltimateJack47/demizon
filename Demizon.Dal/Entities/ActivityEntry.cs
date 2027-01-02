namespace Demizon.Dal.Entities;

/// <summary>
/// One row of the activity journal: what a member did, what they saw and what failed. Never holds passwords, tokens,
/// request bodies, query strings or field values (docs/features/denik-pilotu).
/// </summary>
public class ActivityEntry
{
    public long Id { get; set; }

    public DateTime At { get; set; }

    /// <summary>No foreign key, the journal must outlive the member and never block deleting one.</summary>
    public int? MemberId { get; set; }

    public ActivitySource Source { get; set; }

    public ActivityKind Kind { get; set; }

    public string Name { get; set; } = null!;

    public string? Text { get; set; }

    public int? StatusCode { get; set; }

    public int? DurationMs { get; set; }

    /// <summary>The code shown to the user together with the error.</summary>
    public string? ErrorCode { get; set; }

    public string? Details { get; set; }

    /// <summary>Code of the Blazor circuit, or the one the mobile client sends.</summary>
    public string? Session { get; set; }

    public string? Client { get; set; }
}

public enum ActivitySource
{
    Web,
    Api,

    /// <summary>Background services, nobody's request.</summary>
    Server,
}

public enum ActivityKind
{
    Page,
    Click,
    Message,
    Request,
    Error,
}
