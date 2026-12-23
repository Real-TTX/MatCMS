# Guest Guide — die digitale Gästemappe (Plugin-Entwurf)

Stand: 09.12.2026 — **Phase 1 gebaut** (`plugins/guestguide` 0.1, Buchungen 0.18 mit `lodging.units`); Entwurf am 09.12. von Matthias abgenommen („Ja, Vorschläge so“).
Was beim Bau anders wurde als im Entwurf, steht in §15; 0.2/0.3 in §16/§17. **Phase 2 (persönliche Gästelinks mit Onboarding) gebaut in 0.4** (§18,
freigegeben „Ja, so bauen“); **0.5: jede stille Annahme eine ausdrückliche Wahl, Backoffice neu geordnet** (§19); Wetter steht noch aus.

Auslöser (Matthias, 09.12.2026): Ein Gäste-Guide für Ferienhäuser, Villen und Ferienwohnungen, den Gäste per QR-Code im Apartment öffnen,
allgemein und öffentlich im MatCMS Store. Erste Nutzer: Villa Nika (villa-nika.eu, de/en/hr/sk), Villa Šogi (villa-sogi.com, de/en/hr/sk),
Casa de Kabri (kabri.es, de/en). Vorbild ist nur die **Idee** von villabiograd.digizme.com (Startseite mit Kacheln: Anfahrt, Hausregeln,
Umgebung, Essen, Taxi, Notfall) — unseres soll hübscher und nützlicher sein: eine Seite, die sich wie eine App anfühlt, das WLAN mit einem
Tipp kopiert, den Gastgeber mit einem Tipp anruft, und deren Inhalte in jeder Sprache der Website gepflegt werden.

## 1. Was es ist und was nicht

| Frage | Entscheidung |
| --- | --- |
| Name | **„Guest Guide“** (Store, Manifest, Paketbeschreibung). In der deutschen Oberfläche heißt es „Gästemappe“ — nur als Übersetzung in der Strings-Tabelle. |
| Key / Ordner | `guestguide`, `plugins/guestguide`, Namespace `MatCMS.Plugin.GuestGuide` |
| Art | **Natives Store-Plugin**, code-signiert wie Ablage/Verein/Buchungen; nur gegen `MatCMS.Plugin.Abstractions` (API 2.x) |
| Wer liest | **Jeder mit dem Link** — Gäste brauchen kein Konto. Was geheim ist (WLAN-Passwort, Schlüsselcode), schützt der QR-Schlüssel (§5). |
| Buchungen | Kennt das Buchungs-Plugin nicht. Units übernehmen und (Phase 2) Gäste erkennen über **Ereignisse ohne Typ-Referenz** (§7), Muster Verein ↔ Ablage (`member.roles`). |
| Inhalte | gehören den Eigentümern, **nicht in den Code**. Das Plugin bringt nur leere Standard-Abschnitte mit Titel und Symbol mit. |
| Sprachen | Inhalte in **allen Inhaltssprachen der Website** (`IPluginSite.Locales`, keine Annahme welche); die Texte des Plugins Deutsch + Englisch (Repo-Regel), §6 |
| Suche/Sitemap | **nein** — `noindex` (Meta + `X-Robots-Tag`), kein Sitemap-Eintrag, keine Antwort auf `site.search` |
| Eine Finca | Eine Unterkunft mit **einer** Unit ist der einfachste Fall, kein Sonderfall: `/guide` zeigt dann direkt die Startseite dieser Unit. |

Nicht in Phase 1: Wetter, Buchungs-Erkennung, Nachrichten an den Gastgeber, Bestellungen (Frühstück, Transfer). Das Plugin ist eine
**Mappe**, kein zweites Buchungs-Plugin.

## 2. Begriffe

- **Unit** — ein Apartment, eine Villa, ein Zimmer, eine Finca: das, wofür es eine QR-Karte gibt. Hat WLAN, Zugang, Check-in/-out, Geräte.
- **Abschnitt** — eine Kachel der Startseite („Ankommen“, „Hausregeln“, „Essen & Bars“ …). Jeder Abschnitt hat eine **Art**, die bestimmt,
  wie er aussieht und welche Felder er hat. Abschnitte gelten für alle Units oder nur für ausgewählte.
- **Eintrag** — ein Punkt in einem Abschnitt: ein Restaurant, ein Strand, eine Hausregel, ein Notfallkontakt, ein Bewertungs-Knopf.

## 3. Daten (Schicht 1, Tabellen `p_guestguide_…`, Backup/Aufräumen durch den Host)

**`units`**

| Spalte | Bedeutung |
| --- | --- |
| `slug` | Adresse (`/guide/{slug}`), eindeutig; reserviert: `info`, `qr`, `assets`, `print` |
| `name`, `summary` | Anzeige („Apartment Lavanda“, „2 Schlafzimmer, Terrasse mit Meerblick“) — übersetzbar |
| `image` | Bild aus der Mediathek (Kopf der Unit-Startseite) |
| `wifi_name`, `wifi_pass` | WLAN; das Passwort ist **geheim** (§5) |
| `access` | Zugang: Schlüsselbox-Code, Türcode, „Schlüssel unter …“ — **geheim**, übersetzbar |
| `check_in`, `check_out` | Uhrzeiten als Text (`15:00`, `ab 16 Uhr`) |
| `checkout_notes` | was beim Abreisen zu tun ist (Schlüssel, Müll, Geschirr) — übersetzbar |
| `appliances` | Hinweise zu den Geräten (Klimaanlage, Herd, Waschmaschine, Pool) — übersetzbar, einfacher Text mit Listen (§4.3) |
| `secret_mode` | `key` (Standard: Geheimes nur über den QR-Link) · `open` (jeder mit der Adresse) · Phase 2: `stay` (nur Gäste mit Buchung, ab dem Vortag) |
| `qr_key` | zufälliger Schlüssel des QR-Links (§5), neu erzeugbar |
| `source` | woher übernommen (`booking:{slug}`), leer = hier angelegt |
| `sort`, `active` | Reihenfolge; eine abgeschaltete Unit antwortet mit 404 |

**`sections`**

| Spalte | Bedeutung |
| --- | --- |
| `kind` | `arrival` · `apartment` · `rules` · `help` · `places` · `closing` · `text` (§4.2) |
| `slug` | Adresse (`/guide/{unit}/{slug}`), eindeutig |
| `title`, `intro`, `body` | übersetzbar. **Leerer Titel = Standardtitel der Art in der Sprache des Besuchers** (nur ein unveränderter Standard folgt der Sprache, Repo-Regel) |
| `icon` | Tabler-Name (`ti-map-pin`); leer = Symbol der Art |
| `data` | JSON (als `JsonNode`) mit den festen Feldern der Art — Ankommen: Adresse, Karten-Link, Koordinaten; Hilfe: Telefon und WhatsApp des Gastgebers, Notrufnummer (Standard 112); Abschluss: Buchungs-Link, Rabattcode |
| `units` | für welche Units (Komma-Liste der Ids); leer = alle |
| `sort`, `active` | frei sortierbar, abschaltbar. Ein Abschnitt **ohne Inhalt erscheint nicht** (eine frisch installierte Mappe zeigt Gästen keine leeren Kacheln). |

**`entries`** — die Punkte eines Abschnitts. Welche Felder das Backoffice zeigt, bestimmt die Art des Abschnitts.

