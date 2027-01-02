# Opravy z auditu 2026-12-29

> Stav: ✅ hotovo 2026-12-29, na telefonu a proti skutečnému Googlu neověřeno. Postup práce: [`../../agenti.md`](../../agenti.md).

Audit porovnal `STATUS.md` s kódem a našel chyby, které v plánu nebyly. Nálezy pocházejí ze čtení kódu,
za běhu je reprodukoval jen pád CI.

## Rozhodnutí (Jožka, 2026-12-29)

1. Akce smí přes API a mobil zakládat jen `Admin` a `Leader`. Dřív to mohl každý člen.
   Web se nemění, tam zakládá admin.
2. Automatické připomínky docházky (zkoušky i milníky akcí) odcházejí od 17:00 pražského času.
3. `EventDto` a requesty pro založení a úpravu nesou `Information` (pokyny k akci).
4. Změny DB a API se schvalují jednou, v plánu každé feature.

## Krok A: kalendář a úlohy na pozadí

**Vlastní:** `GoogleCalendarService`, `AttendancesController`, Google část `MemberAttendance.razor.cs`,
`RehearsalWorkflow`, `UnifiedNotificationService`, `DiskMaintenance*`, jejich testy, `docs/notifications.md`.

- **AC-A1** Odvolaný Google token (`invalid_grant`) projde z create, update i delete k volajícímu jako
  `GoogleTokenRevokedException`. Dnes ho spolkne obecný `catch` v `GoogleCalendarService`, takže větve
  volajících jsou mrtvé. Ostatní chyby se dál logují a vracejí `null`/`false`. Test musí běžet nad
  skutečnou službou, ne nad dvojníkem. Prověř všechny volající, ať výjimka neshodí uložení docházky.
- **AC-A2** Když smazání události v kalendáři vrátí `false`, `GoogleEventId` zůstane uložené
  (vzor: `RehearsalWorkflow.RemoveEventAsync`).
- **AC-A3** Výjimka v prvním cyklu `UnifiedNotificationService` ani `DiskMaintenanceHostedService`
  nezastaví host. Zaloguje se a další cyklus proběhne.
- **AC-A4** Připomínky zkoušek a milníky akcí neodejdou před 17:00 pražského času a dny se počítají
  z pražského data. Zmeškaná hodina (restart) se dožene při dalším běhu. „Nová akce“ se nemění.
- **AC-A5** „Nová akce“ se nepošle podruhé ani u akce založené víc než 180 dní předem.
- **AC-A6** Ruční připomínka zkoušky potlačí automatické milníky stejného člena, jak už tvrdí
  `docs/notifications.md`.
- Prázdné `catch` v `AttendancesController` musí logovat.

## Krok B: mobil, API a CI

**Vlastní:** `Demizon.Contracts`, `ContractMappingExtensions`, `EventsController`, `DancesController`,
`FilesController`, jejich testy, `demizon_flutter/`, `.github/workflows/`.

- **AC-B1** CI zase projde: runner připnutý na `ubuntu-24.04` (Playwright 1.56 nezná 26.04). Samostatný
  první commit.
- **AC-B2** CI má úlohu Flutter: připnutá verze SDK, `pub get --enforce-lockfile`, `build_runner`,
  `analyze`, `test`. Lockfile sedí s připnutou verzí.
- **AC-B3** Přihlášený člen vidí v mobilu i neveřejné fotky u tance, i po vypršení access tokenu.
  Anonymní požadavek na neveřejnou fotku dál vrací 404.
- **AC-B4** API tanců vrací členům i tance s `IsVisible == false`. Veřejný web je dál neukazuje.
- **AC-B5** `Information` projde API oběma směry a je v detailu akce i ve formuláři v mobilu. Úprava
  od klienta, který pole nepošle, ho nesmí smazat.
- **AC-B6** `POST /api/events` vrací 403 členovi bez role `Admin` nebo `Leader`. Tlačítko v mobilu
  vidí jen oni.
- **AC-B7** `GET /api/events/month` vrací na neplatný rok nebo měsíc 400, ne 500.
- **AC-B8** Neúspěšné smazání akce nechá její docházku na místě. Prázdné `catch` v `EventsController`
  musí logovat.

## Krok C: závislosti a dokumentace

