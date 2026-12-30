# Stav projektu a plán další práce

> **Živý dokument a vstupní bod.** Průběžně aktualizovat při každé dokončené položce.
> Založeno: 2026-09-08. Poslední aktualizace: 2026-12-29 (audit proti kódu, sekce H).
>
> Účel: předat kontext další session (Claude / kdokoli) — co je hotové, na co
> nesahat, co zbývá a v jakém pořadí.
>
> **Tohle je jediný dopředný plán.** Featury v [`features/`](features/) říkají,
> co se stalo v nich; „co teď“ je jen tady. Rozcestník: [`README.md`](README.md).

**Větev:** `master` (= `origin/master`). **Host:** `Demizon.Mvc` (Blazor Server + API).
**Aplikace zatím není v produkci.**

| | Stav |
|---|---|
| Testy | **1089** — 72 unit + 435 web + 364 integration + 218 E2E; Flutter 285 (2026-12-30 zelené) |
| CI | [`test.yml`](../.github/workflows/test.yml) — tři úlohy: `Demizon.Backend.slnf`, `Demizon.E2E.slnf` a Flutter |
| Docker image | 30 MB publish payload, 190 MB image (`aspnet:10.0-alpine` + ICU + tzdata, stejný base jako mru.sk) |

Kontrakty, pasti prostředí a příkazy jsou v [`../AGENTS.md`](../AGENTS.md) —
nekopírují se sem, aby nezastaraly na dvou místech.

---

## Kde se skončilo (2026-12-30)

Smazat, až to bude vyřízené.

1. **Lokální `master` není pushnutý:** noty v mobilu a konec upozornění po odhlášení. Push je schválený po zelených testech.
   Na spojeném stavu prošly Unit 72 a Integration 364, sady Web, E2E a Flutter se nedoběhly. Každá část zvlášť prošla celá.
2. **Upozornění na iPhonu** (schváleno, nezačato): manifest s `display: standalone` a ikony, dotaz na povolení přímo
   z klepnutí (dnes jde přes SignalR, takže ho iPhone neukáže), návod v profilu, použitelnost webu z plochy (cesta zpět,
   výřez). `service-worker.js` ukazuje na neexistující `/favicon.png`. Jen Demizon.Mvc a testy, bez změny API a databáze.
3. **Složku `Demizon.Maui` smazat**, nikdo ji nepoužívá. Nejdřív z ní převzít ikonu pro Flutter a web.
4. **Čeká na Jožku:**
   - adresa `app.demizon.cz` (správce domény přidá jeden DNS záznam), záložně `demizon.obrtlik.cz`;
   - souhlas změřit přes SSH volnou paměť a disk na `jacks-stardust`, kde by appka běžela vedle mru.sk (1 GB RAM, 9 GB disk);
   - souhlas s vlastním podpisovým klíčem místo debug, se stažením APK na webu po přihlášení a s hláškou „je nová verze“
     (přidá do API verzi a stažení).
5. **Návrh provozu:** zálohy stejným rclone na OneDrive jako mru.sk, jen přidat šifrování. Google bude během roku 2027
   vyžadovat ověřeného vývojáře i u APK mimo Play: účet zdarma do 50 zařízení, neomezený 25 dolarů.
6. Na počítači chybí Android SDK, APK tu nejde sestavit.

---

## Uzavřené featury

Podrobnosti, zdůvodnění a naměřená čísla jsou v záznamech; tady jen co to
znamená pro další práci.

| Feature | Záznam | Co z toho platí |
|---|---|---|
| Disková optimalizace pro Stardust | [`disk-optimalizace`](features/disk-optimalizace/README.md) | ImageSharp, kvóty, purge, WAL, RID publish, odtrackovaná dev DB, DataProtection klíče, env overlay, 30 × 3 min okruhy |
| Role členů | [`features/role-clenu/`](features/role-clenu/README.md) | Víc rolí na člena (`MemberRoles`), `ContentManager` pro obsah webu, kontrakt `roles: string[]`, MAUI vyřazená ze slnx a neudržuje se |
| Kvalita: Result, testy, vizuální QA | [`features/kvalita-result-testy/`](features/kvalita-result-testy/README.md) | Result kontrakt napříč službami, E2E sada, validace formulářů, 13 opravených chyb |

### Na co nesahat — je hotové

- **Disk a paměť.** Nezačínej další diskovou optimalizaci. Co zbývá, jsou ops
  kroky při nasazení (viz D).