| Spalte | Bedeutung |
| --- | --- |
| `section_id`, `sort`, `active` | |
| `name`, `text` | übersetzbar |
| `category` | übersetzbar; bei `places` die Filter-Chips („Restaurant“, „Bar“, „Bäckerei“, „Sandstrand“) |
| `icon` | bei Hausregeln ein Symbol aus einer festen Liste (Rauchen, Haustiere, Ruhezeit, Party, Pool, Müll, Strom sparen, Schuhe, Besuch …), sonst Tabler-Name |
| `image` | Bild aus der Mediathek (Strand, Restaurant) |
| `address`, `map_url` | Adresse; Karten-Link (leer = aus der Adresse gebaut: `https://www.google.com/maps/search/?api=1&query=…` — ein **Link**, nie eine eingebettete Karte) |
| `phone`, `whatsapp`, `web_url` | Anruf (`tel:`), WhatsApp (`https://wa.me/…`), Website (nur `https://`) |
| `hours` | Öffnungszeiten als Text — übersetzbar |
| `distance` | „350 m · 5 min zu Fuß“ — übersetzbar |
| `discount` | Rabatt-Hinweis („10 % mit dieser Mappe“) — übersetzbar, als Abzeichen gezeigt |
| `units` | wie bei Abschnitten |

**`texts`** — die Übersetzungen: (`kind` unit|section|entry, `item_id`, `locale`, `field`, `value`), eindeutig über die ersten vier.
Die Zeile selbst trägt die **Standardsprache der Website**; eine Übersetzung überdeckt Feld für Feld, ein fehlendes Feld fällt auf die
Standardsprache zurück. So hat kabri.es (de/en) und eine Villa (de/en/hr/sk) dasselbe Modell, und eine neue Sprache der Website braucht
nichts als Texte.

## 4. Öffentliche Seiten

### 4.1 Adressen

| Adresse | Was |
| --- | --- |
| `/guide` | Startseite des Hauses. Eine aktive Unit → deren Startseite direkt. Mehrere → Begrüßung, Wahl der Unit (Kacheln mit Bild), dazu die Abschnitte, die für alle gelten. |
| `/guide/{unit}` | **Startseite der Unit**: Kopf mit Bild, Name, Begrüßung; darunter die **Schnellleiste** (WLAN mit Kopier-Knopf, Check-out-Zeit, Gastgeber anrufen); dann die Kacheln der Abschnitte |
| `/guide/{unit}/{abschnitt}` | ein Abschnitt; Zurück-Pfeil zur Startseite |
| `/guide/info/{abschnitt}` | ein Abschnitt ohne gewählte Unit (Startseite mit mehreren Units) |
| `/guide/{unit}?k={schlüssel}` | der Link der QR-Karte (§5) |
| `/{lang}/guide/…` | jede Inhaltssprache der Website; Links über `IPluginSite.LocalePrefix` (folgt „Standardsprache unter /“) |

Alle Links sind **relativ zur Website** (`/guide/…`), nie mit festem Host — so funktioniert die Mappe unverändert unter einer eigenen
Subdomain über das vorhandene Domain-Routing (Einstellungen → Domains: `guide.villa-nika.eu | /guide`, dazu die Domain in der Cloud als
Alias): dort schreibt der Host `/guide/x` zu `/x` um, Links und Weiterleitungen inklusive. Das Plugin muss dafür nichts wissen außer der
**Gäste-Adresse** für die QR-Karten (§5).

### 4.2 Arten von Abschnitten

| Art | Standard-Abschnitte (bei der Installation angelegt, leer) | Aussehen |
| --- | --- | --- |
| `arrival` | **Ankommen** | Adresse mit „Route starten“ (Karten-Link), Textblöcke für Parken, Schlüssel, Anreise; der **Zugang** der Unit (geheim) |
| `apartment` | **Dein Apartment** | WLAN groß mit Kopier-Knopf (und „WLAN-Name kopieren“), Check-in/Check-out, Abreise-Hinweise, Geräte |
| `rules` | **Hausregeln** | Raster aus Symbol + kurzem Text, darunter Freitext |
| `help` | **Hilfe & Notfall** | große Knöpfe „Gastgeber anrufen“ / „WhatsApp“ / „Notruf 112“; darunter Einträge mit Telefon (Arzt, Apotheke, Taxi, Tierarzt) |
| `places` | **Strände**, **Einkaufen**, **Essen & Bars**, **Ausflüge** | Karten-Liste: Bild, Name, Kategorie, Entfernung, Öffnungszeiten, Knöpfe Route/Anrufen/Website, Rabatt-Abzeichen; Filter-Chips nach Kategorie, sobald es mehr als eine gibt |
| `closing` | **Bis bald** | Dank, Knöpfe „Bewerten“ (Einträge = Bewertungsportale mit Link), „Direkt wieder buchen“ (Link; ohne Link kein Knopf), optional Rabattcode zum Kopieren |
| `text` | — (frei anlegbar) | Freitext mit Bild |

Abschnitte lassen sich **frei anlegen** (jede Art, auch mehrmals — zweimal `places` für „Strände“ und „Ausflüge“ ist der Normalfall),
**sortieren** (hoch/runter) und **abschalten**.

### 4.3 Text

Freitexte (`intro`, `body`, `text`, `appliances`) sind **einfacher Text mit wenig Formatierung**: Absätze, Listen (`- `), **fett**, Links
(nur `https:`, `tel:`, `mailto:`, lokal). Eigener kleiner Renderer, der alles kodiert und nur seine eigenen Tags ausgibt (Muster
`AblageMarkdown`/`ForumMarkup`) — kein HTML von außen, kein Rich-Text-Editor nötig (der KI-Assistent und MCP schreiben auch nur Text).

### 4.4 Optik: wie eine App, im Theme der Website

- **Mobile-first**: eine Spalte, große Tippflächen (≥ 44 px), Kacheln 2-spaltig auf dem Telefon, 3–4 auf breiten Schirmen; Abschnittsseiten
  mit Zurück-Pfeil oben; Kopieren mit „Kopiert“-Rückmeldung (`navigator.clipboard`, Rückfall: Text markieren). Kein Framework, ein kleines
  eingebettetes Skript (Muster Ablage: in der DLL, in die Seite geschrieben).
- **Theme**: Die Seite steht im Layout der Website (Kopf, Fuß, Schriften); alles Eigene ist
  `var(--guide-x, var(--accent|--line|--bg|--ink|--font-head, …))` — die Mappe übernimmt Farbe und Schrift der Website von selbst, eine
  Website kann jede Farbe mit `--guide-accent` usw. eigens setzen. **Keine festen Farben** außer dem Rückfall hinter der Variablen.
- **Template-Teile** (`IPluginBuilder.TemplatePart`, im Template-Editor neben `body.html`): `guestguide-home.html` (Startseite: Kopf,
  Schnellleiste, Kacheln als Platzhalter `{{hero_html}}`, `{{quickbar_html}}`, `{{tiles_html}}`, `{{units_html}}`, `{{lang_html}}`) und
  `guestguide-section.html` (`{{back_url}}`, `{{title}}`, `{{intro_html}}`, `{{content_html}}`). Was ein Template nicht ersetzt, zeichnet
  der eingebaute Standard.
- **Sprachwahl** in der Mappe selbst (kleine Chips oben rechts) — Gäste kommen per QR in der Standardsprache an und wollen umschalten,
  ohne die Website zu verlassen. Gezeigt werden die Sprachen der Website.
- Bilder über `IPluginSite.ImageUrl` (verkleinerte Kopien) mit Fokuspunkt (`ImageFocus`); Symbole Tabler (die Website lädt sie ohnehin).
- **Keine externen Ressourcen beim Besucher**: keine eingebettete Karte, kein Wetter-Widget, keine Schrift von außen; Karten und WhatsApp
  sind Links, die erst der Tipp des Gastes öffnet.

### 4.5 Nicht auffindbar

`<meta name="robots" content="noindex, nofollow">` und `X-Robots-Tag: noindex`, kein Sitemap-Eintrag, keine Antwort auf `site.search`,
kein Link-Ziel in der Link-Auswahl außer `/guide` selbst (für einen Menüpunkt, falls ein Gastgeber das will). `Cache-Control: no-store`
für Seiten, die Geheimes zeigen.

## 5. Geheimes und der QR-Schlüssel

