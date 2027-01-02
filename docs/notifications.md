# Notifikační systém – Demizon

> Poslední aktualizace: 2027-01-02 (upozornění na iPhonu). 2026-12-29 (automatické připomínky docházky až od 17:00
> pražského času, viz [`features/opravy-z-auditu`](features/opravy-z-auditu/README.md)).
> Mobilní kanál je Flutter, ne MAUI.

## Přehled

Notifikace jsou plně automatické. Odesílají se pomocí `UnifiedNotificationService` (background hosted service v `Demizon.Mvc`), který každou hodinu zkontroluje podmínky a odešle notifikace oběma kanály:

- **Web Push** (VAPID) – do prohlížeče na desktopu/mobilu
- **FCM** (Firebase Cloud Messaging) – nativní mobilní push přes Flutter app
  (`demizon_flutter/`; MAUI byla předchůdce)

Každý kanál je nezávislý. Povolení notifikací v prohlížeči nespojuje ani neruší mobilní notifikace a naopak.

### V kolik hodin

| Notifikace | Kdy během dne |
|---|---|
| Milníky akcí (2) a připomínky zkoušek (4) | první hodinová kontrola **od 17:00 pražského času** |
| Nová akce (1) | kdykoli, hodinu po založení |
| Ruční a při zrušení (3, 5, 6), krojárka (7, 8) | hned |

- Dny do akce nebo zkoušky se počítají z pražského data (`GoogleCalendar:TimeZone`).
- Když v 17:00 aplikace neběží, připomínku pošle první další kontrola: týž večer, jinak
  následující den od 17:00. Každý milník má proto okno aspoň dva dny.
- „Nová akce“ ani žádná připomínka (automatická i ruční) neodejde, jakmile akce nebo zkouška
  začala. Začátek se porovnává v pražském čase, stejně jako ho drží `Event.DateFrom`.

---

## Typy notifikací

### 1. Nová akce (po zadání do systému)
- **Kdy**: 1 hodinu po vytvoření akce (`Event.CreatedAt + 1h`)
- **Komu**: všem členům
- **Obsah**: název akce + datum + místo (pokud uvedeno)
- **Deduplikace**: jeden záznam na akci (`SentNotification` s `MemberId = null`). Úklid
  starých záznamů ho nemaže, dokud akce existuje, jinak by zpráva odešla podruhé.

> Akce zadané před nasazením nové verze (s `CreatedAt = DateTime.MinValue`) jsou přeskočeny, aby nedošlo ke spamu.

### 2. Připomínky akce (milníkové)
Odesílají se pro každou **budoucí, nezrušenou** akci:

| Milník | Zpráva |
|--------|--------|
| 60 dní před akcí | „Připomínka akce za 2 měsíce" |
| 30 dní před akcí | „Připomínka akce za měsíc" |
| 14 dní před akcí | „Připomínka akce za 2 týdny" |

- **Komu**: pouze členům, od kterých se odpověď čeká a kteří **nemají vyplněnou docházku** na danou akci. Externistům a členům
  skrytým v docházce žádná připomínka (sekce 2 až 5) nechodí, pravidlo je `WhereAttendanceExpected()` (2026-12-29). Pokud se člen v 60d neozval, dostane notifikaci znovu v 30d i 14d. Jakmile si docházku vyplní, na další milník už ji nedostane.
- **Deduplikace**: jeden záznam na akci + milník + člen (`SentNotification` s konkrétním `MemberId`).
- **Legacy kompatibilita**: pokud pro daný milník existuje starý broadcast záznam (`MemberId = null`) z doby před per-member režimem, milník se přeskočí jako již doručený (nezasílá se znovu každému).

#### Inteligentní přeskakování milníků
Pokud je akce zadána pozdě (přesně v den milníku nebo blíž), milník se přeskočí, protože ho
pokryla „Nová akce“. Příklady: akce zadaná 45 dní před konáním → přeskočí se 60d, odejde 30d
a 14d. Akce zadaná 20 dní před konáním → přeskočí se 60d i 30d, odejde pouze 14d.

