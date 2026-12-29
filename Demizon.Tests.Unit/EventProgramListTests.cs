using Demizon.Core.Services.Event;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Event.Components;

namespace Demizon.Tests.Unit;

public class EventProgramListTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("TDT", "1 2 3")]
    [InlineData("HTD", "- 1 2")]
    [InlineData("THTTHHD", "1 - 1 2 - - 1")]
    public void Nadpis_cislo_nema_a_zacina_pod_nim_znovu_od_jedne(string kinds, string expected)
    {
        var items = kinds.Select(k => new EventProgramEntry(
            k switch
            {
                'H' => EventProgramItemKind.Heading,
                'D' => EventProgramItemKind.Dance,
                _ => EventProgramItemKind.Text,
            }, null, "x", null, null)).ToList();

        Assert.Equal(expected, string.Join(' ', EventProgramList.Number(items).Select(n => n?.ToString() ?? "-")));
    }
}
