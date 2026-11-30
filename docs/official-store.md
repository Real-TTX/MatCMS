# MatCMS Store (global) — Entwurf

Stand: 11.11.2026 — **S0–S4 live** (matcms.de/store mit 7 signierten MATTHIX-Plugins, matcms-store 0.2 mit Templates, Komponenten und Bewertungen; cloud2 übernimmt; Websites laden selbst, wo erlaubt). Zweite Fassung nach Matthias' Klarstellung.

**Gebaut:**
- **S0** — `MatCMS.Shared/StoreSignature.cs` (Text, Prüfung, `StoreKeys.Known` mit dem Store-Schlüssel `0b25964caefce574`), Signier-Werkzeug
  `tools/StoreSign` (`keygen`, `pubkey`, `sign`, `sign-package`; privater Schlüssel in `%APPDATA%\MatCMS\store-signing\key.pem` auf Matthias' Rechner – sichern!),
  `PublicRouteOptions.DuringMaintenance` und `MaxBodyMegabytes` (nur mit `RequireMember` + `Antiforgery`, höchstens 200). Tests `StoreSignatureTests`, `PluginRouteLimitsTests`.
- **S1** — `plugins/matcms-store` (nativ, Key `matcms-store`, 0.1): `/store` (Reiter Skript/Native, Suche, Schlagwörter), `/store/{key}` (Bilderleiste mit
  Lightbox, Text, Fakten, Versionen, Paket-Download), `/store/herausgeber/{slug}`, `/store/registrieren`, `/store/konto` (Herausgeber werden, Profil,
  Einträge), `/store/konto/hochladen`, `/store/konto/eintrag/{key}` (Texte, Bilder, Titelbild); API `/store/api/catalog`, `…/plugins/{key}`,
  `…/{version}/bundle`, `…/images/{id}`; Admin Prüfen (Freigabe nur mit gültiger Signatur), Einträge (Version/Eintrag zurückziehen), Herausgeber
  (prüfen, sperren, Konto zuordnen); Menüpunkt „Store“ im Kopfmenü; Mails eingereicht/freigegeben/abgelehnt. Tests `MatcmsStoreTests` (ganzer Weg,
  Signatur aus `MatCMS.Shared` vom Plugin angenommen, Key-Besitz, Versionen nur aufwärts, reservierte Keys, Wartungsmodus). Lokal mit den sieben
  MATTHIX-Plugins und echten Signaturen durchgespielt.

- **S2** — die Cloud übernimmt aus dem MatCMS Store (`MatCMS.Cloud/Services/MatcmsStoreService.cs`): Admin → Store, Reiter **„MatCMS Store“**
  (Katalog mit Stand je Eintrag: noch nicht übernommen / neuere Version da / aktuell / eigener Eintrag; „Übernehmen“/„Aktualisieren“), REST
  `GET /api/v1/store/matcms`, `POST /api/v1/store/matcms/{key}/take-over` (`CanManageStore`), MCP `list_matcms_store`, `take_over_from_matcms_store`.
  Übernehmen = Paket laden (nur Pfade auf dem Store-Server), **Signatur gegen `StoreKeys.Known` des Images prüfen**, `UpsertPluginAsync` (Profile
  mit dem Eintrag rollen aus), Herausgeber und Bilder (ersetzt) mit. `StorePlugin.Origin = matcms`, `Signature`, `SignatureKeyId` (Migration
  `StorePluginOrigin`), additiv im Katalog für die Websites (`CatalogPlugin.Origin/Signature/SignatureKeyId`). Ein übernommener Eintrag wird in der
  Cloud nicht bearbeitet (Repack würde die Signatur brechen); ein eigenes Paket macht ihn wieder zum eigenen Eintrag. Ein **eigener** Eintrag mit
  demselben Key wird nur auf ausdrücklichen Wunsch ersetzt („Ersetzen“ mit Rückfrage; der Eintrag bleibt derselbe, Profile behalten ihn). Store-Adresse: Cloud-Einstellung `store.matcms.url` (leer = https://matcms.de). Tests
  `MatcmsStoreTakeOverTests`; einmal gegen das echte matcms.de mit dem echten Schlüssel: alle 7 Plugins übernommen.
  **Anders als §8:** kein eigener Knopf im Profil — übernommen wird im Store, ins Profil kommt der Eintrag wie jeder andere über „Aus Global
  hinzufügen“; kein stündliches Abfragen und kein „automatisch übernehmen“ — die Liste fragt matcms.de beim Öffnen (5 Minuten zwischengespeichert)
  und zeigt neuere Versionen dort.

- **S3** — Websites laden selbst (`MatCMS/Services/MatcmsStoreClient.cs`): im Store-Dialog von Admin → Plugins ein Reiter **„MatCMS Store“** neben dem
  Cloud-Store (Bilder holt und liefert die Website selbst). Installieren = Paket vom Store-Server, **Signatur gegen die Schlüssel des Images**, Manifest
  muss Key und Version des Katalogs nennen, dann der normale Import (kommt ausgeschaltet an). **Wer darf:** ohne Cloud der eigene Schalter auf der
  Plugins-Seite (`store.matcms`, Standard an); mit Cloud nur, wenn die Cloud es erlaubt — Profil „Aus dem MatCMS Store laden“ (erlauben/verbieten/keine
  Angabe = nein), je Instanz überschreibbar (Details → Konfiguration), REST `PUT /api/v1/instances/{id}/matcms-store`, MCP `set_instance_matcms_store`;
  auf dem Draht `InstanceConfig.MatcmsStore`, auf der Website `store.matcmsCloud`. Beide Schlüssel sind geschützt (kein Backup, keine Rollout-Zeile,
  kein Content-Op). Steht ein Key auch im Cloud-Store, kommt er von dort (Hinweis statt Knopf). Ein Paket aus dem **Cloud-Store**, das aus dem MatCMS Store
  übernommen wurde, wird beim Installieren ebenfalls gegen seine Signatur geprüft. Tests `MatcmsStoreClientTests`, `ProfileInheritanceTests`.
- **S4a** — Sicherheit und Updates: Pakete aus dem MatCMS Store, die per **Profil-Rollout** kommen, werden geprüft wie eine eigene Installation
  (`ConfigPlugin.Origin/Signature/SignatureKeyId`; fehlt die Signatur, passt sie nicht oder ist es ein anderes Plugin → der Rollout meldet „failed“).
  **Update-Hinweise:** die Website fragt den Store alle 6 Stunden im Hintergrund; Admin → Plugins zeigt „Update x im MatCMS Store“ mit
  „Aktualisieren“ (Rückfrage; das Plugin wird dabei ausgeschaltet), „Braucht Aufmerksamkeit“ eine Zeile. Einträge, die auch der Cloud-Store
  anbietet, bekommen keinen Hinweis (sie kommen von dort). **Download-Zahlen** zählen je Adresse, Version und Tag einmal (Tabelle
  `download_marks`, nur ein Hash, nach zwei Tagen gelöscht; `matcms-store` 0.2) und stehen jetzt auch im Store-Dialog der Websites.
- **S4b** — **Templates und Komponenten** im MatCMS Store. Ein Eintrag ist EINE JSON-Datei, genau die aus „Als JSON exportieren“ der Editoren;
  hochgeladen wie ein Plugin (`/store/konto/hochladen` nimmt .zip oder .json; bei JSON gibt das Formular die Version an), geprüft und freigegeben mit
  einer Signatur der Art `template`/`component`. Der Key folgt aus dem Inhalt (`MatCMS.Shared/StoreItemPackage.Key`: Name bzw. Typ, klein, Umlaute
  ausgeschrieben, sonst Bindestriche) — so prüft jede Seite, dass die Datei der genannte Eintrag ist und kein Template anderen Namens überschreibt.
  Ein Key bleibt bei seiner Art (Plugin/Template/Komponente). Katalog: eigene Arrays `templates`/`components` (Template mit `look` und
  `accentColor`), Datei unter `/store/api/items/{key}/{version}/package`; `/store` hat Reiter Templates/Komponenten. **Cloud:** derselbe Reiter
  übernimmt sie (Origin/OriginVersion, Migration `StoreDesignOrigin`); sie bleiben dort bearbeitbar, eine eigene Änderung macht sie zum eigenen Eintrag.
  **Websites:** Templates/Komponenten → „Weitere durchsuchen“ mit Reiter „MatCMS Store“, Installation nur signiert, über denselben Import wie
  eingefügtes JSON (`DesignImport`); ein Template wird nie aktiviert. Noch nicht: Update-Hinweise für Templates/Komponenten (sie haben auf der
  Website keine Versionsnummer), Bilder für Templates in der Cloud.
- **S4c** — **Bewertungen** auf matcms.de (`plugins/matcms-store/StoreReviews.cs`): jedes angemeldete Konto bewertet einen veröffentlichten Eintrag
  einmal (1–5 Sterne, Text freiwillig, angezeigter Name frei wählbar; ändern und löschen möglich), nie den eigenen; der Herausgeber antwortet im Konto
  unter dem Eintrag; jeder kann eine Bewertung melden; Admin → MatCMS Store → **Bewertungen** zeigt gemeldete zuerst (ausblenden, wieder zeigen,
  Meldung erledigt, löschen; gemeldete zählen in die Plakette). Durchschnitt und Anzahl stehen im Katalog (`rating`) und im Store-Dialog der
  Websites. Einstellung „Bewertungen erlauben“ (an). Ein gelöschtes Konto nimmt seine Bewertungen mit, der Datenexport listet sie.
  **Bewusst nicht:** kostenpflichtige Plugins (eigenes Projekt: Zahlung, Lizenzen, Auszahlung, Steuern).
- **Englische Einträge** (matcms-store 0.3): ein Eintrag hat neben den deutschen Texten freiwillig Name, Kurzbeschreibung und Beschreibung auf
  Englisch (Spalten `name_en`, `summary_en`, `description_en`; Formulare „Hochladen“ und „Meine Einträge“). Jedes Feld für sich: ein leeres
  zeigt den deutschen Text. Die Store-Seiten antworten jetzt auch unter `/en/store…` (nicht mehr nur in der Standardsprache) und behalten die
  Sprache in Links und Weiterleitungen (`StoreHtml.Localize`/`Go`); die Suche findet auch englische Wörter. Der Katalog bleibt deutsch und
  trägt `translations.en` {name, summary, description} daneben (nur wenn etwas da ist; ältere Leser übersehen es). Der Store-Dialog der
  Websites zeigt die englischen Texte, wenn die Verwaltung auf Englisch läuft (`MatcmsStoreClient.ListAsync`). Die Cloud übernimmt nur die
  deutschen Texte (ihr Store ist einsprachig). Die Texte der MATTHIX-Einträge: `matcms-websites/matcms-site/store-texte-en.json`.
- **Feinschliff** (matcms-store 0.9, Store-Einblick 1.6) — nichts Gespeichertes geändert, keine Adresse, keine Operation umbenannt:
  - **Zurückziehen mit Grund:** Admin → Einträge fragt den Grund in einem Dialog (vorher kam nie einer an, obwohl Seite und Katalog ihn zeigen).
    Neue Operationen `version.list` (z. B. die Prüf-Warteschlange) und `version.withdraw`; das Rückgängig (`version.restore`, intern) bietet nur
    eine schon signierte Version wieder an.
  - **Gesperrte Herausgeber** liefern auch keine Pakete und Bilder mehr aus (Katalog und Seiten verbargen sie schon). Ein **gelöschtes Konto**
    sperrt sein Herausgeber-Profil und leert Website/Über-Text (die Zeile bleibt, damit der Betreiber sie unter Herausgeber einem anderen Konto
    zuordnen kann); der **Datenexport** nennt jetzt auch Profil und Einträge. Herausgeber-Seiten ohne veröffentlichten Eintrag sind `noindex`
    und nicht in der Sitemap, der Website-Link ist `nofollow ugc` — eine offene Registrierung ist kein Linkplatz.
  - **Versionen:** eine Vorabversion steht vor ihrer Ausgabe („1.0.0-beta“ &lt; „1.0.0“ &lt; „1.0.1“), verglichen ordinal auf jeder Maschine.
  - **Download-Marken** sind ein Hash mit einem Schlüssel, der nur im Speicher liegt — ohne ihn lässt sich keine Adresse zurückrechnen.
  - **Katalog:** Versionen, Bilder und Bewertungen in je einer Abfrage statt drei je Eintrag; `If-None-Match` mit dem ETag → 304 ohne Inhalt.
  - **Abläufe:** „Einreichen“ führt Gäste zur Registrierung des Stores; „Neue Version hochladen“ öffnet ein schlankes Formular für genau diesen
    Eintrag (ein Paket mit anderem Key wird abgewiesen); eine falsche Website-Adresse wird gemeldet statt still verworfen; Löschen (Bild,
    eigene Bewertung) fragt einmal nach; das Bewertungsformular schlägt nie die E-Mail-Adresse als öffentlichen Namen vor; Anmelde- und
    2FA-Rückwege behalten die Sprache.
  - **Englisch:** Zahlen, Tage und der Sterne-Schnitt in der Schreibweise der Seite; die Website-Suche liefert Einträge in der Sprache der
    Anfrage. Die Mails bleiben deutsch (eine Mailvorlage hat einen Text), jetzt in der „Sie“-Form der Seiten.
  - **Admin:** Statusfilter in Einträgen und Bewertungen; eine zweimal gesendete Freigabe entscheidet nur einmal (eine Mail, ein Datum).
  - **Store-Einblick:** Templates aus dem MatCMS Store in ihren Farben (die stehen dort unter `look`); bei Quelle „MatCMS Store“ ist eine leere
    oder unveränderte Adresse matcms.de; ein nicht erreichbarer Store wird eine Minute nicht neu gefragt (vorher wartete jeder Seitenaufruf den
    Timeout ab); Größengrenzen beim Lesen, Bilder ohne Weiterleitung; Kurztext auf der Karte; „1 Bild“/„1 Plugin“; Hinweis zu signierten nativen
    Plugins.

**Abweichungen vom Entwurf (bewusst, für später):** Die öffentlichen Seiten sind noch HTML-Seiten des Plugins (im Look von Store-Einblick 1.2, mit den
Variablen der Website), noch keine Block-Seiten (`PageRole`). Statt einer Tabelle `reviews` steht der Grund einer Ablehnung/eines Rückzugs an der Version.
Texte und Bilder eines Eintrags ändert der Herausgeber direkt (ohne erneute Prüfung; alles wird als Text ausgegeben, nie als HTML). „Registrieren erlauben“
ist im Plugin standardmäßig an – live erst einschalten, wenn die Bedingungen für Herausgeber stehen (§12 Frage 4).

**Vorgabe (Matthias, 10.11.2026):**

> „Sollen wir ein Custom Plugin machen für MatCMS Store was quasi der offizielle Store wird wo sich auch die Cloud / Instanzen bedienen
> können? Was nur auf matcms.de erreichbar ist. matcms.de/store/api/xxxx und matcms.de/store (für den ui der store)“

> „… dass quasi der MatCMS Store (Global) bzw Store Server ein Plugin ist. User können sich auf MatCMS registrieren um Plugins
> hochzuladen usw. Und die Instanzen oder Cloud kann dann auch von Global runterladen. Die Instancen können nur von Global runterladen,
> wenn es im Profil erlaubt ist. Die Cloud kann es natürlich immer, dass man in einem Profil oder den Store von der Cloud über das
> Global Store runterladen kann.“ — „Und es gibt auf MatCMS ein ‚Store‘ Button wo man dann die Inhalte sieht und durchsuchen kann.“

Wie beim Shop und beim Buchungs-Plugin gilt: Was der Store braucht und das Plugin-API nicht kann, kommt **ins API** (§10), nicht am
Plugin vorbei.

## 1. Das Modell in fünf Sätzen

1. **Der MatCMS Store ist ein Store-Server — als natives Plugin `matcms-store` auf matcms.de.** Oberfläche unter `matcms.de/store`
   (im Kopfmenü der Knopf **„Store“**: stöbern, suchen, filtern, Details), API unter `matcms.de/store/api/…`.
2. **Jeder kann sich auf matcms.de registrieren und Plugins hochladen** (später auch Templates und Komponenten). Matthias prüft und gibt
   frei; erst dann ist eine Version im Store.
3. **Eine Cloud darf immer aus dem MatCMS Store holen** — entweder in ihren eigenen Store (Admin → Store) oder direkt in ein Profil.
   Es gibt **keinen automatischen Spiegel**: der Betreiber wählt, die Cloud zeigt neue Versionen an.
4. **Eine Website mit Cloud lädt nur dann selbst aus dem MatCMS Store, wenn ihr Profil es erlaubt** (eigener Schalter am Profil, wie
   „Native Plugins“). Sonst bekommt sie nur, was ihre Cloud ihr gibt.
5. **Alles aus dem MatCMS Store ist signiert** und wird beim Import geprüft — der Store verteilt Code, native Plugins laufen ohne Sandbox.

## 2. Heute

| Was | Wo | Wer liest es |
| --- | --- | --- |
| Store (Plugins, Templates, Komponenten, Mail-Vorlagen) | in **jeder Cloud** (`Store*`-Tabellen, Admin → Store, REST `/api/v1/store`, MCP) | die Profile dieser Cloud; ihre Websites |
| Instanz-Katalog | `GET {cloud}/api/store/{instance}/catalog` + `/plugin/{key}`, `/template/…`, `/component/…`, `/image/{id}` (Instanz-Token) | Store-Dialog der Website (`CloudCatalogService`, `_StoreDialog.cshtml`) — **nur mit verbundener Cloud** |
| Öffentlicher Katalog | `GET {cloud}/api/public/store` (+ Bilder), ohne Schlüssel | Store-Einblick (auf matcms.de: cloud2) |
| Herausgeber, Bilder | am Store-Eintrag der Cloud (`StorePlugin.Publisher`, `StorePluginImage`) | beide Kataloge |
| Pakete | ZIP im Format `MatCMS.Shared/PluginBundle.cs`; Import über `PluginPackager.ImportAsync`, ein Plugin kommt **ausgeschaltet** an; native nur mit `plugins.allowNative` | — |

Ein Plugin von MATTHIX muss heute in jede Cloud einzeln; eine Website ohne Cloud kann nichts aus einem Store installieren; Fremde können
nichts einreichen.

**Name:** In der Cloud heißt der *eigene* Store in den Profilen schon „Global“ (Herkunft „Global“, Knopf „Aus Global hinzufügen“). Damit
das nicht zweimal dasselbe Wort für zwei Dinge ist, nennt dieser Entwurf den neuen **„MatCMS Store“** und den der Cloud **„Cloud-Store“**;
im Profil würde aus „Global“ dann „Cloud-Store“ und daneben „MatCMS Store“ (Frage 1).

## 3. Warum ein Plugin auf matcms.de (entschieden)

Matthias' Vorgabe. Zur Erinnerung, weil Matmon den umgekehrten Weg ging (dort wanderte der Template-Store vom Plugin auf matmon.eu in die
Matmon Cloud): Matmon hat **eine** zentrale Cloud, MatCMS hat **viele** (jeder Betreiber seine) und Websites, die ganz ohne Cloud laufen.
Der Store des Produkts gehört deshalb nicht in eine Betreiber-Cloud, sondern auf die Seite des Produkts. Eine MatCMS-Website hat Konten,
Mails, Dateien, Freigaben und Seitengestaltung schon — der Store-Server ist ein Plugin wie Forum und Verein.

## 4. Wer mit wem

```
             matcms.de — Plugin matcms-store („Store“ im Menü)
   /store (stöbern, suchen) · /store/konto (registrieren, hochladen) · /store/api (Katalog, Pakete, Bilder)
          ▲                                ▲                                   ▲
          │ holt immer                     │ lädt NUR wenn erlaubt             │ lädt (Vorschlag: Schalter,
          │ (in Cloud-Store oder Profil)   │ (Profil-Schalter)                 │  Standard an — Frage 2)
     Cloud (cloud2, …)          Website mit Cloud                   Website ohne Cloud
          │ rollt aus wie heute
          ▼
     Websites der Cloud
```

**Store-Einblick** wird auf matcms.de durch `/store` ersetzt und bleibt für andere Seiten; 1.3 kann den Katalog des MatCMS Store lesen
(gleiches Format, §5.3).

## 5. Das Plugin `matcms-store`

Nativ (wie Forum, Verein, Buchungen), Quelle `plugins/matcms-store`, **nicht im Image** — es läuft nur auf matcms.de. Routen mit festem
erstem Segment `store` (nicht reserviert). Key `matcms-store`, damit es nicht mit dem Cloud-Store verwechselt wird.

### 5.1 Daten (`Data.Table` des Plugins)

| Tabelle | Inhalt |
| --- | --- |
| `publishers` | Herausgeber: Name, Slug, Website, Kurztext, Logo, geprüft ja/nein, Mitgliedskonto(en) |
| `items` | Key, Art (plugin; später template/component), Name, Kurz- und Langtext (Übersetzungen wie im Shop), Herausgeber, Schlagwörter, Lizenz, Homepage, Status (entwurf / in Prüfung / veröffentlicht / zurückgezogen) |
| `versions` | Item, Version, Art (script/native), Plugin-API (native), Mindest-MatCMS, Größe, SHA-256, Signatur + Schlüssel-Id, Änderungen, Status, Downloads (Zähler, anonym), Datum |
| `pictures` | Item, Datei, Bildunterschrift, Reihenfolge (≤ 8, PNG/JPEG/WebP nach den ersten Bytes, wie im Cloud-Store) |
| `reviews` | Prüfverlauf je Version: eingereicht, Rückfrage, freigegeben, abgelehnt (mit Grund) |

Pakete und Bilder liegen in `ctx.Files` (privat, nur über Handler ausgeliefert). **Versionen sind unveränderlich**; eine schlechte wird
*zurückgezogen* (nicht gelöscht — wer sie hat, soll den Grund sehen).

### 5.2 Öffentliche Seiten

- **Knopf „Store“** im Kopfmenü von matcms.de (Menü-Element des Plugins, einmal angelegt, danach wie jeder Menüpunkt verschiebbar).
- `/store` — alles Veröffentlichte: Suche, Reiter nach Art, Filter (Skript/Native, Herausgeber, Schlagwort), Karten mit Titelbild
  (die Darstellung von Store-Einblick 1.2 ist der Ausgangspunkt).
- `/store/{key}` — Detail: Bilderleiste, Text, Versionen mit Änderungen, Herausgeber, Downloads, Installationshinweis.
- `/store/herausgeber/{slug}` — ein Herausgeber und seine Einträge.
- Als **Block-Seiten** (`PageRole`, wie die Shop-Seiten), damit matcms.de sie im Block-Editor gestaltet. Dazu Sitemap, Linkziele und
  Antwort auf `site.search` (Store-Einträge in der Website-Suche und im KI-Bot).

### 5.3 API (`/store/api/…`, öffentlich, nur lesen)

| Weg | Antwort |
| --- | --- |
| `GET /store/api/catalog` | alles Veröffentlichte, **Format 1 wie `/api/public/store`** plus je Eintrag die neueste Version mit sha256, signature, keyId, download, dazu `license`, `homepage`, `rating`, `translations` — ETag (`If-None-Match` → 304), `max-age=300` |
| `GET /store/api/plugins/{key}` | ein Eintrag mit `versions[]` (version, kind, api, minCms, size, sha256, signature, keyId, download — auch zurückgezogene, mit Grund) |
| `GET /store/api/plugins/{key}/{version}/bundle` | das ZIP, gestreamt (`PluginResult.FromStream`), `max-age=86400`, Header `X-Sha256` |
| `GET /store/api/plugins/{key}/images/{id}` | Bild |

Lesen braucht keinen Schlüssel: Der Katalog ist öffentlich, die Sicherheit kommt aus der Signatur. **Wer laden darf, entscheidet nicht
der Server, sondern die Cloud** (Profil-Schalter, §7) — eine Website ohne Erlaubnis fragt gar nicht erst.

### 5.4 Konten und Hochladen (`/store/konto`)

- **Registrieren** auf matcms.de (Mitgliederkonto mit Rolle `herausgeber`; das Plugin legt das Konto selbst an, unabhängig von
  `members.selfRegistration`), E-Mail bestätigen, **2FA Pflicht** für Herausgeber (`MemberTwoFactorService`, `PublicRouteOptions.RequiredRole`).
  Vorher: Nutzungsbedingungen für Herausgeber annehmen (Frage 4).
- **Hochladen**: Paket + Texte + Bilder → automatische Prüfungen (Format und Größen nach `PluginBundle`, Key-Besitz, Version höher als die
  letzte, native: Plugin-API, Mindest-MatCMS) → Status „in Prüfung“ → Mail an Matthias.
- **Meine Einträge**: Status je Version, Rückfragen beantworten, neue Version hochladen, Texte und Bilder ändern (wieder zur Prüfung),
  Downloads sehen.
- **Ein Key gehört dem Herausgeber, dessen erste Version freigegeben wurde**; Keys der eingebauten Plugins (`blog`, `shop`, `bot`) und alle
  von MATTHIX sind reserviert. Umbenennen geht nicht.

### 5.5 Admin (matcms.de)

Store → Prüfen (Warteschlange: Code lesen bei Skripten, Herkunft und Zweck bei nativen Plugins, Bilder, Texte; freigeben = signieren,
§6; ablehnen mit Grund), Einträge, Herausgeber (prüfen, sperren), Übersicht mit Downloads. MATTHIX lädt seine eigenen Plugins über
denselben Weg hoch — es gibt keinen Sonderweg am Prüfen vorbei.

## 6. Sicherheit — der Store ist Lieferkette

| Gefahr | Maßnahme |
| --- | --- |
| Manipuliertes Paket unterwegs (Cloud, Proxy, Cache) | **Signatur** (ECDSA P-256 über `matcms-store-v1\n{kind}\n{key}\n{version}\n{sha256}`); die öffentlichen Schlüssel stecken **im MatCMS-Image** und im Cloud-Image (`MatCMS.Shared/StoreKeys.cs`: Schlüssel-Id → Schlüssel; ein Wechsel = neue Version) |
| matcms.de-Admin übernommen | privater Schlüssel **nicht auf dem Server** (Empfehlung, Frage 3): beim Freigeben lädt Matthias einen kurzen „zu signieren“-Text herunter, signiert lokal (`sign-store.ps1`) und lädt die Signatur hoch; der Store speichert nur Signaturen. Admin mit 2FA |
| Fremder übernimmt einen Key (`forum`-„Update“) | Key-Besitz (§5.4), reservierte Keys |
| Natives Plugin mit Schadcode | Prüfung vor Freigabe; auf der Website wie heute: kommt ausgeschaltet an, läuft nur mit `plugins.allowNative`; evtl. native Plugins nur von geprüften Herausgebern (Frage 4) |
| Template mit Skript | Templates tragen eigenes JavaScript, das bei Besuchern läuft → gleiche Prüfung und Signatur (sobald Templates kommen) |
| Zip-Bombe, falsche Pfade, SVG | `PluginBundle`-Grenzen beim Hochladen **und** beim Import; Bilder nach Bytes, kein SVG |
| Zurückgezogene Version | Katalog nennt sie mit Grund; Cloud und Websites zeigen es am installierten Eintrag |

Ein Paket, das jemand **von Hand** hochlädt, bleibt ohne Signatur möglich (wie heute) — die Signatur gilt für alles, was *aus dem MatCMS
Store* kommt. Die Cloud bearbeitet geholte Einträge nicht: Ihr Editor schreibt `plugin.json` neu (`Repack`), das bräche die Signatur.

## 7. Websites

- **Mit Cloud:** neuer Profil-Schalter **„Aus dem MatCMS Store laden“** (erlauben / verbieten, Standard: verbieten), für eine einzelne
  Instanz überschreibbar (Details → Konfiguration) — gebaut wie „Native Plugins“: eigenes Feld `InstanceConfig.MatcmsStore` auf dem Draht,
  nie eine freie Einstellung, kein Backup und kein Content-Op setzt es (`SettingKeys.Protected`). Ältere Websites kennen das Feld nicht und
  laden ohnehin nur aus der Cloud.
- **Ohne Cloud:** Schalter in Einstellungen → Plugins (Vorschlag: an; Frage 2). Sobald eine Website mit einer Cloud verbunden ist, gilt das Profil.
- **Store-Dialog:** Cloud-Katalog wie heute; ist der MatCMS Store erlaubt, daneben ein Reiter „MatCMS Store“ (eigener Katalog, Suche).
  Steht ein Key in beiden, gewinnt die Cloud — sie kann eine geprüfte Version bewusst festhalten.
- **Installieren:** Paket holen → SHA-256 und Signatur prüfen → `PluginPackager.ImportAsync` (ausgeschaltet, wie immer). Ohne gültige
  Signatur: Abbruch mit Grund.
- Später: Plugins-Seite zeigt „Update im MatCMS Store“ / „zurückgezogen“.

## 8. Cloud

- **Store-Seite der Cloud:** neuer Reiter „MatCMS Store“ — Katalog durchsuchen, **„In den Cloud-Store übernehmen“** (Paket, Bilder,
  Texte, Herausgeber, Signatur werden kopiert).
- **Profil (Plugins-Reiter):** neben „Aus Cloud-Store hinzufügen“ ein **„Aus dem MatCMS Store hinzufügen“** — übernimmt den Eintrag in
  den Cloud-Store und nimmt ihn im selben Schritt ins Profil (Vorschlag; Frage 5).
- Übernommene Einträge: `StorePlugin.Origin = matcms`, `Signature`, `KeyId`, `OriginVersion` (Migration). **Schreibgeschützt** (Ansicht wie
  native Pakete heute). Die Cloud fragt den Katalog stündlich und zeigt „neue Version x im MatCMS Store“ mit **„Übernehmen“**; ein
  Häkchen „automatisch übernehmen“ je Eintrag ist möglich. Übernommen = neue Version im Cloud-Store → Profile, die ihn nutzen, rollen aus
  (`TouchUsersAsync`), wie heute.
- Wie immer API-first: REST (`/api/v1/store/matcms/…`) und MCP-Werkzeuge für Durchsuchen und Übernehmen, eigenes Recht `CanManageStore`.
- Draht zu den Websites: `CatalogPlugin.Origin`, `Signature`, `KeyId` additiv; die Website prüft die Signatur, wenn eine da ist.

## 9. Profil-Schalter im Detail

| | Cloud-Store | MatCMS Store direkt |
| --- | --- | --- |
| Website mit Cloud, Schalter **aus** (Standard) | ja | **nein** — der Reiter fehlt, der Server wird nie gefragt |
| Website mit Cloud, Schalter **an** | ja | ja |
| Website ohne Cloud | — | Schalter der Website (Frage 2) |
| Cloud selbst | — | **immer** |

## 10. Was Host und Plugin-API dafür brauchen

| Bedarf | Stand |
| --- | --- |
| Öffentliche Routen `/store`, JSON, Header, gestreamte Dateien, private Dateien | **vorhanden** |
| Konten, Rollen, 2FA, Mails, Mailvorlagen, Zähler, Block-Seiten, Menü-Element, Suche, Sitemap | **vorhanden** |
| Pakete hochladen im **Admin** | **vorhanden** (Admin-Seiten nehmen bis 1 GB) |
| Pakete hochladen über `/store/konto` (öffentliche Route) | **fehlt**: öffentliche Routen lesen Formulare mit Kestrels Standardgrenze (30 MB), native Pakete können ~90 MB haben → `PublicRouteOptions.MaxBody` (nur mit `RequireMember` + `Antiforgery`) |
| Store-API im **Wartungsmodus** von matcms.de erreichbar | **fehlt**: nur `/api/v1` ist ausgenommen → `PublicRouteOptions.DuringMaintenance` |
| Signatur prüfen beim Import (Website **und** Cloud) | **fehlt**: `MatCMS.Shared/StoreSignature.cs` + `StoreKeys.cs` |
| Profil-Schalter + Drahtfeld + Website-Schalter | **fehlt** (Cloud + Kern, wie `NativePlugins`) |
| MatCMS-Store-Reiter im Store-Dialog | **fehlt** (Kern): `MatcmsStoreService` neben `CloudCatalogService` |
| MatCMS-Store-Reiter + Übernehmen in der Cloud | **fehlt** (Cloud) |
| Signieren bei Matthias | **fehlt**: `sign-store.ps1` (Schlüsselpaar erzeugen, Text signieren) |

Das Signaturformat steht im Kern (`MatCMS.Shared`) und im Plugin (Anzeige „signiert“) — ein Konformitätstest hält beide gleich, wie beim
Skript/Native-Test von Store-Einblick.

## 11. Stufen

| Stufe | Inhalt | Nutzen |
| --- | --- | --- |
| **S0** | Kern: Signatur (Format, Schlüssel, Prüfung), `DuringMaintenance`, `MaxBody`, `sign-store.ps1`, Schlüsselpaar | Grundlage |
| **S1** | **Store-Server** `matcms-store` auf matcms.de: Knopf „Store“, `/store` mit Suche, Detailseiten, API; Registrieren, Hochladen, Prüfen, Freigeben (signieren), Mails. Befüllt mit den MATTHIX-Plugins aus dem cloud2-Store (über denselben Hochlade-Weg) | der MatCMS Store ist da, Fremde können einreichen |
| **S2** | **Cloud holt**: Reiter „MatCMS Store“ im Cloud-Store, „Aus dem MatCMS Store hinzufügen“ im Profil, Update-Hinweis, REST + MCP | ein Ort zum Veröffentlichen statt jede Cloud einzeln |
| **S3** | **Websites**: Profil-Schalter + Website-Schalter, Reiter „MatCMS Store“ im Store-Dialog, Prüfung beim Import | Websites ohne Cloud (und erlaubte mit Cloud) installieren direkt |
| **S4** | Komfort: Update-Hinweise auf den Websites, Templates und Komponenten im MatCMS Store, Bewertungen, öffentliche Download-Zahlen, evtl. kostenpflichtige Plugins | Store wie man ihn kennt |

## 12. Offene Fragen an Matthias

1. **Namen:** „MatCMS Store“ (matcms.de) und „Cloud-Store“ (der eigene der Cloud) — und im Profil wird aus „Global“ „Cloud-Store“?
2. **Website ohne Cloud:** darf sie aus dem MatCMS Store laden (Vorschlag: ja, Schalter standardmäßig an)?
3. **Signaturschlüssel:** bei dir signieren (Empfehlung; jede Freigabe braucht deinen Rechner) oder auf dem Server (bequemer, schützt nicht
   bei übernommenem Admin)?
4. **Herausgeber:** jeder darf sich registrieren, oder nur auf Einladung? Native Plugins von Fremden ja/nein? Nutzungsbedingungen und
   Haftung für Herausgeber (Rechtliches, vor dem Öffnen klären)?
5. **Profil „Aus dem MatCMS Store hinzufügen“:** immer über eine Kopie im Cloud-Store (Vorschlag: die Cloud hat das Paket selbst, prüft die
   Signatur einmal, matcms.de darf ausfallen) — oder soll das Profil direkt auf den MatCMS Store zeigen?
6. **Was:** zuerst nur Plugins (Vorschlag), Templates und Komponenten später?
7. **Backups von matcms.de:** alle Pakete aller Versionen liegen in `ctx.Files` und damit in Backups mit Plugin-Dateien — Inhaltsänderungen
   an matcms.de künftig im Admin statt über den Backup-Zyklus?