### 3. Manuální připomínka docházky (admin, akce)
- **Kdo spouští**: admin ručně přes tlačítko „🔔 Upozornit na docházku" v detailu akce v mobilní aplikaci
- **Endpoint**: `POST /api/events/{id}/notify-missing-attendance` (`Demizon.Mvc/Controllers/Api/EventsController.cs`), `[Authorize(Roles = "Admin")]`
- **Kdy**: jen pro nezrušené akce, které ještě nezačaly
- **Komu**: členům, kteří **nemají vyplněnou docházku** na danou akci (stejný filtr jako automatické milníky)
- **Kanály**: FCM + Web Push paralelně
- **Deduplikace**: žádná – je to explicitní akce admina. Zapisuje ale `EventManualReminder`
  na každého adresáta a automatické milníky téže akce ho pak přeskočí.
- **Odpověď**: `NotifyMissingAttendanceResponse { NotifiedCount, SkippedWithAttendance }` pro zobrazení v UI.

### 4. Připomínky zkoušky (nevyplněná docházka)
- **Kdy**: 5 dní, 3 dny a 1 den před každou zkouškou
- **Které dny jsou zkouška**: rozhoduje `IRehearsalService` (jediné místo s pravidlem,
  viz [`features/zkousky-kalendar`](features/zkousky-kalendar/README.md)). Pátek,
  přes který vede nezrušená akce (i vícedenní, ne jen začínající v pátek), zkouškou
  není. **Zrušená zkouška se přeskočí.**
- **Komu**: pouze členům, kteří **nemají vyplněnou docházku** na daný pátek
- **Obsah**: „Zkouška DD.MM.YYYY – nezapomeň vyplnit docházku!"
- **Deduplikace**: jeden záznam na člena + pátek + milník. Koho na tu zkoušku už upozornil
  admin ručně (sekce 5), toho všechny další milníky přeskočí.

### 5. Manuální připomínka docházky (admin, zkouška)
- **Endpoint**: `POST /api/events/rehearsals/notify-missing-attendance?date=yyyy-MM-dd`
- **404**, když v ten den zkouška není, a to i na pátek s akcí (dřív se kontroloval jen
  den v týdnu, takže šlo poslat „zkouška“ na den vystoupení). **400**, když je zrušená
  nebo už začala. V den zkoušky jde připomínku poslat až do jejího začátku.
- Zapisuje `EventManualReminder` s `RehearsalDate`, aby automatické milníky stejného
  člena přeskočily.

### 6. Zrušení zkoušky nebo akce, změna akce (volitelné)
- **Kdo spouští**: admin nebo vůdce, jen když zaškrtne „Upozornit členy“. Výchozí je vypnuto.
  - zkouška: `POST /api/rehearsals/cancellations` s `notify: true`, nebo Blazor
    `/Admin/Rehearsals` a hlavička sloupce v tabulce docházky
  - akce: `PATCH /api/events/{id}/cancel?notify=true` nebo Blazor seznam akcí.
    Reaktivace akce push neposílá nikdy.
  - změna akce: `PUT /api/events/{id}?notify=true` nebo úprava akce na webu a v appce. U zrušené
    nebo už zahájené akce se neposílá.
- **Komu**: kdo **nemá „ne“**, tedy „ano“, „nevím“ i kdo se ještě nevyjádřil.
  U zrušení více zkoušek najednou (prázdniny) jde push **jednou na člena** a vynechá
  jen toho, kdo má „ne“ na všechny zrušené dny.
- **Obsah**: „Zkouška odpadá“ / „Zkoušky odpadají“ + datum (rozsah) + důvod;
  „Akce odpadá“ + název a datum. Když místo zrušené akce vznikla zkouška, text
  to řekne („Místo ní je zkouška 12. 6. v 19:00.“). „Změna akce“ + název, datum a sraz.
- **Data**: `rehearsalDate` (první zrušený den), resp. `eventId`. Tap otevře detail,
  který zrušení ukáže.
- **Záznam**: `RehearsalCancelled` (s `RehearsalDate`) / `EventCancelled`, `EventChanged` (s `EventId`)
  na každého adresáta. Jen pro dohledání, žádná deduplikace na tom nestojí.
- **Program akce** (`RehearsalWorkflow.NotifyEventProgramAsync`): jen tlačítkem „Upozornit členy“ na programu, stejní
  příjemci, záznam `EventChanged`. Data nesou navíc `program=true`, webový push otevře `/Events/Detail/{id}/Program`.
  Na rozdíl od změny akce jde poslat až do jejího konce.
