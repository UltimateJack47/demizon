# Pokyny k akci a obsazení akce

> Založeno 2026-12-29. Stav: 📝 **naplánováno**, kód zatím nevznikl. Rozhodnutí 1–10 schválil Jožka 2026-12-29.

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

## Krok A: databáze, služby, API

Vlastní: `Event.cs`, `SentNotification.cs`, `DemizonContext.cs`, migraci, `Demizon.Contracts/Events/*`,
`ContractMappingExtensions.cs`, `Demizon.Core/Services/Event/*`, `CoreServicesRegistrationExtension.cs`,
`EventsController.cs`, `RoleNames.cs`, `RehearsalWorkflow.cs`, `EventViewModel.cs` a jejich testy.

- **AC-A1** Tři pole se přes API založí, upraví, smažou a vrátí v detailu, v měsíci i v nadcházejících akcích.
- **AC-A2** Prázdný text se uloží jako `null`. Sraz po začátku akce odmítne `POST` i `PUT` s 400 a českým textem;
  pravidlo je v Core, aby ho použil i web.
- **AC-A3** `EventLineupService` (Core) vrací obsazení podle rozhodnutí 3 a 4. Testy: tanečnice i tanečník bez role,
  muzikant bez role, tančí i hraje s rolí i bez ní, externista s docházkou i bez ní, skrytý člen, smazaný člen,
  člen bez odpovědi. `GET attendees` ho vrací v novém tvaru, neexistující akce dá 404.
- **AC-A4** Vůdce smí `PUT`, `/cancel` a `/public`, na `DELETE` dostane 403. Běžný člen dostane 403 na všechny čtyři.
- **AC-A5** `notify=true` pošle push „Změna akce“ s názvem, datem a srazem všem kromě „nepřijdu“ a zapíše
  `SentNotification` s novým typem `EventChanged`. Zrušená nebo proběhlá akce nic neposílá. Selhání odeslání
  neshodí uloženou úpravu.
- **AC-A6** `EventViewModel` nese nová pole oběma směry, takže dnešní webový formulář je při uložení nesmaže.

## Krok B: web (po A)

Vlastní: `Pages/Admin/Event/**` a nový soubor E2E testů.

- **AC-B1** Formulář má čas od–do, datum a čas srazu, místo srazu a kroj. Konec musí být po začátku, sraz nejpozději
  na začátku; jinak se dialog nezavře a řekne proč.
- **AC-B2** Detail ukazuje čas akce (u staré akce 0:00–0:00 jen datum) a pokyny. Prázdné pole se nezobrazí.
- **AC-B3** Detail ukazuje počty „přijde“ pro ženy, muže a muziku a jména po skupinách, dál „nevím“, „nepřijde“
  a „bez odpovědi“, s poznámkami. Bere je z `EventLineupService`, sám nic nepočítá. Karta je vidět i bez jediné odpovědi.
- **AC-B4** Vůdce na webu akci založí, upraví a zruší, tlačítko smazat nevidí. Běžný člen nevidí nic z toho.
- **AC-B5** Úprava má zaškrtávátko „Upozornit členy“, předem vypnuté, a používá stejnou cestu jako API.
- **AC-B6** Veřejná stránka `/Events` pokyny neukazuje.

## Krok C: mobil (po A, souběžně s B)

Vlastní: `lib/features/events/*`, `lib/models/event*.dart`, `lib/api/api_client.dart`, `lib/core/router.dart`,
`lib/core/auth/auth_controller.dart` a testy akcí.

- **AC-C1** Založení i úprava akce mají sraz, místo srazu a kroj. Vymazané pole se smaže i na serveru.
- **AC-C2** Detail ukazuje pokyny a obsazení ve stejném členění jako web, čitelně i v tmavém režimu.
- **AC-C3** Vůdce vidí „Upravit akci“, ale ne „Smazat“, ani na obrazovce úpravy.
- **AC-C4** Úprava má přepínač „Upozornit členy“, předem vypnutý.
- **AC-C5** Člen bez odpovědi nemá u **akce** předvybrané „Nepřijdu“ a bez výběru nejde uložit. Dnes ho mobil ukazuje
  jako „nepřijdu“, což by odporovalo seznamu „bez odpovědi“. Zkoušky se nemění.

## Krok D: review

Jiný agent než autoři projde celý rozsah. Hlavní session potom opraví `AGENTS.md`, `notifications.md`,
`role-clenu`, `STATUS.md` a tenhle soubor přepíše na popis dnešního chování.

## Mimo rozsah

- Obsazení zkoušek.
- Propsání úprav a mazání z webu do Google kalendářů (samostatná položka ve `STATUS.md`, sekce H).
- Ruční i automatická připomínka docházky počítá i externisty a skryté členy.
- Admin v mobilu u cizího člena bez odpovědi vidí „ne“ (`GetMemberAttendance` vrací `no`).