Die Adresse `/guide/villa-nika/lavanda` ist leicht zu raten und landet in Chats. WLAN-Passwort und Schlüsselcode sollen aber nur Gäste im
Haus sehen. Darum:

- Jede Unit hat einen zufälligen **QR-Schlüssel** (`qr_key`, 10 Zeichen). Der Link auf der Karte ist `{Gäste-Adresse}/{unit}?k={schlüssel}`.
- Wer mit gültigem Schlüssel kommt, bekommt ein Cookie `guestguide.u{id}` (HttpOnly, SameSite=Lax, 30 Tage, an einen Fingerabdruck des
  Schlüssels gebunden) und wird auf die Adresse **ohne** `?k=` weitergeleitet — so steht der Schlüssel nicht in einem geteilten Link.
- Ohne Cookie zeigt die Seite alles außer dem Geheimen; an dessen Stelle „Steht auf der Karte in deinem Apartment“ mit dem Hinweis, den
  QR-Code zu scannen.
- **Schlüssel neu erzeugen** (Backoffice) macht alle alten Karten und Cookies ungültig — nach einem Wechsel des WLAN-Passworts oder wenn eine
  Karte fotografiert im Netz steht. Danach neu drucken.
- `secret_mode = open` schaltet das für eine Unit ab (z. B. ein Haus ohne WLAN-Passwort). Der persönliche Gästelink (0.4, §18) öffnet das Geheime
  zusätzlich vom Vortag der Anreise bis zum Abreisetag; ein eigener Modus „nur mit Gästelink“ (`stay`) ist nicht gebaut.
- Falsche Schlüssel: 10 Versuche je Adresse und Stunde, dann wie ohne Schlüssel (kein Erraten).

## 6. Sprachen

- **Inhalte**: In jedem Formular des Backoffice eine Sprach-Leiste mit den Inhaltssprachen der Website (aus `IPluginSite.Locales`, keine Liste
  im Code). Die Standardsprache bearbeitet die Zeile, jede andere die `texts`; ein leeres Übersetzungsfeld zeigt die Standardsprache als
  Platzhalter. Eine Übersicht „Übersetzungen“ nennt je Sprache, was noch fehlt.
- **Was der Besucher sieht**: der Text in `ctx.Locale`, sonst in der Standardsprache — nie ein leerer Abschnitt, weil eine Übersetzung fehlt.
- **Texte des Plugins** (Backoffice, Einstellungen, Beschriftungen der öffentlichen Seiten, Standardtitel der Abschnitte, Store-Texte):
  Deutsch + Englisch in einer Tabelle `GuestGuideStrings` (`(key, De, En)`), Test „jeder benutzte Schlüssel hat beide“.
- **Offene Frage 1**: Ein Gast aus Kroatien liest auf villa-nika.eu/hr den Inhalt auf Kroatisch, aber die wenigen festen Beschriftungen
  („WLAN kopieren“, „Route starten“, „Geöffnet“) auf Englisch. Vorschlag: die **öffentlichen** Beschriftungen (~40) zusätzlich als
  `strings/{hr,sk,es,it,fr,nl,pl}.json` mitliefern (die API kennt solche Dateien), Rückfall Englisch. Das Backoffice bleibt de/en.

## 7. Buchungen ohne Verweis

### 7.1 Units übernehmen (Phase 1)

Ereignis-Konvention **`lodging.units`** `{}` → `{units:[{key, name, house, summary, image, check_in, check_out, address, wifi, access}]}` —
jedes Plugin, das vermietbare Einheiten führt, antwortet. Das **Buchungs-Plugin bekommt dafür eine kleine Ergänzung** (neue Version):
es antwortet mit seinen aktiven Units (`key` = Slug, Check-in/-out und Adresse vom Haus, `wifi`/`access_info` der Unit).

Im Backoffice: „Aus Buchungen übernehmen“ zeigt die Antwort als Liste mit Häkchen; übernommen wird eine **Kopie** (Name, Slug, Beschreibung,
Zeiten, Bild; WLAN und Zugang nur, wo sie hier noch leer sind — das Buchungs-Plugin hat WLAN als einen Text „Name und Passwort“, der wird in
`wifi_pass` übernommen und im Formular zum Aufteilen angezeigt). `source` merkt die Herkunft; ein zweites Übernehmen aktualisiert
Name/Zeiten verknüpfter Units, sonst nichts. Ohne Buchungs-Plugin erscheint der Knopf nicht. Die Mappe läuft ohne Buchungs-Plugin
vollständig — eine Finca legt ihre eine Unit von Hand an.

Verworfen: die Mappe liest die Tabellen von `booking` mit — es gibt dafür keine API, und ein Umbau dort bräche die Mappe still.

### 7.2 Gäste mit Buchung (Phase 2) — gebaut in 0.4 anders als hier skizziert, siehe §18

- `lodging.stay` `{token}` → `{unit, arrival, departure}`: Die Gastseite des Buchungs-Plugins verlinkt „Gästemappe öffnen“ mit einem
  kurzlebigen, signierten Token; die Mappe fragt per Ereignis nach und zeigt Geheimes ab dem **Vortag der Anreise** bis zum Abreisetag
  (wie die Gastseite dort). `secret_mode = stay` macht das zur einzigen Art, Geheimes zu sehen.
- **Wetter** nur serverseitig: ein Job holt die Vorhersage für die Koordinaten des Hauses (Anbieter ohne Schlüssel, z. B. Open-Meteo, über
  dieselbe Mauer „nur öffentliche Adressen“ wie `BookingNet`), speichert sie, die Seite zeigt sie mit eigenen Symbolen — der Besucher lädt
  nichts von außen.

## 8. QR-Karten

Je Unit eine **Druckvorlage als PDF**, vom Server erzeugt (kein Druckdialog des Browsers):

- **A6-Karte** (Hochformat): Logo der Website, Name der Unit, großer QR-Code, darunter die Adresse als Text, „WLAN · Hausregeln · Tipps“,
  optional das WLAN als zweiter QR-Code (`WIFI:T:WPA;S:…;P:…;;` — das Telefon verbindet sich direkt; Einstellung je Unit, Standard an).
- **Aufsteller** (A4 quer, in der Mitte zu falten → zwei A5-Seiten Rücken an Rücken, eine steht auf dem Kopf), gleicher Inhalt.
- Texte in einer wählbaren Sprache oder zweisprachig (Standardsprache + Englisch). Farbe = Einstellung, Standard das Akzent der Mappe.
- **QR-Encoder selbst geschrieben** (reiner Code, Byte-Modus, Fehlerkorrektur M, Versionen 1–10, eigene Tests gegen bekannte Muster) und
  **PDF selbst geschrieben** (Muster `AblagePdf`/`ShopPdf`, keine Bibliothek — nichts zu lizenzieren). Logo über `LoadImageAsync` als JPEG.
- **Gäste-Adresse** (Einstellung, `guestUrl`): Standard `{Origin der Website}/guide`; mit Subdomain `https://guide.villa-nika.eu`. Der QR-Link
  ist `{Gäste-Adresse}/{unit}?k=…` — bei der Subdomain also kürzer und damit ein kleinerer, besser lesbarer QR-Code.
- „Alle Karten“ als ein PDF (eine Seite je Unit). Backoffice zeigt den QR-Code als SVG zur Vorschau.

## 9. Backoffice (`/admin/p/guestguide/…`, Bereich „Gästemappe“ mit eigenem Menü, nur `Ui.*`)