- Zrušení zároveň smaže členům „Zkoušku Demizon“ z Google Calendaru
  (`RehearsalWorkflow`). Obnovení ji vrátí těm, kdo mají „ano“.

### 7. Krojárka — předávky (automaticky)
- **Kdo posílá**: `CostumeWorkflow` při přechodu předávky, z API i z Blazoru.
  Pravidla „komu“ jsou v čisté funkci `CostumeNotifications` (testy
  `CostumeNotificationsTests`). Autor akce zprávu o vlastní akci nedostane nikdy.

| Událost | Komu | Titulek |
|---|---|---|
| odeslaná předávka členovi | příjemce | „Převzetí krojů k potvrzení“ |
| vrácení do krojárky (potvrzené odesláním) | vracející člen | „Kroje vráceny do krojárky“ |
| potvrzené převzetí | zakladatel předávky | „Převzetí potvrzeno“ |
| potvrzené předání **mezi členy** | navíc všichni správci krojárky | „Předání krojů mezi členy“ |
| odmítnuté převzetí | zakladatel + správci, s důvodem | „Převzetí krojů odmítnuto“ |

- **Data**: `costumeTransferId` — tap otevře detail předávky.
- **Záznam**: žádný `SentNotification`; selhání pushe předávku nevrací (ta už je uložená),
  jen se zaloguje.

### 8. Krojárka — připomínka vrácení (ručně)
- **Kdo spouští**: správce krojárky, `/Admin/Costumes/Holders` (vybraným / všem)
  nebo `POST /api/costumes/reminders` `{ memberIds?, message? }`.
- **Komu**: vybraní členové, kteří něco drží; bez výběru všichni držitelé. Kdo nic
  nedrží, se přeskočí.
- **Obsah**: text správce (nebo „Domluv se prosím se správcem krojárky na vrácení.“)
  + „Máš u sebe N ks: K0001, …“.
- **Data**: `costumes = mine` — tap otevře Moje kroje.
- **Odpověď**: `{ recipients, reached }`; `reached` = komu push dorazil aspoň jedním kanálem.

---

### 9. Oznámení souboru (volitelné)
- **Kdo posílá**: admin nebo vůdce při založení oznámení, volba „Poslat upozornění“ je předem zapnutá. Úprava neposílá nic.
- **Komu**: všem kromě autora a externistů, i skrytým v docházce.
- **Obsah**: nadpis a prvních 200 znaků textu.
- **Data**: `announcementId`, webový push otevře `/Admin/Announcements/{id}`.
- **Odesílání** běží na pozadí (`AnnouncementNotifier`), do `SentNotifications` se nezapisuje. Restart aplikace zbytek
  zahodí. Podrobnosti: [`features/oznameni`](features/oznameni/README.md).

## Technická architektura

### Soubory
| Soubor | Popis |
|--------|-------|
| `Demizon.Mvc/Services/Notification/UnifiedNotificationService.cs` | Hlavní background service (spouštění každou hodinu) |
| `Demizon.Dal/Entities/SentNotification.cs` | Entita pro sledování odeslaných notifikací (deduplication) |
| `Demizon.Dal/Entities/Event.cs` | Pole `CreatedAt` pro detekci nových akcí |
| `Demizon.Mvc/Services/FcmService.cs` | FCM odesílání (Firebase) |
| `Demizon.Mvc/Services/Notification/WebPushSender.cs` | Web Push odesílání (VAPID, `PushSubscriptions`) |

> Staré neregistrované service `NotificationHostedService.cs` a
> `AttendanceReminderBackgroundService.cs` byly **smazány** (2026-09-08, branch
> `feat/stardust-disk-optimization`) — obojí nahradil `UnifiedNotificationService`.
> Historii jejich návrhu drží `docs/implementation-plan.md`.

### SentNotification entita
```
SentNotification
├── Id (PK)
├── NotificationType (enum)
├── EventId? (FK → Event) – pro akce
├── MemberId? (FK → Member) – pro individuální (zkoušky), null = broadcast
├── RehearsalDate? (DateTime) – pro zkoušky
└── SentAt (DateTime, UTC)
```

`DiskMaintenanceService` maže záznamy starší než 180 dní, kromě `NewEvent` u existující akce.