- **Result kontrakt.** Služby vracejí `Result`/`Result<int>` a volající ho
  kontrolují. Nevracet to na `bool`.
- **Validace dialogových formulářů.** Všechny, které mají povinná pole, mají
  `MudForm` a kontrolu v OK handleru. `AttendanceForm` ji záměrně nemá — nemá
  co validovat.
- **Bootstrap prvního admina.** `POST /api/database/seed` je zamčený za
  `Bootstrap__SeedToken` a po prvním použití se sám vypne. Postup v hosting plánu.

### Zablokované na vlastní průchod

- **Per-page render mode** — anonymní stránky pořád otevírají plný SignalR okruh.
  Je to migrace celého Blazor hostu, ne přepínač. Naměřeno ~1,8 MB na okruh,
  takže to při dnešní velikosti souboru nehoří.
- **`IDbContextFactory`** — lazy loading + kontext scoped na celý okruh.
  Několikadenní refaktor s vysokým rizikem regresí.

---

## A. Než poleze na veřejnou IP

- [x] **Seed endpoint zamčený.** Tři pojistky (404 bez tokenu, 401 na špatný
      token, 409 nad neprázdnou databází), heslo se nevrací a v kódu žádné není.
- [x] **Záloha `/data`** — [`ops/backup-demizon.sh`](../ops/backup-demizon.sh),
      `sqlite3 ".backup"` + `integrity_check` + off-site kopie. Cron a postup
      obnovy (včetně smazání starého WAL/SHM) v hosting plánu.
- [x] **EF globální filtr vs. required relace** — prošetřeno, model se záměrně
      nemění, chování zamykají testy.
- [ ] **VAPID klíče vygenerovat až při nasazení**, mimo repozitář, a předat přes
      `Vapid__*`. Dnešní hodnoty v `appsettings.Production.json` jsou navíc jen
      slepené GUIDy, ne platné P-256 klíče — takže web push zatím nikdy nefungoval.
      Historii kvůli nim není třeba přepisovat. Příkaz v [`nasazeni.md`](nasazeni.md).
- [ ] **Jednorázový plný `VACUUM`** na produkční SQLite po zapnutí
      `auto_vacuum=INCREMENTAL` (chce ~2× volného místa). Periodický
      `incremental_vacuum` už běží. Příkaz v [`nasazeni.md`](nasazeni.md).

---

## B. Flutter — hlavní produktová práce

**Kód, který šel dopsat bez telefonu, je hotový.** Zbývá dostat klienta
do rukou — to bez Firebase konzole a fyzického telefonu nejde.
**Odloženo na později** (2026-09-09).

Podrobný seznam je v [`flutter-prepis/`](features/flutter-prepis/README.md).

### Hotové v kódu

- [x] **Notifikační stack.** Cold / background / foreground + pending replay
      po loginu, reset po odhlášení, foreground přes lokální notifikace
      na kanálu `demizon_channel`. Bez `google-services.json` se FCM tiše
      přeskočí. Zamčeno v `test/notification_navigation_test.dart`.
- [x] DateTime na drátě u zkoušek (`?date=`) — interceptor posílá
      `yyyy-MM-dd`, ne ISO instant. Zamčeno v `test/contract_test.dart`.
- [x] Duální režim akce / zkouška — `EventDetailArgs.fromRoute` a
      `MemberAttendanceTarget.isRehearsal`. Zamčeno testy.
