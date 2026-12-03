# Ablage — Dokumente und Dateien (Plugin-Entwurf)

Stand: 03.12.2026 — **Entwurf + Phase 1 gebaut** (`plugins/ablage` 0.1). Phase 2 nur entworfen, wird erst nach OK gebaut.

Auslöser (Matthias, 03.12.2026): „Ich möchte Dokumente bearbeiten / erstellen können, z. B. für den Vereinsvorstand – aber das Plugin
kann man doch generell halten? … PDFs verwalten usw.“

## 1. Was es ist und was nicht

Ein **allgemeines** Store-Plugin (nativ, Key `ablage`, Ordner `plugins/ablage`) für Ordner und Dateien mit Rechten — die Ablage eines
Vorstands, die Unterlagen eines Teams, die öffentlichen Downloads einer Seite (Satzung, Beitragsordnung, Flyer). Erster Anwendungsfall:
der Vereinsvorstand verwaltet seine Dokumente.

| Frage | Entscheidung |
| --- | --- |
| Basis | **Neues Plugin.** `docs` ist ein öffentliches Markdown-Wiki ohne Rechte und ohne Dateien; `verein` hat Dokumente zum Bestätigen mit je einem Anhang — vereinsspezifisch, keine allgemeine Ablage. |
| Art | **Natives Store-Plugin**, code-signiert wie Forum/Verein/Docs; nur gegen `MatCMS.Plugin.Abstractions` (API 2.x, AssemblyVersion bleibt 2.0.0.0) |
| Wer | Die **Mitgliederkonten der Website** (`SiteMember`, `ctx.Member`, Rollen, 2FA der Mitglieder). Kein eigener Login. Dazu der Admin im Backoffice. |
| Wo liegen Dateien | **Privat in `ctx.Files`** (`appdata/plugin-files/ablage/…`), **nie unter `/uploads`**. Ausgeliefert nur über eine Route des Plugins, die bei JEDER Anfrage die Rechte prüft. |
| Verein | Kennt das Plugin nicht. Rollen kommen über die Ereignis-Konvention `member.roles` (§5). |
| Sprachen | Deutsch und Englisch überall (Admin, Mitgliederbereich, Einstellungen, Block, Store-Texte), Tabelle `AblageStrings` + Schlüssel-Test |

## 2. Datenmodell

Tabellen (auf der Platte `p_ablage_*`, im Backup und Aufräumen durch den Host):

**`folders`** — der Ordnerbaum.

| Spalte | Bedeutung |
| --- | --- |
| `parent_id` | Elternordner, `0` = oberste Ebene |
| `name`, `description`, `sort` | Anzeige |
| `read_mode` | `""` erben · `public` alle (auch nicht angemeldet) · `members` alle angemeldeten Mitglieder · `roles` Mitglieder mit einer der Rollen · `none` nur Backoffice |
| `read_roles` | Rollen (Komma-Liste) für `roles` |
| `write_mode` | `""` erben · `roles` · `none` nur Backoffice |
| `write_roles` | Rollen für `roles` |
| `created`/`created_by`/`created_name`, `updated`, `deleted`/`deleted_by`/`deleted_name` | wer/wann; `deleted` gesetzt = im Papierkorb |

**`files`** — eine Datei mit ihrer aktuellen Version.

| Spalte | Bedeutung |
| --- | --- |
| `folder_id` | Ordner |
| `name` | Dateiname, wie er angezeigt und beim Herunterladen benutzt wird (`Satzung 2026.pdf`) |
| `title`, `description`, `tags` | Suche und Anzeige; Schlagwörter durch Komma getrennt, so wie getippt, Vergleich ohne Groß/Klein |
| `ext`, `type`, `size`, `sha256` | der aktuellen Version |
| `version` | Nummer der aktuellen Version |
| `downloads` | Zähler |
| `created…`, `updated…`, `deleted…` | wie bei Ordnern |

**`versions`** — jede hochgeladene Fassung, eindeutig (`file_id`, `version`).

