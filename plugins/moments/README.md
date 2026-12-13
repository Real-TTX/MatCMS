# Moments (Native)

Der Gästebereich einer privaten Veranstaltung – Hochzeit, Geburtstag, Jubiläum, Klassentreffen. Die Website selbst kann öffentlich
bleiben; alles mit Gesichtern und Namen der Gäste liegt hier. Erster Einsatz: grit-steffen.cloud2.matthix.de (Hochzeit 09.10.2026).

Paket: `./pack-native.ps1 -Path ./moments` → `dist/moments-<version>.zip`. Läuft nur mit „Native Plugins erlauben“.

## Was es kann

- **Zugang je Haushalt ohne E-Mail.** Einstellungen → Anmeldung: mit **persönlichem Code** (Standard), mit **Benutzername und
  Passwort** oder mit **beidem** (das Passwort-Formular eingeklappt unter dem Code-Feld).
  - Der Code: standardmäßig acht Zeichen (`K7XM-4QPA`, ohne 0/O/1/I/L); Länge (6–12) und Zeichen (Buchstaben und Ziffern / nur Ziffern /
    nur Buchstaben) sind einstellbar und gelten für neu erzeugte Codes. Je Haushalt kann ein **eigener Code** eingetippt werden
    (`START12345`: mindestens 6 Zeichen A–Z/0–9; Groß-/Kleinschreibung, Leerzeichen und Bindestriche egal). Dazu der persönliche
    Link `/moments/z/{code}`. Er meldet seit 1.11 nicht schon beim Öffnen an: die Seite schickt den Code per Formular weiter (mit Skript
    von selbst, sonst ein Knopf „Weiter“). Ein Messenger, der für die Vorschau des Links die Seite abruft (WhatsApp beim Verschicken der
    Karte), legt so kein Konto mehr an und zählt keinen Besuch; und keine fremde Seite kann jemanden per Bild in einen anderen Haushalt
    wechseln. Nach einem Tippfehler bleibt der Code im Feld stehen.
  - Benutzername und Passwort vergeben die Gastgeber je Haushalt (Gäste → Haushalt, oder „Mehrere auf einmal“). Das Passwort wird nur
    als PBKDF2-Hash gespeichert – neu setzen ja, ablesen nein.
  - Die **Zugangskarten** (`/moments/karten`, nur für Admins, acht pro A4-Seite) tragen Name, Adresse, Code und den QR-Code des Links
    („Mit der Handykamera scannen“) – im Passwort-Modus den Benutzernamen und eine Zeile fürs Passwort. **Jede Karte einzeln** als Bild
    (PNG; am Handy „Teilen“ → WhatsApp), als PDF (eine Seite in Kartengröße) oder als fertige **WhatsApp-Nachricht** mit Link und Code.
    Alles im Browser gemacht (Canvas, ein paar Zeilen PDF) – der Server hat keine Bild- oder PDF-Bibliothek.
    Seit 1.10 läuft nichts mehr unter den QR-Code: auf Bild/PDF endet die linke Spalte 48 px davor, eine lange Adresse (Cloud-Subdomain)
    wird kleiner und notfalls nach dem Host umbrochen, ein Name mit einem langen Wort („Mustermann-Schneider“) kleiner gesetzt; auf der
    Druckkarte bricht die Adresse nach dem Host um und steht ab 29 Zeichen kleiner.
  - „Mehrere auf einmal anlegen“: eine Zeile je Haushalt, `Name | Personen | Tisch | Benutzername | Passwort`.
- **Persönliche Begrüßung** („Willkommen, Zoe & Fabian!“), optional mit Tisch.
- **Alben** (Admin → Moments → Alben): woher die Fotos kommen – „Fotograf“, „Gästebilder“, „Fotobox“. Jedes Foto ist in höchstens
  EINEM Album (anders als Stichworte). Die Reihenfolge legen die Gastgeber fest; ein Album nimmt die Fotos der Gäste von selbst auf
  (beim Umschalten kommen die Gästefotos ohne Album gleich mit). Die Gastgeber wählen beim Hochladen das Album (`/moments/hochladen?album=…`).
  Ein gelöschtes Album lässt seine Fotos da (ohne Album, unter „Alle Fotos“).
