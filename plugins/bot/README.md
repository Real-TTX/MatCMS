# KI-Bot (natives Plugin, Key `bot`)

Ein Chat-Assistent für die **Besucher** einer Website (nicht der KI-Assistent der Redakteure). Bis 2026-11 Teil des Images
(eingebautes Plugin), jetzt ein **code-signiertes Paket des MatCMS Store** (`docs/builtin-extraction.md`) — Key, Einstellungen und
Tabellen sind geblieben. Referenziert nur `MatCMS.Plugin.Abstractions`. **Aus, bis der Betreiber ihn einschaltet.**

## Was er kann
- **Antworten aus der Website**: veröffentlichte Seiten über die Suche des Hosts (`IPluginSite.SearchPagesAsync`, Seiten nur für
  Mitglieder nur für die, die sie öffnen dürfen), dazu was andere Plugins auf `site.search` liefern (Blog-Beiträge, Produkte, Foren).
  Quellen erscheinen unter der Antwort (abschaltbar), nur Adressen dieser Website.
- **Kundendaten** (Schalter `memberData`, aus bei Lieferung): ein angemeldetes Mitglied bekommt Auskunft über seine EIGENEN Daten, die
  Plugins über `member.data` liefern (der Shop: die eigenen Bestellungen). Diese Daten gehen an den KI-Anbieter.
- **Widget** (`assets/ai-bot.js` + `ai-bot.css`, ausgeliefert unter `/plugin-assets/bot/`): Chat-Blase auf jeder Seite (abschaltbar,
  links/rechts) und/oder der Block „KI-Bot“ als Feld auf einer Seite. Name, Begrüßung, Avatar, Farbe (Akzentfarbe des Templates oder
  eigene), Platzhalter. Auf dem Handy öffnet der Chat bildschirmfüllend. Der Verlauf lebt im `sessionStorage` des Tabs.
- **Einwilligung vor der ersten Frage** (Schalter `consent`, aus bei Lieferung): Textvorlagen nach Sitz des Anbieters (EU / USA mit
  Data Privacy Framework / Drittland ohne Angemessenheitsbeschluss, Art. 49 Abs. 1 lit. a DSGVO) oder eigener Text mit `{provider}`,
  `{country}`, `{privacy}`. Keine Rechtsberatung.
- **Grenzen**: Fragen und Tokens pro Besucher und Tag, Tokens pro Monat für die ganze Website, Länge von Frage und Antwort, eigener
  Text bei erreichter Grenze.
- **Verlauf** (`keepDays`, 0 bei Lieferung = nichts gespeichert): Gespräche unter KI-Bot → Verläufe, nach der Frist gelöscht.
- **Admin**: Übersicht (Verbrauch, Status der Schalter), Verläufe (Liste, einzeln lesen, löschen), Einstellungen in Gruppen.
- **Operationen** für KI-Assistent, Cloud und MCP (`BotOps`): `usage.read`, `chat.list`, `chat.read` (die beiden letzten sind
  `PersonalData`). Nichts schreibt Einstellungen oder löscht Gespräche — das bleibt dem Admin.

## Grenzen im Code, nicht im Prompt
- `BotAsk` stellt zusammen, was das Modell sieht. Die Mitgliedsnummer kommt nur aus `ctx.Member` (der Anmeldung beim Host), nie aus
  der Anfrage oder vom Modell — „zeig mir die Bestellungen von Kunde 17“ hat nichts, womit es arbeiten könnte.
- Die Einwilligung prüft auch der Server: ohne die Version des gezeigten Texts (`consent`) geht keine Frage an das Modell, ein
  geänderter Text fragt neu.
- Grenzen werden geprüft, bevor das Modell gefragt wird (Tabelle `usage`). Ein Besucher ist ein Hash aus Adresse, Browser und TAG,
  nach zwei Tagen gelöscht — nie eine IP-Adresse.
- Der Verlauf aus dem Browser sind höchstens die Worte des Besuchers: nur die Rollen `user`/`assistant`, gekürzt, die letzten sechs.
- Das Widget zeichnet alles als DOM-Text; aus einer Antwort werden nur `**fett**`, Listen und Links auf `/lokal` oder `https://` zu Markup.
- Datenschutz: `host.member.erase` löscht die Zeilen des Mitglieds und die Gast-Zeilen derselben Gespräche, nie Zeilen anderer
  Mitglieder; `host.member.export` liefert NUR die Zeilen mit der Nummer des Mitglieds. Eine Website, die den Bot einschaltet, braucht
  einen Absatz in der Datenschutzerklärung.

## Feinschliff 2.2
- Wechselt im selben Tab die angemeldete Person (Abmelden, ein anderes Konto), beginnt das Widget ein neues Gespräch — auf einem
  geteilten Rechner sah sonst der Nächste die Fragen (und Bestellungen) des Vorigen, und sie gingen als Verlauf wieder an das Modell.
  `/ai-bot/config` nennt dafür `who` (`g` oder `m{Nummer}`, nur an das Mitglied selbst). Ein Gast, der sich anmeldet, behält sein Gespräch.
- Ein fehlgeschlagener KI-Aufruf wird nur mit den Tokens gezählt, die der Anbieter meldet — geschätzte Tokens eines Ausfalls fraßen
  sonst das Monatsbudget.
- Die Frage wird gezählt, BEVOR das Modell gefragt wird, und danach noch einmal gelesen: gleichzeitige Fragen überholen die Grenze
  „Fragen pro Besucher und Tag“ nicht mehr (die Tokens kommen nach der Antwort dazu).
- Widget: ohne KI-Verbindung sagt ein platziertes Feld „nicht verfügbar“ statt „bitte erneut versuchen“; der unveränderte Standardname
  heißt für englische Besucher „Assistant“; auf dem Handy 16-px-Eingabe (kein iOS-Zoom), `dvh`-Höhe (Tastatur), Abstand zum
  Home-Balken, größere Knöpfe im Kopf; das platzierte Feld ist eine Region, kein Dialog.
- Texte: „Mitglied“/„Konto“ statt „Kunde“ (der Bot liest die Daten jedes Plugins, nicht nur des Shops), die Grenzen-Meldung sagt nicht
  mehr „für heute“ (sie gilt auch für das Monatsbudget), Englisch geglättet („Custom colour“, „Keep conversations“ …).

## Texte
Deutsch und Englisch in einer Tabelle (`BotStrings.All`, Schlüssel, Deutsch, Englisch); das Widget liest seine Wörter nach der Sprache
der Seite (andere Sprachen bekommen Englisch).

## Bauen
`./pack-native.ps1 -Path ./bot` → `dist/bot-<version>.zip`, dann `tools/StoreSign sign-code` (Matthias' Schlüssel). Unsigniert wird der
Key `bot` von jeder Website abgelehnt (`BuiltInPlugins.FormerKeys`).

Tests: `BotTests` (ganze App, `FakeAi`, Shop an), `BotOpsTests`.
