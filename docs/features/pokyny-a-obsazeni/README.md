# Pokyny k akci a obsazení akce

> Založeno a hotové v kódu 2026-12-29, testy zelené. Mobil zatím nikdo nezkoušel na telefonu.
> Rozhodnutí 1–10 schválil Jožka 2026-12-29. Zadání kroků s akceptačními kritérii je v commitu `60bf301`.

Člen u akce najde, kdy a kde je sraz a jaký kroj si vzít. Vedení vidí, kolik přijde žen, mužů a muziky,
kdo neví a kdo ještě neodpověděl.

## Rozhodnutí

| # | Rozhodnutí | Proč |
|---|---|---|
| 1 | Kroj je volný text, bez vazby na krojárku | „ženy kopanický, muži bez vesty“ se vybrat nedá; krojárka je záměrně bez vazby na akce |
| 2 | Migrace: tři nepovinné sloupce v `Event`: `MeetingAt` (datum a čas), `MeetingPlace`, `CostumeNote` | odjíždět se může den předem; ostatní pokyny zůstávají v `Information` |
| 3 | Skupina: role u docházky → jinak muzikant do muziky → jinak podle pohlaví | stejně to dnes píše webový formulář docházky |
| 4 | „Bez odpovědi“ jsou jen členové s `IsAttendanceVisible`, bez externistů. Kdo docházku vyplněnou má, počítá se vždy | externista se nepřihlásí a visel by tam pořád |
| 5 | Webový formulář akce dostane čas od–do, u nové akce předvyplněný 18:00–20:00 | dnes akce z webu začíná v 0:00 |
| 6 | Vůdce smí akci založit, upravit a zrušit na webu i v mobilu, včetně příznaku „Veřejná“. Smazat smí jen admin | dnes ji v mobilu založí, ale neopraví |
| 7 | Celé obsazení se jmény a poznámkami vidí každý přihlášený | web i měsíční tabulka to z větší části ukazují už dnes |
| 8 | Úprava akce má volbu „Upozornit členy“, předem vypnutou. Push nedostane, kdo odpověděl „nepřijdu“ | stejně jako u zrušení akce; oprava překlepu nikoho neruší |
| 9 | Odpověď `GET /api/events/{id}/attendees` se nahradí novým tvarem | jeden výpočet pro web i mobil; aplikace není v produkci |
| 10 | Pokyny jsou jen v detailu akce, ne na veřejném webu ani v Google kalendáři | sraz je interní; úpravy z webu se do kalendářů nepropisují a zůstal by tam starý čas |

## Kontrakt

- `EventDto`, `CreateEventRequest` a `UpdateEventRequest` mají navíc `DateTime? MeetingAt`, `string? MeetingPlace`
  a `string? CostumeNote`. `MeetingAt` je **místní čas** jako `DateFrom`.
- V `UpdateEventRequest` znamená `null` u těchto tří polí **smazat** (na rozdíl od `Information`, kde `null` text nechá).
- `PUT /api/events/{id}?notify=true` po uložení pošle upozornění. Bez parametru se nic neposílá.
- `EventAttendeesDto(List<EventAttendeeDto> Members)`, kde
  `EventAttendeeDto(int MemberId, string FullName, string Section, string? Status, string? Comment)`:
  `Section` = `women` / `men` / `music`, `Status` = `yes` / `maybe` / `no`, `null` = bez odpovědi.
  Řazeno podle příjmení. Počty si klient sečte ze seznamu.

## Jak to funguje dnes

- **Pravidla jsou v Core.** `EventRules.ValidateMeeting` hlídá, že sraz není po začátku akce, `EventLineupService`
  počítá obsazení. Web i API volají totéž. `EventService` sraz sám nekontroluje, volá ho formulář a controller.
- **Formulář akce** (web i mobil): když se posune datum začátku, posune se o stejný počet dní i sraz, aby nezůstal
  na starém datu. API nic neposouvá. Na webu sraz potřebuje datum i čas.
- **Stará akce z webu** se začátkem i koncem v 0:00 ukazuje jen datum a při úpravě si čas vyžádá.
- **Obsazení** dělí na ženy, muže a muziku jen ty, kdo přijdou. „Neví“, „Nepřijde“ a „Bez odpovědi“ jsou jednoduché
  seznamy. Poznámka je text pod jménem.
- **Vlastní odpověď v mobilu:** kdo na akci neodpověděl, nemá předvybrané nic a bez výběru nic neuloží. U zkoušek
  zůstává výchozí „Nepřijdu“.
- **Upozornění na změnu** popisuje [`notifications.md`](../../notifications.md), sekce 6. Neposílá se u zrušené ani
  zahájené akce, tedy ani druhý den vícedenní akce.
- **Docházka patří do měsíce podle začátku akce**, ne podle `Attendance.Date`. To se při přesunu akce nemění, takže
  dřív odpovědi z tabulky zmizely a uložení založilo druhý řádek pro stejného člena.

## Review (2026-12-29)

Jiný agent než autoři, rozsah `60bf301..03f74bb`, bez závažného nálezu. Opravené: přesunutá akce a docházka, posun
srazu s akcí, chybějící test textu upozornění, zastaralý seznam akcí a zastaralý původní termín na webu.

**Známá omezení**

- `PUT ?notify=true` čeká na Google kalendář i na odeslání všem. Při pomalé síti by mobil po 30 s ohlásil chybu, i když
  se akce uložila, a opakované uložení by upozornění poslalo znovu. Neměřeno.
- Neplatný čas napsaný rukou na webu hlásí MudBlazor anglicky, aplikace nemá `MudLocalizer`.

## Odloženo do plánu

- Obsazení zkoušek.
- Připomínky docházky (ruční i automatické) počítají i externisty a skryté členy.
- Bez odpovědi jako „ne“: webový formulář docházky má předvybrané „Nezúčastním se“ a admin v mobilu vidí u cizího
  člena „ne“ (`GetMemberAttendance`).
- Měsíční tabulka na webu nepočítá roli „Muzikant“ u člena, který není označený jako muzikant. Obsazení ano, takže se
  počty mohou lišit.
- Zastaralá data v dlouho otevřené stránce: zrušení akce už zrušené a obnovené odjinud se neuloží, ale ohlásí úspěch
  (`EventService.SetCancelledAsync`). Zrušení a smazání v seznamu bere termín z řádku tabulky a tabulka docházky drží
  staré údaje členů.
- Detail neexistující akce na webu ukazuje pořád načítání.
- `GET /api/attendances/me` řadí přesunutou akci podle původního data. `MemberAttendance.GetThemeStyle` nikdo nevolá.

## Testy

Služby a pravidla: `EventLineupServiceTests`, `AttendanceAndEventServiceTests`, `AttendanceReportServiceTests`. API,
práva a push: `EventsApiTests`. Web: `EventInstructionsTests` v prohlížeči, `EventPagesCalendarTests`,
`MemberAttendanceCalendarTests`. Mobil: `event_detail_screen_test.dart`, `event_permissions_and_information_test.dart`.
Skutečné doručení na zařízení nepokrývá nic.