- **Galerie** `/moments`: mit Alben eine **Übersicht** – Begrüßung, Highlights, die Alben als Kacheln (Titelbild, Anzahl) in eurer
  Reihenfolge, „Alle Fotos“, darunter „Wer ist drauf?“ und „Stichworte“. Ohne Alben gleich der Strom aller Fotos. Ein Album
  (`?album=`) oder alle (`?alle=1`): chronologisch mit Stunden-Überschriften, „Neueste“, „Beliebteste“; Filter nach Person,
  Stichwort, Hochlader, „Meine Herzen“; drei Fotos pro Zeile am Handy.
- **Nachladen beim Scrollen**: die Seite bringt 48 Kacheln mit, die nächsten holt ein Skript, kurz bevor man unten ankommt
  (`?…&teil=1` antwortet die fertigen Kacheln als JSON); jedes Bild lädt erst, wenn es in die Nähe kommt (`loading=lazy`). Ohne
  Skript bleiben Seitenlinks. Klappt das Nachladen nicht (WLAN weg), steht dort ein Knopf „noch einmal“.
- **Viele Fotos, viele Gäste zugleich** (1.11): die freigegebenen Fotos samt Markierungen, Herzen, Kommentarzahlen und Haushalten werden
  EINMAL gelesen und von allen Anfragen geteilt (`MomentsPublic.SnapshotAsync`), bis sich etwas ändert – vorher las jedes Wischen zum
  nächsten Foto und jedes nachgeladene Stück die ganze Galerie neu (bei einigen hundert Fotos über zehntausend Zeilen pro Anfrage).
  Jeder Schreibzugriff des Plugins geht durch `MomentsStore.Table` und zählt `MomentsStore.Version` hoch; ein Schreiben von außen (eine
  Wiederherstellung) verrät sich an den Zeilenzahlen, und älter als eine Minute wird keine Momentaufnahme. Wer drin ist (Haushalt,
  gesperrt), wird weiter bei jeder Anfrage frisch geprüft. Bilder tragen ihren Dateinamen als ETag (er ändert sich nie): eine neu geladene
  Galerie bekommt „nicht geändert“ statt 48 Kacheln noch einmal; Videos bekommen keinen (die Bereichsanfragen des Players kennen ihn nicht).
- **Foto-Seite** `/moments/foto/{id}`: groß, Wischen und Pfeiltasten für vor/zurück (seit 1.11 ohne Eintrag im Verlauf – „Zurück“ am
  Handy führt nach 30 Fotos gleich zur Galerie, nicht durch alle 30; der Link oben nennt, wohin: das Album, „Alle Fotos“, „Zur Galerie“,
  bei einem eigenen noch nicht freigegebenen Foto „Zu meinen Fotos“), Herz (ohne Neuladen), Herunterladen,
  Personen und Stichworte markieren, Kommentare. Am Handy steht das Feld zum Markieren über die volle Breite und der Knopf darunter (1.3: vorher
  lief die Spalte auf schmalen Handys rechts über den Rand). Wer hochgeladen hat, kann Bildunterschrift setzen und löschen.
- **Hochladen vom Handy** `/moments/hochladen`: ein großer Knopf, beliebig viele Fotos, jede Kachel füllt sich beim Hochladen.
  Das Handy rechnet Ansicht (2048 px) und Kachel (640 px) selbst aus – das Plugin hat keine Bildbibliothek; das Original geht mit
  (Download), es sei denn, es ist zu groß oder HEIC.