Po A a B. Zranitelné tranzitivní balíčky (`Microsoft.Bcl.Cryptography`, `Microsoft.Extensions.Validation`),
posouzení GHSA-v76p-62qx-wwq2 u ImageSharp, zastaralé odškrtnutí v `testing-plan.md`
a `disk-optimalizace`, počty testů ve `STATUS.md`.

## Krok D: nálezy z review

Nezávislé review `9c7bf2f..f25ce4c` (2026-12-29). Jeden agent, vlastní všechny dotčené soubory.

- **AC-D1** Odvolaný Google token nevrátí 500. Hlavička `X-GCal-Warning` nesla češtinu a Kestrel
  ne-ASCII hlavičku odmítne; `TestServer` to nekontroluje. Hodnota bude ASCII kód `gcal-disconnected`
  na všech místech, test běží přes skutečný Kestrel.
- **AC-D2** Úprava akce nepřepíše `CreatedAt`, jinak se v den milníku nepošle připomínka.
- **AC-D3** Selhání samotného odpojení kalendáře neshodí uložení docházky ani založení akce a zaloguje se
  (`AttendancesController`, `RehearsalWorkflow`).
- **AC-D4** Začátek akce a zkoušky se porovnává v místním čase: „Nová akce“, ruční připomínka akce
  i ruční připomínka zkoušky. V den zkoušky jde připomínku poslat až do jejího začátku.
- **AC-D5** Odpověď 404 a 401 z `GetImage` se neukládá do cache.
- **AC-D6** Výpadek sítě při obnově tokenu v mobilu člena neodhlásí. Odhlásí ho jen odmítnutí serverem.
- **AC-D7** `catch` v `Events/Detail.razor` loguje. Smazání docházky, u kterého Google vrátil `false`, se loguje
  jako osiřelá událost.

## Krok E: heslo a víc zařízení

Rozhodnuto 2026-12-29 (Jožka): heslo má aspoň 8 znaků, jeho změna odhlásí ostatní zařízení a jeden člen
smí být v mobilu přihlášený na víc zařízeních. Bez migrace: cookie i JWT ponesou zkrácený otisk uloženého
`PasswordHash` a `MemberSessionValidator` ho porovná s databází.

- **AC-E1** Nové heslo pod 8 znaků odmítne API, web (profil i správa členů), založení prvního admina i mobil.
  Stávající kratší heslo se dál přihlásí.
- **AC-E2** Změna hesla jakoukoli cestou (mobil, profil na webu, admin u jiného člena) zneplatní ostatní
  cookies i JWT člena a zruší jeho refresh tokeny.
- **AC-E3** Zařízení, na kterém si člen heslo změnil, zůstane přihlášené. `PUT /api/members/me/password` proto
  vrací nový `TokenResponse` (dřív prázdné tělo) a mobil si ho uloží.
- **AC-E4** Přihlášení na druhém zařízení první neodhlásí. Použitý refresh token dál platí jen jednou.
- **AC-E5** Úprava člena beze změny hesla nikoho neodhlásí.

## Krok F: nálezy z review kroku E

- **AC-F1** Odpověď, která v mobilu dorazí po odhlášení nebo po přihlášení jiného člena, jeho tokeny nepřepíše.
  Platí pro změnu hesla i pro běžnou obnovu tokenu.
- **AC-F2** Když se odpověď na změnu hesla ztratí (timeout, výpadek), mobil netvrdí, že se heslo nezměnilo.
- **AC-F3** Uložení člena na webu nesmaže `CostumeQrToken`.
- **AC-F4** `GoogleRefreshToken` se nezapisuje do `AuditLogs`.
- **AC-F5** Externistu jde na webu založit a člena na externistu převést (nejdřív ověřit, že to dnes nejde).
- Nepoužívaný `AuthenticationService.IssueToken` pryč.

## Krok G: pojistky přihlášení

Rozhodnuto 2026-12-29 (Jožka). AC-G1 je bez migrace. AC-G2 a G3 přidávají nepovinný sloupec
`RefreshToken.RotatedAt` (schváleno), kdy byl token vyměněný. Prázdný znamená, že skončil jinak.

- **AC-G1** Odhlášení v mobilu zruší refresh token tohoto zařízení i na serveru (nový `POST /api/auth/logout`).
  Ostatní zařízení zůstanou přihlášená. Bez připojení se mobil odhlásí i tak.