| Seite | Was |
| --- | --- |
| `units` | Liste (Bild, Name, Adresse, WLAN gesetzt ja/nein, aktiv), „Neue Unit“, „Aus Buchungen übernehmen“ |
| `units/{id}` | Formular mit Sprach-Leiste; Geheimes; QR: Vorschau, Link kopieren, „Karte A6“, „Aufsteller“, „Schlüssel neu erzeugen“; „Ansehen“ (öffnet mit Schlüssel) |
| `sections` | Liste mit Art, Titel, für welche Units, Zahl der Einträge, an/aus, hoch/runter; „Neuer Abschnitt“ (Art wählen) |
| `sections/{id}` | Formular der Art (Sprach-Leiste) + Einträge des Abschnitts als Liste |
| `sections/{id}/entries/{eid}` | ein Eintrag; Felder je Art |
| `translations` | was je Sprache fehlt, mit Links |
| `print` | alle Karten auf einmal, Sprache, Format |
| `_settings` | Gäste-Adresse, Begrüßungstext, Name des Bereichs, Farbe der Karten, WLAN-QR auf der Karte |

Dazu: Dashboard-Kachel (Units, Abschnitte, fehlende Übersetzungen), Link-Ziel `/guide`.

## 10. Operationen (KI, Cloud-MCP, MCP der Website — `docs/plugin-system-v2.md` §3.2a)

Aufruf als `guestguide.<name>`; jedes Schreiben antwortet mit `undo`. Übersetzungen über das Argument `locale` (fehlt es: Standardsprache).

| Operation | Schreibt | Personenbezogen |
| --- | --- | --- |
| `unit.list`, `unit.read` (ohne WLAN-Passwort und Zugang: nur „gesetzt ja/nein“) | nein | nein |
| `unit.create`, `unit.update`, `unit.delete` (abschalten) | ja | nein |
| `unit.secrets` (WLAN-Passwort, Zugang lesen) | nein | **ja** — Geheimes geht nie an das Modell des Assistenten; ein MCP-Schlüssel braucht `guestguide:personal` |
| `unit.set_secrets` | ja | **ja** |
| `unit.import` (aus `lodging.units`) | ja | nein |
| `section.list`, `section.read` (mit Einträgen) | nein | nein |
| `section.create`, `section.update`, `section.move`, `section.delete` (abschalten) | ja | nein |
| `entry.list`, `entry.read`, `entry.create`, `entry.update`, `entry.delete` | ja/nein | nein |
| intern: `unit.remove`, `unit.restore`, `section.remove`, `section.restore`, `entry.remove`, `entry.restore` | | |
| 0.4: `guest.list`, `guest.read`, `guest.create` (Link nur in dieser Antwort), `guest.update`, `guest.revoke`; intern `guest.remove`, `guest.restore` | ja/nein | **ja** — alle |

Damit kann der KI-Assistent einen Guide aus einem Dokument der Eigentümer füllen („hier unsere Restaurant-Tipps als Liste“), Einträge
übersetzen und anlegen — gegen dieselben Prüfungen wie die Formulare.

## 11. Sicherheit und Datenschutz

- Keine personenbezogenen Daten in Phase 1 (keine Gäste, keine Konten, kein Protokoll von Besuchen). Ein Zähler „Aufrufe je Unit und Tag“
  ohne Adresse oder Cookie wäre möglich — **offene Frage 3**.
- Alle Ausgaben kodiert; Links nur `https:`, `tel:`, `mailto:`, `https://wa.me/`, lokal; Bilder nur aus der Mediathek oder `https:`.
- Geheimes: §5; im Backup mit dabei (es ist Inhalt der Website), nie in einer Operations-Antwort ohne `PersonalData`.
- Antiforgery für alle Formulare im Backoffice (Host); die öffentlichen Seiten haben keine Formulare.

## 12. Tests (`tests/MatCMS.Plugins.Tests`, wie Ablage/Verein)

- Strings: jeder benutzte Schlüssel in de + en; Store-Texte zweisprachig.
- QR-Encoder: bekannte Codes (Versionen, Masken), Länge → Version; PDF öffnet (Kopf, xref) und enthält den Link.
- Ganze Anwendung (`AppFactory`, gebaute DLL importiert und geladen): eine Unit, `/guide` zeigt sie direkt; mehrere Units → Auswahl;
  Abschnitt für eine Unit erscheint nur dort; leere Abschnitte unsichtbar; abgeschaltet → 404; Sprache: Übersetzung vs. Rückfall;
  `/en/guide/…`; noindex-Kopf; QR-Schlüssel: ohne → kein Passwort, mit → Cookie + Weiterleitung ohne `?k=`, neuer Schlüssel → altes Cookie
  ungültig; Subdomain-Routing (`guide.example.test | /guide`) mit relativen Links; `lodging.units` mit dem Buchungs-Plugin.
- Operationen: jede Schreib-Operation + ihr `undo`; `unit.read` ohne Geheimes; `unit.secrets` nur mit `PersonalData`.
- **Entladen**: Plugin über Admin → Plugins abschalten, `WeakReference` des Ladekontexts wird frei (Muster `ForumUnloadTests`).

## 13. Phasen

| Phase | Inhalt |
| --- | --- |
| 0 | dieser Entwurf, Abnahme durch Matthias |
| 1 | Units, Abschnitte, Einträge, Übersetzungen, öffentliche Seiten + Template-Teile, QR-Schlüssel, QR-PDF, Backoffice, Operationen, `lodging.units` im Buchungs-Plugin, Tests, signiertes Store-Paket (`guestguide-0.1`) — PR, **nicht live** |
| 2 | (nach OK) Gäste mit Buchung (`lodging.stay`, ab Vortag), Wetter serverseitig |
| danach | Einrichten auf villa-nika.eu, villa-sogi.com, kabri.es mit Inhalten und Subdomain — eigener Schritt |

## 14. Entschieden (09.12.2026, alle fünf Vorschläge angenommen)

1. **Öffentliche Beschriftungen in weiteren Sprachen** (hr, sk, es, …) mitliefern, Rückfall Englisch? (§6) — **ja**: hr, sk, es, it, fr, nl, pl (nur die Beschriftungen für Gäste und die Karte); Rückfall: Standardsprache der Website, dann Englisch (Regel des Hosts).
2. **QR-Schlüssel für Geheimes** als Standard (§5), oder zeigt die Mappe das WLAN einfach jedem mit der Adresse (wie digizme)? — **Schlüssel** (Standard; je Unit auf „Jedem mit der Adresse“ umstellbar).
3. **Aufrufzähler** je Unit und Tag (ohne Cookie/Adresse) fürs Backoffice — ja oder nein? — **nein** in 0.1.
4. **Kopf und Fuß der Website**: die Mappe steht im Layout der Website (Theme gratis). Ein echter Vollbild-„App-Modus“ ohne Kopf/Fuß
   bräuchte eine kleine Host-Erweiterung (`PluginResult.Page` mit schlankem Layout). Jetzt mitbauen oder später? — **später**; 0.1 im normalen Layout.
5. **Buchungs-Plugin anfassen** für `lodging.units` (kleine neue Version 0.18) in diesem PR? — **ja**, Buchungen 0.18.

## 15. Beim Bau (Phase 1)

- **Akzente ohne ICU**: Das Image läuft mit invariant globalization — `Normalize(FormD)` lässt dort „č“ stehen. Slugs („Šogi Ruža“ → `sogi-ruza`) und
  die PDF-Schrift (WinAnsi) gehen deshalb über eine eigene Tabelle (`GuideText.Plain`).
- **QR-Encoder geprüft**: Byte-Modus, Stufe M, Versionen 1–20; Modul für Modul gleich mit `qrcode.min.js` bei gleicher Maske (Versionen 1, 4, 5, 9, 13, 19
  verglichen; zwei Referenzmatrizen im Test). Die Maske wählt jeder Encoder selbst (Strafpunkte) — jede ist gültig.
- **Fund im Kern**: Plugin-Meta-Angaben wurden als `<meta property="robots">` geschrieben, was keine Suchmaschine liest. `_Layout.cshtml` schreibt
  jetzt `name=` für Schlüssel ohne Doppelpunkt (`robots`, `description`) und `property=` nur für `og:…`/`twitter:…` — betrifft auch die Seiten des Buchungs-Plugins.
