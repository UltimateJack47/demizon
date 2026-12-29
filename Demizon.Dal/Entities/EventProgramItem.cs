namespace Demizon.Dal.Entities;

/// <summary>
/// Řádek programu akce. Navigaci z <see cref="Entities.Event"/> a <see cref="Entities.Dance"/> záměrně nemá:
/// program se ukládá nahrazením celého seznamu a sledované řádky by v okruhu Blazoru zastaraly.
/// </summary>
public class EventProgramItem
{
    public int Id { get; set; }

    public int EventId { get; set; }

    /// <summary>Pořadí od 0.</summary>
    public int Position { get; set; }

    public EventProgramItemKind Kind { get; set; }

    /// <summary>Jen u <see cref="EventProgramItemKind.Dance"/>.</summary>
    public int? DanceId { get; set; }

    public virtual Dance? Dance { get; set; }

    /// <summary>Text nebo nadpis. U tance jeho název v době uložení, zobrazuje se aktuální.</summary>
    public string Title { get; set; } = null!;

    public string? Note { get; set; }

    /// <summary>U nadpisu vždy <c>null</c>.</summary>
    public int? Minutes { get; set; }
}

public enum EventProgramItemKind
{
    Dance = 0,
    Text = 1,
    Heading = 2,
}