- **AC-G2** Opakované použití už vyměněného refresh tokenu po víc než minutě zruší všechny refresh tokeny člena.
  Do minuty se jen odmítne (401), protože jde nejspíš o ztracenou odpověď.
- **AC-G3** Použitý token se pozná po celou dobu své platnosti, úklid ho nesmí smazat dřív. Token zrušený
  odhlášením nebo změnou hesla tuhle pojistku nespustí, jinak by staré zařízení odhlásilo ostatní.
- **AC-G4** Pojistka se spustí nejvýš jednou. Po ní i po změně hesla už žádný dříve vyměněný token člena nic
  nezruší, jinak by držitel starého ukradeného tokenu mohl člena odhlašovat pořád dokola.

## Odloženo do plánu

- Profilovky členů: samostatná feature, viz `docs/features/profilovky/`.
- Limit 10 přihlášení za minutu platí i pro nové přihlášení po změně hesla na webu. Při překročení je heslo
  změněné, ale člen vidí chybu bez vysvětlení.
- Odhlášení v mobilu ani pojistka proti krádeži tokenu registraci zařízení pro push neruší, odhlášený telefon tak
  upozornění dál dostává. Změna hesla ji od 2026-12-29 ruší.
- Admin nemá na webu pole pro heslo jiného člena, AC-E2 je pro tenhle případ splněné jen ve službě.

- Role v mobilu se čtou při přihlášení a startu, nový vůdce uvidí „+“ až po restartu appky.
- Úprava akce na webu přepisovala `Recurrence` a `RecurrenceEndDate`, protože je formulář nenesl. Pole jsou od
  2027-01-02 odstraněná.
- Přechod Flutteru z `package:flutter/material.dart` na `material_ui` (nová závislost).
- Když Google jednou selže při mazání akce, událost v kalendáři člena zůstane, `EventWorkflow` ji podruhé nezkouší.

## Kroky H a I (2027-01-02, hotovo)

Bez změny schématu, API a závislostí.

**H, server.** Soubory: `Demizon.Dal/Interceptors`, `Demizon.Core`, `Demizon.Mvc/Services`, `Demizon.Mvc/Controllers`,
stránky `Rehearsals.razor`, `Public/Events.razor`, `MemberAttendance.razor.cs`, `AttendanceStats.razor`.

- **AC-H1** Otevření spojení nečeká na zápisový zámek: čtení projde, i když jiné spojení drží dlouhý zápis. Nejdřív test,
  který dnešní chování v aplikaci prokáže. Nová databáze má dál `auto_vacuum=INCREMENTAL`.
- **AC-H2** „Dnešek“ se na těchto stránkách a v `RehearsalsController` počítá podle Prahy, ne podle serveru.
- **AC-H3** Počet členů, kterým upozornění odešlo, nezahrnuje ty, u nichž odeslání do prohlížeče selhalo.
- **AC-H4** Ze dvou souběžných změn hesla se stejným starým heslem projde jen jedna.

Výsledek H (hotovo 2027-01-02):

- **H1** potvrzeno testem: čtení na novém spojení čekalo 34 s na cizí zápis. `PRAGMA auto_vacuum` se teď posílá jen do
  prázdné databáze (`page_count` = 0). Databáze s `NONE` potřebuje dál jednorázový `VACUUM` podle `docs/nasazeni.md`.
- **H2** společný výpočet je `TimeProviderExtensions.GetEnsembleNow`, používá ho i `EventsController` a `RehearsalWorkflow`.
- **H3** člen se počítá, když push přijala služba aspoň jednoho jeho prohlížeče nebo telefonu. Záznam v `SentNotifications`
  vzniká dál i po neúspěchu, takže se připomínka neopakuje. Mobil u nich píše, že notifikace
  nemají zapnuté, nebo odeslání selhalo.
- **H4** nová `MemberService.ChangePasswordAsync` porovná ověřený hash s uloženým až pod zápisovým zámkem. Druhá změna
  dostane 400 „Aktuální heslo je nesprávné.“ Web se na současné heslo neptá, jeho změna projde vždy jako dřív.

**I, testy.** Soubory: `Demizon.Tests.E2E/MemberPhotoTests.cs`, infrastruktura E2E, nový zátěžový test, `testing-plan.md`.