- **Stichwort beim Hochladen** (1.7): Einstellungen → Dateien → „Stichworte zur Auswahl beim Hochladen“ (eine Zeile je Stichwort, z. B. die Tische einer Hochzeit) und die Frage darüber. Wer hochlädt, wählt eines (oder keins); es hängt an jedem Foto dieses Hochladens, die Galerie filtert danach wie nach jedem Stichwort. Angenommen wird nur ein angebotenes Stichwort, nie ein freier Text aus dem Formular.
- **Videos** (1.8): Gäste und Gastgeber laden auch Videos hoch (MP4, MOV, WebM; Einstellungen → Dateien: „Videos erlauben“, „Größtes Video“, Standard 500 MB).
  Der Browser schickt ein Video in Stücken von 6 MB (eine Anfrage an ein Plugin darf nicht beliebig groß sein), der Server setzt sie beim Schreiben
  zusammen und überschreibt dabei jeden Standort im Kopf des Films (ISO 6709, wo Handys ihn ablegen) mit Nullen; Aufnahmezeit und Länge liest er von dort.
  Das Vorschaubild malt der Browser aus dem Video (seit 1.13 auch auf dem iPhone: der Player liegt dafür unsichtbar in der Seite und wird kurz
  angestoßen); kann er das nicht, steht ein Platzhalter da. Im Admin (Fotos → ein Video) läuft seit 1.13 ein echter Player statt des Platzhalterbilds,
  und „Dieses Bild als Vorschaubild“ nimmt die gerade gezeigte Stelle als neues Vorschaubild (gemalt im Browser der Gastgeber). Abgespielt wird über `/moments/video/{id}` mit Spulen
  (Range), eine MOV-Datei als `video/mp4` (Chrome spielt QuickTime nur unter diesem Namen). Ein Video ist eine Zeile der Fototabelle mit `kind = video` –
  Alben, Stichworte, Herzen, Kommentare und Freigabe gelten wie für Fotos. Was ein geschlossener Browser an Stücken liegen lässt, räumt ein stündlicher Job ab.
- **Freigabe**: Fotos der Gäste sehen die anderen erst nach Freigabe (Admin → Moments → Freigabe, Zähler im Menü und Hinweis auf dem
  Dashboard). Seit 1.12 eine Karte je Gast (Haushalt), der mit den meisten Fotos zuerst, darin kleine quadratische Vorschauen mit Freigeben,
  Löschen und Groß-Ansehen als Symbol – und „Alle n freigeben“ für genau diesen Gast (vorher eine große Karte je Foto in Upload-Reihenfolge).
  Seit 1.14 öffnet ein Klick auf die Vorschau (oder die Lupe) das Foto groß bzw. das Video im Player direkt auf der Seite – mit Pfeilen
  (Tasten, Wischen) durch alles Wartende und Freigeben/Löschen darin, das gleich zum nächsten springt; vorher öffnete nur die Lupe die
  Gästeseite in einem neuen Tab, ein Video ließ sich vor der Freigabe nicht ansehen.
  Kommentare optional ebenfalls. Ein Gast, dessen Fotos noch warten, liest das auf der Startseite (mit Link zu „Meine Fotos“) –
  sie stehen in keiner Galerieansicht. Personen und Stichworte, die nur an wartenden oder ausgeblendeten Fotos hängen, erscheinen nirgends
  (weder als Filter noch im Vorschlagsfeld), bis ein Foto mit ihnen freigegeben ist.
- **Hochladen mit wackligem WLAN** (1.11): ein Foto, das wegen eines Netzfehlers nicht ganz hinausging, wird bis zu dreimal neu geschickt
  (ab dem zweiten Versuch ohne Original); lehnt ein Proxy die Anfrage als zu groß ab (413), geht es einmal ohne Original (nur Ansicht und
  Kachel); jeder Fehler steht mit Grund unter dem Fortschritt; wer die Seite verlassen will, solange noch etwas hochlädt, wird gefragt.
