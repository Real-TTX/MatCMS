# Buchungen (natives Plugin)

Ferienhäuser, Villen und Apartments für eine MatCMS-Seite, gebaut nur gegen `MatCMS.Plugin.Abstractions`. Key `booking`, Admin unter
Admin → Buchungen. Entwurf und Phasen: [`docs/booking-plugin.md`](../../docs/booking-plugin.md). Erste Seiten: Villa Nika, Villa Sogi.

## Stand: 0.20 — Löschen im ganzen Verbund

„Daten löschen“ an einem Gast wirkte bisher nur auf der eigenen Seite und im Spiegel der Zentrale; die Karte der Zentrale (mit gemerktem Check-in)
und die Kopien der anderen Häuser blieben. Jetzt hinterlässt jede Löschung einen **Grabstein** (Tabelle `erased`), der den Gast nur über den
SHA-256 der kleingeschriebenen Adresse nennt (`BookingErase`):

- Ein Haus schickt seine Grabsteine sofort und mit jedem Abgleich an die Zentrale (`DELETE /api/v1/booking/guests?hash=…`, Recht `booking:personal`).
  Die Zentrale löscht Karte und Spiegel und behält den Grabstein.
- Die Zentrale gibt ihre Grabsteine beim nächsten Abgleich an die Häuser weiter (`erased` in `GET guests`, nur auf Seite 1; ein älteres Haus übergeht
  das Feld). Jedes Haus löscht seine Kopie.
- Wo der Gast noch einen Aufenthalt vor sich hat, bleibt seine Karte (der Aufenthalt braucht sie); die Löschung dort macht der Gastgeber danach von Hand.
- Schickt ein Haus die alte Karte noch einmal (es hatte die Löschung noch nicht abgeholt), legt die Zentrale sie nicht wieder an. Nur ein Feld, das
  NACH der Löschung geändert wurde (der Gast kommt wieder), bringt die Karte zurück; dann vergisst die Zentrale den Grabstein.
- Test: `BookingFederationTests.Deleting_a_guest_reaches_every_site_of_the_federation_but_not_a_card_with_a_coming_stay`.

## Stand davor: 0.19 — persönliche Gästemappe einer Buchung

Hat die Website die Gästemappe (`plugins/guestguide` 0.4) mit der Unterkunft, bekommt eine bestätigte Direktbuchung (keine Portal-Buchung) ihren
persönlichen Gästelink — ohne dass eines der Plugins das andere kennt (Ereignisse, nur JSON):

- Ereignis **`lodging.guide_link`** (hier gefragt): {source, unit, ref = `booking:{id}`, name, arrival, departure, locale, checkin, mint} → {url, path}.
  Die Gastseite zeigt „Ihre Gästemappe“ (nur ein Knopf; der Link entsteht erst beim Klick auf `/buchung/gast/{key}/mappe`), Check-in-Mail und
  Zugangs-Mail haben den Platzhalter **`{{gaestemappe}}`** (ein Absatz mit dem Link, leer ohne Mappe). Bestehende Mailvorlagen ändert das Plugin nicht —
  dort den Platzhalter unter Admin → Mailvorlagen selbst einfügen.
- Ereignis **`lodging.checkin`** (hier beantwortet): {ref, mint} → {available, done, path} — der Check-in-Schritt der Mappe führt mit einem frischen
  Schlüssel (`keys.via = guide`, einer je Buchung) zum Online-Check-in. Ein solcher Schlüssel öffnet NUR das Formular zum Ausfüllen: keine Buchungsseite,
  kein PDF, keinen weiteren Gästelink, keine eingetragenen oder gemerkten Angaben, nach dem Check-in oder der Anreise nichts mehr (der Gästelink kann
  mit Mitreisenden geteilt sein). Er zählt nie als „per Mail gekommen“.
- Ereignis **`lodging.stay`** (hier beantwortet): {ref} → {status, source, unit, arrival, departure} — die Mappe fragt bei jeder Nutzung des Links; eine
  stornierte Buchung öffnet ihren Gästelink nicht mehr, verschobene Daten folgen.

## Stand davor: 0.18 — Einheiten für die Gästemappe

Das Plugin antwortet auf das Ereignis **`lodging.units`** {} → {source: "booking", units:[{key, name, house, summary, image, check_in, check_out, address, wifi, access}]}
mit seinen aktiven Einheiten (Zeiten und Adresse vom Haus, WLAN und Zugang der Einheit — nur was ein Gast der Einheit ohnehin erfährt, keine Preise,
Buchungen oder Gäste). Der Guest Guide (`plugins/guestguide`) übernimmt sie darüber als Kopie, ohne dass eines der Plugins das andere kennt.

## Stand davor: 0.17 — Feinschliff

Keine neue Funktion. Ein Durchgang über Ablauf, Kanäle, Datenschutz, Texte und das Handy, mit Tests (`BookingPolishTests`, neue Fälle in
`BookingChannelsTests`). Gespeicherte Werte, Einstellungen, Adressen und Operationen sind unverändert.

- **Ablauf**:
  - „Angebot erneut schicken“ ging nie: `Angebot → Angebot` fehlte in `BookingStatus.CanMove`. Das Annehmen-Formular trägt die Fassung des Angebots (Betrag + Frist, `BookingFlow.OfferVersion`), geprüft unter der Sperre (`MoveAsync(still:)`). Eine vorher geöffnete Seite bucht also nie ein inzwischen geändertes Angebot, und der Ablauf-Job lässt ein eben neu geschicktes Angebot nicht ablaufen.
  - Ein Angebot gilt höchstens bis zum Ende des Anreisetags. Nach der Anreise lässt es sich weder annehmen noch neu schicken.
  - Die Gästekarte wird erst geschrieben, wenn die Anfrage Nächte hält, und nur mit Feldern, die etwas sagen und sich geändert haben. Eine abgelehnte Anfrage oder ein Rentlio-Import ohne Telefon und Sprache leert keine Karte mehr. Vorher wanderte so eine Leerung als „neueste Änderung“ durch den Verbund.
  - Der Status in einer Fehlermeldung erscheint in der Sprache des Lesers.