- **AC-I1** Známe příčinu jednoho pádu `Admin_nastavi_fotku_jinemu_clenovi` při souběhu sad a je opravená. Když se
  nenajde, zapíše se, co je vyloučené. Delší čekání naslepo není oprava.
  **Hotovo:** test nečekal na Blazor okruh, `NetworkIdle` WebSocket nevidí. Ztratilo se kliknutí na úpravu, soubor
  vybraný dřív, než mu `InputFile` začal naslouchat, nebo vyplněné přihlášení. Pod zátěží starý test spadl 8× z 10,
  opravený prošel 12× z 12. Pomůcky `OpenAsync` a `SelectFileAsync` jsou v `E2ETestBase`, ostatní testy na ně zbývá
  převést, zatím mají opravené jen `LoginAsync`. Viz [`testing-plan.md`](../../testing-plan.md), *Otevírání stránek
  v E2E*.
- **AC-I2** Zátěžový test zpracování obrázků ve vlastním procesu změří paměť proti stropu 128 MB. V rychlé bráně neběží.
  **Hotovo:** `Demizon.Tests.Memory`, v CI vlastní úloha. Strop platí pro jeden buffer, ne pro proces: jedna fotka
  24 Mpx 82 MB, čtyři naráz 152 MB, čtyři PNG po 42 Mpx 554 MB. Souběh nahrání aplikace neomezuje, viz
  [`testing-plan.md`](../../testing-plan.md), *Paměť zpracování fotek*.

## Výsledek

Kroky A až G jsou sloučené v `master`. Testy: 350 unit, 273 integračních, 85 E2E, 125 Flutter.

- **A** docházka na webu navíc dělala osiřelou událost při dvou úpravách za sebou. Mřížka se teď načítá
  až po synchronizaci a `AttendanceService` čte měsíční docházku bez trackeru, který vracel staré ID.
- **B** fotky v mobilu jdou přes `ApiImage` (Dio + `AuthInterceptor`), ne `Image.network`. V úpravě akce
  `Information: null` text nechá, `""` ho smaže.
- **C** `Microsoft.Bcl.Cryptography` a `Microsoft.Extensions.Validation` připnuté na 10.0.16.
- **D** odpojení kalendáře běží až po uložení docházky: neúspěšné odpojení zahodí rozpracované změny
  a docházka by se uložila se starými hodnotami.
- **E** web po změně hesla odešle nové heslo na `/ProcessLogin` stejně jako přihlašovací formulář, nový endpoint
  nevznikl. První admin má dál minimum 12 znaků. Formulář člena už nenese uložený hash: starší otevřená
  stránka by jím vrátila původní heslo. Otevřená stránka na jiném zařízení se odhlásí do minuty.
  Po nasazení se každý na webu jednou přihlásí znovu, mobil si token obnoví sám.
- **F** mobil u každého requestu drží login, pod kterým vznikl, a po odhlášení ho
  neodešle. Uložení člena navíc odpojovalo dříve nahranou fotku a ze starší otevřené stránky obnovilo smazaného
  člena. Audit vynechává i `CostumeQrToken` a u push odběrů `Endpoint` a `Auth`. Starší záznamy s tokenem
  zmizí samy po 90 dnech. Text 400 při špatném aktuálním hesle je nově „Aktuální heslo je nesprávné.“
- **G** mobil zruší i token, který obnova nebo změna hesla vydala až po odhlášení. Na serveru
  zůstane platný do vypršení, když odhlášení proběhne bez připojení nebo když se odpověď obnovy cestou ztratí.
  Pokus se neopakuje, na zařízení už token není. Verze appky před touto změnou odhlašují dál jen lokálně.
  Pojistka proti opakovanému použití nerozezná krádež od ztracené odpovědi, na kterou mobil naváže až po víc než
  minutě: dřív se odhlásil jen ten mobil, teď všechna mobilní zařízení člena. Webu se netýká a vydané JWT doběhnou
  do hodiny. Tokeny vyměněné před nasazením mají `RotatedAt` prázdné a nic nespustí.

**Poučení:** `TestServer` nekontroluje hlavičky, chyby na úrovni Kestrelu zachytí jen test přes
`UseKestrel(0)` (`GoogleTokenRevokedKestrelTests`).
