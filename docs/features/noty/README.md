# Noty u tanců

> Založeno 2026-12-29. Stav: ✅ **web hotový** (2026-12-30), mobil nezačal. Rozhodnutí 1–5, sloupec, pole v API a knihovnu schválil Jožka 2026-12-29.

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

Noty ukládá jen `DanceService.UpdateNotationAsync`. `UpdateAsync` je nemění.

## Jak to funguje

- **Karta „Noty“** v detailu tance noty rovnou kreslí. Bez not ji vidí jen admin a správce obsahu.
- **Stránka** `/Dances/Detail/{id}/Notation` (`DanceNotationPage.razor`): transpozice po půltónech (−12 až +12, neukládá se),
  tisk na A4 a úpravy s náhledem. Práva se před úpravou a uložením ověřují proti databázi.
- **Kreslení** je v `wwwroot/js/sheet-music.js`. abcjs (`wwwroot/js/vendor/abcjs`) se stáhne, až když je co kreslit. Do
  500 px šířky se řádky zalomí, jinak platí řádky autora. Každý řádek je vlastní obrázek, tisk ho proto nerozdělí.
- **Text při úpravě drží jen prohlížeč**, server se dozví, jestli se změnil, a při uložení si ho přečte po částech. Dlouhý
  zápis by jinak překročil 32kB limit zprávy SignalR a opožděná odpověď by přepisovala psaní.
- Chyby zápisu se vypisují jako čistý text, uložit jde i s nimi.

## Krok 2: mobil (schváleno 2026-12-30 včetně `webview_flutter`)

Appka noty jen ukazuje, upravují se na webu. Kreslí je abcjs přibalená v appce, z internetu se nic nestahuje.

- **M1** Detail tance má „Noty“, jen když tanec noty má. Klepnutí otevře vlastní obrazovku, zpět vede na tanec.
- **M2** Nakreslí se všechny melodie zápisu, na šířku telefonu se řádky zalomí, po otočení se překreslí. Jdou přiblížit.
- **M3** Transpozice po půltónech od −12 do +12 jako na webu, neukládá se.
- **M4** Text zápisu se nikdy nevykoná jako HTML ani skript a z obrazovky se nedá odejít na jinou adresu.
- **M5** Když se noty nenakreslí, obrazovka to řekne česky. V tmavém režimu jsou noty čitelné.

## Známá omezení

- Když noty jednoho tance upravují dva lidé najednou, platí poslední uložení. U ostatních údajů tance je to stejné.
- Text chyb od abcjs je anglicky, česky je jen „Řádek X, znak Y“.
- Zápis blízko limitu (stovky řádků not) se kreslí několik sekund a prohlížeč mezitím stojí.
- Zkoušeno jen v Chromiu, ne ve Firefoxu, Safari ani na telefonu.

## Mimo rozsah

Mobil, přehrávání, nahrání souboru (MusicXML, PDF; ten jde přiložit jako dokument), noty na veřejném webu.

## Testy

Integrační `DanceNotationTests`, unit `DanceNotationApiTests`, E2E `DanceNotationTests` (tisk do PDF, šířka 390 px, vložené HTML).