- **Undo**: `section.move` antwortet mit dem internen `section.order` (die alte Reihenfolge aller Abschnitte); `unit.set_secrets` mit dem internen,
  personenbezogenen `unit.restore_secrets`. Der Zustand für ein Undo einer gewöhnlichen Operation enthält WLAN-Passwort und Zugang nie.
- **Gelöschte Unit**: Ein Abschnitt/Eintrag nur für sie wird abgeschaltet statt „für alle“.
- **Übernahme aus Buchungen** setzt zusätzlich die Adresse des Hauses in den Abschnitt „Ankommen“, solange der keine hat.
- **Wetter**, Gäste mit Buchung: Phase 2.

## 16. 0.2 (09.12.2026, Wünsche von Matthias nach dem ersten Einsatz)

- „Kann man das so machen, dass man nur seine Unterkunft sieht (also beide Optionen gibt?)“ → Einstellung **Unterkünfte für Gäste**: `all`
  (Standard) | `own`. Mit `own` darf ein Gast eine Unterkunft nur mit ihrer Karte öffnen (`GuideAccess.MaySee`: Cookie des aktuellen Schlüssels,
  Unterkunft „offen“ oder Backoffice); `/guide` führt zur einzigen eigenen, sonst Hinweis „QR-Code scannen“ + allgemeine Abschnitte. Andere
  Unterkünfte leiten auf `/guide` (kein 404 — ein abgelaufenes Cookie soll nicht wie eine kaputte Seite aussehen).
- „WLAN usw. hinterlegen, vor allem Handy-optimiert“ → Backoffice-Seite **WLAN & Zugang** (`access`): eine Karte je Unterkunft, jede speichert für
  sich, nur die Standardsprache (Übersetzungen des Zugangs auf der Unterkunftsseite).
- „Warum kann man doppelt Sprache umschalten?“ → die eigene Sprachwahl der Mappe ist weg; der Umschalter der Website bekommt über
  `PluginResult.WithAlternates` dieselbe Gästemappen-Seite in jeder Sprache (vorher führte er zur Startseite der Sprache, deshalb gab es die eigene).
- Abschnitts-Seite im Backoffice: Einträge zuerst, Einstellungen des Abschnitts darunter.

## 17. 0.3 (09.12.2026)

- „Wäre es nicht gut, dass man eine Auswahl hat, wo man seine Unterkunft auswählen kann?“ → mit „Alle zeigen“ ist `/guide` die Auswahl, und die Mappe
  merkt sich die Wahl (Cookie `last`, kein Geheimnis): das nächste `/guide` öffnet die gewählte Unterkunft, `/guide?choose=1` und der Link „Andere
  Unterkunft wählen“ führen zurück zur Auswahl. WLAN und Zugang bleiben an die Karte gebunden. Die Villen stehen deshalb wieder auf „Alle zeigen“.
- „Der Gastgeber ist bestimmt einstellbar? Es ist Andrea“ → Feld `host_name` im Abschnitt Hilfe; die Beschriftung der Schnellleiste ist jetzt
  „Ihr Kontakt“ (neutral, in allen 9 Sprachen), die Knöpfe „{Name} anrufen“ / „Nachricht an {Name}“.
- „Villa Šogi ist ja schon in der Überschrift … mit und ohne Header?“ → Einstellung **Darstellung**: mit Rahmen (Kasten „Gästemappe“, Sprachwahl der
  Website) oder **ohne** (`PluginResult.WithoutLayout`, neu in Plugin-API 2.4: der Kopf der Seite bleibt — Theme, Schriften, Admin-Leiste —, der
  Rahmen des Templates fällt weg; dann Logo + Name im Kasten und die eigene Sprachwahl der Mappe).
- Restaurants der Villen: recherchiert (Google ≥ 4,5), mit Google-Maps-Link; ohne eigenen Link sucht der Knopf nach Name + Adresse.

## 18. 0.4 — persönliche Gästelinks mit Onboarding (09.12.2026, Phase 2)

Matthias: „Können wir im Plugin personalisierte Links anlegen, z. B. Willkommen <Gastname> … Anfahrt, Abfahrt, Einchecken, Schlüsselabholung … also das
Onboarding?“ — Entwurf freigegeben: „Ja, so bauen“.

**Der Link.** `/guide/g/{token}` (zwei feste Segmente gewinnen gegen `/guide/{unit}/{section}`; `g` ist als Adresse einer Unit gesperrt). Der Token hat
192 Zufallsbits (32 Zeichen base64url) und wird **nur als SHA-256** gespeichert (Tabelle `guest_keys`, eindeutig) — ein Datenbank-Abzug öffnet keinen
Link. Ein Link kann mehrere Tokens haben (jede Mail einer Buchung ihren eigenen, höchstens die 12 neuesten); „Neuen Link erzeugen“ ersetzt alle.
Das Backoffice zeigt den Link **einmal**, als Antwort auf den POST selbst (keine Weiterleitung, kein Zwischenspeicher): kopieren, per WhatsApp
(`https://wa.me/?text=` mit einer Nachricht in der Sprache des Gastes — ohne Nummer, der Gastgeber wählt den Chat), QR-Code.

**Die Seite.** „Willkommen, Anna!“, Unterkunft, Anreise–Abreise, Countdown („Noch 10 Tage …“, „Morgen geht es los!“, „Schön, dass Sie da sind …“),
die Kontaktleiste des Gastgebers, dann die Schritte (ein leerer erscheint nicht, erledigte bekommen einen Haken):
1. **Anreise** — Text `ob_travel` der Unterkunft, Adresse mit Route und die Punkte (Parken, Lage …) aus dem Abschnitt „Ankommen“, Check-in-Zeit.
2. **Ankunftszeit mitteilen** — Formular (`HH:mm`, Antiforgery, 10 POSTs je Minute), bis zum Anreisetag änderbar; steht im Backoffice.
3. **Check-in** — Text `ob_checkin`; bei einer Direktbuchung der Online-Check-in des Buchungs-Plugins (Ereignis `lodging.checkin`, s. u.).
4. **Schlüsselübergabe** — Ort und Uhrzeit (`ob_keys`, nicht geheim), der Code aus „Zugang“ (geheim).
5. **Vor Ort** — WLAN-Karte, Hausregeln, Kacheln der ganzen Mappe.
6. **Abreise** — Check-out-Zeit, Hinweise vor der Abreise, Bewerten / direkt wieder buchen aus dem Abschnitt „Bis bald“.
Die drei neuen Texte je Unterkunft sind übersetzbar (Spalten der Unit + `texts`). Gäste-Beschriftungen in de/en/hr/sk/es/it/fr/nl/pl.

**Geheimes.** WLAN-Passwort und Zugang zeigt der Link **vom Tag vor der Anreise bis zum Abreisetag** (`SecretsOpen`, Tag in Europe/Berlin wie im
Buchungs-Plugin), vorher „Steht hier ab dem …“. In diesem Fenster setzt der Besuch das Cookie `guest` (HttpOnly, bis Ende des Abreisetags), mit dem
auch `/guide/{unit}` dieser einen Unterkunft das Geheime zeigt (und sie bei „Nur die eigene“ öffnet). Der QR-Schlüssel der Karte gilt daneben weiter.

**Missbrauch.** Ein unbekannter Token zählt wie ein falscher Kartenschlüssel (gemeinsamer Zähler: 10 je Adresse und Stunde, danach öffnet von dort
nichts, auch kein richtiger Link). Unbekannt, abgelaufen, gesperrt und blockiert sehen gleich aus (404 „Dieser Link öffnet nicht (mehr)“). Seiten
mit Token: `Referrer-Policy: no-referrer`, `Cache-Control: private, no-store`, `noindex`. Alles kodiert ausgegeben (auch der Name).

