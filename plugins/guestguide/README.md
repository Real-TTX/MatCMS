# Guest Guide (natives Plugin)

Die digitale Gästemappe für Ferienhäuser, Villen und Ferienwohnungen: Gäste öffnen sie per QR-Code in der Unterkunft und sehen sie auf dem Handy
wie eine App, in Farbe und Schrift der Website. Key `guestguide`, öffentlich unter `/guide`, gebaut nur gegen `MatCMS.Plugin.Abstractions`.
In der deutschen Oberfläche heißt es „Gästemappe“. Entwurf und Entscheidungen: `docs/guestguide-plugin.md`.

**Was es kann (0.1)**

- **Unterkünfte (Units)** mit Name, Kurzinfo, Bild, Check-in/-out, Hinweisen vor der Abreise und zu den Geräten, WLAN (Name, Passwort, optional
  WLAN-QR-Code) und Zugang (Schlüsselbox-Code …). Eine einzelne Finca ist eine Unit — `/guide` zeigt dann gleich ihre Seite.
- **Abschnitte** = die Kacheln der Startseite, frei anlegbar, sortierbar, abschaltbar, für alle oder ausgewählte Units. Arten: Ankommen (Adresse mit
  Route, Zugang, Hinweise wie Parken/Schlüssel/Anreise), Apartment (Daten der Unit), Hausregeln (Symbol + Text), Hilfe & Notfall (Gastgeber anrufen,
  WhatsApp, Notruf 112, Kontakte wie Arzt und Apotheke), Orte & Tipps (Strände, Einkaufen, Essen & Bars, Ausflüge: Kategorie-Filter, Öffnungszeiten,
  Telefon, Karten-Link, Rabatt-Hinweis), Abschluss (Bewerten, direkt wieder buchen, Stammgast-Code), freier Text. Ohne Inhalt erscheint ein Abschnitt nicht.
- **Alle Inhalte in jeder Sprache der Website** (Tabelle `texts`, Feld für Feld über der Standardsprache; fehlt eine Übersetzung, gilt die Standardsprache).
  Backoffice → Übersetzungen zeigt, was fehlt. Die Beschriftungen für Gäste gibt es auf Deutsch, Englisch, Kroatisch, Slowakisch, Spanisch,
  Italienisch, Französisch, Niederländisch und Polnisch; das Backoffice Deutsch/Englisch.
- **QR-Schlüssel**: WLAN-Passwort und Zugang sieht nur, wer mit dem Link der Karte kommt (`?k=…` → Cookie mit einem Fingerabdruck, Weiterleitung auf die
  Adresse ohne Schlüssel); 10 falsche Versuche je Adresse und Stunde. „Neuen QR-Schlüssel erzeugen“ macht alte Karten ungültig. Je Unit abschaltbar („Jedem mit der Adresse“).
- **QR-Karten als PDF** (Server, eigener QR-Encoder und PDF-Writer, keine Bibliothek): A6-Karte und Aufsteller (A4 quer zum Falten), Sprache wählbar,
  optional Englisch darunter, Logo der Website, Farbe aus den Einstellungen; alle Units auf einmal unter QR-Karten.
- **Eigene Domain**: Einstellungen → Domains `guide.villa.eu | /guide` + Alias in der Cloud; in den Plugin-Einstellungen „Adresse für die QR-Karten“
  `https://guide.villa.eu`. Alle Links sind relativ.
- **Theme**: Template-Teile `guestguide-home.html` und `guestguide-section.html`; CSS nur über Variablen (`--guide-accent` → `--accent` …).
- **Nicht auffindbar**: `noindex` als Meta und `X-Robots-Tag`, kein Sitemap-Eintrag, keine Website-Suche.
- **Units aus dem Buchungs-Plugin** übernehmen (Ereignis `lodging.units`, ab Buchungen 0.18) — als Kopie; ein zweites Übernehmen frischt Name und Zeiten auf.

**Neu in 0.2**

- **Unterkünfte für Gäste** (Einstellung `unitList`): „Alle zeigen“ (wie bisher) oder **„Nur die eigene“** – dann führt `/guide` einen Gast mit
  QR-Karte direkt zu seiner Unterkunft, die Seiten der anderen leiten zu `/guide`, wo ohne Karte nur „QR-Code scannen“ und die allgemeinen
  Abschnitte stehen. Eine Unterkunft auf „Jedem mit der Adresse“ bleibt offen; das Backoffice sieht alles.
- **WLAN & Zugang** (Backoffice): alle Unterkünfte untereinander, je eine Karte mit WLAN-Name, Passwort, Zugang, WLAN-QR – zum Eintragen am Handy
  direkt in der Unterkunft, jede Karte speichert für sich.
- **Eine Sprachwahl**: die der Website (die Gästemappe gibt ihr per `WithAlternates` dieselbe Seite in jeder Sprache); die eigene Sprachwahl der
  Mappe ist weg (`{{lang_html}}` bleibt als leerer Platzhalter für Template-Teile, die ihn verwenden).