| Spalte | Bedeutung |
| --- | --- |
| `store` | Name in `ctx.Files`: `f/{file_id}/{version}{ext}` — nie aus einer Anfrage gebildet |
| `original`, `size`, `sha256`, `type`, `ext`, `note` | was hochgeladen wurde |
| `created`, `created_by`, `created_name` | wer |

**`activity`** — wer hat was getan: `at`, `by`, `by_name`, `action` (`upload`, `version`, `rename`, `move`, `edit`, `trash`, `restore`,
`purge`, `folder.create`, `folder.edit`, `folder.rights`, …), `kind` (`file`/`folder`), `item_id`, `item_name` (Name zum Zeitpunkt),
`detail`. Herunterladen wird NICHT protokolliert (nur der Zähler) — ein Protokoll, wer wann welches Dokument gelesen hat, wäre
Verhaltensdaten ohne Zweck.

`by` ist `m:{memberId}` (Mitglied), `a:{name}` (Backoffice), `api:{name}`/`op` (Operation). `by_name` ist der Name zum Zeitpunkt —
beim Löschen eines Kontos (`host.member.erase`) wird er überall zu „Gelöschtes Mitglied“ und `by` zu `m:0`.

## 3. Rechte

- **Lesen und Schreiben getrennt, je Ordner, nach Rollen der Mitglieder.** Schreiben schließt Lesen ein.
- **Vererbung:** Ein Ordner ohne eigene Einstellung (`""`) hat die seines Elternordners; die oberste Ebene ohne Einstellung ist `none`
  (nur Backoffice) — **eine neue Ablage ist zu**, nichts wird aus Versehen sichtbar. Eine eigene Einstellung ersetzt die geerbte
  (auch nach oben: ein öffentlicher Ordner „Satzung“ unter „Verein“ ist öffentlich, ohne dass „Verein“ es ist).
- **Schreiben** heißt: hochladen, neue Version, umbenennen, Schlagwörter, innerhalb beschreibbarer Ordner verschieben, Unterordner
  anlegen, in den Papierkorb legen und aus ihm zurückholen. **Rechte ändern, endgültig löschen und Ordner auf oberster Ebene anlegen
  nur im Backoffice** — sonst könnte ein Schreiber einen Ordner des Vorstands öffentlich machen. Ein Unterordner, den ein Mitglied
  anlegt, erbt immer.
- **Der Admin (Backoffice) darf alles**, auch auf den öffentlichen Seiten der Ablage.
- **Optional 2FA** (Einstellung `twoFactor`: aus · zum Schreiben · für alles außer Öffentliches): ein Mitglied ohne zweiten Faktor
  wird zu `/anmelden/sicherheit?pflicht=1&returnUrl=…` geschickt — wie beim Verein.
- Wer etwas nicht lesen darf, bekommt **404**, nicht 403 (verrät nicht, dass es den Ordner gibt).
- Die Prüfung ist reiner Code (`AblageRights`, ohne Datenbank, eigene Tests): `Effective(folder, ancestors)` → (read, write),
  `CanRead(viewer)`, `CanWrite(viewer)`.

## 4. Adressen

Mitgliederbereich (öffentliche Routen, Texte in der Sprache der Seite, `/en/ablage` geht auch):

| Adresse | Was |
| --- | --- |
| `/ablage` | Startseite: die obersten Ordner, die man lesen darf, Suche, „zuletzt geändert“ |
| `/ablage/ordner/{id}` | Ordner: Brotkrumen, Unterordner, Dateien; mit Schreibrecht: Hochladen (mehrere Dateien), Ordner anlegen, umbenennen |
| `/ablage/datei/{id}` | Datei: Vorschau (PDF im Browser, Bilder), Daten, Versionen, Verlauf; mit Schreibrecht: neue Version, Daten ändern, verschieben, Papierkorb |
| `/ablage/datei/{id}/download` | die Datei (`?v=3` eine ältere Version, `?inline=1` zur Vorschau) — Rechte bei jeder Anfrage |
| `/ablage/suche?q=` | Suche nach Name, Titel, Schlagwort, Beschreibung — nur in lesbaren Ordnern |
| `/ablage/papierkorb` | Papierkorb der Ordner, die man beschreiben darf: zurückholen |
| `/ablage/hochladen` | POST-Ziel für Dateien (nur Mitglieder, Antiforgery, großes Limit) |

