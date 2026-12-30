# Oznámení souboru

> Založeno 2026-12-29. Stav: ✅ **hotové v kódu** (2026-12-30), telefon a skutečný push neověřené.
> Rozhodnutí 1–10, databázi a API schválil Jožka 2026-12-29.

Admin nebo vůdce napíše zprávu všem členům. Přijde jako upozornění a zůstane v seznamu na webu i v mobilu.
Každý vidí, co ještě nečetl, vedení vidí, kdo oznámení neotevřel.

## Rozhodnutí

| # | Rozhodnutí | Proč |
|---|---|---|
| 1 | Píše admin a vůdce | stejně jako akce a rušení zkoušek; správce krojárky má vlastní připomínky |
| 2 | Jde vždy všem členům, bez výběru skupin | nikdo se nediví, že něco neviděl; skupiny jde doplnit |
| 3 | Člen vidí nepřečtené, admin a vůdce navíc počet a jména těch, kdo oznámení neotevřeli | vedení ví, komu zavolat. Členům se to řekne v aplikaci |
| 4 | V mobilu zvonek s počtem nahoře na Docházce a Akcích, na webu položka v menu s počtem | správce krojárky má už pět tabů |
| 5 | Volba „Poslat upozornění“, předem **zapnutá** | u akcí je vypnutá, tady je upozornění hlavní smysl |
| 6 | Nadpis do 100 a prostý text do 4 000 znaků, odkazy jdou rozkliknout. Bez obrázků a příloh | na soubor stačí odkaz |
| 7 | Bez vazby na akci | akce má vlastní pokyny a upozornění na změnu |
| 8 | Upravit a smazat smí kterýkoli admin nebo vůdce. Úprava ukáže „upraveno“, neposílá upozornění a nemění přečtení. Smazání se zeptá a je natrvalo | překlep opraví, kdo je po ruce |
| 9 | Připnutá nahoře, pak od nejnovějšího. Připnutí se ruší ručně, platnost se nezadává | datum platnosti by se nevyplňovalo |
| 10 | Přečtené je po otevření detailu nebo po „Označit vše jako přečtené“ | samotné zobrazení seznamu by vedení nic neřeklo |

## Databáze

Dvě nové tabulky, stávající se nemění:

| `Announcements` | Typ | Poznámka |
|---|---|---|
| `Id` | klíč | |
| `Title` | string, max 100, povinný | |
| `Body` | string, max 4000, povinný | prostý text |
| `IsPinned` | bool | |
| `CreatedById` | FK na člena, nepovinný, `SetNull` | jen klíč bez navigace, viz níže |
| `CreatedAt`, `UpdatedAt` | UTC, `UpdatedAt` nepovinný | |

| `AnnouncementReads` | Typ | Poznámka |
|---|---|---|
| `Id` | klíč | |
| `AnnouncementId` | FK, `Cascade` | smazání oznámení smaže i přečtení |
| `MemberId` | FK, `Cascade` | |
| `ReadAt` | UTC | |

`(AnnouncementId, MemberId)` je unikátní. Na člena vede jen cizí klíč bez navigace, stejně jako v
[krojárce](../krojarka/README.md): filtr smazaných členů by jinak skryl i oznámení, která napsali.

## API `/api/announcements`

| Metoda | Kdo | Co |
|---|---|---|
| `GET /` | přihlášený | seznam |
| `GET /unread-count` | přihlášený | počet nepřečtených |
| `GET /{id}` | přihlášený | detail; sám nic neoznačuje, 404 u neexistujícího |
| `POST /{id}/read`, `POST /read-all` | přihlášený | 204, opakování nevadí |
| `POST /` | admin, vůdce | založí, `Notify` rozešle upozornění |
| `PUT /{id}`, `DELETE /{id}` | admin, vůdce | |
| `GET /{id}/readers` | admin, vůdce | kolik členů četlo a kdo ne |