- **Moderation** im Admin: Fotos ausblenden/löschen/als Highlight, Markierungen und Kommentare ausblenden/löschen, Personen &
  Stichworte umbenennen, zusammenführen, löschen. Ein Admin, der die Seite ansieht, hat dieselben Knöpfe auch im Gästebereich.
- **Block „Gästebereich (Moments)“** (`moments_access`) für eine normale Seite: Code-Feld für Besucher, Begrüßung und die neuesten
  Fotos für angemeldete Gäste.
- **Menü**: Angemeldete Gäste bekommen im Hauptmenü einen eigenen Eintrag (Name in den Einstellungen; er öffnet die Startseite) mit
  Alle Fotos (seit 1.11 wirklich der Strom aller Fotos, `?alle=1` – vorher dieselbe Startseite noch einmal), Hochladen, Meine Fotos – und
  „Abmelden“ als letzten Punkt daneben (ganz rechts). „Abmelden“ meldet nur das Konto eines Haushalts ab, kein anderes Konto der Website. Ein öffentlicher Menüpunkt zum Gästebereich bekommt die
  Sichtbarkeit „nur nicht angemeldet“.
- **Deutsch und Englisch** (1.5): alle Texte stehen in `MomentsStrings.cs` (Schlüssel, Deutsch, Englisch) und kommen über `ctx.T` –
  im Admin in der Sprache der Oberfläche, im Gästebereich in der Sprache der Seite. Einstellungen, Block-Felder und Menüpunkte tragen
  die Schlüssel selbst. Die Skripte (Hochladen, Herz, Nachladen, Zugangskarten) bekommen ihre Wörter vom Server (`data-`-Attribute).
  Was die Gastgeber selbst schreiben (Überschrift, Begrüßung, Anmeldetext, Menüpunkt) bleibt ihr Inhalt; die Vorgaben dafür sind deutsch.

## Operationen (KI/MCP)

Seit 1.9 beschreibt das Plugin, was es kann, als Plugin-Aktionen (`MomentsOps.cs`) – für den KI-Assistenten der Website, das MCP der
Cloud und den MCP-Server der Website. Aufgerufen werden sie als `moments.<name>`; jede schreibende Aktion antwortet mit einem
Rückgängig (eine interne Aktion, die nur der Host ausführt).

| Aktion | schreibt | personenbezogen |
| --- | --- | --- |
| `album.list`, `album.read` | nein | nein |
| `album.create`, `album.update` (umbenennen, Gäste-Album), `album.delete` (Fotos bleiben, ohne Album) | ja | nein |
| `guest.list`, `guest.read` | nein | ja |
| `guest.create`, `guest.update` (`active: false` = gesperrt) | ja | ja |
| `photo.list`, `photo.read` | nein | ja |
| `photo.update` (freigeben, ausblenden, Highlight, Album, Bildunterschrift) | ja | ja |
| `photo.tag`, `photo.untag` (Person oder Stichwort am Foto, 1.11) | ja | ja |
| `comment.list` (1.11) | nein | ja |
| `comment.update` (`visible` / `hidden`, 1.11) | ja | ja |
| `tag.list` (1.11) | nein | ja |
| `tag.update` (umbenennen, 1.11) | ja | ja |

Intern (nur als Rückgängig): `album.remove`, `album.restore`, `album.recreate`, `guest.remove`, `guest.restore`, `photo.restore`,
`mark.remove`, `mark.restore`, `comment.restore`, `tag.restore`.

- **Fotos und Videos neu anlegen** geht nicht über eine Aktion (das sind Dateien vom Handy); Stichworte zusammenführen und löschen sowie
  Kommentare löschen nur im Admin.
- Das Rückgängig von `album.create` lässt ein Album stehen, in das inzwischen eigene Fotos gekommen sind (1.11: vorher verloren die Fotos des
  Fotografen still ihr Album). Das Rückgängig einer Freigabe nimmt auch ihre Zeit zurück (sonst stand das Foto, erneut freigegeben, nie unter
  „Neueste“). `album.recreate` legt das Album unter einer NEUEN id an und nennt sie.