- **Anfragen bremsen**: Eine Anfrage hält Nächte, auch bei den Portalen und in Rentlio. Darum gelten höchstens 6 je Minute und Adresse und höchstens 3 offene Anfragen oder Angebote je E-Mail-Adresse.
- **Rentlio**:
  - Ein Portal-Aufenthalt mit Überschneidung nimmt seine fehlenden Nächte, sobald sie hier frei werden (`HealAsync` vor jedem Abgleich). Vorher blieben sie frei und wurden auf der Website und in Rentlio wieder angeboten.
  - Eine Umbuchung in Rentlio auf eine hier nicht verbundene Einheit gibt die alten Nächte frei, nur bei kommenden oder laufenden Aufenthalten.
  - Der Webhook antwortet bei jedem Fehler mit 200; Rentlio sperrt ihn nach 50 Fehlschlägen.
  - Eine Zeitüberschreitung bei einem Unit-Type hält die anderen nicht auf.
- **iCal**:
  - Ein unverändert gelesener Kalender ohne Konflikt wird nicht jedes Mal neu geschrieben (eine Schreibsperre, auf die jede Anfrage wartete). Neu geschrieben wird beim ersten Lesen am Tag, von Hand und nachdem eine Portal-Sperre von Hand entfernt wurde.
  - Eine leere Antwort glaubt der Job erst eine Stunde nach der ersten; „Jetzt lesen“ glaubt sie sofort.
  - UTC-Zeiten (`…T220000Z`) werden als Tag in der Zeit der Häuser gelesen.
- **Ein Maß für „belegt“** (`BookingStore.TakenDaysAsync`, mit Puffertagen): Datumswähler, Belegungskalender-Block und Rentlio-Stopp-Verkauf. Der Kalender-Block zeigte vorher Pufferstage als frei.
- **Datenschutz**:
  - Gemerkte Meldedaten lassen sich nur über einen Link lesen, ändern oder löschen, der per Mail kam. Vorausfüllen und das Kästchen „merken“ gibt es nur dort. Den ersten Link einer Buchung bekommt, wer das Formular abschickt, mit welcher Adresse auch immer.
  - „Daten löschen“ nimmt die Adresse auch aus dem Verlauf und anonymisiert den Spiegel einer Zentrale. Auf der Zentrale wird es abgelehnt, solange ein anderes Haus einen kommenden Aufenthalt des Gastes meldet.
  - Zugang und WLAN stehen nur noch in der Mail vom Vortag.
  - CSV-Formelschutz auch für Tab/CR.
- **Netz**: Auch der Verbund nimmt `BookingNet.Handler()`. Antworten werden beim Lesen gezählt (`BookingNet.ReadAsync`), NAT64/6to4 mit privater IPv4, das lokale NAT64-Präfix, Teredo und SIIT werden abgewiesen.
- **Zeit**: eine Stelle für die Zeit der Häuser (`B.Local`/`B.ToUtc`), ohne Zeitzonendaten nach EU-Regel statt UTC.
- **Kleinere Fehler**:
  - `B.ParseMoney` versteht das „−“, das das Plugin selbst schreibt.
  - Eine Bestätigung ohne `confirmed_at` zählt den Zahlungsplan ab dem Anlegen statt ab heute.
  - Eine weitere Einheit im „ganzen Haus“ wird abgelehnt, solange das Haus kommende Nächte hat.
  - `/buchung/belegung` mit Jahr 9999 lief über.
  - `stay.move` meldet Rentlio sofort.
- **Texte und Oberfläche**:
  - Mailvorlagen (nur Standards neuer Seiten): `{{naechte_text}}` („1 Nacht“), Zahlungserinnerung im Nominativ, die Zugangs-Mail nennt den Tag statt „morgen“.
  - Englischer Admin ohne deutsche Uhrzeiten und Personen. Check-in-Werte und gesendete Gästemails stehen in Worten.
  - Einheitliche Begriffe: „Einheit“, „Guests“, „booked period“, „Federation“.
  - Leere Zustände mit nächstem Schritt. Der Verbund hat eine Tab-Leiste statt zwei, der Belegungsplan eine vollständige Legende.
  - Nebenspalten sind auf dem Handy ausgeblendet. Das öffentliche CSS nimmt Variablen mit Rückfall statt fester Farben.
  - „Zurück zum Formular“ behält die Eingaben. Der Merken-Hinweis nennt den Verbund.

## Stand davor: 0.16 — Portale: iCal zuverlässiger, Rentlio-Anbindung

Booking.com und Airbnb nehmen keine neuen API-Partner an (Booking.com: „pausing integrations with new connectivity providers“, keine
Direktanbindung einzelner Unterkünfte; Airbnb: „not accepting new access requests“). Direkt geht also nur iCal — der Hebel ist **Rentlio**
(Channel-Manager mit offener REST-API, `https://api.rentl.io/v1/`): Rentlio spricht mit den Portalen, diese Seite mit Rentlio. Beides ist
optional; ohne Einstellung läuft alles wie bisher.

- **iCal zuverlässiger** (`BookingIcal`): Abrufintervall einstellbar (Einstellungen → Kanäle: 5/15/30/60 Min., Standard 15; der Job läuft alle 5 Min.
  und liest, was fällig ist), „Alle jetzt lesen“. Airbnbs „Reserved“ (mit „Reservation URL“) und „Airbnb (Not available)“ werden unterschieden
  (`blocks.kind`, `link`): nur ein Aufenthalt ist eine Reinigung, der Belegungsplan verlinkt die Reservierung bei Airbnb. Booking.coms
  „CLOSED - Not available“ steht für beides und bleibt „unbekannt“ (zählt wie bisher als Aufenthalt). **Leere Antwort**: ein abgerufener Kalender,
  der eben noch ≥ 3 kommende Belegungen hatte und plötzlich keine, öffnet nichts — die Sperren bleiben, der Kanal zeigt „Leer gelesen“, erst ein
  zweites leeres Lesen gibt frei (ein eingefügter Kalender gilt sofort). Je Kanal „zuletzt geändert“ (Hash der Ereignisse ohne DTSTAMP) und der
  Takt, in dem das Portal UNSEREN Kalender liest (Airbnb ~3 h, Booking.com ~1–4 h).
