# Program vystoupení

> Založeno 2026-12-29. Stav: 📝 **naplánováno**, kód zatím nevznikl. Rozhodnutí 1–13 schválil Jožka 2026-12-29.
> Databáze a API níže: ⏳ čeká na schválení.

U akce je vidět pořadí tanců a dalších čísel. Sestaví ho admin nebo vůdce na webu i v mobilu, členové si ho
otevřou v mobilu i bez signálu a z webu jde vytisknout do zákulisí.

**Začít až po dokončení [`pokyny-a-obsazeni`](../pokyny-a-obsazeni/README.md):** mění stejné stránky akce,
kontrakty i migrace.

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
- `POST /api/events/{id}/program/notify`: admin a vůdce. 400 u prázdného programu, zrušené nebo proběhlé akce.

```
EventProgramDto(string Version, int TotalMinutes, int ItemsWithoutMinutes, List<EventProgramItemDto> Items)
EventProgramItemDto(string Kind, int? DanceId, string Title, string? Note, int? Minutes)   // dance | text | heading
UpdateEventProgramRequest(string Version, List<EventProgramItemDto> Items)
```

`Version` je otisk uložených řádků, ne sloupec v `Events`: formulář akce ukládá celý řádek a verzi by přepsal.
Dnešní `ResultErrorKind` konflikt nezná (`Rejected` je záměrně 400). Přidat `Conflict` → 409, aby ho mobil poznal.

## Krok A: databáze, služba, API

- **AC-A1** Program se uloží a načte ve stejném pořadí se všemi poli. Uložení nahradí celý seznam v jedné transakci,
  při chybě zůstane původní.
- **AC-A2** Odmítne se 400 s českým textem: prázdný nebo dlouhý název, neexistující tanec, minuty mimo rozsah nebo
  u nadpisu, víc než 200 položek.
- **AC-A3** Porovnání verze a zápis jsou v jedné transakci: ze dvou souběžných uložení se stejnou verzí uspěje jedno,
  druhé dostane 409 a nic nezmění. Platí i pro první uložení prázdného programu.
- **AC-A4** Tanec se vrací s aktuálním názvem. `DanceService.DeleteAsync` předtím v téže transakci změní jeho položky
  na `Text` s aktuálním názvem.
- **AC-A5** Běžný člen dostane na `PUT` a `notify` 403, nepřihlášený 401 na všechno.
- **AC-A6** Upozornění dostanou všichni kromě „nepřijdu“, stejnou cestou jako „Změna akce“ z `pokyny-a-obsazeni`.
  Data pushe nesou `eventId` a `program=true`. Webový push otevře stránku programu: `WebPushSender.SendAsync` má
  parametr `url`, `AttendanceReminderService.SendToMemberAsync` ho dnes nepředává.
- **AC-A7** Součet a počet položek bez minut počítá jen služba, web i mobil ho přebírají. Nadpisy se nepočítají.

## Krok B: web (po A)

Vlastní stránka `/Events/Detail/{id}/Program`, v detailu akce jen karta s pořadím a odkazem.

- **AC-B1** Program vidí každý přihlášený. Upravit, zkopírovat a upozornit nabízí jen adminovi a vůdci.
- **AC-B2** Položky jde přidat, upravit, smazat a posunout tlačítky nahoru a dolů. Přetahování v prohlížeči telefonu
  nefunguje spolehlivě, proto na něm nic nesmí záviset. Tanec se vybírá hledáním v celém katalogu, i ze skrytých.
- **AC-B3** Ukládá se tlačítkem. Odchod s neuloženými změnami se zeptá. Konflikt nabídne načíst nový program.
- **AC-B4** Číslují se všechny položky kromě nadpisů a pod každým nadpisem se začíná od 1.
- **AC-B5** „Zkopírovat z akce“ nabídne akce s programem od nejnovější a naplní editor. Uloží se až tlačítkem.
- **AC-B6** Tisk na A4 na výšku bez menu a tlačítek, podle vzoru `CostumeLabels.razor`. Položka se nerozdělí mezi
  dvě stránky. Zkontrolovat i vygenerovaným PDF z Playwrightu.
- **AC-B7** Program není na veřejných stránkách.

## Krok C: mobil (po A, souběžně s B)

Vlastní obrazovka `/events/{id}/program`, z detailu akce vede odkaz.

- **AC-C1** Zobrazení odpovídá webu (číslování, poznámky, součet), čitelně i v tmavém režimu. Tanec z katalogu
  otevře svůj detail.
- **AC-C2** Admin a vůdce upravují podle rozhodnutí 6, pořadí přetažením (`ReorderableListView`, je ve Flutteru).
  Ukládá se tlačítkem, odchod s neuloženými změnami se zeptá.
- **AC-C3** Konflikt (409) nabídne načíst nový program, rozepsané změny do té doby zůstanou na obrazovce.
- **AC-C4** Bez signálu se ukáže uložený program s časem načtení a bez úprav. **Dostat se k němu musí jít i tehdy,
  když se nenačte seznam ani detail akce**, dnes obě obrazovky skončí chybou. Uložit proto i název a datum akce.
- **AC-C5** Pamatuje se posledních 20 programů (`shared_preferences`, už v projektu). Odhlášení je smaže.
- **AC-C6** Klepnutí na push s `program=true` otevře program, stará verze appky detail akce.
- **AC-C7** „Upozornit členy“ se před odesláním zeptá.

## Krok D: review

Jiný agent než autoři. Hlavní session pak doplní `AGENTS.md`, `notifications.md` a `STATUS.md` a tenhle soubor
přepíše na popis dnešního chování.

## Odhad

| Krok | Tokeny agenta | Závisí na |
|---|---|---|
| A databáze, služba, API | 150–200 tisíc | `pokyny-a-obsazeni` v `master` |
| B web | 200–250 tisíc | A |
| C mobil | 200–250 tisíc | A |
| D review | 100–150 tisíc | B, C |

## Mimo rozsah

Úpravy bez signálu, texty písní v tisku, pojmenované šablony, program u zkoušek, kdo který tanec tančí.

## Předání nové session

1. Ověř, že `pokyny-a-obsazeni` je v `origin/master` a že databáze a API výše jsou schválené.
2. Pracuj ve vlastním worktree z větve `program-vystoupeni`, slouč do ní `origin/master`.
3. Postupuj podle [`agenti.md`](../../agenti.md): hlavní session řídí a kontroluje, kód píšou subagenti.
4. Názvy z `pokyny-a-obsazeni` (typ notifikace, role, soubory) ověř v kódu, tenhle plán vznikl před ním.