**Zwei Wege zum Link.**
- *Von Hand* (Portal-Gäste, kabri.es ohne Buchungs-Plugin): Backoffice → Gästelinks, oder Operation `guest.create`.
- *Automatisch* bei Direktbuchungen (Buchungen 0.19), über Ereignisse ohne Typ-Referenz:
  - `lodging.guide_link` {source, unit, ref, name, arrival, departure, locale, checkin, mint} → mit `mint` {url, path, expires}, sonst {available}.
    Die Mappe findet die Unit über `source:unit` (übernommene) oder den Slug; derselbe `ref` (`booking:{id}`) ergibt dieselbe Zeile (Daten werden
    nachgezogen, ein gesperrter Link wird nicht wiederbelebt). Vom Namen bleibt nur das erste Wort. Die Gastseite fragt ohne `mint` (nur ob es die
    Mappe gibt), der Klick auf „Gästemappe öffnen“ (`/buchung/gast/{key}/mappe`) und die Check-in-/Zugangs-Mail (`{{gaestemappe}}`) mit.
  - `lodging.checkin` {ref, mint} → {available, done, path}: der Check-in-Schritt fragt ohne `mint` beim Anzeigen und mit erst beim Klick
    (`/guide/g/{token}/checkin`). Der dafür erzeugte Buchungsschlüssel trägt `via = guide` (höchstens einer je Buchung, der neue ersetzt den alten) und
    öffnet **nur das Check-in-Formular, nur zum Ausfüllen**: keine Buchungsseite, kein PDF, kein weiterer Gästelink, keine schon eingetragenen oder
    gemerkten Angaben (der Gästelink kann mit Mitreisenden geteilt sein); nach dem Check-in oder nach der Anreise öffnet er nichts mehr. Ändern geht über
    den Link aus der Mail.
  - `lodging.stay` {ref} → {status, source, unit, arrival, departure}: bei JEDER Nutzung eines Buchungs-Links (Seite und Cookie) gefragt. Nicht mehr
    bestätigt (storniert …) → der Link öffnet nicht (der Türcode erreicht keinen Gast, der nicht mehr kommt); verschobene Daten oder eine andere Unit
    werden übernommen. Keine Antwort (Buchungs-Plugin aus) lässt den Link, wie er ist.
  - Die Unit wird über `source:unit` gefunden; nur wenn die Mappe aus dieser Quelle gar nichts übernommen hat, über den Slug.
  - „Löschen“ eines Buchungs-Links sperrt ihn (sonst legte die nächste Mail ihn neu an); der Job löscht ihn am Ende der Frist.
  - Portal-Buchungen (Rentlio) bekommen keinen automatischen Link (der Gast hört vom Portal); dafür der Weg von Hand.

**Weitere Grenzen.** Daten eines Links liegen zwischen einem Jahr zurück und drei Jahren voraus (sonst abgelehnt); alle Datumsrechnungen sind gegen
den Rand des Kalenders geklemmt, der Löschjob fängt Fehler je Zeile. Eine eigene Gäste-Adresse (`guestUrl`) wird für Gästelinks nur mit https benutzt.
Das Cookie-Weg prüft die Sperre der Adresse ebenfalls. Bekannt und hingenommen: Der Token steht in der Adresse — Skripte der Website (z. B. GA4 nach
Einwilligung) sehen ihn; die Gäste-Adresse ohne Token wäre nicht mehr teilbar. Gemeinsame Sperre hinter einem WLAN (NAT) wie bei den Karten.

**Datenschutz.** Gespeichert: Name (so wird der Gast begrüßt — seit 0.6 frei, z. B. „Anna“ oder „Familie Muster“), Unterkunft, Anreise, Abreise, Sprache, Ankunftszeit (+ Herkunft `ref`). Kein Mitgliedskonto beteiligt, daher
kein Export-/Löschweg über `host.member.*` nötig. Einstellung `linkDays` (Standard 14): danach öffnet der Link nicht mehr, der tägliche Job
`guest-links` löscht ihn samt Tokens (auch verwaiste Tokens). Die Tabellen reisen wie alle Plugin-Tabellen im Backup. Operationen `guest.*` sind alle
`PersonalData` (der Assistent schickt sie nie an ein Modell, ein MCP-Schlüssel braucht `guestguide:personal`).

## 19. 0.5 — alles ausdrücklich einstellbar, Backoffice neu geordnet (10.12.2026)

Auslöser (Matthias): „Das ist noch nicht gut konfigurierbar … WhatsApp ist aktuell ‚leer gleich wie Telefon‘ – aber was ist, wenn man kein WhatsApp
hat? … Und mach das Admin-UI ordentlich!“

**Regel: keine stille Annahme mehr.** Jede Stelle, an der die Mappe aus einem leeren Feld etwas ableitete, ist eine Wahl mit eigenem Feld
(`GuestGuideChoices.cs`, die eine Stelle für alle):

| Wo | Wahl | früher still |
| --- | --- | --- |
| Hilfe & Notfall | `host_whatsapp_mode`: phone (gleiche Nummer wie Telefon) · own (eigene Nummer `host_whatsapp`) · none (kein WhatsApp) | leer = Telefon |
| Hilfe & Notfall | `emergency_mode`: on · none; Nummer `emergency` | leer = 112, Knopf immer da |
| Ankommen + jeder Eintrag | `map_mode`: address (Route aus der Adresse) · own (eigener https-Link `map_url`) · none | leer = Google-Suche |
| Einstellung `mapProvider` | google · apple · osm — der Dienst für „Route aus der Adresse“ | immer Google |
| Unterkunft | `times_mode`: house (Einstellungen `checkIn`/`checkOut` des Hauses) · own · none | nur Zeiten je Unterkunft |
| Einstellung `quickbar` | WLAN · Zeiten · Gastgeber (Mehrfachwahl) | immer alles |
| Abschnitt/Eintrag „Gilt für“ | Für alle Unterkünfte · Nur für ausgewählte (+ Haken; ohne Haken abgelehnt) | kein Haken = alle |
| Onboarding | Reihenfolge + an/aus je Schritt (Seite „Onboarding“, Tabelle `options`, Schlüssel `onboarding.steps`) | feste Reihenfolge |
| Sprachen | welche Sprachen der Website die Mappe anbietet (Seite „Sprachen“, `options.languages`; leer = alle); eine andere führt zur Standardsprache | alle Sprachen |
| Ankunftszeit-Formular | vorbelegt mit der Check-in-Zeit der Unterkunft (sonst leer) | 16:00 |

Gäste sehen nur, was eingeschaltet UND gefüllt ist. Eine Wahl, die einen Wert braucht, wird ohne ihn abgelehnt (eigene WhatsApp-Nummer, Notruf ohne
Nummer, eigener Link ohne https-Link, eigene Zeiten ohne Zeit, „Nur für ausgewählte“ ohne Haken) — im Backoffice wie über die Operationen. Ebenso
abgelehnt: ein WERT ohne seine Wahl, wenn die gespeicherte Wahl ihn nicht zeigt (`check_in` bei „wie das Haus“, `host_whatsapp` bei „gleiche Nummer“,
`map_url` bei „aus der Adresse“ — sonst stünde er gespeichert, aber kein Gast sähe ihn), eine WhatsApp-Nummer ohne Ländervorwahl, `units`, die keine
Unterkunft hier nennen (wären „alle“ gewesen), ein Bewertungs-Knopf ohne Link. Geprüft wird nur, was eine Speicherung schreibt: WLAN-Seite und
Übersetzungen scheitern nie an den Zeiten oder am Notruf. Neue Operationen `options.read/update` (Schritte, Sprachen; mit Rückgängig); `section.read`
nennt die geltenden Wahlen unter `choices`. Ein Gästelink bekommt nur eine angebotene Sprache.

Bewusst so: Eine Unterkunft ohne Zeiten wird bei der Migration „wie das Haus“ — die Zeiten des Hauses sind anfangs leer, es ändert sich also nichts;
trägt der Betreiber sie ein, gelten sie für genau diese Unterkünfte (das ist der Sinn der Einstellung).