- **Ein Weg nach draußen** (`BookingNet`): https, öffentliche Adresse geprüft auf der aufgelösten IP im Verbindungsaufbau — iCal, Verbund und Rentlio
  nehmen alle `BookingNet.Handler()`. Ein neuer ausgehender Abruf nimmt ihn auch.
- **Rentlio** (`BookingRentlio`, Admin → Buchungen → Kanäle → Rentlio): API-Schlüssel (Geheim-Einstellung, Gruppe „Kanäle“), „nur lesen“ zum
  Ausprobieren; je Einheit genau ein Rentlio-Unit-Type (`rentlio_map`, das „ganze Haus“ ist ein eigener).
  - **Herein**: eine Reservierung in Rentlio (Portal oder dort erfasst) wird eine ECHTE Buchung: bestätigt, Quelle `rentlio`, `ext_ref` =
    `rentlio:{id}`, `ext_channel` (Booking.com, Airbnb …), Gast, Personen, Betrag als eine Zeile „Preis laut …“ (andere Währung: Betrag 0, Hinweis),
    Provision als Notiz. Kein Zahlungsplan-Mahnen, keine Gästemails (der Gast hört vom Portal). Schnell per Webhook (`POST /buchung/rentlio/{token}`,
    Token im Pfad UND als Rentlios Body-Token; der Inhalt wird nie geglaubt — nur die Reservierungs-Id, dann `GET /reservations/{id}/details` mit
    eigenem Schlüssel; Antwort 200 auch bei Fehler, Rentlio sperrt einen Webhook nach 50 Fehlschlägen), sicher per Job alle 10 Min. (alles seit dem
    letzten GELUNGENEN Lauf geändert, ein Tag Überlappung). Daten kommen als Unix-Sekunden und werden in der Zeit der Häuser gelesen (Mitternacht in
    Kroatien = 22/23 Uhr UTC am Vortag). Änderung zieht die Nächte um, Storno (Status 3/5/6) gibt frei. Eine Nacht, die hier schon belegt ist, wird
    nicht genommen: die Buchung bleibt mit den freien Nächten und `conflict` (rot, Aufmerksamkeit, Mail wie beim iCal).
  - **Hinaus**: belegte Nächte (Buchungen, Anfragen, Sperren, Portal-Kalender — mit „ganzes Haus“ und Puffertagen) schließen den Unit-Type in Rentlio
    (`POST /unit-types/{id}/availrates`, `closed`), sofort nach jeder Änderung im Admin oder einer Anfrage (`BookingFederation.Pushing` ruft auch
    Rentlio) und alle 2 Min. als Abgleich gegen das zuletzt Gesendete. Als **Stopp-Verkauf, nie als Bestand**; geöffnet wird nur, was diese Seite
    selbst geschlossen hat (`rentlio_map.closed`) — ein Tag, den der Gastgeber in Rentlio schließt, bleibt zu. 730 Tage voraus.
  - Eine Buchung aus Rentlio wird **dort** geändert oder storniert: Admin und `stay.move` lehnen ab (sonst holte der nächste Lauf sie zurück).
  - Ist eine Einheit mit Rentlio verbunden, sind ihre Portal-Kalender überflüssig (Hinweis auf der Kanäle-Seite).
- **Operationen** `channel.list`, `channel.sync`, `channel.types`, `channel.map` (+ intern `channel.restore`) — siehe unten.
- Tests: `BookingIcalReliabilityTests`, `BookingRentlioTests` (`BookingChannelsTests.cs`, ein nachgebautes Rentlio nach dessen Doku).
- **Noch nicht geprüft gegen ein echtes Rentlio-Konto** (kein Testzugang; Rentlio hat keine Sandbox, nur Demo-Objekte). Offen und später:
  Preise/Mindestaufenthalt an Rentlio, Direktbuchungen als Rentlio-Reservierung, Gästemails an Portal-Gäste.

## Stand davor: 0.15 — Operationen für KI und MCP

- **0.15**: das Plugin beschreibt, was es kann, als Plugin-Operationen (siehe „Operationen (KI/MCP)“ unten) — der KI-Assistent der Seite, das MCP
  der Cloud und der eigene MCP-Server der Seite können Objekte, Einheiten, Saisons mit Preistabelle und Gebühren pflegen, Preise prüfen und (mit dem
  Recht auf personenbezogene Daten) Anfragen und Buchungen lesen und weiterschalten.

## Operationen (KI/MCP)

`BookingOps.cs` (Einrichtung, Preis) und `BookingOpsStays.cs` (Anfragen/Buchungen). Deklariert mit kurzen Namen (`house.list`); ein Host mit
Namensraum nennt sie `booking.house.list`. Beschreibungen sind deutsch (die KI liest sie), Beträge immer ganze Cent, Daten `JJJJ-MM-TT`.