Formulare tragen Antiforgery (dann `no-store`); Lesen geht auch ohne Anmeldung, wenn der Ordner öffentlich ist.
**Download:** `Content-Disposition` (`inline` nur für PDF und Bilder, sonst `attachment`), `X-Content-Type-Options: nosniff`,
`Cache-Control: private, no-store`, Bilder zusätzlich mit `Content-Security-Policy: … sandbox`. Gestreamt (`FromStream`, Range).
Erlaubt sind PDF, Office (doc/docx/xls/xlsx/ppt/pptx/odt/ods/odp), Bilder (jpg/png/webp/gif), txt/csv/md, zip — **nie HTML, SVG oder
Skripte** (eine Datei wird im Browser gezeigt). PDF, Bilder, OOXML/ODF (zip) und alte Office-Dateien werden an ihren ersten Bytes
erkannt; passt der Inhalt nicht zur Endung, wird abgelehnt.

Backoffice (`/admin/p/ablage/…`, Bereich „Ablage“ mit eigenem Menü, nur `Ui.*`):

| Seite | Was |
| --- | --- |
| `folders` | Ordnerbaum als Liste (eingerückt, Rechte als Text, Zahl der Dateien), „Neuer Ordner“ |
| `folders/{id}` | ein Ordner: Name, Eltern, Beschreibung, **Rechte** (Lesen/Schreiben, Rollen als Schlagwörter mit Vorschlägen), Dateien, Hochladen |
| `files/{id}` | eine Datei: Daten, Versionen (laden, zurückholen), neue Version, Verlauf |
| `search` | Suche über alles |
| `trash` | Papierkorb: zurückholen, endgültig löschen, leeren |
| `log` | Protokoll mit Filter |
| `_settings` | Name des Bereichs, max. Dateigröße, Tage im Papierkorb, 2FA |

Dazu: Dashboard-Kachel, Link-Ziele (`/ablage`, öffentliche Ordner), ein **Block „Dateien eines Ordners“** (`ablage_folder`, Ordner aus
einer Liste) — zeigt einem Besucher genau, was er lesen darf (Satzung auf der öffentlichen Vereinsseite, Protokolle im Mitgliederbereich).

## 5. Verein ohne Verweis

Verein führt Rollen in **seiner eigenen** Tabelle (`people.roles`, „Vorstand“ = die Rollen aus seiner Einstellung `board`), nicht in den
Rollen des Website-Kontos. Ablage darf Verein nicht kennen. Entscheidung: **Ereignis-Konvention**, wie `site.search` und `member.data`:

- **`member.roles`** `{member_id}` → `{roles:["Kassierer","vorstand"]}` — jedes Plugin, das Rollen für Konten führt, antwortet mit den
  Rollen dieses Kontos. Ablage nimmt die Rollen des Kontos (`ctx.Member.Roles`) **plus** alle Antworten (einmal je Anfrage).
- **`member.roles.list`** `{}` → `{roles:[…]}` — die Rollennamen, die ein Plugin vergibt; Ablage schlägt sie im Rechte-Formular vor.
- **Verein (1.23) antwortet** mit den Rollen der Person, die zu diesem Konto gehört (nur eine aktive, kein Kind), mit **`mitglied`** und — gehört sie zum Vorstand —
  zusätzlich mit **`vorstand`**. So schreibt man in der Ablage einfach `vorstand` und es gilt, wer im Verein gerade im Vorstand ist.
  Ein ausgetretenes Mitglied verliert die Rollen sofort, ohne dass jemand die Ablage anfasst.

Verworfen: Verein schreibt Rollen in die Website-Konten — es gibt dafür keine API, zwei Plugins schrieben in dieselbe Spalte, und
ein abgeschaltetes Verein-Plugin hinterließe Rollen, die nicht mehr stimmen.