- **Zugangscode, Benutzername und Passwort verlassen das Plugin nie** – keine Antwort enthält sie (nur `has_login`/`has_password`),
  und keine Aktion setzt sie. Den Zugang geben die Gastgeber weiter (Zugangskarte im Admin: `admin_url`, `cards_url`).
- Nichts wird endgültig gelöscht: ein Haushalt wird gesperrt, ein Foto ausgeblendet; ein gelöschtes Album kommt per Rückgängig mit
  seinen Fotos wieder. Fotos und Haushalte löschen nur die Gastgeber im Admin.
- Haushalte, Fotos, Kommentare und Personen/Stichworte (Vornamen der Gäste) sind personenbezogen: der KI-Assistent bekommt sie nicht (seine Antworten gehen an einen fremden Anbieter), die
  Cloud nur mit dem passenden Recht. Antworten bleiben deutsch. Tests: `MomentsOpsTests`.

## Wie es gebaut ist (und warum)

- **Ein Haushalt = ein Konto der Website** (`SiteMember`), angelegt beim ersten Anmelden mit `InviteAsync` an eine Adresse
  `gast-…@moments.invalid` – `.invalid` ist reserviert und kann nie Post bekommen, `InviteAsync` verschickt keine. **Das Plugin
  verschickt überhaupt keine E-Mails.** Weil es ein echtes Konto ist, funktionieren Mitglieder-Seiten, Menü-Sichtbarkeit und
  `ctx.Member` wie überall.
- **Der QR-Code** wird mit der Kamera-App des Handys gelesen, nicht von der Seite – die Anmeldeseite sagt das unter dem Code-Feld,
  sonst sucht man dort einen Scan-Knopf.
- **Haushalt und Konto gehören über Nummer UND Adresse zusammen** (1.4). Ein Backup trug damals keine Konten (heute trägt es sie mit ihren
  Nummern, eine Wiederherstellung ergänzt nur): in einer anderen Instanz wiederhergestellt, hielten Haushalte noch die Nummer ihres alten Kontos, und das erste dort neu angelegte Konto bekam genau so eine
  Nummer – ein Gast landete im Bereich eines ANDEREN Haushalts. Jetzt zählt ein Konto nur, wenn auch seine Adresse (`gast-…@moments.invalid`)
  zum Haushalt passt; beim Anmelden wird die Nummer bei allen anderen Haushalten gelöst, und beim Start lässt jeder Haushalt eine Nummer
  los, die auf kein oder ein fremdes Konto zeigt (`MomentsPlugin.ReleaseStaleAccountsAsync`).
- **„Neuer Code“ löscht auch das Konto** (ebenso ein von Hand geänderter Code, ein neues Passwort und seit 1.11 das Sperren – Häkchen „aktiv“
  weg im Admin oder `guest.update` mit `active: false`; vorher öffnete das Konto eines gesperrten Haushalts weiter Mitglieder-Seiten der
  Website): der alte Link gilt nicht mehr UND jedes damit angemeldete Gerät ist draußen (ein neues Konto entsteht beim nächsten Anmelden).
  Gelöscht wird ein Konto nur, wenn Nummer UND Adresse zum Haushalt passen (`MomentsStore.DropAccountAsync`) – eine veraltete Nummer
  könnte sonst das Konto eines Shop-Kunden treffen. Wird ein Konto anderswo gelöscht (Admin → Mitglieder), bleibt der Haushalt mit seinem
  Code, seinen Fotos und Kommentaren (die gehören zur Feier, nicht zum technischen Konto) und bekommt beim nächsten Anmelden ein neues.