| Operation | Schreibt | Personenbezogen |
|---|---|---|
| `house.list`, `house.read` (mit Einheiten, Saisons, Gebühren) | nein | nein |
| `house.create`, `house.update` | ja | nein |
| `unit.list`, `unit.read` (mit Saisonpreisen) | nein | nein |
| `unit.create`, `unit.update` (`active: false` schaltet ab — gelöscht wird nie) | ja | nein |
| `season.list` (mit Preistabelle) | nein | nein |
| `season.create`, `season.update` (je mit `rates` für die Preistabelle), `season.delete` | ja | nein |
| `fee.list` | nein | nein |
| `fee.create`, `fee.update`, `fee.delete` | ja | nein |
| `price.check` (dieselbe Rechnung wie `GET /buchung/preis`) | nein | nein |
| `stay.list`, `stay.read` | nein | **ja** |
| `stay.move` (`offer`, `confirmed`, `declined`, `cancelled`; nicht für Buchungen aus Rentlio) | ja | **ja** |
| `channel.list` (Portal-Kalender mit Stand, Rentlio-Zuordnung; Adressen nur als Hostname) | nein | nein |
| `channel.types` (Unit-Types des Rentlio-Kontos) | nein | nein |
| `channel.sync` (`feed`, `all`, `rentlio`; ohne Angabe alles — kein undo) | ja | nein |
| `channel.map` (Einheit ↔ Rentlio-Unit-Type, `type: null` löst; undo über `channel.restore`) | ja | nein |

- **Dieselben Regeln wie die Formulare des Admins**: Längen, Grenzen (Personen 1–50, Puffer 0–14, Mindestnächte 1–60, Rang 0–99), Ländercodes der
  Meldefelder, Bilder nur aus der Mediathek oder https, „ganzes Haus“ nur aus Einheiten desselben Objekts (eine Ebene). Eine falsche Eingabe antwortet
  `failed` mit dem Grund und schreibt nichts — auch eine Preistabelle wird erst geprüft, dann geschrieben.
- **Jede Änderung hat ein Rückgängig** (`undo`): interne Operationen `house|unit|season|fee.remove` (für eben Angelegtes) und `….restore` (mit dem
  Stand davor; eine gelöschte Saison oder Gebühr kommt als neue Zeile mit denselben Werten zurück, eine Saison mit ihrer ganzen Preistabelle). Die
  internen kann nur der Host selbst ausführen. `unit.remove` lehnt ab, sobald die Einheit belegte Nächte hat, `house.remove`, solange es Einheiten gibt.
- **Anfragen und Buchungen** (`PersonalData`, also nie für den KI-Assistenten, dessen Antworten an einen Modell-Anbieter gehen): `stay.move` geht
  nur durch `BookingFlow.MoveAsync`/`OfferAsync` (erlaubte Wechsel, Nächte freigeben, Verlauf mit „(über eine Aktion)“), schickt beim Angebot IMMER die
  Angebotsmail (wie der Knopf im Admin), sonst nur mit `notify: true`, und meldet den Stand gleich an die Zentrale eines Verbunds und an Rentlio. Ein Wechsel ist
  nicht rückgängig zu machen (kein `undo`). Meldedaten der Reisenden kommen nie heraus.
- **Nicht über Operationen**: Zugang (Türcode, Schlüsselbox) und WLAN einer Einheit — Gäste sehen sie erst am Tag vor der Anreise, und eine Antwort
  an den Assistenten geht nach außen. Ebenso nicht: Sperren, das Anlegen von iCal-Kanälen und der Rentlio-Schlüssel (0.16: Stand, Abgleich und Zuordnung über `channel.*`), Zahlungen, Check-in, Verbund-Einstellungen.
- Tests: `BookingOpsTests` (alle Operationen mit ihren Kennzeichen, Rundlauf anlegen → lesen → ändern → rückgängig mit Preisprüfung bei jedem Schritt,
  abgelehnte Eingaben, interne nur für den Host, eine Anfrage durch Angebot, Bestätigung und Stornierung).

## Stand davor: 0.14 — Englisch auch bei Beträgen, Daten und Fehlern

- **0.14**: Beträge und Daten folgen der Sprache (`B.Money(t, …)`/`B.Date(t, …)`: englisch „€1,200.50“ und „12/01/2027“, deutsch unverändert
  „1.200,50 €“ und „12.01.2027“; die Sprache liest `B.English` aus der Texttabelle, Schlüssel `booking.fmt.lang`). Fehler beim Abruf von Kalendern
  und der Zentrale sowie Doppelbuchungs-Hinweise werden als Schlüssel + Argumente gespeichert (`BookingStrings.Pack`) und erst beim Anzeigen
  übersetzt (`Shown`) — alte, schon gespeicherte deutsche Texte erscheinen unverändert, die Konflikt-Mail bleibt deutsch und kommt nicht doppelt.
  Deutsch bleiben weiter: Mailvorlagen samt Werten, Verlauf, Meldeliste (CSV), Reinigungskalender (Abo ohne Sprache), API-Antworten an andere Programme.

## Stand davor: 0.13 — Deutsch und Englisch

- **0.13**: zweisprachig (Deutsch/Englisch) wie das Forum: alle Texte als `(Key, De, En)` in `BookingStrings*.cs`, gelesen mit `ctx.T("booking.…")`
  (Admin in der Sprache des Admins, öffentliche Seiten unter `/en/` englisch). Deutsch unverändert. Deutsch bleiben: Mailvorlagen und ihre Werte,
  Verlaufseinträge und gespeicherte Fehlermeldungen (Daten), Geld- und Datumsformat. Test `BookingStringsTests`.

## Stand davor: 0.12 — UI-Durchgang

- **0.12**: Erklär-Untertitel und Hinweisabsätze gestrichen (Übersicht, Listen, Kanäle, Meldungen, Reinigung, Verbund, Neue Buchung, Anfrageformular);
  Einstellungen „Allgemein“ (Währung, „Neue Anfragen an“, Haltezeit, Angebot, Zahlungshinweis, Datenschutz) sind wieder erreichbar (eigene Gruppe);
  Übersicht mit Anreisen/Abreisen heute und Kachel „Unbezahlt“, „Einrichten“ nur solange etwas fehlt; Buchung: nächste Schritte als Knöpfe oben
  (Dialoge, Felder unverändert), PDF oben, Verlauf in Ortszeit statt „UTC“; Liste mit eigener Spalte „Zahlung“; Belegungsplan nennt den Monat;
  Saisonpreise je Einheit als eine Feldzeile mit kurzen Labels (keine Karte je Einheit); „Neue Adressen erzeugen“ mit Text; Seitenleiste:
  Einheiten, Saisons, Gebühren und Preis prüfen unter „Einrichtung“.