### NotificationType enum
| Hodnota | Popis |
|---------|-------|
| `NewEvent` | Notifikace o nové akci |
| `EventReminder60Days` | Připomínka 60 dní předem |
| `EventReminder30Days` | Připomínka 30 dní předem |
| `EventReminder14Days` | Připomínka 14 dní předem |
| `RehearsalReminder5Days` | Připomínka nevyplněné docházky 5 dní předem |
| `RehearsalReminder3Days` | Připomínka nevyplněné docházky 3 dny předem |
| `RehearsalReminder1Day` | Připomínka nevyplněné docházky 1 den předem |
| `EventManualReminder` | Ruční připomínka admina (akce i zkouška) |
| `EventCancelled` | Akce zrušena, push volitelný (sekce 6) |
| `EventChanged` | Akce změněna, push volitelný (sekce 6) |
| `RehearsalCancelled` | Zkouška/období zrušeno, push volitelný (sekce 6) |

---

## Konfigurace

### Web Push (VAPID)
Nastavení v `appsettings.json` pod klíčem `Vapid`:
```json
{
  "Vapid": {
    "Subject": "mailto:...",
    "PublicKey": "...",
    "PrivateKey": "..."
  }
}
```

### FCM
Firebase konfiguraci zajišťuje `FcmService` – nejdřív env
`FIREBASE_CREDENTIAL_JSON` (celý JSON service account), fallback soubor
`Firebase:CredentialFile`. Postup pro kontejner je v [`nasazeni.md`](nasazeni.md).

### Perioda
Service se spouští každou hodinu (`PeriodicTimer(TimeSpan.FromHours(1))`).
Po startu aplikace proběhne první kontrola s 30sekundovým zpožděním. Chyba v kterémkoli
cyklu (i v prvním) se zaloguje a další cyklus běží dál; host kvůli ní nespadne.

---

## Web Push vs. FCM – nezávislost

Push notifikace jsou dva zcela samostatné systémy:
- **Web Push**: subscription je uložena v `PushSubscriptions` tabulce (koncový bod prohlížeče)
- **iPhone a iPad** umí Web Push jen z webu přidaného na plochu (iOS 16.4+). Profil tam místo přepínače ukáže návod.
  O povolení se žádá přímo v klepnutí na přepínač, ne z Blazoru. Podrobnosti i to, jak se otevírá stránka po klepnutí na
  upozornění: [`features/upozorneni-iphone`](features/upozorneni-iphone/README.md).
- **FCM**: device token je uložen v `DeviceTokens` tabulce (zařízení s Flutter
  appkou; dřív MAUI)
- **Změna hesla** smaže zařízení i odběry člena. Mobil se znovu zaregistruje po změně nebo po přihlášení, prohlížeč
  při prvním otevření administrace s novým heslem. Prohlížeč si k tomu v `localStorage` (`demizonPushOwner`) pamatuje
  člena a otisk hesla, se kterým se upozornění zapnula. Se stejným otiskem nebo jiným členem se nic neobnoví.
  Známé omezení: odběr zrušený přes „odregistrovat všechna zařízení“ se po pozdější změně hesla nebo novém přihlášení
  může v jiném prohlížeči vrátit.
- **Odhlášení v mobilu** (i když session ukončí server) zruší token u Firebase a server ho smaže při dalším odeslání.
  Bez signálu se to dokončí při dalším startu (`revoke_device_token`). Token se registruje a ruší jen přes
  `device_registration.dart`, kde to jde jednou frontou.
- **Odhlášení na webu** vede přes stránku `/SignOut`, která smaže odběr tohoto prohlížeče a v `demizonPushOwner` nechá
  člena bez otisku. Stejnému členovi se po přihlášení odběr obnoví. Přímé otevření `/Logout` odběr nesmaže.

Uživatel může mít aktivní oba, jen jeden, nebo žádný. Nemají vliv na sebe navzájem.
Admin může v profilu vidět stav web push subscriptions. Mobilní device tokeny
spravuje Flutter app (přepínač v profilu + sync po přihlášení). Bez
`google-services.json` se FCM na klientovi tiše přeskočí.

---

## Pole `NotifyBeforeDays` na entitě Event

Toto pole existuje v DB schématu z původní implementace (kde se notifikace nastavovaly manuálně per-akci), ale **nový systém ho ignoruje**. Nezobrazuje se ve formulářích ani se nenastavuje při vytváření/úpravě akcí. Může být v budoucnu odstraněno migrací.
