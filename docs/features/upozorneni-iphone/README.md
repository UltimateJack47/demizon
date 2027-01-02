# Upozornění na iPhonu

> Založeno 2027-01-02. Stav: naprogramováno, čeká na review a ověření na iPhonu. Schválil Jožka 2026-12-30, bez změny API a databáze.

iPhone umí webová upozornění jen ze stránky přidané na plochu (iOS 16.4+) a na povolení se zeptá jen přímo z klepnutí.
Před touhle feature web na plochu přidat nešel a dotaz na povolení šel oklikou přes server, takže ho iPhone neukázal.

## Jak to funguje

| Co | Kde |
|---|---|
| Manifest, začíná se na docházce | `wwwroot/site.webmanifest`, odkaz v `_Layout.cshtml` |
| Ikony z `appicon.svg` na bílém pozadí, odznak pro Android je jen srdce | `wwwroot/icons/` |
| Poznání iPhonu a spuštění z plochy | `wwwroot/js/installed-app.js` (`demizonApp`), načítá se v `<head>` |
| Odstupy od výřezu a spodního okraje | konec `site.css`, třída `.demi-installed` na `<html>` |
| Dotaz na povolení a návod | konec `push-notifications.js`, `Profile.razor` |
| Klepnutí na upozornění | `service-worker.js` (`openPage`) a `onmessage` v `push-notifications.js` |
| Hláška místo stránky, na kterou návštěvník nesmí | `Shared/AccessDenied.razor`, použitá v `App.razor` a `AdminMainLayout.razor` |
| Návrat po přihlášení a kontrola adresy | `Services/Authentication/SignInReturnUrl.cs`, `Login.razor`, `AuthenticationService.Login` |
| Stejný návrat z propojení Google Kalendáře (`/google/*`) | `LoginPath` v `MvcAuthenticationServicesRegistrationExtension` |

- **Povolení:** přepínač v profilu je v prvku s `data-push-toggle`. Klepnutí i klávesy na něm odchytí posluchač přímo
  v prohlížeči a hned zavolá `Notification.requestPermission()`. Blazor pak přes `demizonPush.subscribe` jen počká na
  odpověď a odběr uloží jako dřív. Service worker se registruje až po povolení. Než se zjistí stav, je přepínač vypnutý.
  Když se povolení nebo odběr nepodaří, vrátí se zpátky a další klepnutí se zeptá znovu.
- **Návod** se ukáže na iPhonu a iPadu, když prohlížeč upozornění neumí a web neběží z plochy. iPad se pozná podle
  dotykové obrazovky, protože se hlásí jako Mac.
- **Z plochy:** `viewport-fit=cover` a odstupy se zapnou jen tam, v prohlížeči se stránka nemění. Cestu zpět dávají
  šipky, které vnořené stránky měly už dřív, a menu. Aplikace z plochy má vlastní cookies, takže se člen musí
  přihlásit znovu. Bez „Zapamatovat mě“ ho telefon po zavření odhlásí.
- **Přihlášení:** nepřihlášený na kterékoli stránce administrace uvidí tlačítko „Přihlásit se“. Cíl nese parametr
  `returnUrl`, drží se i po špatném hesle a ověřuje se až na serveru při přesměrování. Projde jen cesta v rámci webu,
  která není přihlašovací ani odhlašovací stránka, jinak se jde na `/Admin`. Ikona v liště cíl nepředává. Členovi bez
  potřebné role se místo tlačítka ukáže, že nemá oprávnění. Hlášky jsou jen česky jako celá administrace.
- **Klepnutí na upozornění:** service worker se otevřených oken zeptá, jestli běží z plochy. Takové okno přejde na
  stránku samo, celým načtením, protože po chvíli na pozadí už spojení Blazoru nebývá. Když se do 0,5 s nikdo neozve,
  otevře se nové okno. Opožděnou zprávu poslechne jen iPhone a iPad, kde má aplikace jediné okno a stránka se teprve
  probouzí; na Androidu a počítači zůstane původní okno, kde bylo. V běžném prohlížeči se dál otevírá nová karta.
  Rozepsané neuložené změny se tím na iPhonu ztratí, Safari varování před odchodem neumí.