## Stand davor: 0.11 — B7a: Verbund mit Zentrale (lesen)

- **„Kundenverbund“ heißt „Verbund“**, die Rollen „für sich“, **Zentrale** (`lead`), **Haus im Verbund** (`member`) — Werte der Einstellung unverändert.
- **Die Zentrale** (Buchungen → Verbund): Übersicht mit offenen Anfragen ALLER Häuser, Anreisen/Abreisen heute, Häuser im Verbund; Tab „Alle Buchungen“
  (offen / kommend / alle, Suche). Eigene Buchungen öffnen sich hier, die eines anderen Hauses in dessen Admin (`origin` aus dem Spiegel, nur https).
  Antworten aus der Zentrale ist B7b.
- **Sofort melden**: nach jeder Anfrage, Gast-Antwort und Änderung im Buchungs-Admin schickt ein Haus den Stand gleich (`BookingFederation.Pushing`, höchstens
  5 s); was nicht durchkommt, holt der Job (Warteschlange wie in B6). Der Spiegel (`remote_stays`) hat jetzt auch Telefon, Personen, Nachricht, Fristen,
  Eingang und die Adresse des Hauses.

## Stand davor: 0.10 — Zeitraum-Picker statt großer Kalender, Knöpfe der Seite

- **0.10**: Picker-Dateien unter `?v=busy2` — unter busy1 hatten Browser die ALTE Datei behalten, weil 0.7 vor dem Image-Update ausgeliefert wurde.
- **0.9**: „Unterkünfte“ legt vier Karten in eine Reihe (Spalten ab 230 px, auto-fit) — mit 260 px stand die vierte allein in der zweiten Zeile.

- **0.8: Knöpfe sind die Knöpfe der Seite** (`class="btn bk-btn"`; `btn-outline` für den zweiten): Schrift, Großschreibung und Ecken kommen vom Template, das
  eigene Aussehen `.bk-btn:not(.btn)` gilt nur noch, wo ein Template keine `.btn` hat. Die Unterkunfts-Karten sind eine Spalte (nicht mehr ein Grid, das die
  Zeilen streckte — der Knopf wuchs mit dem Text): Preis und Knopf stehen unten, über alle Karten auf einer Linie.

- **Das Anfrageformular hat EIN Feld „Anreise – Abreise“**: der Zeitraum-Picker der Website (`mat-datepicker.js`, derselbe wie im Formular-Builder),
  der über `GET /buchung/belegung?einheit=&von=&bis=` (höchstens 400 Tage, nur Nächte, nie Gäste) lernt, was belegt ist: belegte Nächte durchgestrichen,
  kein Zeitraum über eine belegte Nacht, die Abreise am Wechseltag möglich, Mindestaufenthalt und Anreisetage aus der Saison der ANREISE-Nacht
  (wie `Pricing.Calculate`), Pufferstage der Einheit eingerechnet. Das Formular postet `zeitraum=a..b`; ohne Script zwei normale Datumsfelder
  (`<noscript>`), die Anfrage nimmt beides. Felder im Aussehen des Kontaktformulars (`.form-field` aus site.css).
- **„Belegungskalender“ kompakt**: zwei Monate nebeneinander (Handy: einer), Pfeile blättern durch bis zu 12.
- Die Picker-Dateien bindet der Block selbst ein (`/css|js/mat-datepicker.*?v=busy1`). Auf einem älteren Host ohne Belegung im Picker wählt der
  Gast trotzdem, der Preis darunter sagt „belegt“.

## Stand davor: Phase B6 (0.6) — alle Phasen des Entwurfs gebaut

### Kundenverbund (B6)

Mehrere Seiten mit denselben Gästen (Villa Nika + Villa Sogi) teilen eine Gästekartei — ohne Cloud. Einstellungen → Kundenverbund, Rolle:

- **für sich** (Standard): eigene Kartei.
- **führt die Kartei**: bietet ihre Gäste über die Plugin-API an — `GET /api/v1/booking/guests?email=…` (ein Gast mit seinen Aufenthalten auf allen Seiten),
  `GET …/guests?since=…&page=` (geänderte), `PUT …/guests` (anlegen/abgleichen, Antwort = der Gast, wie er jetzt dasteht), `POST …/stays` (Aufenthalte einer
  anhängenden Seite als Zusammenfassung). Zugang: ein Site-API-Schlüssel mit dem Recht `booking:personal` (Admin → API-Schlüssel); eine Seite, die nicht führt,
  antwortet 409. Unter Buchungen → Kundenverbund stehen die Seiten, die schon gemeldet haben (nach dem Namen ihres Schlüssels).
- **hängt an**: Adresse + Schlüssel der führenden Seite. Ein Job (alle 10 Minuten, oder „Jetzt abgleichen“) schickt jede seit dem letzten gelungenen Lauf
  geänderte Gästekarte und jeden geänderten Aufenthalt (Haus, Einheit, Zeitraum, Status, Betrag — keine Meldedaten) und übernimmt, was die Kartei zu den Gästen
  dieser Seite weiß. Die Seite hält eine **Kopie** ihrer Gäste: eine Anfrage geht auch, wenn die führende Seite nicht erreichbar ist; was nicht durchging,
  wartet (die Marke rückt erst nach einem gelungenen Lauf vor). „Verbindung prüfen“ sagt, was fehlt (Schlüssel, Recht, Adresse).
- **Je Feld gewinnt die spätere Änderung** (`guests.stamps`: Name, Telefon, Land, Sprache, Notiz, gemerkter Check-in je mit Zeitstempel); Karten von vor dem
  Verbund (ohne Stempel) füllen nur leere Felder. Meldedaten reisen nur, wenn der Gast sie beim Check-in „merken“ ließ — und dann nur die bekannten Spalten.
