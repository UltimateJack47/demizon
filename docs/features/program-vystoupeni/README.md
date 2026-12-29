# Program vystoupení

> Založeno 2026-12-29. Stav: ✅ **hotové v kódu** (2026-12-29), telefon a skutečný push neověřené.
> Rozhodnutí 1–13, databázi a API schválil Jožka 2026-12-29.

U akce je vidět pořadí tanců a dalších čísel. Sestaví ho admin nebo vůdce na webu i v mobilu, členové si ho
otevřou v mobilu i bez signálu a z webu jde vytisknout do zákulisí.

## Rozhodnutí

| # | Rozhodnutí | Proč |
|---|---|---|
| 1 | Položka je tanec z katalogu, volný text, nebo nadpis. Každá může mít poznámku | příchod, slovo a sólo muziky v katalogu nejsou |
| 2 | Jeden program na akci. Víc vystoupení oddělí nadpis („Sobota 14:00, náměstí“) | většina akcí má jedno vystoupení |
| 3 | Upravuje admin a vůdce | pořadí určuje vedoucí |
| 4 | Upravuje se na webu i v mobilu, v mobilu zjednodušeně | v zahraničí bývá po ruce jen mobil |
| 5 | Vidí ho všichni přihlášení hned po uložení, na veřejném webu není | krok „zveřejnit“ by se zapomínal |
| 6 | V mobilu jde přesunout, smazat, přidat tanec, text i nadpis a upravit poznámku a minuty. Kopírování a tisk jsou jen na webu | program se na místě často mění celý |
| 7 | Mobil si pamatuje naposledy otevřené programy a bez signálu je ukáže s časem načtení. Upravovat jde jen s připojením | úpravy bez signálu by vytvořily dvě verze |
| 8 | Když program mezitím uložil někdo jiný, uložení se odmítne a nabídne se načtení nového | tichá ztráta by se poznala až na pódiu |
| 9 | Tisk na A4: název akce, datum, místo, očíslované pořadí velkým písmem, poznámky. Bez textů písní | visí v zákulisí |
| 10 | Nepovinné minuty u položky a součet. Když u některé chybí, součet to řekne | pořadatel zadává délku bloku |
| 11 | Na webu „Zkopírovat z akce“. Existující program se nahradí až po potvrzení. Kopie je samostatná | minulá akce slouží jako šablona |
| 12 | Upozornění jen ručně tlačítkem „Upozornit členy“, na webu i v mobilu. Nedostane ho, kdo odpověděl „nepřijdu“ | při ladění pořadí by automatika posílala pořád |
| 13 | Po smazání tance z katalogu zůstane v programech jeho název jako text. Přejmenování se projeví samo | program minulé akce zůstane úplný |

## Databáze

Nová tabulka `EventProgramItems`, stávající tabulky se nemění:

| Sloupec | Typ | Poznámka |
|---|---|---|
| `Id` | klíč | |
| `EventId` | FK, povinný | smazání akce smaže i program |
| `Position` | int | pořadí od 0 |
| `Kind` | string | `Dance` / `Text` / `Heading` |
| `DanceId` | FK, nepovinný | jen u `Dance`, při smazání tance `SetNull` |
| `Title` | string, max 200, povinný | text nebo nadpis; u tance název v době uložení |
| `Note` | string, max 500, nepovinný | |
| `Minutes` | int, nepovinný | 1–600, u nadpisu vždy prázdné |

Starý `DanceNumber` se nepoužívá: není v `DemizonContext` a patří k tanci, ne k akci.

## API

- `GET /api/events/{id}/program`: každý přihlášený. Akce bez programu vrací prázdný seznam, neexistující 404.
- `PUT /api/events/{id}/program`: admin a vůdce. Posílá se celý seznam, vrací uložený program.
  400 u neplatných dat, **409**, když `Version` neodpovídá uloženému stavu.
- `POST /api/events/{id}/program/notify`: admin a vůdce, 204 bez těla. 400 u prázdného programu, zrušené nebo skončené
  akce. Upozornit jde až do konce akce, program se mění i na místě.

