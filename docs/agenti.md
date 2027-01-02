# Práce s agenty

> Založeno 2026-12-29 podle postupu z repa slovik, zmenšeno na velikost tohoto projektu.

Hlavní session zadává a kontroluje, kód píšou subagenti. Stav zůstává v [`STATUS.md`](STATUS.md),
zadání a výsledek kroku v README dané feature. Žádný další plán se nezakládá.

## Průběh kroku

1. **Zadání** píše hlavní session do README feature: cíl, vlastněné soubory, závislosti, akceptační
   kritéria (AC). Změny schématu DB, API a nové závislosti schvaluje Jožka jednou, v plánu feature.
2. **Subagent** implementuje, napíše test ke každému AC, spustí kontroly a commituje.
3. **Hlavní session** projde diff, ověří vlastnictví souborů a **sama spustí testy**. Co nesedí, vrací.
4. **Review** celé feature dělá jiný agent než autor. Nálezy se opraví, nebo zapíšou do `STATUS.md`.
5. **Push** dělá jen hlavní session, po zelených testech (povoleno 2026-12-29 pro tohle repo). Potom
   zkontroluje výsledek CI.

## Pravidla pro subagenta

- Přečti `AGENTS.md`, tenhle soubor a svůj krok v README feature.
- Pracuj jen ve svém worktree a jen na svých souborech. Změnu jinde nedělej, popiš ji v reportu.
- Commituj po uzavřených částech, anglicky, conventional commits, jen vyjmenované cesty. Nepushuj,
  nepoužívej amend, stash, reset ani `--no-verify`. Další agenty nespouštěj.
- Test nevypínej ani neoslabuj. Když má krok změnit chování, které test zamyká, uprav ho a napiš to.
- Nová závislost, migrace nebo změna kontraktu mimo zadání: zastav a nahlas.
- Nečti `.mcp.json`, `appsettings.Local.json` ani jiné soubory s tajnými hodnotami.
- Strop 350 tisíc tokenů. Když se blíží, skonči na zeleném commitu a popiš zbytek.

**Kontroly:** backend `dotnet test Demizon.Backend.slnf`; změna webového UI navíc `Demizon.E2E.slnf`;
Flutter `flutter pub get`, `dart run build_runner build`, `flutter analyze`, `flutter test`.

**Report:** stav (hotovo / částečně / blokováno), AC a jejich testy, přesné výsledky kontrol,
**co neproběhlo**, odchylky od zadání, commity, nálezy mimo zadání.

## Souběh

Nejvýš dva píšící agenti (čtyři, když to Jožka pro danou práci povolí), každý ve vlastním worktree (sdílené `bin/obj` se zamykají). Souběžné kroky
nesmí vlastnit stejný soubor. Jen jeden agent naráz smí měnit: migrace v `Demizon.Dal`, `Demizon.Contracts`,
`Program.cs`, `CoreServicesRegistrationExtension.cs`, resx, `*.csproj`, `pubspec.*`.
`STATUS.md` mění jen hlavní session.