- Abrufe nur über https an öffentliche Adressen (dieselbe Prüfung wie beim iCal-Abruf). Die Gästekarte zeigt „Auf anderen Seiten“ (führend: die gemeldeten
  Aufenthalte; anhängend: live aus der Kartei). Löschen eines Gastes gilt für die Seite, auf der es geschieht. Datenschutz-Hinweis im Admin (gemeinsame Verarbeitung).

### Check-in, Gästemails, Reinigung (B5)

- **Online-Check-in** `/buchung/gast/{schlüssel}/checkin` (bestätigte Buchung, bis zur Anreise änderbar): je Person die Felder des Landes — Kroatien/eVisitor
  (Geschlecht, Wohnland/-ort, Ausweis), Deutschland/Österreich/Meldeschein (Adresse des Hauptgastes), Italien/Alloggiati (Geburtsort, Ausweis), sonst „einfach“;
  Einstellung „Meldedaten“ (nach Land oder fest). Dazu Ankunftszeit und Anreise (Auto/Kennzeichen …). „Für meinen nächsten Aufenthalt merken“ legt die Angaben
  — und NUR dann — in die Gästekarte (`guests.checkin`), der nächste Check-in ist vorausgefüllt.
- **Admin**: Karte „Online-Check-in“ an der Buchung (Personen, Ankunft, CSV, Meldeschein-PDF, gesendete Gästemails), Seite **Meldungen** (Anreisen eines Zeitraums mit
  Check-in-Stand, alle als CSV für die Meldung). Formelschutz in jeder CSV.
- **Löschfrist**: täglicher Job löscht die Personen-Angaben N Monate nach der Abreise (Einstellung, Standard 12) — die Buchung bleibt, im Verlauf steht es.
- **Gästeseite**: Karte „Online-Check-in“ (Knopf/erledigt) und „Ihre Anreise“: Anfahrt und Hausregeln immer, **Zugang (Code/Schlüsselbox) und WLAN erst ab dem Tag vor der Anreise**.
- **Gästemails** (Job stündlich, je Buchung jede höchstens EINMAL — die Schlüssel in `bookings.mails` werden VOR dem Senden geschrieben; einzeln abschaltbar;
  eine abgeschaltete gilt als erledigt, Einschalten schickt nichts Altes nach): Check-in-Link N Tage vorher (mit Anfahrt, Hausregeln), Zugang + WLAN am Tag davor,
  Abreise-Hinweise am Abreisetag ab 7 Uhr, Danke (mit Bewertungslink, wenn eingestellt) 2–14 Tage danach. `BookingGuestMails.Due` ist die reine Regel.
- **Reinigung**: die Wechselliste ergibt sich aus den belegten Nächten — eine Buchung ODER Portal-Reservierung, die an einem Tag endet, ist eine Reinigung
  (Eigennutzung/Renovierung nicht; die „ganze Villa“ wird als ihre Apartments gereinigt). Mit nächster Anreise (Personen, Extras), „Wechsel bis 15:00“ bei
  Anreise am selben Tag, Zuständige (Einstellung, ein Name je Zeile), Erledigt, PDF mit den Checklisten der Einheiten, geheimer Kalender fürs Team
  (`/buchung/reinigung/{token}.ics`, ohne Gästenamen).
- Neu an Objekt/Einheit: Anfahrt, Hausregeln, Hinweise zur Abreise; Zugang, WLAN, Reinigungs-Checkliste.

## Stand davor: Phase B4 (0.4)

### Kalender-Abgleich mit den Portalen (B4)

- **Admin → Buchungen → Kanäle**: je Einheit die eigene Kalender-Adresse und die verbundenen Portale (Airbnb, Booking.com, Vrbo, Rentlio, Google Kalender, andere)
  mit Stand, Zahl der Belegungen, Fehler und Überschneidungen; „Jetzt lesen“, „Entfernen“ (gibt die Nächte frei), „Neue Adressen erzeugen“ (alle alten tot).
  Ein Kalender kann statt einer Adresse auch einmal eingefügt werden (Inhalt einer .ics-Datei).
- **Ausgang** `/buchung/ical/{token}.ics`: der Token der Einheit = alle belegten Nächte (Buchungen, haltende Anfragen, Sperren, andere Portale, bei der
  ganzen Villa auch die ihrer Apartments) samt Puffertagen, ohne Namen und Preise, einen Monat zurück bis drei Jahre voraus. Der Token eines PORTALS = dasselbe
  ohne die Nächte, die von diesem Portal kamen — so bekommt Airbnb seine eigenen Reservierungen nicht als fremde Sperre zurück.
- **Eingang**: Job alle 15 Minuten. Abruf nur https, nur öffentliche Adressen (geprüft auf der aufgelösten IP IM Verbindungsaufbau, auch nach jeder
  Weiterleitung — kein Weg nach localhost, 10.x, 169.254.x, fc00::/7 …), 2 MB, 20 s, drei Weiterleitungen. Gelesen wird nachsichtig (gefaltete Zeilen,
  DATE und DATE-TIME, ohne Ende = eine Nacht, STATUS:CANCELLED übersprungen). Die Sperren des Portals werden in EINER Transaktion ersetzt — was das Portal
  storniert, wird hier frei. Ein fehlgeschlagener Abruf lässt die letzten Sperren stehen.
- **Überschneidung**: eine Nacht, die hier schon belegt ist, wird nicht überschrieben; die Sperre wird mit den freien Nächten und einem Vermerk geschrieben,
  rot im Belegungsplan, als Hinweis auf dem Dashboard und einmal je neuem Konflikt per Mail (Vorlage „Doppelbuchung“) an „Neue Anfragen an“. Zwei Ereignisse
  DESSELBEN Kalenders am selben Tag sind kein Konflikt (Google führt manche Feiertage doppelt).
- Geprüft gegen einen echten Kalender (Googles Feiertage, 462 Ereignisse) im Testcontainer.

## Stand davor: Phase B3 (0.3)

### Admin-Werkzeuge (B3)