- Abschnitte im Backoffice: die Einträge stehen oben, die Einstellungen des Abschnitts darunter (am Handy kein Scrollen mehr bis zu „Ort hinzufügen“).

**Neu in 0.3**

- **Darstellung** (Einstellung `chrome`): „Mit Kopf und Fuß der Website“ (Standard; der Kasten oben heißt dann „Gästemappe“, der Name der
  Website steht ja im Kopf) oder **„Ohne – wie eine App“**: nur die Gästemappe auf dem Bildschirm, in Farben und Schrift der Website, mit Logo
  und Namen oben und eigener Sprachwahl (`PluginResult.WithoutLayout`, Plugin-API 2.4; ein älterer Host zeigt sie mit Rahmen).
- **Auswahl der Unterkunft mit Gedächtnis** („Alle zeigen“): `/guide` bietet die Unterkünfte zur Wahl; wer eine gewählt (oder ihre Karte gescannt)
  hat, landet beim nächsten `/guide` direkt dort (Cookie `last`), oben „Andere Unterkunft wählen“ (`/guide?choose=1`).
- **Name des Gastgebers** im Abschnitt Hilfe & Notfall (`host_name`): Schnellleiste „Ihr Kontakt · Andrea“, Knöpfe „Andrea anrufen“, „Nachricht an Andrea“.
- Der Karten-Link eines Ortes ohne eigenen Link sucht nach **Name + Adresse** (Google öffnet das Lokal selbst, mit Bewertungen).

**Neu in 0.9 — Eigene Felder** (`docs/guestguide-plugin.md` §23)

- Gästemappe → Einstellungen → **Eigene Felder**: Felder selbst festlegen, z. B. Parkplatz, Tor-Code, Fahrradraum (Name, Symbol, geheim oder für alle, Reihenfolge).
- Der Wert steht bei der Unterkunft (auch unter „WLAN & Zugang“); beim Gästelink lässt er sich für einen Gast ersetzen, leer = wie bei der Unterkunft.
- Gäste sehen die Felder im Schritt „Vor Ort“ und unter „Ihr Apartment“, Geheimes nur mit der QR-Karte oder ab dem Tag vor der Anreise. Namen und Werte sind übersetzbar.
- „Als Gast ansehen“ zeigt jetzt auch den eigenen Türcode und das eigene WLAN des Gastes (0.8 zeigte dort die der Unterkunft).

**Neu in 0.8 — Eigener Zugang pro Gästelink** (`docs/guestguide-plugin.md` §22)

- Jeder persönliche Gästelink kann einen **eigenen Türcode** (Zugang) und ein **eigenes WLAN** bekommen — zum Beispiel einen Code nur für diesen
  Aufenthalt. Was ausgefüllt ist, sieht dieser Gast statt der Angaben der Unterkunft; leere Felder bleiben wie bei der Unterkunft.
- Sichtbar nur für diesen Gast und erst ab dem Tag vor der Anreise; die Liste der Gästelinks zeigt nur „Eigener Zugang“, nie den Code.

**Neu in 0.7 — Wünsche aus dem Betrieb** (`docs/guestguide-plugin.md` §21)

- **E-Mail an den Gastgeber**, sobald ein Gast im persönlichen Link seine Ankunftszeit mitteilt oder ändert (Einstellung „E-Mail bei Angaben eines
  Gastes“, Text unter Mailvorlagen). Leer = keine E-Mail.
- Der **Türcode** (Zugang) steht im Gästelink unter „Vor Ort“ direkt beim WLAN.
- Wer mit seinem persönlichen Link kommt, bekommt kein „Andere Unterkunft wählen“ mehr — die Mappe öffnet seine Unterkunft.
- Hausregeln: weitere Symbole (Sonnenschirm, Wind/Markise, Wichtiger Hinweis).

**Neu in 0.6 — Backoffice rund gemacht** (`docs/guestguide-plugin.md` §20)

- Gästelinks mit „Name“ statt „Vorname“ („Familie Schmoldt“), Reitern nach Status, „geöffnet“, Kopieren-Knöpfen, Vorschau „So sieht es der Gast“.
- Felder erscheinen nur, wenn ihre Wahl sie braucht (Toolkit `ShowWhen`, MatCMS mit API 2.5; ältere zeigen alle Felder).
- Neue Übersicht als Startseite, Menü nach Aufgaben, Listen zeigen, was fehlt; Übersetzen Text für Text mit Original daneben (optional KI-Vorschläge).

**Neu in 0.5 — alles ausdrücklich einstellbar** (`docs/guestguide-plugin.md` §19)

- Keine stille Annahme mehr: WhatsApp des Gastgebers (gleiche Nummer wie Telefon · eigene · keins), Notruf-Knopf (zeigen + Nummer · nicht zeigen),
  Route-Knopf je Ort und für die Adresse des Hauses (aus der Adresse · eigener Link · keiner) und der Karten-Dienst (Google Maps, Apple Maps,
  OpenStreetMap), Check-in/-out des Hauses oder je Unterkunft (wie das Haus · eigene · keine), die Schnellleiste (WLAN, Zeiten, Gastgeber),
  „Gilt für“ (alle · nur ausgewählte), Reihenfolge und An/Aus der Onboarding-Schritte, die Sprachen der Mappe.