**Nichts ändert still seine Bedeutung.** `GuideChoices.MigrateAsync` läuft bei jedem Laden und schreibt für jede Zeile OHNE Wahl die, die ihr altes
Verhalten bedeutete (leeres WhatsApp → phone, leerer Notruf → on + 112, ein https-Link → own, sonst address, Zeiten vorhanden → own, sonst house).
Die Leser leiten bis dahin dasselbe ab, so zeigt auch ein später eingespieltes altes Backup genau, was es zeigte. Ein http-Link (wurde nie benutzt)
bleibt „aus der Adresse“. Das erneute Übernehmen aus Buchungen schreibt die Zeiten nur noch bei „Eigene Zeiten“.

**Backoffice.** Menü in vier Gruppen: Inhalt (Unterkünfte, Abschnitte, Übersetzungen) · Gäste (Gästelinks, Onboarding) · Vor Ort (WLAN & Zugang,
QR-Karten) · Einstellungen (Allgemein = die Einstellungsgruppen Allgemein, Aufenthalt, QR-Karten & Gästelinks als Untermenü des Hosts; Sprachen). Jeder Editor ist EIN Formular in `Ui.Columns`: links Karten nach Inhalt (Allgemein, Aufenthalt, WLAN und Zugang, Onboarding;
Inhalt, Adresse & Route, Gastgeber, Notruf, Wieder buchen; Eintrag, Lage & Öffnungszeiten, Kontakt), rechts „Anzeige“ (sichtbar, Symbol, Adresse,
Gilt für) und die QR-Karte. Lose Erklärsätze unter Listen sind weg (Hilfe steht am Feld). Der Teilen-Dialog eines Gästelinks nutzt `Ui.Input`/`Ui.TextArea`
statt eigener Felder. Vorher/Nachher-Bilder: `matcms-websites/matcms-site/build/store-release-2026-12-10-gg05/vergleich`.

## 20. 0.6 — Backoffice rund gemacht, „Name“ statt „Vorname“ (10.12.2026)

Auslöser (Matthias): „Mach das mal komplett schön. Vorname wird zu Name und man kann z. B. Familie Schmoldt eingeben … Das ist alles noch nicht ganz
rund und gut zu bedienen. Mach mal bisschen UI/UX im Admin-Bereich vor allem!“ Vorgehen: unabhängige UX-Prüfung jeder Admin-Seite (Desktop + Handy,
60 bestätigte Funde), Umsetzung in vier Bereichen, danach eine unabhängige Prüfung des Ergebnisses. Vorher/Nachher-Bilder:
`matcms-websites/matcms-site/build/store-release-2026-12-10-gg06/vergleich`.

**Name statt Vorname.** Ein Gästelink trägt den Namen, mit dem die Mappe begrüßt — „Anna“, „Familie Schmoldt“, „Anna & Ben“ (eine Zeile, Leerzeichen
zusammengefasst, höchstens 60 Zeichen, `GuideGuests.GuestName`). Spalte bleibt `first_name`, die Operationen verstehen zusätzlich `name` und antworten
mit beiden Feldern. Eine Direktbuchung bringt weiter nur den Vornamen mit (`FirstName`; „Familie Müller“, „Herr Müller“ bleiben ganz) und aktualisiert ihn,
bis der Gastgeber den Namen selbst ändert (`name_set`) — danach bleibt seine Fassung.

**Felder nur, wenn ihre Wahl sie braucht** — dafür bekam das Toolkit `UiField.ShowWhen` (API 2.5, CLAUDE.md): eigene WhatsApp-Nummer, Notrufnummer,
eigener Karten-Link, Auswahl der Unterkünfte, eigene Check-in-/Check-out-Zeiten. Ein verstecktes Feld schickt nichts, der gespeicherte Wert bleibt
(die Prüfungen aus §19 sehen nur, was geschrieben wird). Auf einem älteren Host (`GuideUi.When`) stehen alle Felder da wie in 0.5.

**Gästelinks.** Reiter Aktuell & kommend · Abgereist · Gesperrt · Alle (`?state=`), wer als Nächstes kommt, steht oben; der Status sagt, was zählt („Anreise
in 3 Tagen“, „Vor Ort“, „Abgereist · Link bis …“), dazu ob der Gast den Link geöffnet hat (`opened_first/opened_last`, nur bei einem Besuch des Gastes,
höchstens stündlich, nie für einen angemeldeten Admin oder die Vorschau; gelöscht mit dem Link). Neuer Link: Unterkunft bewusst wählen (bei mehreren),
die Teilen-Seite hat „Nachricht kopieren“ und „Nur den Link kopieren“ (für den Chat von Booking.com/Airbnb, SMS, WhatsApp), den Hinweis „nur jetzt
sichtbar“ oben; Neuladen legt keinen zweiten Link an (Einmalwert im Formular, gespeichert nur als Hash in `once`). „So sieht es der Gast“ =
Vorschau `/guide/g/vorschau` (nur Admins, GET, kein Token in der Adresse, kein Cookie, kein „geöffnet“, Geheimes nur wie für diesen Gast; mit
Beispielgast vor/während/nach dem Aufenthalt). Gesperrte Links lassen sich wieder freigeben; Daten und Unterkunft einer Direktbuchung sind gesperrt.
„Ablauf Gästelink“ zeigt je Schritt, ob Gäste ihn sehen (gleicher Baustein wie die Gastseite).

**Unterkünfte.** Die Liste zeigt, was fehlt (WLAN & Zugang vollständig / fehlt, sichtbar, aus Buchungen); „Aus Buchungen übernehmen“ nur bei neuen,
Aktualisieren als Dialog. Editor: Allgemein · Ankunft und Abreise · Ausstattung · WLAN & Zugang (erst „Wer sieht …?“) · Für den persönlichen Gästelink;
rechts Adresse und Sichtbarkeit, QR-Karte („Alte Karten sperren“ statt „Neuer QR-Schlüssel“), Herkunft. WLAN & Zugang zeigt den Stand je Unterkunft;
QR-Karten: Tabelle und Auswahl der Unterkünfte fürs gemeinsame PDF.

**Abschnitte.** Status nach dem, was Gäste sehen (sichtbar · leer – unsichtbar · ausgeblendet), neuer Abschnitt direkt aus dem Dialog (Art erklärt, Titel
optional), Position in einem Schritt („Ganz oben / Nach …“), Einträge ein-/ausblenden in der Liste, Eintrag in einen anderen Abschnitt derselben Art
verschieben, Kategorie nennt die schon benutzten, Sprach-Reiter mit offenen Texten, ein Spickzettel fürs Textformat.

**Übersicht, Menü, Einstellungen, Übersetzungen.** Neue Startseite „Übersicht“ (was Gäste sehen, was fehlt — mit Knopf dorthin; fehlendes WLAN/Zugang
auch im Dashboard). Menü: Übersicht · Unterkünfte (WLAN & Zugang, QR-Karten) · Inhalte (Abschnitte, Übersetzungen) · Gäste · Einstellungen (jede Gruppe
ein Punkt, Sprachen). Einstellungen in den Worten des Gastgebers, der Karten-Dienst unter „Ansicht für Gäste“ (Schlüssel unverändert). Übersetzungen:
Reiter je Sprache mit Anzahl, die fehlenden Felder je Zeile, eine Seite je Text mit dem Original daneben und „Speichern und nächster Text“; mit KI der
Website „Leere Felder mit KI vorschlagen“ (füllt nur vor, speichert nichts, schickt Zugang und Schlüsselübergabe nie).

**Unverändert:** keine Spalte, Tabelle, Operation oder Einstellung umbenannt; neue Spalten sind optional (`once`, `opened_first`, `opened_last`,
`name_set`), alte Adressen des Backoffice antworten weiter.

## 21. 0.7 — Wünsche aus dem Betrieb (21.12.2026)