- **Zwei Handys, eine Karte, ein Augenblick** (1.11): die Adresse des neuen Kontos wird zuerst im Haushalt reserviert (nur solange sie leer
  ist) – beide Handys landen im selben Konto. Vorher machte jedes sein eigenes, das letzte gewann, und das andere Handy stand wieder draußen.
  Hat jemand am gemeinsamen Konto eines Haushalts einen zweiten Faktor eingerichtet (Mitglieder-Seite der Website), nimmt das Plugin ihn beim
  Anmelden mit dem Code wieder weg – der Code ist der Schlüssel dieses Kontos, sonst stünden alle anderen Handys des Haushalts draußen.
- **Code-Raten**: das Formular steht auch in einem Block auf einer normalen Seite und hat dort kein Antiforgery-Token; stattdessen
  zählt `Throttle` Fehlversuche in 10 Minuten – für Codes und Passwörter gemeinsam, zweimal: je GERÄT (Adresse + Browser) 12, je ADRESSE
  ebenfalls 12, solange kurze Codes, reine Ziffern oder Passwörter hineinführen, und 60, wenn nur lange Codes es tun (1.11): Anmeldung
  nur per Code und JEDER offene Haushalt mit einem gespeicherten Code von mindestens 8 Zeichen, nicht nur Ziffern – gezählt werden die
  vorhandenen Codes (auch von Hand vergebene und alte), nicht die Einstellung für neue. Vorher sperrten 12 Tippfehler im WLAN des Saals –
  eine Adresse für alle – die ganze Gesellschaft aus, die richtigen Codes eingeschlossen. IPv6 zählt je /64. Ein unbekannter Benutzername
  kostet dieselbe Rechenzeit wie ein falsches Passwort. Das POST-Limit des Hosts gilt pro Plugin und Adresse über ALLE Routen –
  bei einer Feier lädt die ganze Gesellschaft über die eine Adresse des WLANs hoch, daher 600/min.
- **Login-CSRF** (seit 1.15): ohne Token könnte eine fremde Seite einen Code IHRER Wahl absenden und den Besucher als diesen Haushalt
  anmelden – was er dann hochlädt, landet beim Fremden. Angenommen wird eine Anmeldung deshalb nur von der Website selbst (`SameOrigin`):
  `Sec-Fetch-Site` muss `same-origin` oder `none` sagen (`same-site` reicht nicht – Seiten unter einer Cloud-Domain sind untereinander
  same-site); fehlt der Header, muss ein `Origin` einen eigenen Host nennen (Host, X-Forwarded-Host, X-MatCMS-Host, kanonische Adresse).
  Ohne beide Header (alter Browser, Skript) geht es durch – dann steckt auch keine fremde Seite dahinter.
- **Standortdaten**: aus dem JPEG-Original wird der GPS-Block der EXIF-Daten geleert (Einträge und Werte genullt, Anzahl 0 – ein
  gültiges leeres Verzeichnis, Ausrichtung und Aufnahmezeit bleiben) und ein XMP-Paket (auch „erweitertes XMP“) mit GPS-Angaben überschrieben
  (`MomentsImage.StripLocation`) – seit 1.11 auch in den Bildern, die ein Handy HINTER das eigentliche Bild hängt (MPF: HDR-Gain-Map,
  Vorschau), jedes mit eigenem EXIF. Ein PNG- oder WebP-Original verliert seine Metadaten-Stücke (PNG `eXIf` und EXIF/XMP-Texte, WebP
  `EXIF`/`XMP `, ImageMagicks „Raw profile type …“; `MomentsImage.WithoutMetadata`) – vorher blieben sie samt Position darin. Die schon
  gespeicherten Originale holt ein Job nach (`strip-v2`, alle 10 Minuten hundert Fotos, einmal je Website, Fortschritt in der Meta-Zeile
  `strip.v2`; gleicher Dateiname, gleiche Zeile, geschrieben wird nur, was sich ändert). Höchstens 16 eingebettete Bilder werden angesehen,
  und das Suchen läuft in EINEM Durchgang – eine gebastelte Datei aus lauter Bildanfängen kann keinen Prozessor stundenlang beschäftigen.
  Ein Video verliert jede ISO-6709-Position und seit 1.11 auch den 3GPP-Kasten `loci` und XMP-Angaben (`exif:GPSLatitude="48,51.4N"` aus
  einem Schnittprogramm), im Filmkopf wie in `udta`/`meta`/`uuid` auf oberster Ebene. Ansicht und Kachel aus dem Canvas haben ohnehin keine
  Metadaten.
