# Přechod na PostgreSQL

> Stav: schváleno Jožkou 2027-01-02 (Npgsql, nové migrace, v testech `Testcontainers.PostgreSql`). Backlog #14. Začne po kroku 1 [deníku pilotu](../denik-pilotu/README.md).

Demizon poběží nad stejným PostgreSQL 17 jako mru.sk na `jacks-stardust`, s vlastní databází a uživatelem. `backup_db.sh`
zálohuje všechny databáze v tom kontejneru, takže vlastní zálohování databáze odpadá.
Aplikace ještě nikde neběží: žádná data se nepřevádějí a dosavadní migrace nahradí jedna nová.

## Co se musí vyřešit

| Oblast | Dnes v SQLite | V PostgreSQL |
|---|---|---|
| **Souběh** | 17 transakcí spoléhá na to, že `BEGIN` hned drží zápisový zámek celé databáze | `BEGIN` nezamkne nic. Jedna pomocná metoda otevře transakci a vezme `pg_advisory_xact_lock`, všech 17 míst ji použije |
| **Souběh bez transakce** | na transakci čekal i obyčejný zápis odjinud | nečeká. U každé ze 17 transakcí najít zápisy, které jí mohou změnit ověřená data, a dát jim stejný zámek |
| **Čekání na zámek** | `busy_timeout`, `EventProgramService` chytá `SqliteBusy` | `lock_timeout` a `PostgresException` se stavem `55P03` |
| **Časy v UTC** | `Kind` se ztratí, na čtyřech místech se doplňuje | `timestamp with time zone`, `Kind` zůstane `Utc`, doplňování pryč |
| **Místní časy** | `Event.DateFrom/DateTo/MeetingAt`, `Attendance.Date`, `SentNotification.RehearsalDate`, `Member.BirthDate/MemberSince` | `timestamp without time zone`. Npgsql odmítne hodnotu se špatným `Kind`, převod patří do modelu na jedno místo |
| **Login** | `NOCASE` | `citext` jako mru.sk, mění se jen chování u písmen s diakritikou podle locale |
| **Syrové SQL** | dva `INSERT … ON CONFLICT` v `AnnouncementService` | názvy v uvozovkách |
| **Chyba uvnitř transakce** | transakce jde používat dál | transakce je zrušená. Ověřit audit, který selhání dopsání klíčů polyká |
| **Údržba** | WAL, `PRAGMA`, vacuum, `SqliteBusyTimeoutInterceptor` | odpadá, zůstane jen mazání starých řádků |

## Krok 1: aplikace, migrace a testy

- **AC-1** Aplikace i všechny sady běží nad PostgreSQL 17. V produkčním kódu ani v balíčcích není SQLite.
- **AC-2** Jedna migrace vytvoří schéma odpovídající modelu. Start nad prázdnou databází projde a seed založí admina.
- **AC-3** Stávající testy souběhu běží nad skutečnými spojeními PostgreSQL a na verzi bez zámku padají.
- **AC-4** Čas uložený v UTC se vrátí jako UTC a místní čas beze změny, i když server běží v jiné zóně.
- **AC-5** `Jana` a `jana` je jeden login v indexu, při přihlášení i v kontrole obsazeného loginu.
- **AC-6** API vrací stejná data ve stejném tvaru, mobil se nemění.
- **AC-7** Rychlá brána nepotřebuje ruční přípravu: databázi pro testy si zvedne sama přes Testcontainers, lokálně i v CI.
  Lokálně k tomu musí běžet Docker. Když neběží, testy to řeknou srozumitelně. Balíček je jen v testovacích projektech.

Testy smazaných migrací zmizí s nimi. Žádný jiný test se nevynechává.

## Krok 2: provoz

- **AC-8** `docs/nasazeni.md`: databáze a uživatel, připojovací řetězec podle mru.sk (`Maximum Pool Size=5`,
  `GSS Encryption Mode=Disable`), obnova jedné databáze ze společné zálohy a její vyzkoušení.
- **AC-9** `ops/backup-demizon.sh` zálohuje už jen klíče DataProtection.
- **AC-10** Změřená paměť aplikace a PostgreSQL pod zátěží pilotu, podle toho `--memory`.

**Fotky a zálohy:** fotky jsou v databázi a textový `pg_dump` je zapíše asi dvakrát větší. Na serveru jsou 4,1 GB volného
místa a `backup_db.sh` skládá dump všech databází najednou. Kvóta fotek 2 GB by tak shodila i zálohu mru.sk. Pro pilot proto
kvóta 300 MB. Před spuštěním pro celý soubor se fotky musí přesunout mimo databázi, nebo zálohovat zvlášť.

**Repo `scaleway-infrastructure` se v těchto krocích nemění:** push do jeho `master` se hned nasadí na produkci mru.sk.
