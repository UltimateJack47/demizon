# Profilovky členů

Rozhodnuto 2026-12-29 (Jožka). Stav: v kódu, web hotový.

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

## Jak to funguje dnes

- **Pravidla jsou v `MemberPhotoService`** (Core): výběr fotky, výměna, odebrání i to, kdo smí měnit. Oprávnění se
  čte z databáze při každém uložení, takže odebraná role admina platí i na otevřené stránce.
- **Výměna** běží v jedné transakci: smaže všechny fotky téhož druhu a vloží novou. Když vložení selže, stará zůstane.
  Limity a zpracování obrázku dělá `FileUploadService`, důvod odmítnutí se ukáže uživateli.
- **Úpravy** jsou v jedné komponentě `MemberPhotosEditor`, v profilu i ve formuláři člena. Ukládají se hned po
  nahrání, tlačítko formuláře ani „Zrušit“ na ně nemá vliv. `MemberService.UpdateAsync` fotky nemění.
- **Zobrazení:** `/Members` bere `GetPublicIdsAsync` (jen ID, jeden dotaz na všechny členy), detail člena
  `MemberPhotoIds.ForSignedIn`. Obrázek se načítá z `/api/files/{id}/image`, `File.Path` se nepoužívá.
- **Galerie a správa fotek** vynechávají soubory s `MemberId`.

Při zakládání nového člena fotku nahrát nejde, nejdřív musí člen existovat. Dřív to formulář uměl, ale fotka se
nikde neukázala. Kdyby se založil člen a fotka selhala, zůstal by formulář napůl uložený.

**Známé omezení:** fotka člena, kterou někdo dřív ve správě fotek přiřadil k tanci, zůstává i ve fotkách toho tance.
Nově ji tam přiřadit nejde.

Testy: `MemberPhotoServiceTests` (AC-2, 3, 4, 7), `MemberPhotosApiTests` (AC-1, 5, 6), `MemberPhotoTests` v prohlížeči
(AC-1 až 4, správa fotek z AC-6).