Auslöser: Andrea (Villa Šogi) per WhatsApp mit Screenshots eines Gästelinks, Matthias: „Mach es heute oder morgen“.

| Wunsch | Umsetzung |
| --- | --- |
| „Ist es möglich, dass eine Nachricht an E-Mail generiert wird, sobald der Gast was eingegeben hat? … ohne separat in die App reinzuschauen“ (WhatsApp: nein) | Einstellung **`notifyEmail`** („E-Mail bei Angaben eines Gastes“, Gruppe QR-Karten & Gästelinks; mehrere Adressen mit Komma) und Mailvorlage **`guestguide.arrival.host`** (Name, Unterkunft, Anreise/Abreise, Uhrzeit, „Vorher: …“ bei einer Änderung, Link zum Gästelink im Backoffice). Geht nur, wenn sich die Uhrzeit wirklich ändert; eine Mail, die nicht rausgeht, wird geloggt und ändert nichts an der Antwort des Gastes. Leer = keine Mail — **nicht** still die Adresse des Buchungs-Plugins (Regel aus §19). Deutsch wie die Gastgeber-Mails des Buchungs-Plugins. |
| „Hier den Türcode hinzu“ (Schritt „Vor Ort“, wo nur das WLAN stand) | Der Zugang (`access`, geheim, ab dem Vortag) steht unter „Vor Ort“ direkt nach dem WLAN. Die Schlüsselübergabe zeigt ihren Text (`ob_keys`) und den Code nur noch, wenn „Vor Ort“ ausgeschaltet ist — die Seite nennt ihn nie zweimal. |
| „Ist das so gewollt?“ (oben „Andere Unterkunft wählen“, Gast kam über seinen Link) | Wer den persönlichen Link öffnet, bekommt das Cookie **`mine`** (Slug der Unterkunft, kein Geheimnis, bis zum Abreisetag) und `last`; `GuidePublic.BoundTo` (Kartenschlüssel, Gast-Cookie oder `mine`) blendet „Andere Unterkunft wählen“ aus, `/guide` führt zur eigenen Unterkunft. Das Backoffice sieht den Wechsel immer. |
| „Wichtige Hinweise“ (Gasgrill NADA/MIR, Sonnenschirm MIR, Markise LJUBAV) — „wo einbauen?“ | Inhalt, kein Code: Einträge im Abschnitt **Hausregeln**, je mit „Gilt für“ die genannten Unterkünfte, in de/en/hr/sk. Neue Symbole in der Auswahl: Sonnenschirm (`ti-umbrella`), Wind/Markise (`ti-wind`), Wichtiger Hinweis (`ti-alert-triangle`). |
| „Hier bitte möglichst Familie xxx“ | Der Name ist seit 0.6 frei — der Link „Ovcarik“ war von Hand angelegt und heißt jetzt „Familie Ovcarik“. Kein Code. |

## 22. 0.8 — Eigener Zugang pro Gästelink (21.12.2026)

Wunsch von Matthias: „Ich möchte die Möglichkeit haben, beim personalisierten Zugang auch einen Türcode zu hinterlegen usw.“ — ein Türcode, der nur für
einen Aufenthalt gilt (ein Code pro Gast), und gegebenenfalls ein eigenes WLAN.

- Ein Gästelink hat drei weitere Felder: **`access`** (Türcode, Schlüsselbox, wie der Gast hineinkommt), **`wifi_name`**, **`wifi_pass`** (Tabelle
  `guests`, leer = nichts Eigenes). Backoffice: „Eigener Zugang für diesen Gast“ im Formular des Links (auch bei einer Direktbuchung — das sind
  Angaben des Gastgebers, nicht der Buchung), die leeren Felder zeigen als Platzhalter, was die Unterkunft hat. Die Liste sagt nur „Eigener Zugang“,
  nie den Code.
- **Feld für Feld** (`GuideGuests.ForGuest`): ein ausgefülltes Feld des Links ersetzt das der Unterkunft, ein leeres lässt es stehen — nur für die
  Unterkunft des Links. `GuideView.LoadAsync(ctx, ct, link)` legt es über die Unterkünfte der Seite: die Seite des Links (`link`) und — über das
  Gast-Cookie, also nur im Fenster — Unterkunfts- und Abschnittsseiten. Wer sonst die Unterkunft öffnet (Karte, „offen“), sieht die der Unterkunft.
- **Nur im Fenster** (Vortag der Anreise bis Abreisetag), auch wo die Unterkunft ihre Angaben allen zeigt (`secret_mode` = open) oder der Besucher
  den Kartenschlüssel hat: hat der Link eigene Angaben, ist die Seite des Links vor dem Fenster gesperrt (`unlocked` nur mit `open`).
- Operationen: `guest.create`/`guest.update` nehmen `access`, `wifi_name`, `wifi_pass` (`""` = wieder die der Unterkunft), `guest.list`/`read`
  nennen sie — alle `PersonalData`; Rückgängig stellt sie wieder her. Die Karten-PDFs der Unterkunft bleiben, wie sie sind (sie gehören keinem Gast).

## 23. 0.9 — Eigene Felder (23.12.2026)

Wunsch von Matthias: „Kann man das grundsätzlich flexibel halten … die „Custom“-Felder oder so?“ — nicht für jede Angabe eine neue Version, sondern
Felder, die der Gastgeber selbst festlegt.

- **Einmal festlegen** (Einstellungen → Eigene Felder, `fields` und `fields/{id}`): Name, Symbol, geheim ja/nein, sichtbar ja/nein, Reihenfolge. Tabelle
  `fields`. Löschen fragt nach und nimmt alle Werte mit; Ausblenden behält sie.
- **Wert je Unterkunft und je Gästelink** (Tabelle `field_values`: `field_id`, `owner` = unit|guest, `owner_id`, `value`, höchstens 300 Zeichen). Im Formular
  heißt ein Feld `field_{id}`; nicht gesendet = nicht geändert, leer = entfernt. Eingabe auf der Seite der Unterkunft, unter „WLAN & Zugang“ und beim
  Gästelink (Platzhalter = der Wert der Unterkunft).
- **Was der Gast sieht** (`GuideFields.Merge`): der Wert des Gastes, sonst der der Unterkunft; ohne Wert erscheint das Feld nicht. `GuideView.LoadAsync` legt
  das Ergebnis auf `Unit.Extras`. Gezeigt im Schritt „Vor Ort“ unter WLAN und Zugang (ist der Schritt aus: bei der Schlüsselübergabe, wie der Zugang) und im
  Abschnitt „Ihr Apartment“.
- **Geheim** folgt der Regel des Türcodes: Kartenschlüssel, „offene“ Unterkunft oder Fenster des Gästelinks. Ein geheimer Wert NUR für einen Gast wartet immer
  auf das Fenster (`Unit.HasOwnSecretExtras`), auch wenn die Unterkunft offen ist. Nicht Geheimes steht sofort da.
- **Sprachen**: der Name als Text der Art `field`; der Wert einer Unterkunft als Text der Unterkunft unter `field_{id}`. Die Übersetzungsliste nennt nur Werte
  aus Wörtern (`IsWords`) — „4711“ ist in jeder Sprache gleich. Geheime Werte gehen nie an eine KI. Der Wert eines Gastes gilt in jeder Sprache.
- **Operationen**: `field.list/create/update/move/delete` (abschalten) ohne Werte; `field.values` und `field.set_values` sind `PersonalData`. Alle mit
  Rückgängig. `unit.read` und das Rückgängig von `unit.update` enthalten die Werte und ihre Übersetzungen nie.
- Werte verschwinden mit der Unterkunft, dem Feld und dem Gästelink (auch über den täglichen Lösch-Job).
- Nebenbei behoben: „Als Gast ansehen“ zeigte seit 0.8 die Angaben der Unterkunft statt der eigenen des Gastes und sperrte dessen Code bei einer offenen
  Unterkunft nicht vor dem Fenster.