- **Video fertig** (`vdone`) nimmt sich das Hochladen in dessen Zeile (nur solange sie noch so dasteht, wie sie gelesen wurde) – ein doppelt
  geschicktes „fertig“ legte vorher einen abgeschnittenen zweiten Film an. Die Zeile bleibt bis zum Schluss, damit nach einem Neustart
  mitten im Zusammensetzen der stündliche Job die Stücke noch findet. Fehlt ein Stück, wird kein Film gespeichert.
- **Fotos wiederholt schicken** nur, solange das Foto NICHT ganz beim Server angekommen ist: kam es an und nur die Antwort ging verloren
  (WLAN, Zeitlimit eines Proxys), hätte ein zweites Schicken es doppelt in die Galerie gelegt – dann entscheidet der Gast.
- **Aufnahmezeit**: EXIF `DateTimeOriginal` des Originals, sonst `lastModified` der Datei vom Handy, sonst jetzt. Sie bestimmt die
  chronologische Reihenfolge; im Admin änderbar.
- **Dateien** liegen privat (`ctx.Files`, `p/{guid}[-v|-t].jpg`), ausgeliefert nur nach Prüfung (`private, max-age=604800`,
  `nosniff`). Ein Foto, das (noch) nicht freigegeben ist, gibt für andere 404 – Seite und Bild.
- **Autor 0** = die Gastgeber (Uploads/Kommentare eines Admins ohne Gästekonto, Name aus „Name der Gastgeber“), **-1** = ein
  entfernter Gast, dessen Fotos geblieben sind.

## Tests

`dotnet test tests/MatCMS.Plugins.Tests --filter MomentsTests` – lädt die gebaute DLL in die ganze Anwendung: Anmelden mit Code und
Link, kein Postfach, „Neuer Code“ wirft alte Geräte raus; Upload wartet auf Freigabe und ist bis dahin für andere 404; GPS ist aus dem
Original entfernt, Datum bleibt; Markieren (Person aus der Gästeliste vs. Stichwort), Herz per Skript, Kommentar bleibt Text;
Gäste in einem Rutsch, Zugangskarten nur für Admins (mit Bild, PDF, WhatsApp); Block und Admin-Seiten, „Abmelden“ ganz rechts im Menü;
kurze Codes nur aus Ziffern, eigene Codes; Benutzername und Passwort (nur der Hash gespeichert; im reinen Passwort-Modus gilt der
Karten-Link nicht); „Meine Herzen“ nur für wen, der eines vergeben hat. Seit 1.11 dazu: der Link allein meldet niemanden an (Vorschau
eines Messengers = kein Besuch); ein gesperrter Haushalt ist überall zugleich draußen (Galerie, Bilder, Nachladen, Menü, Konto); ein
Stichwort nur an einem wartenden Foto bleibt unsichtbar, der Hinweis auf eigene wartende Fotos steht da; ein PNG-Original verliert EXIF und
XMP, Bilder antworten mit 304. `MomentsThrottleTests` (eigene App): ein ratendes Handy wird gestoppt, ein anderes im selben WLAN kommt
hinein, der Code bleibt nach einem Tippfehler im Feld. `MomentsOpsTests`: auch Markierungen, Kommentare und Stichworte, mit Rückgängig. `MomentsStringsTests`: jeder Schlüssel im Code hat Deutsch und Englisch.
