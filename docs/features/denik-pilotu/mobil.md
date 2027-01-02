# Deník pilotu: mobil

> Stav: krok 2, backlog #12, zadaný 2027-01-02. Co se ukládá a proč, drží [README](README.md).

Aplikace posílá na server obrazovky, hlášky a chyby, i ty, které vznikly bez signálu. Co uživatel na serveru udělal, je už
v záznamech požadavků. Spojí je společný kód relace.

## Rozhraní

Každý požadavek na API nese dvě hlavičky, obě jen ASCII:
- `X-Demizon-Client`: systém, telefon a verze, třeba `Android 14; Pixel 7; 1.0.0`, nejvýš 200 znaků.
- `X-Demizon-Session`: 8 znaků `A-Z0-9`, nový kód při každém startu aplikace.

`POST /api/activity`, jen s JWT, vrací 204:

```json
{ "entries": [ { "at": "2027-01-02T18:40:12.123Z", "session": "K7Q2M9XA", "kind": "page", "name": "/events/12",
                 "text": null, "errorCode": null, "details": null } ] }
```

- `kind` je `page`, `message` nebo `error`. Nejvýš 100 záznamů, víc nebo neznámý `kind` je 400.
- `session` u záznamu platí před hlavičkou, protože může pocházet z dřívějšího běhu aplikace.
- Člen se bere z tokenu. Zdroj je `Mobile`. Delší texty server zkrátí.
- Záznam starší 30 dní server zahodí, čas z budoucnosti nahradí svým.
- Požadavek na `/api/activity` se sám do deníku nezapisuje. Při vypnutém deníku vrací 204 a nic neuloží.

## Aplikace

- **Obrazovka:** každá změna adresy v `go_router`, bez query.
- **Hláška:** každý `SnackBar`, na jednom místě nad celou aplikací, obrazovky se nemění.
- **Chyba:** `FlutterError.onError`, `PlatformDispatcher.onError` a požadavek, který k serveru nedošel. Odpověď serveru
  s chybou zapisuje server. Kód z pole `code` se ukáže uživateli v textu chyby.
- **Fronta:** soubor v telefonu, nejvýš 500 záznamů, při přeplnění se zahodí nejstarší. Chyba se zapíše hned.
- **Odeslání:** po dávkách při běhu, při odchodu na pozadí, po návratu signálu a po startu. Smaže se až po úspěchu. Ztracená
  odpověď smí záznam zdvojit.
- **Člen:** záznam si pamatuje, kdo byl přihlášený, a pošle se jen pod ním. Záznam bez přihlášení se pošle po přihlášení.
- **Kliknutí** se v mobilu neukládají, Flutter je nemá kde spolehlivě zachytit na jednom místě.

## Akceptační kritéria

- **M-1** Obě hlavičky jdou s každým požadavkem včetně obnovy tokenu a odhlášení.
- **M-2** Přechod mezi obrazovkami, hláška a nezachycená chyba se uloží ve správném pořadí.
- **M-3** Bez signálu se záznamy drží i přes restart a po návratu signálu odejdou právě jednou.
- **M-4** Po odhlášení a přihlášení jiného člena se záznamy prvního nepošlou pod druhým.
- **M-5** V záznamech není heslo, token, tělo požadavku, query ani hodnota pole. Platí i pro texty výjimek z `dio`.
- **M-6** Chyba deníku nikdy neshodí ani nezdrží aplikaci a sama se do deníku nezapisuje.
- **M-7** Server: platné záznamy uloží pod členem z tokenu, bez přihlášení 401, přes 100 záznamů 400.
- **M-8** Při chybě serveru s `code` uživatel kód vidí.