- [x] Auth refresh 5 min + 401 — kód je v `auth_interceptor.dart`.
- [x] Křížová tabulka — zamrzlý sloupec jmen i gesture aréna jsou v kódu.
- [x] **Proklik na emulátoru proti lokálnímu backendu** (2026-10-14). Našel
      a opravil 4 chyby: neobnovený přehled po uložení docházky, admin editace
      docházky člena (router čekal `extra`), „zpět“ po přepnutí tabů zavřel appku
      (go_router 14 → 18), data minulého uživatele po přihlášení jiného.
      Detail a postup: [`flutter-prepis`](features/flutter-prepis/README.md#proklik-proti-lokálnímu-backendu-2026-10-14).

### Čeká na člověka (Firebase konzole + telefon)

- [x] `flutterfire configure` (Android, 2026-10-29) — iOS až s Macem
- [ ] Ikony a splash (`flutter_launcher_icons`, `flutter_native_splash`)
      ze `Demizon.Maui/Resources/AppIcon/` + `demizon_flutter/assets/images/demizon_logo.jpg`
- [ ] **Release keystore** — Flutter release se zatím podepisuje debug klíčem;
      pro update přes rozdanou MAUI appku musí být stejný keystore jako MAUI.
      Kde je, není známo.
- [x] **Telefon proti lokálnímu backendu** (2026-10-29, Galaxy S25, Wi-Fi ladění +
      `adb reverse tcp:5272`). Opravený tmavý režim, horní lišta, výdej/příjem.
- [ ] Běh na **fyzickém telefonu** proti živému API — hlavně ťuknutí
      na notifikaci a auth refresh. Docházka, tabulka, akce, tance a profil
      jsou ověřené na emulátoru.

Až tohle pojede:

- [x] `Demizon.Maui` vyřazená z `Demizon.slnx` (2026-10-26). **MAUI se neudržuje**,
      kontrakty na ni neberou ohled, složka zůstává jen jako historie.
- [ ] Offline cache — MAUI ji neměla, není regrese, jen vylepšení k zvážení.

---

## C. Backend

- [x] **Osiřelé události v Google Calendaru** u nové docházky — opraveno v obou
      směrech (vytvořená událost se po selhaném uložení ruší, ID smazané se
      z databáze nuluje).
- [x] **Zahazované `bool` z Core služeb** — převedeno na `Result`/`Result<T>`,
      všech 35 volajících kontroluje výsledek.
- [x] **Vizuální kontrola MudBlazoru 9.9** — automatizovaná část v E2E,
      ruční proklikání hotové, tři nálezy opravené.
- [x] **Automatické FCM připomínky zkoušky nesly `data: null`.** Tap na
      notifikaci proto nemohl otevřít detail. Teď posílají `rehearsalDate`
      stejně jako ruční připomínka.
- [x] **`Demizon.Api`.** Paralelní host je pryč (`71d9916`). Jediný web host
      je `Demizon.Mvc`. Flutter i Blazor jedou proti němu. Není co dávat do CI
      ani co mazat.
- [x] **Testy `GoogleCalendarService`** nad skutečnou službou s podvrženým HTTP (`GoogleCalendarServiceTests`, 2026-12-29).
- [ ] *Jen kdyby bylo potřeba:* náhrada ImageSharp 3.1.12 za **NetVips** (nebo
      SkiaSharp). Dnes netřeba — zranitelnosti 3.1.x jsou mimo naši cestu
      (`Directory.Build.props`). Kandidáti a postup:
      [`disk-optimalizace`](features/disk-optimalizace/README.md).

---

## D. Nasazení (až bude doména)

**Postup shora dolů je v [`nasazeni.md`](nasazeni.md)** (VAPID, Firebase env,
`VACUUM`, nginx vhost, seed, cron, CI). Tady jen co zbývá, ať STATUS zůstane
krátký:

- [ ] Doména. Dnes `AllowedHosts` v `appsettings.Production.json` i
      `GoogleCalendar.RedirectUri` míří na Railway — na Scalewayu by každý request
      skončil HTTP 400. (Základní `appsettings.json` už `demizon.cz` obsahuje.)
- [ ] HTTPS přes master nginx + certbot (vhost podle `mru.conf`), Kestrel jen HTTP
      na localhost. Ne `dotnet dev-certs`. Caddy ne, na 443 už sedí nginx.
- [x] `ForwardedHeaders` v `Program.cs` (2026-09-30, `ForwardedHeadersTests`).
- [x] Rate limiter podle IP (2026-09-30). Dřív jedno okno 5/min pro všechny a i pro
      `/api/auth/refresh` — po push notifikaci by šestý člověk dostal 429.
      Dnes `auth` 10/min/IP (heslo, seed) a `refresh` 60/min/IP, viz `ApiLimitTests`.
- [ ] Google OAuth redirect URI 1:1 s Google Cloud Console.
- [ ] Registry: zůstat u Docker Hubu (`jackeq/demizon-mvc`) nebo GHCR.
- [ ] `build.yml` — po testech image `latest` + `sha-<commit>`.
- [ ] `deploy.yml` — `workflow_dispatch` / release, SSH `docker pull` + restart + prune.
- [ ] Image stavět s `docker build --pull`: zranitelnosti v .NET runtime 10.0.0–10.0.15 opravuje 10.0.16.
- [ ] Na hostiteli `/etc/docker/daemon.json` s rotací logů.
- [ ] Firebase credentials do kontejneru (`FIREBASE_CREDENTIAL_JSON`), jinak FCM
      jen zaloguje warning a mlčí.
- [ ] Naplánovat cron na `ops/backup-demizon.sh` a **vyzkoušet obnovu**, ne jen záloh.

---

## E. Testy

Podrobnosti, konvence a co která sada hlídá: [`testing-plan.md`](testing-plan.md).

- [x] **Oddělit HTTP testy do `Demizon.Tests.Web`** (2026-12-30). Čistá logika v `Demizon.Tests.Unit` běží 5 s.
- [ ] **Zátěžový test paměti** obrazového pipeline proti stropu 128 MB. Chce
      vlastní proces, v testovacím hostu se RSS neizoluje.
- [ ] **bUnit** — nízká priorita, E2E pokrývá, proč byl na seznamu. Zbývá pro
      případ izolované komponenty s vnucenými parametry.

---

## F. Kalendář zkoušek

Záznam: [`features/zkousky-kalendar/`](features/zkousky-kalendar/README.md).
**Hotové v kódu (2026-10-01).** Pravidlo „pátek bez akce“ žije jen v
`RehearsalSchedule` / `IRehearsalService`. Zkoušky jdou rušit jednotlivě i po
obdobích (`RehearsalCancellation`, `/Admin/Rehearsals`, `/api/rehearsals/cancellations`).
Google Calendar a volitelný push řeší `RehearsalWorkflow`.

- [x] A–C: `RehearsalSchedule` + `IRehearsalService`, přepojit pět míst, validace upsertu
- [x] D–G: tabulka `RehearsalCancellation`, admin UI, úklid Google Calendar, Flutter
- [x] Rušení a obnovení zkoušky z appky, smí i vůdce (2026-10-29).
- [ ] Flutter část (zrušená zkouška, zamčená docházka) ověřit na telefonu spolu s B. Stejně pokyny a obsazení akce (H).
- [ ] `Event.Recurrence` / `RecurrenceEndDate` jsou kandidáti na odstranění
      (rozhodnutí 7), ale až samostatně, protože pole nese `EventDto`.

**Pozor:** časy akcí jsou v DB **místní** (Europe/Prague), ne UTC. Podrobnosti
v záznamu featury, sekce *Současný stav*.

---

## G. Krojárka

Záznam: [`features/krojarka/`](features/krojarka/README.md). **Hotové v kódu (2026-10-26).** Zbývá ověřit Flutter část na telefonu spolu s B.
Inventář krojů po kusech i počtem, QR štítky, předávky s fotkou každého kusu
a potvrzením příjemce, předávky člen → člen, údržba, inventura.

- [x] 0: více rolí na člena — [`role-clenu`](features/role-clenu/README.md) (2026-10-26). `Leader` a `CostumeKeeper` přibudou v kroku A
- [x] A–B: model + migrace, Core služby (2026-10-26)
- [x] C: API `/api/costumes` (2026-10-26)
- [x] D: Blazor — katalog, štítky, Moje kroje, potvrzení, karta kusu, kdo co má (2026-10-26)
- [x] E: předávka se skenem z mobilního webu (2026-10-26)
- [x] F: notifikace předávek + ruční připomínky vrácení (2026-10-26)
- [x] G: údržba, inventura, hodnota (2026-10-26)
- [x] H: Flutter — Moje kroje, potvrzení, předávka se skenem a fotoaparátem, tab správce (2026-10-26)
- [x] První proklik na telefonu (2026-10-29): opraven prázdný výdej/příjem, detail předávky, výběr ze seznamu
- [ ] Sken štítku kamerou, fotka u předávky a push na telefonu

---

## H. Opravy z auditu a nové funkce

Práci dělají subagenti podle [`agenti.md`](agenti.md).

- [x] **Opravy z auditu** (2026-12-29): [`opravy-z-auditu`](features/opravy-z-auditu/README.md).
- [x] Heslo aspoň 8 znaků, jeho změna odhlásí ostatní zařízení, víc mobilů najednou (2026-12-29, kroky E a F).
- [x] Odhlášení v mobilu i na serveru a odhlášení všech mobilů při podezření na krádež tokenu (2026-12-29, krok G).
- [x] Profilovky členů: interní a veřejná zvlášť (2026-12-29, `docs/features/profilovky/`).
- [x] Akce smazaná nebo upravená na webu se promítne do Google kalendářů členů (2026-12-29, `EventWorkflow`).
      Další drobnosti jsou v záznamu auditu, *Odloženo do plánu*.
- [x] Pokyny k akci (čas a místo srazu, kroj), obsazení akce po skupinách a správa akcí pro vůdce (2026-12-29):
      [`pokyny-a-obsazeni`](features/pokyny-a-obsazeni/README.md). Drobné nálezy jsou v záznamu, *Odloženo do plánu*.
- [x] Docházku ostatních mění na webu jen admin, vlastní každý (2026-12-29): [role](features/role-clenu/README.md).
- [x] Vůdce zruší i obnoví zkoušku z hlavičky tabulky docházky, vlastní CSS a JS se načítají s verzí (2026-12-29).
- [x] Připomínky docházky nechodí externistům ani skrytým členům, člen bez odpovědi na akci není „ne“ a součty
      v tabulce sedí s obsazením akce (2026-12-29).
- [x] Změna hesla vypne upozornění na odhlášených zařízeních (2026-12-29): [`notifications.md`](notifications.md).
- [x] Program vystoupení: pořadí tanců u akce na webu, v mobilu i bez signálu a k tisku (2026-12-29):
      [`program-vystoupeni`](features/program-vystoupeni/README.md). Na telefonu ověřit spolu s B.
- [x] Noty u tanců na webu: ABC notace, transpozice a tisk (2026-12-30): [`noty`](features/noty/README.md).
- [x] Noty v mobilu (2026-12-30): [`noty`](features/noty/README.md). Na telefonu ověřit spolu s B.
- [x] Oznámení souboru: zpráva všem, upozornění, seznam a kdo nečetl, web i mobil (2026-12-30):
      [`oznameni`](features/oznameni/README.md). Na telefonu ověřit spolu s B.
- [ ] Mobil: detail předávky krojů otevřený z notifikace nemá šipku zpět ani taby. Zjištěno čtením kódu, ověřit na telefonu.
- [ ] E2E `MemberPhotoTests.Admin_nastavi_fotku_jinemu_clenovi` jednou spadl při souběhu tří sad, příčina neznámá. Další běhy prošly.
- [x] Po odhlášení už na zařízení nic nechodí, web i mobil, a oznámení nechodí externistům (2026-12-30):
      [`notifications.md`](notifications.md).
- [ ] Upozornění na iPhonu: web přidaný na plochu. Před pilotem (rozhodnuto 2026-12-30).
- [ ] `PRAGMA auto_vacuum` v `SqliteBusyTimeoutInterceptor` si při otevření spojení bere zápisový zámek, takže při dlouhém
      zápisu čekají i čtení. Ověřeno v čistém SQLite, v aplikaci ne.

Další nápady bez termínu: odběr kalendáře (.ics), prezenčka, poptávka vystoupení a nábor, kdo co tančí.

---

## Doporučené pořadí

1. **Flutter na telefonu. (B)** Odloženo. Postup:
   [`flutter-prepis`](features/flutter-prepis/README.md) → *Až budeš mít Firebase a telefon*.
2. **Až bude jasná doména. (D + A)** Postup shora dolů:
   [`nasazeni.md`](nasazeni.md) → *Až budeš nasazovat*. nginx vhost, secrets, seed,
   VAPID, `VACUUM`, cron záloh + vyzkoušená obnova, CI.

Bez telefonu a bez domény je na řadě **H**. Položky v E (oddělit HTTP testy, zátěž paměti,
bUnit) jsou úklid s nízkou prioritou.

Nezačínej další diskovou optimalizaci ani per-page render mode.

---

## Příkazy

```bash
dotnet test Demizon.Backend.slnf     # unit + integrační (rychlá brána)
dotnet test Demizon.E2E.slnf         # E2E v prohlížeči (chce Chromium)
dotnet run --project Demizon.Mvc/Demizon.Mvc.csproj
# EF: startup host je Mvc
dotnet ef migrations add <Name> --project Demizon.Dal --startup-project Demizon.Mvc
# Flutter (v demizon_flutter/; *.g.dart jsou gitignorované)
flutter pub get && dart run build_runner build && flutter analyze && flutter test
```

Chování aplikace, kontrakty a pasti prostředí: [`../AGENTS.md`](../AGENTS.md).
Commity ve stylu stávající historie (`fix(...)`, `test(...)`, `docs(...)`),
na `master`, pokud uživatel neřekne jinak.
