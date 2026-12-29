# Noty u tanců

> Založeno 2026-12-29. Stav: 🟡 **ve vývoji** (web). Rozhodnutí 1–5, sloupec, pole v API a knihovnu schválil Jožka 2026-12-29.

U tance jsou vidět noty. Zapisují se textem v ABC notaci, kreslí je v prohlížeči knihovna abcjs.

## Rozhodnutí

| # | Rozhodnutí | Proč |
|---|---|---|
| 1 | Nový nepovinný sloupec `Dances.Notation`, stejné pole v `DanceDto` | noty patří k jednomu tanci, stávající tance se nemění |
| 2 | abcjs 6.7.3 (MIT) uložená v projektu, načte se jen tam, kde se noty kreslí | 512 kB nemá stahovat každá stránka; nic nejde ven |
| 3 | Upravuje admin a správce obsahu s živým náhledem, vidí každý přihlášený | stejní lidé upravují tance; na veřejném webu noty nejsou kvůli autorským právům |
| 4 | Nejdřív web s transpozicí a tiskem, bez přehrávání | mobil potřebuje `webview_flutter`, přehrávání stahuje zvuky z cizího serveru |
| 5 | Noty před oznámeními souboru | vejdou se do zbývajícího limitu |
| 6 | Jeden zápis může mít víc melodií (`X:`), nakreslí se všechny pod sebou | k tanci patří i několik písní |
| 7 | Noty ukládá vlastní operace, formulář tance je nemění | formulář ukládá celý řádek a přepsal by je starou verzí |

## Databáze a API

- `Dances.Notation`: text, nejvýš 20 000 znaků, nepovinný. Prázdný text se ukládá jako `null`.
- `DanceDto` dostane na konec `string? Notation`. Zápis přes API není, mobil ho zatím nepoužívá.

## Krok A: web

**Vlastněné soubory:** `Demizon.Dal` (entita `Dance`, kontext, jedna migrace), `Demizon.Contracts/Dances/DanceDto.cs`,
`ContractMappingExtensions.cs`, `DanceService`/`IDanceService`, `Pages/Admin/Dance/**`, `DanceViewModel.cs`, `site.css`,
`wwwroot/js/sheet-music.js`, `wwwroot/js/vendor/abcjs/`, testy. Závisí na programu vystoupení (migrace jde po
`AddEventProgramItems`).

- [ ] **AC-1** Migrace přidá jen sloupec `Notation`, existující tance zůstanou beze změny.
- [ ] **AC-2** `GET /api/dances` a `/api/dances/{id}` vrací `notation`; bez not `null`. Veřejná stránka tanců noty nikde nevypíše.
- [ ] **AC-3** Uložení not nezmění ostatní pole tance a uložení formuláře tance nezmění noty, ani když se mezitím změnily.
  Příliš dlouhý text a neexistující tanec vrátí neúspěch s textem.
- [ ] **AC-4** V detailu tance je karta „Noty“ s nakreslenými notami a odkazem na stránku not. Bez not ji vidí jen ten,
  kdo je smí přidat. Knihovna se u tance bez not nestáhne.
- [ ] **AC-5** Stránka `/Dances/Detail/{id}/Notation` ukáže všechny melodie i s akordy a textem. Na telefonu (390 px) nic nepřetéká.
- [ ] **AC-6** Transpozice po půltónech nahoru a dolů (−12 až +12) změní noty i akordy, jen na obrazovce a v tisku. Neukládá se.
- [ ] **AC-7** Tisk je A4 na výšku: název tance a noty, bez menu a tlačítek, notový řádek se nerozdělí mezi stránky.
- [ ] **AC-8** Úprava: textové pole a náhled, který se překresluje při psaní. Chyby zápisu se ukážou jako text a uložit
  jde i s nimi. Pod polem je krátká nápověda s příkladem.
- [ ] **AC-9** Upravovat může jen admin a správce obsahu, právo se při uložení ověří proti databázi. Neuložené změny
  hlídá odchod ze stránky i zavření záložky.
- [ ] **AC-10** HTML v zápisu, textu písně ani v hlášce o chybě se neprovede. Kreslení nevolá žádný cizí server.

## Mimo rozsah

Mobil, přehrávání, nahrání souboru (MusicXML, PDF; ten jde přiložit jako dokument), noty na veřejném webu.