```
EventProgramDto(string Version, int TotalMinutes, int ItemsWithoutMinutes, List<EventProgramItemDto> Items)
EventProgramItemDto(string Kind, int? DanceId, string Title, string? Note, int? Minutes)   // dance | text | heading
UpdateEventProgramRequest(string Version, List<EventProgramItemDto> Items)
```

`Version` je otisk uložených řádků, ne sloupec v `Events`: formulář akce ukládá celý řádek a verzi by přepsal.
Konflikt je `ResultErrorKind.Conflict` → 409. Zaneprázdněná databáze vrací 400 s textem, ne 409: klient by jinak nabídl
načíst nový program a zahodit rozepsané změny.

## Jak to funguje

- **Služba** `EventProgramService` je společná pro web i API. Ukládá se vždy celý seznam. Verze se čte v transakci, kterou
  SQLite otevírá se zápisovým zámkem, takže ze dvou souběžných uložení uspěje jedno. Součet minut počítá jen ona.
- **Tanec** se ukazuje s aktuálním názvem z katalogu. `DanceService.DeleteAsync` jeho položky nejdřív změní na text.
- **Web:** `/Events/Detail/{id}/Program` (`EventProgramPage.razor`), v detailu akce je karta s pořadím. Vykreslení
  a číslování je jen v `EventProgramList.razor`. Práva se před každou úpravou ověřují proti databázi.
- **Tisk** je A4 na výšku: název, datum, místo, pořadí a poznámky. Minuty v něm nejsou.
- **Mobil:** `/events/{id}/program`. Posledních 20 programů je v `SharedPreferences` (`saved_programs.dart`), podepsaných
  loginem, a maže je každé odhlášení. Kopie se ukáže jen při výpadku spojení, ne po chybě serveru. Když se nenačte seznam
  nebo detail akce, jsou pod chybou odkazy na uložené programy. Čas načtení je vidět vždy a po návratu appky z pozadí
  se program načte znovu, pokud se neupravuje.
- **Neuložené změny** hlídá na webu `NavigationLock`, v mobilu `onExit` v routeru (`PopScope` nezachytí přepnutí tabu ani
  klepnutí na push). Počítá se i rozepsaná položka v otevřeném dialogu.
- **Konflikt:** rozepsané změny zůstanou, ale uložit nejdou. Zrušení úprav pak načte aktuální program, starý se už neukáže.
- **Upozornění** jde cestou `RehearsalWorkflow.NotifyEventProgramAsync`, data nesou `eventId` a `program=true`.

## Známá omezení

- Při slabém signálu (telefon připojený, data netečou) se v mobilu uložený program ukáže až po vypršení limitu, tedy
  po desítkách sekund. V režimu letadlo hned.
- Když po odmítnutém uložení doběhne pomalé načítání z návratu do appky, zrušení úprav už program znovu nenačte.
  Zjištěno čtením kódu, nezkoušeno. Čas načtení je na obrazovce vidět.
- Když server program uloží, ale odpověď se ztratí, další uložení ohlásí, že ho změnil někdo jiný. Data se neztratí.
- Mobil po upozornění neukáže, kolik členů ho dostalo, a neukazuje, že je akce zrušená.
- Hledání tance v mobilu nenajde „cardas“, web ano.
- Akce, která začala včera, není v `/api/events/upcoming`. Druhý den vícedenní akce se tak v mobilu k programu jde
  z upozornění nebo z docházky.
- Nepřihlášený po klepnutí na webové upozornění uvidí jen chybějící přístup a po přihlášení se na program nevrátí.
  Stejně se chová detail akce.
- Vyprázdnění programu nezanechá stopu v auditu, staré řádky se mažou přímo v databázi.

## Mimo rozsah

Úpravy bez signálu, texty písní v tisku, pojmenované šablony, program u zkoušek, kdo který tanec tančí.

## Testy

`EventProgramServiceTests` (souběh nad souborovou SQLite), `EventProgramApiTests`, `EventProgramListTests`,
E2E `EventProgramTests` (včetně PDF) a ve Flutteru `event_program_test.dart`.