## 6. Operationen (KI, Cloud-MCP, MCP der Website)

| Operation | Schreibt | Personenbezogen |
| --- | --- | --- |
| `folder.list` (Baum mit Rechten, Zahl der Dateien) | nein | nein |
| `folder.create`, `folder.update` (Name, Eltern, Beschreibung, Rechte), `folder.delete` (Papierkorb) | ja | nein |
| `file.list` (Ordner, Suche, Schlagwort), `file.read` (Daten + Versionen, kein Inhalt) | nein | **ja** |
| `file.create` (Inhalt base64, ≤ 10 MB), `file.update` (Name, Titel, Beschreibung, Schlagwörter, Ordner), `file.delete` (Papierkorb) | ja | **ja** |
| `activity.list` | nein | **ja** |
| intern: `folder.remove`, `folder.restore`, `file.remove`, `file.restore` (Rückgängig) | | |

Dateien sind „personenbezogen“: Namen und Inhalte von Vorstandsunterlagen handeln oft von Menschen, und jede Antwort an den
KI-Assistenten geht an einen fremden Anbieter. Der Assistent kann deshalb die Struktur anlegen, aber keine Dateien sehen; ein
MCP-Schlüssel braucht `ablage:personal`. Ordnernamen gelten als Struktur.

## 7. Datenschutz und Backup

- Tabellen und `ctx.Files` gehören dem Host: Backup (Schalter „Plugin-Dateien“), Restore, Aufräumen, „Plugin löschen“.
- `host.member.erase`: Namen in Dateien, Versionen, Ordnern und Protokoll werden „Gelöschtes Mitglied“; Dateien bleiben (sie gehören
  dem Verein, nicht dem Hochladenden). `host.member.export`: was das Konto hochgeladen und getan hat (Namen, Zeitpunkte).
- Papierkorb: nach `trashDays` (Standard 30) löscht ein täglicher Job endgültig — die Datei samt allen Versionen.

## 8. Phasen

**Phase 1 (gebaut, 0.1):** Ordner/Dateien, Rechte mit Vererbung, Hochladen, Versionen, Papierkorb, PDF-/Bild-Vorschau, Suche,
Protokoll, Mitgliederbereich, Backoffice, Block, Download-Route, Operationen, DE/EN, Ereignis `member.roles` (+ Verein 1.23 antwortet),
Tests `AblageTests`, `AblageRightsTests`, `AblageOpsTests`, `AblageStringsTests`.

**Phase 2 (nur Entwurf — erst nach OK):**
- **Dokumente im Browser schreiben:** eine Datei der Art `doc` (Endung `.md`, Inhalt Markdown in einer Version wie jede andere Datei,
  also mit Versionen und Papierkorb). Editor: Markdown mit Vorschau, gerendert vom eigenen sicheren Renderer nach dem Muster von
  `DocsMarkdown` (alles kodieren, nur eigene Tags heraus, Adressen über `SafeUrl`) — kopiert, nicht referenziert (Plugins kennen
  einander nicht). Kein Rich-Text-Editor mit freiem HTML.
- **PDF-Export mit Briefkopf** wie Verein (`IPluginSite.LogoUrl`, Name/Adresse aus Einstellungen, ein eigener kleiner PDF-Schreiber wie
  `ShopPdf`/`VereinPdf`), als neue Version „PDF“ neben dem Text ablegbar.
- **Vorlagen:** Ordner „Vorlagen“ mit Markdown-Dokumenten und Platzhaltern (`{{datum}}`, `{{titel}}`, `{{seite}}`); „Neu aus Vorlage“
  (Protokoll, Einladung, Rundschreiben). Mitgelieferte Starter nur einmal angeboten (Marke wie `seed.offered`).
- Später denkbar: Freigabe-Links mit Ablauf für Externe (Steuerberater), Benachrichtigung bei neuen Dateien in einem Ordner,
  Aufbewahrungsfristen je Ordner, Volltextsuche in PDFs.
