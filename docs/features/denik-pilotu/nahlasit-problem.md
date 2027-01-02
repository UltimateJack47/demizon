# Deník pilotu: „Nahlásit problém“

> Stav: krok 3, backlog #13, zadaný 2027-01-02, začne po mobilu. Co se ukládá a proč, drží [README](README.md).

Člen napíše, co je špatně, a správce u toho rovnou vidí, co člen předtím dělal. Nic dalšího vyplňovat nemusí.

## Jak to má fungovat

- **Člen:** položka „Nahlásit problém“ na webu v menu administrace, v mobilu v profilu. Otevře okno s jedním polem „Co se stalo?“
  (povinné, nejvýš 500 znaků). Po odeslání: „Díky, správce to má. Kód hlášení: K7Q2M9.“
- **Neúspěch:** okno zůstane otevřené i s textem. V mobilu bez signálu řekne, že hlášení neodešlo.
- **Uložení:** záznam deníku s novým `Kind` `Report`, text v `Text`, kód v `ErrorCode`. Žádná nová tabulka ani migrace.
  Zapisuje se přímo, ne přes frontu: fronta smí záznam zahodit a člen by dostal potvrzení, které neplatí.
- **Vypnutý deník** hlášení nezastaví, jen u něj nebudou předchozí kroky.
- **Správce:** push všem členům s rolí Admin na pozadí, odkaz vede na `/Admin/Activity`. Text hlášení v push není, jen kdo ho poslal.
- **Stránka deníku:** filtr „Jen hlášení“ a u hlášení tlačítko „Co tomu předcházelo“. Ukáže záznamy stejného člena za 30 minut
  před hlášením, nejnovější nahoře, z webu i mobilu.
- **API:** `POST /api/activity/reports`, jen s JWT, tělo `{ "text": "…" }`, vrací 201 a `{ "code": "K7Q2M9" }`. Prázdný nebo
  dlouhý text je 400. Relaci server bere z hlavičky `X-Demizon-Client`.
- **Mobil** před odesláním hlášení nejdřív zkusí odeslat frontu deníku. Když to nejde, hlášení pošle stejně.
- **Ochrana osobních údajů:** do sekce 4 přibude „text problému, který nahlásili“, česky i anglicky. Maže se po 30 dnech jako
  zbytek deníku.

## Akceptační kritéria

- **P-1** Hlášení z webu i z mobilu se uloží s členem, relací, klientem a kódem, který člen viděl.
- **P-2** Prázdný a příliš dlouhý text neprojde, na serveru ani v okně.
- **P-3** Když se hlášení neuloží, člen se to dozví a text mu zůstane.
- **P-4** Push dostane každý Admin a nikdo jiný. Chyba push hlášení neshodí ani nezdrží.
- **P-5** Správce z hlášení jedním klepnutím uvidí předchozí kroky toho člena, ne cizí a ne pozdější.
- **P-6** Hlášení projde i při vypnutém deníku a plné frontě.
- **P-7** Nepřihlášený nahlásit nemůže (401).
- **P-8** Dvojí klepnutí na odeslání uloží jedno hlášení.

**Mimo:** snímek obrazovky, odpověď členovi, stav vyřešeno.
