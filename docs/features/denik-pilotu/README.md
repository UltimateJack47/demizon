# Deník pilotu

> Stav: krok 1 (server a web) zadaný 2027-01-02, backlog #11. Kroky 2 (mobil, #12) a 3 („Nahlásit problém“, #13) čekají.

Když kolega v pilotu nahlásí chybu, má jít bez dalších otázek zjistit, co dělal, co viděl a co se na serveru stalo.
Audit (`AuditLog`) dál drží, kdo co změnil. Deník drží průběh.

Schváleno Jožkou 2027-01-02: nová tabulka, admin stránka, kód chyby v odpovědi API, uchování 30 dní.

## Co se ukládá

Tabulka `ActivityEntries`. Sloupce pro mobil jsou hned, aby krok 2 nepotřeboval migraci.

| Sloupec | Obsah |
|---|---|
| `Id`, `At` | čas v UTC |
| `MemberId` | přihlášený člen, `null` u nepřihlášeného. Jen číslo, bez cizího klíče a navigace |
| `Source` | `Web`, `Api` |
| `Kind` | `Page`, `Click`, `Message`, `Request`, `Error` |
| `Name` | cesta stránky, text tlačítka, metoda a cesta požadavku, u chyby typ výjimky (200 znaků) |
| `Text` | hláška, kterou uživatel viděl, důvod odmítnutí, u chyby zpráva výjimky (500 znaků) |
| `StatusCode`, `DurationMs` | u požadavků API |
| `ErrorCode` | krátký kód chyby, který vidí i uživatel |
| `Details` | výpis zásobníku, jen u chyb (8000 znaků) |
| `Session` | krátký kód okruhu na webu, na API z hlavičky klienta |
| `Client` | prohlížeč, nebo telefon a verze appky z hlavičky `X-Demizon-Client` (200 znaků) |

**Neukládá se:** hesla, tokeny, těla požadavků, query string, hodnoty polí, IP adresa. Stránky nepřihlášených taky ne, jen
chyby. Za tokeny v cestě (`/…/qr/<token>` a podobné) se uloží šablona routy, ne hodnota.

## Jak to vzniká

- **API:** middleware za autentizací, jeden záznam na požadavek `/api/*`. U odpovědi 4xx i text, který dostal klient.
- **Web, stránky:** otevření stránky a každá navigace v okruhu.
- **Web, hlášky:** všechno, co ukázal `ISnackbar`. Řeší se na jednom místě v layoutu, stránky se nemění.
- **Web, kliknutí:** text nebo `aria-label` tlačítka, odkazu, položky menu a přepínače (80 znaků). Nikdy obsah pole.
- **Chyby:** všechno zalogované na úrovni `Error` a výš, se členem a okruhem, ve kterém to vzniklo.
- **Zápis:** přes omezenou frontu v paměti a službu na pozadí po dávkách. Deník nesmí zpomalit ani shodit akci uživatele;
  když nestíhá, zahodí nejstarší a zapíše to do logu. Chyba zápisu deníku se nesmí zapisovat do deníku.
- **Úklid:** 30 dní, v `DiskMaintenanceService`. Z auditu je tabulka vynechaná.
- **Vypnutí:** `Activity:Enabled=false`, výchozí zapnuto.

## Co vidí uživatel

- API při neočekávané chybě vrátí navíc `code` vedle dosavadního `error`.
- Stránka `/Error` ukáže kód. Lišta po pádu okruhu ukáže česky, co se stalo, a kód okruhu, podle kterého jdou záznamy najít.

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
