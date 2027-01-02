# Upozornění na iPhonu

> Založeno 2027-01-02. Stav: 🔨 probíhá. Schválil Jožka 2026-12-30, bez změny API a databáze.

iPhone umí webová upozornění jen ze stránky přidané na plochu (iOS 16.4+) a na povolení se zeptá jen přímo z klepnutí.
Web zatím nejde na plochu přidat jako aplikace a dotaz na povolení jde oklikou přes server, takže ho iPhone neukáže.

## Zadání

Vlastněné soubory: `Demizon.Mvc` kromě `Controllers/`, `Services/` a stránek z kroku H v
[`opravy-z-auditu`](../opravy-z-auditu/README.md); testy v `Demizon.Tests.Web` a `Demizon.Tests.E2E` v nových souborech.

- **AC-1** Web má manifest (`display: standalone`, název Demižón, `start_url` na docházku, ikony 192, 512 a maskable)
  a `apple-touch-icon` 180 px bez průhlednosti. Zdroj ikony je `Demizon.Maui/Resources/AppIcon/appicon.svg`.
  Všechny odkazované soubory existují a vracejí správný typ, i nepřihlášenému.
- **AC-2** `service-worker.js` ukazuje na existující ikonu i odznak.
- **AC-3** Povolení se v prohlížeči vyžádá přímo v obsluze klepnutí, bez předchozí cesty na server a bez čekání na jiný
  asynchronní krok. Dosavadní chování (vlastník odběru, odhlášení, obnovení po změně hesla) platí dál.
- **AC-4** V Safari na iPhonu mimo plochu ukáže profil návod, jak web přidat na plochu, místo hlášky, že prohlížeč
  upozornění nepodporuje. Z plochy ukáže přepínač. iPad, který se hlásí jako Mac, se chová stejně.
- **AC-5** Z plochy jde web ovládat bez lišty prohlížeče: na vnořených stránkách je cesta zpět, obsah ani horní lišta
  nejsou pod výřezem a spodní okraj nepřekáží. V běžném prohlížeči se nic nemění.
- **AC-6** Klepnutí na upozornění otevře správnou stránku i v už spuštěné aplikaci z plochy.

Skutečné doručení na iPhone ověří až Jožka po nasazení na HTTPS s platnými VAPID klíči.