- **Belegungsplan** (Admin → Buchungen → Belegungsplan): Einheiten × Nächte eines Monats, Buchungen als Balken nach Status (Anfrage/Angebot/bestätigt),
  Sperren schraffiert, die „ganze Villa“ zeigt „Teil belegt“, solange ein Apartment belegt ist; eine Buchung der ganzen Villa steht in jeder Apartment-Zeile
  („über Ganze Villa“). Ein Klick auf einen freien Tag öffnet „Neue Buchung“ mit Einheit und Anreise. Nur Admin-Variablen (hell/dunkel).
- **Zahlungen**: Plan je bestätigter Buchung — Anzahlung (Einstellung %, Standard 30, auf ganze Euro aufgerundet) fällig N Tage nach der Bestätigung,
  Rest N Tage vor Anreise; liegt die Anreise zu nah, ist alles auf einmal fällig (`BookingPayments.Plan`, rein). Eingänge eintragen/entfernen (Betrag, Tag,
  Art, Notiz), Stand offen/teilweise/angezahlt/bezahlt in der Liste. **Erinnerung**: ein Job alle 6 Stunden schickt EINE Mail je Fälligkeit, zwei Tage
  danach (gemerkt in `reminded_deposit/rest`), abschaltbar.
- **Buchungsbestätigung als PDF** (Admin und Gastseite `/buchung/gast/{schlüssel}/pdf`, erst ab „bestätigt“): Aufenthalt, Preis, Zahlungsplan, Bezahltes,
  Zahlungshinweis — auf dem Briefkopf aus „Druckvorlage (PDF)“ (Logo, Zeilen rechts oben, Fußzeile, Farbe; leer = Name und Logo der Website).
  `PdfWriter`/`PrintLayout` sind Kopien aus dem Verein-Plugin (ein natives Plugin nutzt keine fremden Typen).
- **Gäste**: Kartei (Aufenthalte, zuletzt, Umsatz), Gästekarte mit Notiz und allen Aufenthalten; „Daten löschen“ erst ohne offene/kommende Buchung —
  dann werden die Aufenthalte anonymisiert (bleiben für die Buchhaltung) und ihre Links ungültig.
- „Heute“ ist überall mitteleuropäische Zeit (`B.Today`), nicht UTC.

## Stand davor: Phase B2 (0.2)

### Website und Anfragen (B2)

- **Blöcke**: „Buchungsanfrage“ (Unterkunft, Zeitraum, Personen, wählbare Extras, Kontakt, Einwilligung; der Preis erscheint live über `/buchung/preis`,
  `?einheit=` wählt vor), „Belegungskalender“ (2–12 Monate, frei/belegt; zwei Klicks füllen An- und Abreise im Formular derselben Seite — eine belegte
  Nacht dazwischen geht nicht, ein belegter Tag als Abreise schon) und „Unterkünfte“ (Karten mit Bild, Personen, „ab … € / Nacht“, Knopf zur Anfrage).
- **Ablauf** (`BookingFlow`, die EINE Liste erlaubter Wechsel `BookingStatus.CanMove`): Anfrage (hält die Nächte, Einstellung „Anfrage hält … Stunden“, Standard 48)
  → Angebot (mit Nachlass/Aufschlag und Text, gilt N Tage) → bestätigt; oder direkt bestätigt; abgelehnt, abgelaufen, storniert geben die Nächte frei — in
  derselben Transaktion. Ein Job (alle 15 Min.) lässt Unbeantwortetes ablaufen und schreibt dem Gast.
- **Gastseite** `/buchung/gast/{schlüssel}`: Stand, Rechnung, „Verbindlich buchen“ beim Angebot (mit Antiforgery-Token), Zahlungshinweis nach der Bestätigung;
  `noindex`. Gespeichert werden nur Hashes der Schlüssel (Tabelle `keys`); jede Mail bekommt einen frischen, alle bleiben gültig.
- **Admin → Anfragen & Buchungen**: Reiter Offen/Kommend/Vergangen/Alle, Zähler im Menü, Hinweis „neue Buchungsanfrage“ auf dem Dashboard; eine Buchung mit
  Angebot schicken / Bestätigen / Ablehnen / Stornieren, interner Notiz und Verlauf (jeder Wechsel, jede Mail — auch „nicht verschickt, weil …“).
  **Neue Buchung** (Telefon): sofort bestätigt, darf Mindestnächte/Anreisetag brechen, nie eine belegte Nacht.
- **Mails** (Admin → Mailvorlagen, eigener Wortlaut): Anfrage erhalten, neue Anfrage (an „Neue Anfragen an“), Angebot, Bestätigung, Absage, abgelaufen,
  Stornierung, Angebot angenommen. Nummern lückenlos je Anreisejahr (`2027-0001`).
- **Gästekartei** (`guests`, eindeutig nach E-Mail) wird bei jeder Anfrage gepflegt — die Admin-Seite dazu kommt mit B3.

### Grundlagen (B1)

- **Objekte** (Haus, Villa): Adresse, Land, Check-in-/Check-out-Zeit.
- **Einheiten** (Apartment, Zimmer, ganzes Haus): Personen im Preis / höchstens, Schlafzimmer, Titelbild, Text, Grundpreis je Nacht mit
  Mindestnächten und Personenaufschlag, Puffertage (Reinigung) und **„Ganzes Haus“** — eine Einheit, die andere enthält: ist eines ihrer
  Apartments belegt, ist sie belegt, und umgekehrt.
- **Saisons** je Objekt mit **Rang** (überschneiden sich zwei, gewinnt der höhere: Silvester liegt in der Nebensaison) und je Einheit ein Preis:
  je Nacht, Mindestnächte, erlaubte Anreisetage (Sa, So, Sa/So …), Wochenpreis (7 Nächte am Stück in derselben Saison), Aufschlag je Person über der
  Grundbelegung. „Ins nächste Jahr kopieren“ nimmt die Preise mit.