```
AnnouncementListItemDto(int Id, string Title, string Preview, bool IsPinned, string? AuthorName,
                        DateTime CreatedAt, DateTime? UpdatedAt, bool IsRead)
AnnouncementDto(int Id, string Title, string Body, bool IsPinned, string? AuthorName,
                DateTime CreatedAt, DateTime? UpdatedAt, bool IsRead)
UnreadAnnouncementsDto(int Count)
CreateAnnouncementRequest(string Title, string Body, bool IsPinned, bool Notify)
UpdateAnnouncementRequest(string Title, string Body, bool IsPinned)
AnnouncementReadersDto(int ReadCount, List<AnnouncementMemberDto> Unread)   // podle příjmení
AnnouncementMemberDto(int MemberId, string FullName)
```

`Preview` je začátek textu do 200 znaků. Časy jdou ven označené jako UTC. `AuthorName` je `null`, když autor už
není člen.

`POST` vrací 201 a `PUT` 200, oba s `AnnouncementDto`, `DELETE` 204. Chyby pravidel jsou 400 s českým textem.

## Jak to funguje

- **Zakládá se jen přes** `AnnouncementWorkflow.CreateAsync` (web i API). Ta oznámení uloží a `AnnouncementNotifier` rozešle
  upozornění na pozadí ve vlastním scope. Odpověď na rozeslání nečeká: mobil by po 30 s ohlásil chybu a opakované
  uložení by založilo druhé oznámení. Selhání u jednoho člena se zaloguje a ostatní upozornění dostanou.
- **Upozornění** dostanou všichni kromě autora, i externisté a členové skrytí v docházce. Data nesou `announcementId`,
  webový push otevře `/Admin/Announcements/{id}`. Do `SentNotifications` se nezapisuje.
- **Přečtení** zapisuje jeden příkaz `INSERT … ON CONFLICT DO NOTHING`, takže dvě zařízení najednou neskončí chybou.
  Autor má své oznámení přečtené rovnou. Přečtení se neaudituje, oznámení ano.
- **Kdo nečetl** počítá současné členy bez externistů, včetně skrytých v docházce.
- **„Upraveno“** se ukáže jen po změně nadpisu nebo textu, připnutí ho nevyvolá.
- **Odkazy v textu:** klikací jsou jen `http` a `https`, web i mobil mají stejné pravidlo (`AnnouncementText.cs` a mobil
  `core/text_links.dart`, měnit vždy obojí).
- **Mobil:** `/announcements` je mimo taby, vede k němu zvonek na Docházce a Akcích. Počet se srovná po startu, po návratu
  do appky, po přijetí upozornění a po každé změně, pravidelně se nenačítá.
- **Web:** `/Admin/Announcements` a `/Admin/Announcements/{id}`. Počet v menu drží `UnreadAnnouncements`, jeden na okruh, a
  čte ho ve vlastním scope: menu a stránka se načítají zároveň a `DemizonContext` snese jen jednu operaci. Oznámení se
  označí až po skutečném zobrazení, ne při předběžném vykreslení. Práva se před zápisem ověřují proti databázi. Formulář
  ukládá s otevřeným dialogem, takže chyba nezahodí text.

## Známá omezení

- Restart aplikace během rozesílání zbytek upozornění zahodí.
- Souběžná úprava: platí poslední uložení. Hlídání konfliktu by měnilo API.
- „Označit vše jako přečtené“ označí i oznámení, které vyšlo až po načtení seznamu.
- Po odhlášení nebo převedení na externistu chodí upozornění na zařízení dál, viz `STATUS.md`, sekce H.
- Když se v mobilu ztratí odpověď na založení, oznámení už může existovat. Hláška proto radí nejdřív zkontrolovat seznam.
- Stará verze appky po klepnutí na upozornění jen otevře aplikaci.

## Mimo rozsah

Skupiny příjemců, komentáře a reakce, koncepty, odložené odeslání, e-mail, veřejný web, čtení bez signálu, fronta
odchozích zpráv v databázi.

## Testy

Integrační `AnnouncementServiceTests`, unit `AnnouncementsApiTests`, `AnnouncementTextTests`, `UnreadAnnouncementsTests`
a `AnnouncementFormDialogTests`, E2E `AnnouncementsTests`, ve Flutteru `announcements_test.dart` a `text_links_test.dart`.
