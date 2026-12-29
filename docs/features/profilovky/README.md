# Profilovky členů

Rozhodnuto 2026-12-29 (Jožka). Stav: ve vývoji.

Každý člen má nejvýš dvě samostatné fotky. Databáze se nemění: obě jsou `File` s `MemberId`, liší se `IsPublic`.

| | Interní (`IsPublic = false`) | Veřejná (`IsPublic = true`) |
|---|---|---|
| Kdo ji vidí | jen přihlášení | kdokoli |
| Kdo ji nastaví a odebere | člen v profilu, admin u člena | člen v profilu, admin u člena |
| Když chybí | ukáže se veřejná, jinak silueta | silueta, interní se nikdy nepoužije |

## Akceptační kritéria

- **AC-1** Veřejná stránka `/Members` ukazuje u viditelných členů veřejnou fotku, jinak siluetu. Nikdy interní, ani
  přihlášenému. Kdo je na stránce, se nemění (`IsVisible`).
- **AC-2** Detail člena a místa pro přihlášené, která fotku dnes mají ukazovat, berou interní, pak veřejnou, pak siluetu.
- **AC-3** Člen si v profilu na webu nahraje, vymění a odebere každou z fotek zvlášť. U veřejné je napsané, že ji
  uvidí kdokoli na internetu. Admin umí totéž ve formuláři člena. Jiný člen cizí fotku změnit nemůže.
- **AC-4** Nová fotka nahradí dosavadní téhož druhu. Odebrání smaže všechny fotky téhož druhu, aby se neobjevila
  starší. Druhá z fotek zůstane.
- **AC-5** Interní fotku nepřihlášený nedostane ani přes `/api/files/{id}/image`.
- **AC-6** Fotky členů nejsou ve veřejné galerii (`/Photos`, `GET /api/files/gallery`) ani ve správě fotek
  (`ListPhotos`), kde by šla interní omylem zveřejnit.
- **AC-7** Výpis členů nenačítá data fotek, jen jejich ID.

Fotky nahrané dřív zůstávají, jak jsou uložené: formulář člena je vždy ukládal jako interní.
Mobil fotky členů neukazuje a v tomhle kroku se nemění.