- **Gebühren und Kurtaxe**: je Aufenthalt, Nacht, Person oder Person und Nacht; Pflicht oder wählbar; für alle Einheiten oder eine. Die Kurtaxe ist
  eine eigene Zeile, Kinder zahlen voll, die Hälfte oder nichts.
- **Preis prüfen** (Admin) und **`GET /buchung/preis`** (öffentlich, JSON): dieselbe Rechnung, mit dem Grund, wenn ein Aufenthalt nicht passt
  („Hauptsaison: Anreise nur Sa“, „mindestens 7 Nächte“, „höchstens 4 Personen“), und ob er frei ist.
  `?einheit=<slug|nr>&anreise=JJJJ-MM-TT&abreise=JJJJ-MM-TT&erwachsene=2&kinder=0&extras=<gebühr-nr,…>`
- **Sperren** je Einheit (Eigennutzung, Renovierung): „bis“ ist der Tag, an dem wieder frei ist — wie eine Abreise.

## Regeln, die man leicht bricht

- **Deutsch ohne Kulturdaten**: das Image läuft mit invarianter Globalisierung, dort formatiert „de-DE“ still englisch („523.50“, „January“). Geld, Monate
  und Wochentage schreibt `B` selbst — nie `ToString(…, CultureInfo.GetCultureInfo("de-DE"))`.
- **Geld in ganzen Cent**, Preise brutto; der Server rechnet, ein Formular schickt nie einen Preis. Eingaben wie „1.300“ (= 1300 €), „1,50“,
  „1,200.50“ liest `B.ParseMoney` (das letzte Trennzeichen mit 1–2 Ziffern dahinter ist das Komma).
- **Nacht für Nacht** (`Pricing.Calculate`, rein, ohne Datenzugriff): Saison mit dem höchsten Rang (Gleichstand: die kürzere, dann die spätere);
  Mindestnächte und Anreisetag nach der Saison der **Anreisenacht**. Personen werden für Gebühren in **halben** Personen gezählt (Kinder „zur Hälfte“),
  ein halber Cent am Ende wird aufgerundet.
- **Doppelbuchung verhindert die Datenbank**: jede belegte Nacht ist eine Zeile in `nights` mit eindeutigem (`unit_id`, `night`). `HoldAsync` beginnt
  die Transaktion mit einem Schreibzugriff (Zeile `__lock` in `meta`, beim Laden angelegt), prüft, schreibt — eine parallele zweite scheitert am Index.
- **Eine Belegung schreibt für sich und die Einheiten, die sie ENTHÄLT** — nie für die, die sie enthalten (`BookingStore.Occupies`). Sonst sähe ein
  belegtes Apartment über das Haus auch das Nachbar-Apartment belegt. Das Haus prüft die Zeilen seiner Apartments.

## Tests

`dotnet test tests/MatCMS.Plugins.Tests --filter BookingTests` — die ganze App im Speicher, Einrichtung über die Admin-Formulare, Preise über
`/buchung/preis`: Nebensaison, Wochenpreis + Aufschlag, Anreisetag und Mindestnächte, Silvester über den Jahreswechsel, zwei Saisons in einem
Aufenthalt, Kinder-Kurtaxe, wählbare Gebühr, zu viele Gäste, Apartment ↔ ganzes Haus in beide Richtungen, sechs gleichzeitige Sperren → genau eine,
Saisons ins nächste Jahr kopieren. `BookingFlowTests`: Anfrage über das Formular (Einwilligung, Honigtopf, belegt, Regeln), Gastseite, Angebot mit
Nachlass und Annahme über den Link (ohne Token abgewiesen), Ablehnen/Stornieren geben frei, Ablauf durch den Job, Telefonbuchung, die drei Blöcke.
`BookingB3Tests`: Anzahlung aufgerundet + Rest, Zahlungen → angezahlt/bezahlt, kurzfristig = alles sofort, Erinnerung genau einmal, PDF für Admin und Gast
(nicht vor der Bestätigung), Gästekartei und Löschen, Belegungsplan. `BookingIcalTests`: Ausgang ohne Gastdaten, Portal-Adresse ohne seine eigenen
Nächte, eingefügter Kalender sperrt + meldet Überschneidung + neue Fassung ersetzt die alte, nachsichtiges Lesen, Abweisung von http/localhost/127.0.0.1/10.x/::1/169.254.169.254,
neue Adressen machen die alten ungültig. `BookingB5Tests`: Check-in mit eVisitor-Feldern (Fehler je Person, CSV, PDF, „merken“ füllt den nächsten vor),
Zugang erst ab dem Vortag, jede Gästemail einmal und nur in ihrem Fenster, Reinigungsliste aus Buchungen + Airbnb samt Teamkalender, Löschfrist.
`BookingFederationTests` (zwei ganze Seiten in einem Test): Gäste und Aufenthalte wandern, spätere Änderung gewinnt je Feld, führende Seite weg = Buchung geht, Abgleich später, API nur mit Personendaten-Recht und nur auf der führenden Seite, gemerkter Check-in nur mit bekannten Spalten.
`BookingPolishTests` (0.17): Angebot erneut und nur bis zur Anreise, höchstens 3 offene Anfragen je Adresse, Gästekarte bei abgelehnter Anfrage und ohne Telefon,
„Daten löschen“ auch im Verlauf, Puffertage im Datumswähler wie in der Anfrage; in `BookingChannelsTests` dazu: leerer Kalender erst nach einer Stunde (Job),
unverändert gelesener Kalender ohne Neuschreiben, UTC-Zeiten, Rentlio-Aufenthalt nimmt frei gewordene Nächte, Umbuchung auf eine nicht verbundene Einheit.

## Nächste Phasen

Online-Zahlung (Stripe/PayPal), Preise an Rentlio, Direktbuchungen als Rentlio-Reservierung, Gutscheine, Bewertungen auf der Seite; die Verbindung im Verbund per Cloud einrichten (Schlüssel auf Knopfdruck).