- Gespeicherte Werte behalten ihre Bedeutung: eine Migration beim Laden schreibt die alte Bedeutung als Wahl (leeres WhatsApp = gleiche Nummer wie Telefon, 112 …).
- Backoffice neu geordnet: Menü Inhalt / Gäste / Vor Ort / Einstellungen, Editoren als Karten in zwei Spalten, Einstellungen in Gruppen.

**Neu in 0.4 — persönliche Gästelinks mit Onboarding** (`docs/guestguide-plugin.md` §18)

- **`/guide/g/{token}`** begrüßt den Gast („Willkommen, Anna!“) mit Unterkunft, Anreise–Abreise und Countdown und führt in Schritten durch die
  Ankunft: Anreise (Text `ob_travel`, Adresse mit Route und die Punkte aus „Ankommen“ wie Parken, Check-in-Zeit), Ankunftszeit mitteilen (Formular, im Backoffice sichtbar),
  Check-in (Text `ob_checkin`; bei Direktbuchungen der Online-Check-in des Buchungs-Plugins), Schlüsselübergabe (Ort/Zeit `ob_keys`, der Code aus
  „Zugang“), Vor Ort (WLAN, Hausregeln, die ganze Mappe), Abreise (Check-out, Hinweise, Bewerten/Wieder buchen). Ein leerer Schritt erscheint nicht;
  die drei neuen Texte je Unterkunft sind übersetzbar.
- **Geheimes erst ab dem Vortag der Anreise bis zum Abreisetag** (WLAN-Passwort, Zugang); in diesem Fenster hinterlässt der Besuch ein Cookie, mit
  dem auch die normalen Seiten der Unterkunft es zeigen.
- **Token nur als Hash** (192 Bit, SHA-256); falsche Links zählen wie falsche Kartenschlüssel (10 je Adresse und Stunde).
- **Backoffice → Gästelinks**: anlegen (Name wie „Anna“ oder „Familie Schmoldt“, Unterkunft, Anreise/Abreise, Sprache) — der Link wird EINMAL gezeigt: kopieren, per WhatsApp
  (`wa.me`-Text in der Sprache des Gastes), QR-Code; Liste mit Ankunftszeit, Sperren, Neu erzeugen (der alte gilt dann nicht mehr), Löschen.
- **Direktbuchungen automatisch** (Buchungen 0.19): Gastseite „Gästemappe öffnen“ und Platzhalter `{{gaestemappe}}` in Check-in- und Zugangs-Mail über
  das Ereignis `lodging.guide_link`; der Check-in-Schritt fragt `lodging.checkin`. Ohne Buchungs-Plugin läuft alles von Hand.
- **Datenschutz**: gespeichert werden nur Name, Unterkunft, Daten, Sprache, Ankunftszeit, wann der Link geöffnet wurde; Einstellung `linkDays` (Standard 14): so viele Tage nach
  der Abreise öffnet der Link nicht mehr, ein täglicher Job löscht ihn mit seinen Tokens. Kein Mitgliedskonto beteiligt.
- Operationen `guest.list/read/create/update/revoke` (alle PersonalData; der Link nur in der Antwort von `guest.create`).

**Operationen (KI/MCP)** (`GuestGuideOps.cs`, Aufruf als `guestguide.<name>`): `unit.list/read/create/update/delete/import`, `unit.secrets` und
`unit.set_secrets` (PersonalData — WLAN-Passwort und Zugang gehen nie an das Modell des Assistenten), `section.list/read/create/update/move/delete`,
`entry.list/read/create/update/delete`; intern `*.remove`, `*.restore`, `unit.restore_secrets`, `section.order`. Mit `locale` werden Texte als Übersetzung geschrieben.

**Bauen und paketieren**: `./pack-native.ps1 -Path ./guestguide` → `dist/guestguide-<version>.zip`, dann `tools/StoreSign sign-code` und `sign-package`.
Tests: `dotnet test tests/MatCMS.Plugins.Tests --filter GuestGuide` (lädt die gebaute DLL mit dem Buchungs-Plugin in die ganze Anwendung; Entladen inklusive).

**Fallen**

- Das Image läuft mit invariant globalization: `Normalize(FormD)` entfernt dort keine Akzente. Slugs und PDF nutzen deshalb die eigene Tabelle `GuideText.Plain`.
- Der QR-Encoder ist gegen `qrcode.min.js` (Kazuhiko Arase) geprüft — Modul für Modul bei gleicher Maske; zwei Referenzmatrizen stehen im Test.
- Ein Abschnitt oder Eintrag NUR für eine gelöschte Unit wird abgeschaltet (sonst würde aus „nur für sie“ eine leere Liste = „für alle“).
