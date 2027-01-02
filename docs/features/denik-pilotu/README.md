# Deník pilotu

> Stav: krok 1 (server a web) hotový 2027-01-02 na větvi `denik-pilotu`, backlog #11, čeká na review a nasazení. Kroky 2 (mobil, #12) a 3 („Nahlásit problém“, #13) čekají.

Když kolega v pilotu nahlásí chybu, má jít bez dalších otázek zjistit, co dělal, co viděl a co se na serveru stalo.
Audit (`AuditLog`) dál drží, kdo co změnil. Deník drží průběh.

Schváleno Jožkou 2027-01-02: nová tabulka, admin stránka, kód chyby v odpovědi API, uchování 30 dní.

## Co se ukládá

Tabulka `ActivityEntries`. Sloupce pro mobil jsou hned, aby krok 2 nepotřeboval migraci.

| Sloupec | Obsah |
|---|---|
| `Id`, `At` | čas v UTC |
| `MemberId` | přihlášený člen, `null` u nepřihlášeného. Jen číslo, bez cizího klíče a navigace |
| `Source` | `Web`, `Api`, `Server` (služby na pozadí, bez člena a kódu) |
| `Kind` | `Page`, `Click`, `Message`, `Request`, `Error` |
| `Name` | cesta stránky, text tlačítka, závažnost hlášky, metoda a cesta požadavku, u chyby typ výjimky (200 znaků) |
| `Text` | hláška, kterou uživatel viděl, důvod odmítnutí, u chyby zpráva výjimky (500 znaků) |
| `StatusCode`, `DurationMs` | u požadavků API |
| `ErrorCode` | krátký kód chyby, který vidí i uživatel. V okruhu je to kód okruhu, u API jeden kód na požadavek |
| `Details` | kdo chybu zalogoval, šablona zprávy a výpis zásobníku, jen u chyb (8000 znaků) |
| `Session` | krátký kód okruhu na webu, na API z hlavičky klienta |
| `Client` | prohlížeč, nebo telefon a verze appky z hlavičky `X-Demizon-Client` (200 znaků) |

**Neukládá se:** hesla, tokeny, těla požadavků, query string, hodnoty polí, IP adresa. Stránky nepřihlášených taky ne, jen
chyby. Za tokeny v cestě (`/…/qr/<token>` a podobné) se uloží šablona routy, ne hodnota.

## Jak to funguje

```
požadavek ─ ActivityMiddleware ─ obsluha výjimek ─ … ─ autorizace ─ UseActivityMember ─ controller / stránka
okruh ───── ActivityCircuitHandler ─ ActivityPageView (stránky), ActivityRecorder (hlášky, kliknutí)
LogError ── ActivityLoggerProvider
                 └─ všechno: ActivityScope (kdo) → ActivityJournal (fronta) → ActivityWriter (dávky) → ActivityEntries
```

- **Kdo a kde:** `ActivityScope` je `AsyncLocal` s členem, kódem, okruhem a klientem. Zakládá ho každý požadavek a jednou
  každý okruh. Okruh ho nastaví kolem všeho, co v něm běží, včetně prvního vykreslení. Člen se bere z id v přihlášení.
- **API:** jeden záznam na požadavek `/api/*`. Middleware je **před** obsluhou výjimek, jinak by neznal výsledný stav.
  Důvod odmítnutí si bere `ActivityResultFilter` z objektu odpovědi, tělo nikdo nečte. Odpověď bez těla (403, 429) má v `Text`
  název stavu. U chyby v JSON jen klíč, hláška cituje tělo. Načtené obrázky se neukládají, galerie by zahltila průběh.
- **Nepřihlášení:** ukládá se jen chyba 5xx a odmítnutí na `/api/auth/*` (nepovedené přihlášení), kromě 429. Dohromady nejvýš
  100 záznamů za hodinu, pak jeden řádek `ActivityJournal` řekne, že se další neukládají. Bez toho by robot vytlačil
  záznamy členů z fronty a zaplnil disk.
- **Cesty:** z parametrů routy se ukládají jen čísla a `code`, když má tvar inventárního kódu kroje, jinak zůstane `{token}`. U adresy, kterou
  žádná routa nezná, se vynechají části delší než 15 znaků.
- **Stránky:** `ActivityPageView` v routeru, ten jediný zná šablonu routy. Předběžné vykreslení se nepočítá.
- **Hlášky a kliknutí:** `ActivityRecorder` v kořenové komponentě `App`, ne v layoutu. Layout se při přechodu mezi webem
  a administrací vymění, kořen ne, takže se nic neuloží dvakrát. Kliknutí hlásí `wwwroot/js/activity.js`, naslouchá jen
  přihlášenému. Z adresy v popisku zůstane jen server, odkaz v oznámení by prozradil heslo ke schůzce. Dny v kalendáři a položky výběru jsou hodnota pole, ty se nehlásí.
- **Chyby:** všechno od úrovně `Error`, jen dvě kategorie ne (`ExceptionHandlerMiddleware`, `Database.Command`), protože tutéž
  chybu zaloguje znovu ten, koho se týká. Ze zprávy logu s výjimkou se ukládá jen šablona: hodnoty v ní bývají i tokeny zařízení.
