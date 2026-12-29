# Oznámení souboru

> Založeno 2026-12-29. Stav: 📝 **naplánováno**, kód zatím nevznikl. Rozhodnutí 1–10 schválil Jožka 2026-12-29.
> Databázi a API níže schválil Jožka 2026-12-29, znovu se na ně neptej. Jiná změna schématu nebo API schválení potřebuje.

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

## Krok A: databáze, služba, API

- **AC-A1** Oznámení jde založit, upravit a smazat. Prázdný nebo příliš dlouhý nadpis či text vrátí 400 s českou hláškou.
- **AC-A2** Seznam je seřazený podle rozhodnutí 9 a `IsRead` platí pro přihlášeného. Oznámení bývalého člena zůstane vidět.
- **AC-A3** Autor má své oznámení rovnou přečtené. Dvojí i souběžné označení skončí jedním řádkem a bez chyby.
- **AC-A4** `readers` počítá současné členy bez externistů, včetně skrytých v docházce.
- **AC-A5** Zápis a `readers` hlídá nová konstanta `RoleNames.AnnouncementManagers` (admin, vůdce). Ostatní dostanou 403,
  nepřihlášený 401 na všechno.
- **AC-A6** Upozornění dostanou všichni kromě autora. Titulek je nadpis, text začátek oznámení. Data nesou
  `announcementId`, webový push otevře `/Admin/Announcements/{id}` (parametr `url` má `WebPushSender.SendAsync`,
  `SendToMemberAsync` ho musí předat; možná už to udělal program vystoupení).
- **AC-A7** **Odpověď na `POST /` nečeká na rozeslání.** Upozornění běží na pozadí ve vlastním scope, selhání se zaloguje a
  oznámení zůstane. Jinak by mobil po 30 s ohlásil chybu a opakované uložení by založilo druhé oznámení.
  Restart aplikace během rozesílání zbytek zahodí, to je přijaté omezení.
- **AC-A8** `AnnouncementRead` je vyloučený z auditu (`ExcludedEntityTypes`), oznámení samotné se audituje.

## Krok B: web (po A)

Stránky `/Admin/Announcements` a `/Admin/Announcements/{id}`, obě s `[Authorize]`.

- **AC-B1** Seznam odlišuje nepřečtená a připnutá, otevření detailu oznámení označí. Počet v menu se srovná bez
  obnovení stránky.
- **AC-B2** Text drží odstavce. Klikací jsou jen adresy `http` a `https`, HTML v textu se ukáže jako text.
- **AC-B3** Založit, upravit, smazat a „kdo nečetl“ nabízí jen adminovi a vůdci a kontroluje se to i před zápisem,
  ne jen skrytím tlačítka. Formulář validuje před zavřením.
- **AC-B4** Čte se bez trackingu, okruh by jinak ukazoval stará data.
- **AC-B5** Členové se na stránce dozvědí, že vedení vidí, kdo oznámení otevřel.
- **AC-B6** Nic z toho není na veřejném webu. Stránka nepřetéká na šířce telefonu.

## Krok C: mobil (po A, souběžně s B)

Obrazovky `/announcements` a `/announcements/{id}`, mimo taby, podle vzoru detailu předávky krojů.

- **AC-C1** Zvonek s počtem je na Docházce i Akcích. Počet se srovná po startu, po návratu do aplikace, po přijetí upozornění a po
  přečtení. Pravidelné dotazování není. Když se počet nenačte, zvonek zůstane bez čísla a obrazovka funguje.
- **AC-C2** Seznam a detail odpovídají webu, i v tmavém režimu. Odkazy se otevřou v prohlížeči.
- **AC-C3** Admin a vůdce oznámení založí, upraví, smažou a vidí, kdo nečetl.
- **AC-C4** Klepnutí na upozornění otevře detail. Smazané oznámení ukáže srozumitelnou hlášku. Stará verze appky jen
  otevře aplikaci.
- **AC-C5** Data jsou vázaná na přihlášeného: přidat do `invalidateSessionData`.

## Krok D: review

Jiný agent než autoři. Hlavní session pak doplní `AGENTS.md`, `notifications.md`, `role-clenu` a `STATUS.md` a tenhle
soubor přepíše na popis dnešního chování.

## Odhad

| Krok | Tokeny agenta | Závisí na |
|---|---|---|
| A databáze, služba, API | 130–180 tisíc | sloučený program vystoupení, krok A |
| B web | 130–180 tisíc | A |
| C mobil | 150–200 tisíc | A a sloučený program vystoupení, krok C |
| D review | 80–120 tisíc | B, C |

Závislost na [programu vystoupení](../program-vystoupeni/README.md): oba přidávají migraci a mění
`SendToMemberAsync`, `notification_target.dart` a `router.dart`.

## Mimo rozsah

Skupiny příjemců, komentáře a reakce, koncepty, odložené odeslání, e-mail, veřejný web, čtení bez signálu, fronta
odchozích zpráv v databázi.

## Předání nové session

1. Databáze a API jsou schválené. Ověř, že je program vystoupení sloučený v `origin/master`, a začni krokem A.
2. Pracuj ve vlastním worktree a nové větvi z `origin/master`.
3. Postupuj podle [`agenti.md`](../../agenti.md): hlavní session řídí a kontroluje, kód píšou subagenti.
