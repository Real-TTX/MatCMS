# Ablage (natives Plugin)

Dokumente und Dateien für eine MatCMS-Seite – allgemein gehalten, erster Anwendungsfall: der Vorstand eines Vereins verwaltet seine Unterlagen.
Key `ablage`, Mitgliederbereich unter `/ablage`, gebaut nur gegen `MatCMS.Plugin.Abstractions`. Entwurf und Entscheidungen: `docs/ablage-plugin.md`.

**Was es kann (0.1)**

- **Ordnerbaum** mit Beschreibung und Reihenfolge; Unterordner beliebig tief.
- **Rechte je Ordner**, Lesen und Schreiben getrennt: öffentlich (auch ohne Anmeldung) · alle angemeldeten Mitglieder · Mitglieder mit bestimmten
  Rollen · nur Backoffice. Ohne eigene Einstellung gilt die des übergeordneten Ordners; ganz oben ohne Einstellung „nur Backoffice“ – eine neue
  Ablage ist zu. Schreiben schließt Lesen ein. Rechte ändern, endgültig löschen und Ordner auf oberster Ebene anlegen nur im Backoffice.
- **Rollen aus anderen Plugins** über das Ereignis `member.roles` {member_id} → {roles}: der Verein (ab 1.23) nennt die Vereinsrollen,
  `mitglied` und `vorstand`. Ein Ordner „für den Vorstand“ gilt so immer für den aktuellen Vorstand, ohne dass die Ablage den Verein kennt.
- **Dateien privat** in den Plugin-Dateien (`appdata/plugin-files/ablage/f/{id}/…`), nie unter `/uploads`. Erlaubt: PDF, Office
  (doc/docx/xls/xlsx/ppt/pptx/odt/ods/odp), Bilder (jpg/png/webp/gif), txt/csv/md, zip – an der Endung UND an den ersten Bytes geprüft; nie HTML/SVG.
- **Herunterladen** nur über `/ablage/datei/{id}/download` – die Rechte werden bei jeder Anfrage geprüft (wer nicht lesen darf: 404, wer nicht
  angemeldet ist: Anmeldung). `Content-Disposition` mit dem echten Namen, `nosniff`, `no-store`, Bilder in einer Sandbox.
- **Vorschau** von PDF (im Browser) und Bildern auf der Dateiseite.
- **Versionen**: dieselbe Datei noch einmal hochladen (gleicher Name) oder „Neue Version hochladen“ – die alte bleibt; „Wiederherstellen“ macht
  eine alte Version als NEUE Version wieder aktuell, nichts wird überschrieben.
- **Papierkorb**: Dateien und Ordner (mit Inhalt) wandern hinein; wer im Ordner schreiben darf, holt sie zurück; endgültig löschen im Backoffice
  oder nach `trashDays` (Standard 30) automatisch.
- **Suche** nach Name, Titel, Beschreibung und Schlagwörtern – nur in Ordnern, die man lesen darf; Schlagwörter als Links.
- **Protokoll**: wer hat was hochgeladen, ersetzt, umbenannt, verschoben, gelöscht, zurückgeholt, welche Rechte geändert. Herunterladen wird nur
  gezählt, nicht protokolliert.
- **Backoffice** (Ablage → Ordner, Suche, Papierkorb, Protokoll, Einstellungen): Baum mit Rechten, Ordnerseite mit Rechten/Dateien/Hochladen,
  Dateiseite mit Vorschau/Versionen/Verlauf.
- **Block** „Dateien eines Ordners“ (`ablage_folder`): z. B. die Satzung auf der öffentlichen Vereinsseite – jeder sieht nur, was er lesen darf.
- **Einbindung**: Link-Auswahl (`/ablage` und Ordner), Website-Suche (nur öffentliche Ordner), Dashboard-Kachel, Datenschutz-Löschen/-Export,
  Einstellung „Zwei-Faktor verlangen“ (zum Schreiben / für alles außer Öffentlichem).

**Dokumente schreiben (0.2)**

- **Neues Dokument schreiben** im Ordner (leer oder aus einer Vorlage): eine Datei `Titel.md` in Markdown, gespeichert als Version wie jedes Hochladen.
- **Editor** im Mitgliederbereich und im Backoffice (0.3): Formatierungsleiste, Tasten (Strg+S/B/I/K, Listen setzen sich fort), Ansicht Schreiben |
  Nebeneinander | Vorschau mit **Live-Vorschau** (vom Server, derselbe Renderer wie Ansicht und PDF), Wortzahl, Notiz zur Version, Formatierungshilfe.
  Hat inzwischen jemand anderes gespeichert, wird nichts überschrieben – der Text bleibt im Editor, ein zweites „Speichern“ legt ihn als neue Version darüber.
- **Ansicht** gerendert auf der Dateiseite: Überschriften, fett/kursiv, Listen, Aufgaben, Zitate, Code, Tabellen, Links (nur http(s), mailto, lokal). Kein HTML.
- **Als PDF** mit Briefkopf (Einstellungen → Briefkopf: Logo, Zeilen oben rechts, Fußzeile, Farbe; leer = Logo/Name der Website) und **Als PDF ablegen**
  (`Titel.pdf` daneben, beim nächsten Mal als neue Version).
- **Vorlagen**: Ordner mit Häkchen „Vorlagen-Ordner“; Platzhalter `{{datum}}`, `{{uhrzeit}}`, `{{jahr}}`, `{{titel}}`, `{{name}}`, `{{seite}}` werden beim
  Anlegen gefüllt. Mitgeliefert werden keine Vorlagen – der Verein schreibt sie selbst.

**Operationen (KI/MCP)** (`AblageOps.cs`, Aufruf als `ablage.<name>`): `folder.list`, `folder.create`, `folder.update`, `folder.delete` (Papierkorb);
`file.list`, `file.read`, `file.create` (Base64, ≤ 10 MB), `file.update`, `file.delete`; `activity.list`; (0.2) `template.list`, `doc.read`, `doc.create`,
`doc.update`; intern `folder.remove`, `folder.restore`, `file.remove`, `file.restore`, `doc.revert`. **Dateien und Protokoll sind `PersonalData`** (Vorstandsunterlagen handeln oft von Menschen): der KI-Assistent legt
Ordner an, sieht aber keine Dateien; ein MCP-Schlüssel braucht `ablage:personal`.

**Bauen und paketieren**: `./pack-native.ps1 -Path ./ablage` → `dist/ablage-<version>.zip`, für den Store mit `tools/StoreSign` signieren.
Tests: `dotnet test tests/MatCMS.Plugins.Tests --filter Ablage` (lädt die gebaute DLL zusammen mit dem Verein in die ganze Anwendung).

**Fallen**

- Hochladen im Mitgliederbereich geht über die eigene Route `/ablage/hochladen` (Mitglied + Antiforgery + großes Limit); im Backoffice gilt die
  Grenze des Servers (~28 MB).
- Ein Admin, der den Mitgliederbereich ansieht, darf dort alles lesen, lädt aber im Backoffice hoch (die Upload-Route ist nur für Mitglieder).
- Ein öffentlicher Ordner unter einem geschlossenen ist öffentlich (eigene Einstellung gewinnt) und erscheint im Mitgliederbereich als eigener
  Einstieg; die Namen der Ordner darüber sieht man nicht.