- **Zápis:** fronta na 2000 záznamů, zápis jednou za vteřinu po nejvýš 200. Plná fronta zahodí nejstarší a napíše to do logu.
  Dávka, která se nezapíše ani na třetí pokus, se zahodí taky. Zapisovač je ztlumený (`ActivityScope.IsMuted`), jeho chyby
  jdou jen do logu. Při vypnutí aplikace se zastavuje poslední a frontu dopíše.
- **Úklid:** 30 dní, v `DiskMaintenanceService`. Z auditu je tabulka vynechaná.
- **Vypnutí:** `Activity:Enabled=false` (`Activity__Enabled`), výchozí zapnuto. Kód chyby vidí uživatel i pak a je v logu aplikace.

**Hlavička pro krok 2:** `X-Demizon-Client: Android 15; Pixel 8; 1.4.0; session=K7M2QX`. Co je za `session=`, jde do `Session`,
zbytek do `Client`. Bez hlavičky je v `Client` prohlížeč z `User-Agent`.

## Co vidí uživatel

- API při neočekávané chybě vrátí navíc `code` vedle dosavadního `error`.
- Stránka `/Error` ukáže kód. Lišta po pádu okruhu ukáže česky, co se stalo, a kód okruhu, podle kterého jdou záznamy najít.
  Kód je v liště už z načtení stránky (`_Host` ho předá okruhu), takže funguje i při pádu hned po otevření.

- Stránka `/Privacy-Policy` česky i anglicky říká, co se zaznamenává, proč a jak dlouho (schváleno Jožkou 2027-01-02). Kdo změní,
  co se ukládá nebo na jak dlouho, mění i ji. Lhůty hlídá `PrivacyPolicyTests`. V měsíčních zálohách záznamy přežívají
  400 dní, proto stránka slibuje nejdéle 15 měsíců. Po konci pilotu se sekce smaže nebo přepíše.

## Admin stránka `/Admin/Activity`

Jen role Admin, odkaz v admin menu. Filtr: člen, od–do, jen chyby, kód chyby nebo okruhu. Nejnovější nahoře, po stránkách,
časy v Praze, detail chyby rozbalením. Na telefonu použitelná (`DataLabel`).

## Krok 1: akceptační kritéria

- **AC-1** Požadavek API uloží člena, metodu, cestu, stav a dobu. U 400, 403, 404 i 409 také text z odpovědi.
- **AC-2** V žádném záznamu není heslo, token, tělo požadavku ani query string: přihlášení, změna hesla, obnova tokenu,
  QR člena, `/google/callback`.
- **AC-3** Přihlášený na webu: otevření stránky, přechod, kliknutí i hláška se uloží ve správném pořadí se členem a okruhem.
- **AC-4** Nepřihlášený návštěvník nezanechá záznam, jen když nastane chyba.
- **AC-5** Neošetřená výjimka v API i v okruhu uloží chybu se členem, kódem a zásobníkem a uživatel ten kód vidí.
- **AC-6** Nedostupná nebo zamčená databáze deníku nezdrží ani neshodí požadavek a nezacyklí se. Při vypnutí aplikace se
  fronta dopíše.
- **AC-7** Záznamy starší 30 dní zmizí, mladší zůstanou.
- **AC-8** `/Admin/Activity` pustí jen Admina. Filtry fungují a stránkují v databázi, ne v paměti.
- **AC-9** `Activity:Enabled=false` nezapíše nic.
- **AC-10** Kód nepoužívá nic, co umí jen SQLite: bez syrového SQL, časy s `DateTimeKind.Utc`. Databáze se možná změní na
  PostgreSQL.

**Mimo krok 1:** mobil, tlačítko „Nahlásit problém“, export, upozornění na chyby.

## Odchylky kroku 1 od zadání

- Hlášky sbírá komponenta v `App`, ne v layoutech, a middleware API stojí před obsluhou výjimek, ne za autentizací. Proč: výš.
- `Source` má navíc `Server`.
- Lišta po pádu okruhu byla bílým písmem na světle žluté a zčásti pod menu, kód by nikdo nepřečetl. Opraveno v `site.css`.
- Stránka `/Error` je nově česky a bez textu o vývojovém režimu.

## Co deník neukáže

- Přepínač ovládaný klávesnicí (MudBlazor při něm kliknutí nevyvolá) a výběr položky v seznamu nebo kalendáři.
- Fotky, které appce server odmítl: `/api/files/{id}/image` je anonymní a token ověřuje až controller, takže člen není známý.
- Odmítnutý požadavek s prošlým tokenem (401). Následná obnova tokenu v deníku je.
- Chyby, které stránka ukáže jinak než přes `ISnackbar` (`MudAlert`), pokud je zároveň nezaloguje.
- Kód u odmítnutí 500, které služba sama ošetřila (`ResultErrorKind.Failure`): v deníku je, klientovi se neposílá.