## Testy

| AC | Test |
|---|---|
| 1, 2 | `Demizon.Tests.Web/InstallableWebTests` |
| 3 | `InstalledAppTests`: pořadí volání, klepnutí i klávesy, odmítnutí, zavřený dotaz; dosavadní chování `PushSubscriptionRestoreTests` |
| 4 | `InstalledAppTests.Profil_ukaze_navod_nebo_prepinac` (iPhone, iPad, Mac, z plochy, starý iOS) |
| 5 | `InstalledAppTests`: výřez na výšku i na šířku, spodní lišta, šipky zpět, přihlášení, beze změny v prohlížeči |
| 6 | `InstalledAppTests.Klepnuti_na_upozorneni_*` nad skutečným service workerem, `Opozdena_odpoved_*` |
| 7, 8, 9 | `Demizon.Tests.Web/SignInReturnUrlTests` (všechny stránky administrace, adresy), `SignInReturnTests` v prohlížeči |

Testy běží v Chromiu, které iPhone jen předstírá. **Neověřeno na zařízení:** dotaz na povolení a doručení, přechod na
stránku z uspané aplikace, skutečné odstupy, propojení Google Kalendáře a otevření dokumentu u tance z plochy.
Zavírací křížek fotogalerie má odstup od výřezu, ale test na něj není.

## Zadání

Vlastněné soubory: `Demizon.Mvc` kromě `Controllers/`, `Services/` a stránek z kroku H v
[`opravy-z-auditu`](../opravy-z-auditu/README.md); testy v `Demizon.Tests.Web` a `Demizon.Tests.E2E` v nových souborech.

- **AC-1** Web má manifest (`display: standalone`, název Demižón, `start_url` na docházku, ikony 192, 512 a maskable)
  a `apple-touch-icon` 180 px bez průhlednosti. Zdroj ikony je `demizon_flutter/tool/app_icon/appicon.svg`.
  Všechny odkazované soubory existují a vracejí správný typ, i nepřihlášenému.
- **AC-2** `service-worker.js` ukazuje na existující ikonu i odznak.
- **AC-3** Povolení se v prohlížeči vyžádá přímo v obsluze klepnutí, bez předchozí cesty na server a bez čekání na jiný
  asynchronní krok. Dosavadní chování (vlastník odběru, odhlášení, obnovení po změně hesla) platí dál.
- **AC-4** V Safari na iPhonu mimo plochu ukáže profil návod, jak web přidat na plochu, místo hlášky, že prohlížeč
  upozornění nepodporuje. Z plochy ukáže přepínač. iPad, který se hlásí jako Mac, se chová stejně.
- **AC-5** Z plochy jde web ovládat bez lišty prohlížeče: na vnořených stránkách je cesta zpět, obsah ani horní lišta
  nejsou pod výřezem a spodní okraj nepřekáží. V běžném prohlížeči se nic nemění.
- **AC-6** Klepnutí na upozornění otevře správnou stránku i v už spuštěné aplikaci z plochy.

Doplněno 2027-01-02, schválil Jožka:

- **AC-7** Nepřihlášený na kterékoli stránce administrace uvidí místo anglického „Not authorized“ krátkou českou hlášku
  a tlačítko k přihlášení. Přihlášený bez potřebné role dostane jinou hlášku, bez tlačítka.
- **AC-8** Po přihlášení tímhle tlačítkem se člen vrátí na původní stránku včetně parametrů v cestě i v dotazu. Špatné
  heslo cíl nezahodí. Ikona v liště vede dál na `/Admin`, změna hesla na profil.
- **AC-9** Návratovou adresu ověří server při přesměrování: jen cesta v rámci webu, bez cizích adres, řídicích znaků,
  jejich zakódovaných podob a bez smyčky na `/Login`, `/Logout`, `/SignOut` a `/ProcessLogin`. Jinak `/Admin`.

Skutečné doručení na iPhone ověří až Jožka po nasazení na HTTPS s platnými VAPID klíči.
