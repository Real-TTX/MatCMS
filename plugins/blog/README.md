# Blog (natives Plugin, Key `blog`)

Bis 2026-11 Teil des Images (eingebautes Plugin), jetzt ein **code-signiertes Paket des MatCMS Store** (`docs/builtin-extraction.md`).
Referenziert nur `MatCMS.Plugin.Abstractions`.

## Was es kann
- Beiträge mit Titelbild, Galerie (Wisch-Galerie/einzeln/Raster), Tags, Anhängen, Quelle und Terminierung; Entwürfe sieht nur der Admin.
- Seiten: Übersicht `/blog`, Beitrag `/blog/{slug}` — gezeichnet über den Template-Teil `post` des **Kerns** (`article.html`), darunter
  was andere Plugins über `content.discussion` beitragen (Forum).
- Block „Beiträge“ (Kacheln oder ganze Beiträge, Tag-Filter, Seiten), Dashboard-Kachel, „Zuletzt bearbeitet“, Sitemap, Link-Ziele,
  `site.search`, `content.item`, Operationen `post.list/read/create/update/delete` (+ intern `post.restore`) für Cloud, MCP und KI-Assistent.
- Editor: „Aus Link übernehmen“ (`IPluginSite.ImportFromLinkAsync`, API 2.2), „KI: Teaser“ (`IPluginSite.AskAiAsync`); die Skripte
  `blog-editor.js` und `ai-seo-field.js` liegen in `assets/` und werden unter `/plugin-assets/blog/` ausgeliefert.

## Feinschliff 2.1
- Das Datumsfeld kennt nur den Tag: Speichern mit demselben Tag behält die Uhrzeit (die Reihenfolge eines Tages blieb sonst nicht),
  ein anderer Tag beginnt um Mitternacht (UTC) — ein Tag in der Zukunft plant den Beitrag (Hinweis am Feld).
- Galerie und Anhänge behalten nur lokale oder http(s)-Adressen (`BlogText.IsSafeUrl`) — beim Speichern UND beim Zeichnen, so sind auch
  ältere Zeilen sicher. Operationen schreiben den Teaser als reinen Text (er wird überall kodiert ausgegeben) und Tags je einmal.
- Das Rückgängig einer Löschung bringt Galerie, Anhänge, Quelle und Erstellungstag mit (`post.read` zeigt sie jetzt auch); ein älteres
  Rückgängig findet den wiederhergestellten Beitrag über seine Adresse — nur wenn er nachweislich derselbe ist (gleicher Erstellungstag);
  gehört die Adresse inzwischen einem anderen Beitrag, lehnt es ab, statt ihn zu überschreiben. `post.create` mit einer Sprache, in der die Website nicht
  veröffentlicht, wird abgelehnt statt in die Hauptsprache geschrieben. `content.item` nennt keinen Beitrag einer abgeschalteten Sprache.
- „Aus Link übernehmen“ und „KI: Teaser“ antworten nur auf POST; der Teaser kommt in der Sprache des Beitrags und ohne Anführungszeichen.
- Seitenzahlen: erste, letzte und zwei um die aktuelle (`…` dazwischen); Filter-Chips und Seitenzahlen nehmen `--bg`/`--line` der Website
  (dunkle Templates), das Bild der Blog-Liste ist auf dem Handy niedriger.
- Texte: unbenutzte Schlüssel des alten Editors entfernt, die Block-Beschriftungen liegen als Rückfall auch im Plugin, Englisch
  geglättet („Import from a link“, „Cover image“ …), „1 Entwurf“ statt „1 Entwürfe“, „Neuer Beitrag“ unter der Liste.

## Mehrsprachig
- Ein Beitrag hat eine Sprache (`Locale`). Beiträge der Standardsprache behalten ihre Adressen (`/blog/{slug}`), andere Sprachen liegen unter
  dem Präfix der Website (`/en/blog/{slug}`, `IPluginSite.LocalePrefix` — folgt „Standardsprache unter /“). Eine Sprache, in der die Website
  nicht veröffentlicht, hat keinen Blog (404).
- Übersetzungen teilen `TranslationGroup` (neue Spalte, vom Plugin und vom Kern deklariert, nie gelöscht/umbenannt). Der Sprachumschalter
  führt von einem Beitrag zu seiner Übersetzung (`PluginResult.WithAlternates`, API 2.2), die Übersicht zu den Übersichten der anderen Sprachen.
- Admin: neuer Beitrag wählt seine Sprache; gespeicherter Beitrag zeigt Übersetzungen und „Übersetzung anlegen (EN)“ (füllt den Editor mit dem
  Original); je Sprache höchstens eine Übersetzung; Liste mit Sprachspalte und Filter (nur bei mehr als einer Sprache).
- Forum-Quelle: `blog:{slug}` für die Standardsprache (wie bisher), `blog:{sprache}_{slug}` für andere.

## Daten
- Tabelle ist die **Kerntabelle `Posts`** (adoptiert, `BlogStore.Columns` = `src/MatCMS/Services/PostsTable.cs` — beide Listen gleich halten).
  Die Sicherung trägt `Posts` im Kern, mit oder ohne Plugin.

## Bauen
`./pack-native.ps1 -Path ./blog` → `dist/blog-<version>.zip`, dann `tools/StoreSign sign-code` (Matthias' Schlüssel). Unsigniert wird der Key
`blog` von jeder Website abgelehnt (`BuiltInPlugins.FormerKeys`).
