namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Every text of the guide as (key, German, English) — the repo's rule: back office, settings, the guests' pages and the store texts in both languages.
/// <c>GuestGuideStringsTests</c> checks that each key the code uses is here. The labels a GUEST reads (<see cref="Public"/>) come in further languages
/// too: a guest on <c>/hr/guide</c> reads the owner's Croatian texts and should not read "WLAN kopieren" next to them. A language without its own table
/// falls back to the site's default, then English (the host's rule).
/// </summary>
public static partial class GuideStrings
{
    public static void Register(IPluginBuilder b)
    {
        b.Strings("de", All.ToDictionary(r => r.Key, r => r.De));
        b.Strings("en", All.ToDictionary(r => r.Key, r => r.En));
        foreach (var (culture, table) in PublicTables) b.Strings(culture, table);
    }

    public static bool Has(string key) => Lookup.ContainsKey(key);

    // a property, not a field: a field initialiser here would run before All below is set
    private static Dictionary<string, (string De, string En)>? _lookup;
    private static Dictionary<string, (string De, string En)> Lookup => _lookup ??= All.ToDictionary(r => r.Key, r => (r.De, r.En));

    /// <summary>A text in a given language (the printed cards are in the language the host chooses, not the admin's): its own table, else English.</summary>
    public static string Text(string locale, string key)
    {
        var l = (locale ?? "").Split('-')[0].ToLowerInvariant();
        if (l == "de" && Lookup.TryGetValue(key, out var de)) return de.De;
        if (PublicTables.TryGetValue(l, out var t) && t.TryGetValue(key, out var v)) return v;
        return Lookup.TryGetValue(key, out var en) ? en.En : key;
    }

    /// <summary>Every row: the guide's own and the guest links' (<see cref="GuestRows"/>, <see cref="GuestPublicRows"/>). A property — the parts live in two files.</summary>
    public static (string Key, string De, string En)[] All => _all ??= BaseRows.Concat(GuestRows).Concat(GuestPublicRows).Concat(ConfigRows)
        .Concat(UxGuestsRows).Concat(UxUnitsRows).Concat(UxSectionsRows).Concat(UxSettingsRows).ToArray();
    private static (string Key, string De, string En)[]? _all;

    private static readonly (string Key, string De, string En)[] BaseRows =
    [
        ("guestguide.nav", "Gästemappe", "Guest Guide"),
        ("guestguide.tile", "Unterkünfte in der Gästemappe", "Units in the guest guide"),
        ("guestguide.tileSections", "{0} Abschnitte sichtbar", "{0} sections switched on"),
        ("guestguide.links.group", "Gästemappe", "Guest Guide"),
        ("guestguide.links.unit", "Gästemappe: {0}", "Guest guide: {0}"),

        // settings
        ("guestguide.set.group", "Gästemappe", "Guest Guide"),
        ("guestguide.set.guestUrl", "Webadresse der QR-Karten", "Web address of the QR cards"),
        ("guestguide.set.guestUrlHelp", "Leer = die Adresse der Website + /guide. Hat die Gästemappe eine eigene Domain (Einstellungen → Domains, z. B. „guide.villa.eu | /guide“), hier diese eintragen: https://guide.villa.eu – die Karten werden kürzer und der QR-Code leichter lesbar. Nach einer Änderung die Karten neu drucken.",
            "Empty = the site's address + /guide. If the guide has a domain of its own (Settings → Domains, e.g. \"guide.villa.eu | /guide\"), enter it here: https://guide.villa.eu – the cards get shorter and the QR code easier to read. Reprint the cards after a change."),
        ("guestguide.set.cardColor", "Farbe der QR-Karten", "Colour of the QR cards"),
        ("guestguide.set.chrome", "Darstellung", "Display"),
        ("guestguide.set.chromeSite", "Mit Kopf und Fuß der Website", "With the website's header and footer"),
        ("guestguide.set.chromeApp", "Ohne – wie eine App", "Without – like an app"),
        ("guestguide.set.chromeHelp", "„Ohne“: nur die Gästemappe, mit Logo, Name und eigener Sprachwahl oben.", "\"Without\": the guide alone, with logo, name and its own language choice at the top."),
        ("guestguide.set.unitList","Unterkünfte für Gäste", "Units for guests"),
        ("guestguide.set.unitListAll", "Alle Unterkünfte", "All units"),
        ("guestguide.set.unitListOwn", "Nur die eigene", "Only their own"),
        ("guestguide.set.unitListHelp", "„Nur die eigene“: Gäste sehen nur die Unterkunft, deren QR-Karte sie gescannt haben.", "\"Only their own\": guests see only the unit whose QR card they scanned."),
        ("guestguide.set.cardColorHelp","Band und Akzente der gedruckten Karten. Auf dem Handy folgt die Gästemappe der Farbe der Website.", "Band and accents of the printed cards. On the phone the guide follows the site's colour."),

        // template parts
        ("guestguide.part.home", "Gästemappe – Startseite", "Guest guide – home"),
        ("guestguide.part.homeHelp", "Startseite der Gästemappe: Kopf, Schnellleiste (WLAN, Check-out, Gastgeber), Wahl der Unterkunft, Kacheln.", "The guide's home: header, quick bar (Wi-Fi, check-out, host), choice of unit, tiles."),
        ("guestguide.part.section", "Gästemappe – Abschnitt", "Guest guide – section"),
        ("guestguide.part.sectionHelp", "Eine geöffnete Kachel: Zurück, Titel, Einleitung, Inhalt.", "One opened tile: back, title, intro, content."),
        ("guestguide.ph.lang", "Sprachwahl", "Language switch"),
        ("guestguide.ph.hero", "Kopf mit Bild, Name und Begrüßung", "Header with picture, name and greeting"),
        ("guestguide.ph.quickbar", "Schnellleiste: WLAN, Check-in/-out, Gastgeber", "Quick bar: Wi-Fi, check-in/-out, host"),
        ("guestguide.ph.units", "Wahl der Unterkunft (Haus mit mehreren)", "Choice of unit (a house with several)"),
        ("guestguide.ph.tiles", "Kacheln der Abschnitte", "Tiles of the sections"),
        ("guestguide.ph.unitName", "Name der Unterkunft", "Name of the unit"),
        ("guestguide.ph.siteName", "Name der Website", "Name of the site"),
        ("guestguide.ph.backUrl", "Adresse zurück zur Übersicht", "Address back to the overview"),
        ("guestguide.ph.backLabel", "Beschriftung „Übersicht“", "Label \"Overview\""),
        ("guestguide.ph.icon", "Symbol (Tabler-Name)", "Icon (Tabler name)"),
        ("guestguide.ph.title", "Titel", "Title"),
        ("guestguide.ph.intro", "Einleitung", "Intro"),
        ("guestguide.ph.content", "Inhalt des Abschnitts", "Content of the section"),

        // kinds of section (admin)
        ("guestguide.kind.arrival.name", "Ankommen", "Arrival"),
        ("guestguide.kind.apartment.name", "Apartment (Daten der Unterkunft)", "Apartment (the unit's data)"),
        ("guestguide.kind.rules.name", "Hausregeln", "House rules"),
        ("guestguide.kind.help.name", "Hilfe & Notfall", "Help & emergency"),
        ("guestguide.kind.places.name", "Orte & Tipps", "Places & tips"),
        ("guestguide.kind.closing.name", "Abschluss (Bewerten, wieder buchen)", "Goodbye (review, book again)"),
        ("guestguide.kind.text.name", "Freier Text", "Free text"),
        ("guestguide.kind.arrival.help", "Adresse mit Routen-Knopf, der Zugang der Unterkunft (nur mit dem QR-Link sichtbar) und Hinweise wie Parken, Schlüssel und Anreise als Einträge.",
            "Address with a directions button, the unit's access (visible only with the QR link) and notes such as parking, keys and getting here as entries."),
        ("guestguide.kind.apartment.help", "Zeigt die Daten der jeweiligen Unterkunft: WLAN mit Kopier-Knopf, Check-in/-out, Hinweise zur Abreise und zu den Geräten. Gepflegt wird das unter „Unterkünfte“.",
            "Shows the data of the guest's unit: Wi-Fi with a copy button, check-in/-out, notes on leaving and on the appliances. Edited under \"Units\"."),
        ("guestguide.kind.rules.help", "Hausregeln als Raster aus Symbol und kurzem Text.", "House rules as a grid of icon and short text."),
        ("guestguide.kind.help.help", "Große Knöpfe zum Gastgeber (Anruf, WhatsApp) und zum Notruf, darunter Kontakte wie Arzt, Apotheke, Taxi.",
            "Big buttons to the host (call, WhatsApp) and to the emergency number, below them contacts such as doctor, pharmacy, taxi."),
        ("guestguide.kind.places.help", "Orte mit Bild, Kategorie, Öffnungszeiten, Telefon, Karten-Link und Rabatt-Hinweis – für Strände, Restaurants, Einkaufen, Ausflüge. Bei mehreren Kategorien erscheinen Filter-Knöpfe.",
            "Places with picture, category, opening hours, phone, map link and discount note – for beaches, restaurants, shops, trips. With several categories, filter buttons appear."),
        ("guestguide.kind.closing.help", "Zum Schluss: Knöpfe zu Bewertungsportalen (Einträge), „Direkt wieder buchen“ und ein Stammgast-Code.",
            "At the end: buttons to review sites (entries), \"Book again directly\" and a returning-guest code."),
        ("guestguide.kind.text.help", "Ein freier Text mit Absätzen, Listen und Links.", "A free text with paragraphs, lists and links."),
        ("guestguide.kind.arrival.entries", "Hinweise (Parken, Schlüssel, Anreise …)", "Notes (parking, keys, getting here …)"),
        ("guestguide.kind.rules.entries", "Regeln", "Rules"),
        ("guestguide.kind.help.entries", "Kontakte", "Contacts"),
        ("guestguide.kind.places.entries", "Orte", "Places"),
        ("guestguide.kind.closing.entries", "Bewertungs-Knöpfe", "Review buttons"),
        ("guestguide.kind.arrival.add", "Hinweis hinzufügen", "Add a note"),
        ("guestguide.kind.rules.add", "Regel hinzufügen", "Add a rule"),
        ("guestguide.kind.help.add", "Kontakt hinzufügen", "Add a contact"),
        ("guestguide.kind.places.add", "Ort hinzufügen", "Add a place"),
        ("guestguide.kind.closing.add", "Bewertungs-Knopf hinzufügen", "Add a review button"),
        ("guestguide.kind.arrival.entryName", "Überschrift (z. B. Parken)", "Heading (e.g. Parking)"),
        ("guestguide.kind.rules.entryName", "Regel", "Rule"),
        ("guestguide.kind.help.entryName", "Name", "Name"),
        ("guestguide.kind.places.entryName", "Name", "Name"),
        ("guestguide.kind.closing.entryName", "Beschriftung (z. B. „Auf Google bewerten“)", "Label (e.g. \"Review us on Google\")"),
        ("guestguide.kind.help.categoryHelp", "z. B. Arzt, Apotheke, Taxi, Tierarzt.", "e.g. doctor, pharmacy, taxi, vet."),
        ("guestguide.kind.places.categoryHelp", "z. B. Restaurant, Bar, Bäckerei, Sandstrand – Gäste filtern danach.", "e.g. restaurant, bar, bakery, sandy beach – guests filter by it."),

        // the admin
        ("guestguide.admin.units", "Unterkünfte", "Units"),
        ("guestguide.admin.access", "WLAN & Zugang", "Wi-Fi & access"),
        ("guestguide.admin.accessHelp", "WLAN und Zugang aller Unterkünfte auf einer Seite – gut zum Eintragen am Handy, direkt in der Unterkunft. Jede Karte speichert für sich. Den Zugang in weiteren Sprachen gibt es auf der Seite der Unterkunft („Alle Angaben“).",
            "Wi-Fi and access of every unit on one page – easy to fill in on the phone, right in the unit. Each card saves on its own. The access text in further languages is on the unit's own page (\"All details\")."),
        ("guestguide.admin.savedUnit", "„{0}“ gespeichert.", "\"{0}\" saved."),
        ("guestguide.admin.openUnit", "Alle Angaben", "All details"),
        ("guestguide.admin.sectionSettings", "Einstellungen des Abschnitts", "Section settings"),
        ("guestguide.admin.sections", "Abschnitte", "Sections"),
        ("guestguide.admin.translations", "Übersetzungen", "Translations"),
        ("guestguide.admin.print", "QR-Karten", "QR cards"),
        ("guestguide.admin.settings", "Einstellungen", "Settings"),
        ("guestguide.admin.open", "Gästemappe ansehen", "View the guide"),
        ("guestguide.admin.view", "Ansehen", "View"),
        ("guestguide.admin.viewSection", "Abschnitt ansehen", "View the section"),
        ("guestguide.admin.edit", "Bearbeiten", "Edit"),
        ("guestguide.admin.save", "Speichern", "Save"),
        ("guestguide.admin.saveAndNew", "Speichern und nächster", "Save and add another"),
        ("guestguide.admin.saved", "Gespeichert.", "Saved."),
        ("guestguide.admin.delete", "Löschen", "Delete"),
        ("guestguide.admin.deleted", "„{0}“ gelöscht.", "\"{0}\" deleted."),
        ("guestguide.admin.up", "Nach oben", "Move up"),
        ("guestguide.admin.down", "Nach unten", "Move down"),
        ("guestguide.admin.on", "an", "on"),
        ("guestguide.admin.off", "aus", "off"),
        ("guestguide.admin.switchOn", "Einschalten", "Switch on"),
        ("guestguide.admin.switchOff", "Ausschalten", "Switch off"),
        ("guestguide.admin.state", "Status", "State"),
        ("guestguide.admin.search", "Suchen …", "Search …"),
        ("guestguide.admin.address", "Webadresse", "Web address"),
        ("guestguide.admin.defaultLang", "Standard", "default"),
        ("guestguide.admin.translateHelp", "Übersetzung – {0}: leere Felder zeigen Gästen den Text der Standardsprache (grau als Platzhalter). Adressen, Telefonnummern, Links und WLAN gelten für alle Sprachen und werden in der Standardsprache gepflegt.",
            "Translation into {0}: empty fields show guests the default language's text (grey as the placeholder). Addresses, phone numbers, links and Wi-Fi are the same in every language and are edited in the default language."),
        ("guestguide.admin.titleFollows", "(Standardtitel in der Sprache des Gastes)", "(default title in the guest's language)"),
        ("guestguide.admin.untranslated", "nicht übersetzt", "not translated"),
        ("guestguide.admin.noUnits", "Noch keine Unterkunft.", "No unit yet."),
        ("guestguide.admin.newUnit", "Neue Unterkunft", "New unit"),
        ("guestguide.admin.newUnitHelp", "Eine Unterkunft ist das, wofür es eine QR-Karte gibt: ein Apartment, eine Villa, ein Zimmer – oder eine Finca, wenn es nur eine gibt. Sie bekommt beim Anlegen ihren QR-Schlüssel.",
            "A unit is what a QR card is printed for: an apartment, a villa, a room – or the finca, if there is only one. It gets its QR key when it is created."),
        ("guestguide.admin.unitsHelp", "Jede Unterkunft hat ihre Seite /guide/{Adresse} und ihre QR-Karte. Mit nur einer Unterkunft zeigt /guide gleich deren Seite.",
            "Every unit has its page /guide/{address} and its QR card. With only one unit, /guide shows its page directly."),
        ("guestguide.admin.stay", "Aufenthalt", "Stay"),
        ("guestguide.admin.secrets", "WLAN und Zugang", "Wi-Fi and access"),
        ("guestguide.admin.qr", "QR-Karte", "QR card"),
        ("guestguide.admin.qrLink", "Link der Karte", "The card's link"),
        ("guestguide.admin.qrHelp", "Der Link enthält den QR-Schlüssel für WLAN-Passwort und Zugang – nur für die Karte in der Unterkunft.", "The link carries the QR key for the Wi-Fi password and access – only for the card in the unit."),
        ("guestguide.admin.cardA6", "Karte A6 (PDF)", "A6 card (PDF)"),
        ("guestguide.admin.cardTent", "Aufsteller (PDF)", "Tent card (PDF)"),
        ("guestguide.admin.newKey", "Neuen QR-Schlüssel erzeugen", "Create a new QR key"),
        ("guestguide.admin.newKeyConfirm", "Alle gedruckten Karten und gespeicherten Zugänge dieser Unterkunft gelten dann nicht mehr. Danach die Karten neu drucken. Weiter?",
            "Every printed card and every saved access of this unit stops working. Reprint the cards afterwards. Go on?"),
        ("guestguide.admin.keyRenewed", "Neuer QR-Schlüssel – bitte die Karten neu drucken.", "New QR key – please reprint the cards."),
        ("guestguide.admin.deleteUnitConfirm", "Unterkunft „{0}“ mit ihren Übersetzungen löschen? Abschnitte und Einträge nur für sie werden ausgeschaltet.",
            "Delete the unit \"{0}\" with its translations? Sections and entries only for it are switched off."),
        ("guestguide.admin.fromSource", "{0}. Erneutes Übernehmen aktualisiert den Namen, die Zeiten nur bei „Eigene Zeiten“.", "{0}. Taking over again updates the name, the times only with \"Own times\"."),
        ("guestguide.admin.importTitle", "Aus Buchungen übernehmen", "Take over from bookings"),
        ("guestguide.admin.importHelp", "Kopie aus einem anderen Plugin (z. B. Buchungen): Name, Adresse, Zeiten, Bild; WLAN und Zugang nur, wo hier leer. Erneutes Übernehmen: Name, Zeiten nur bei „Eigene Zeiten“.", "A copy from another plugin (e.g. Bookings): name, address, times, picture; Wi-Fi and access only where empty here. Taking over again: name, times only with \"Own times\"."),
        ("guestguide.admin.importKnown", "schon übernommen", "taken over before"),
        ("guestguide.admin.importButton", "Übernehmen", "Take over"),
        ("guestguide.admin.importNone", "Keine Unterkunft ausgewählt.", "No unit chosen."),
        ("guestguide.admin.imported", "{0} angelegt, {1} aktualisiert.", "{0} created, {1} updated."),
        ("guestguide.admin.noSections", "Keine Abschnitte.", "No sections."),
        ("guestguide.admin.newSection", "Neuer Abschnitt", "New section"),
        ("guestguide.admin.newSectionOf", "Neuer Abschnitt: {0}", "New section: {0}"),
        ("guestguide.admin.sectionsHelp", "Die Abschnitte sind die Kacheln der Startseite, in dieser Reihenfolge. Ein Abschnitt ohne Inhalt erscheint bei Gästen nicht – die mitgelieferten warten auf Ihre Texte.",
            "The sections are the tiles of the home page, in this order. A section without content does not appear for guests – the ones that came with the plugin wait for your texts."),
        ("guestguide.admin.kindsHelp", "Die Art bestimmt Aussehen und Felder. Jede Art geht auch mehrmals (z. B. „Orte & Tipps“ für Strände und noch einmal für Ausflüge).",
            "The kind decides look and fields. Every kind can be used more than once (e.g. \"Places & tips\" for beaches and again for trips)."),
        ("guestguide.admin.deleteSectionConfirm", "Abschnitt „{0}“ mit allen Einträgen und Übersetzungen löschen? (Ausschalten geht in der Liste.)",
            "Delete the section \"{0}\" with all its entries and translations? (Switching off is in the list.)"),
        ("guestguide.admin.entries", "Einträge", "Entries"),
        ("guestguide.admin.noEntries", "Noch keine Einträge.", "No entries yet."),
        ("guestguide.admin.entryDeleted", "Eintrag gelöscht.", "Entry deleted."),
        ("guestguide.admin.deleteEntryConfirm", "Eintrag „{0}“ löschen?", "Delete the entry \"{0}\"?"),
        ("guestguide.admin.backToSection", "Zum Abschnitt", "To the section"),
        ("guestguide.admin.forUnits", "Für welche Unterkünfte", "For which units"),
        ("guestguide.admin.forUnitsHelp", "Nur bei „Nur für ausgewählte“.", "Only with \"Only the ones chosen\"."),
        ("guestguide.admin.forUnitsEntryHelp", "Nur bei „Nur für ausgewählte“.", "Only with \"Only the ones chosen\"."),
        ("guestguide.admin.allUnits", "Alle Unterkünfte", "All units"),
        ("guestguide.admin.iconDefault", "Standard der Art", "Default of the kind"),
        ("guestguide.admin.iconNone", "Kein Symbol", "No icon"),
        ("guestguide.admin.formatTitle", "Texte gestalten", "Formatting texts"),
        ("guestguide.admin.formatHelp", "Leerzeile = neuer Absatz · Zeile mit „- “ = Liste · **fett** · [Text](https://…) = Link (auch tel:+385… und mailto:). Mehr nicht – so sieht es auf jedem Handy gut aus.",
            "Empty line = new paragraph · line starting with \"- \" = list · **bold** · [text](https://…) = link (also tel:+385… and mailto:). Nothing else – so it looks good on every phone."),
        ("guestguide.admin.oneLanguage", "Die Gästemappe hat nur eine Sprache – es gibt nichts zu übersetzen. Weitere Sprachen der Website schalten Sie unter „Sprachen“ zu.", "The guide has one language – there is nothing to translate. Further languages of the site are switched on under \"Languages\"."),
        ("guestguide.admin.missingIn", "Fehlt in", "Missing in"),
        ("guestguide.admin.allTranslated", "Alles übersetzt.", "Everything is translated."),
        ("guestguide.admin.translationsHelp", "Texte auf {0}, die in einer anderen Sprache noch fehlen. Gäste sehen dort die Standardsprache.", "Texts in {0} still missing in another language. Guests see the default language there."),
        ("guestguide.admin.kind.unit", "Unterkunft", "Unit"),
        ("guestguide.admin.kind.section", "Abschnitt", "Section"),
        ("guestguide.admin.kind.entry", "Eintrag", "Entry"),
        ("guestguide.admin.printAll", "Karten aller {0} Unterkünfte", "Cards of all {0} units"),
        ("guestguide.admin.printHelp", "Ein PDF, eine Seite je Unterkunft. Den Aufsteller in der Mitte falten.", "One PDF, one page per unit. Fold the tent card in the middle."),
        ("guestguide.admin.format", "Format", "Format"),
        ("guestguide.admin.cardLang", "Sprache der Karte", "Language of the card"),
        ("guestguide.admin.cardEnglish", "Zusätzlich auf Englisch", "English as well"),
        ("guestguide.admin.makePdf", "PDF erzeugen", "Create PDF"),
        ("guestguide.admin.guestUrl", "Webadresse auf den Karten", "Web address on the cards"),
        ("guestguide.admin.qrLinkBase", "Beginnt mit", "Starts with"),
        ("guestguide.admin.guestUrlHelp", "Ändern unter Einstellungen → QR-Karten (eigene Domain der Gästemappe).", "Change it under Settings → QR cards (the guide's own domain)."),

        // fields
        ("guestguide.field.name", "Name", "Name"),
        ("guestguide.field.namePlaceholder", "z. B. Apartment Lavanda", "e.g. Apartment Lavanda"),
        ("guestguide.field.slug", "Webadresse (Kürzel)", "Web address (short name)"),
        ("guestguide.field.slugHelp", "Kleinbuchstaben, Ziffern, Bindestriche; leer = aus dem Namen. Achtung: eine Änderung macht gedruckte Karten ungültig.",
            "Lower-case letters, digits, dashes; empty = from the name. Careful: a change makes printed cards invalid."),
        ("guestguide.field.summary", "Kurzinfo", "Short info"),
        ("guestguide.field.image", "Bild", "Picture"),
        ("guestguide.field.checkIn", "Check-in ab", "Check-in from"),
        ("guestguide.field.checkOut", "Check-out bis", "Check-out by"),
        ("guestguide.field.checkoutNotes", "Vor der Abreise", "Before leaving"),
        ("guestguide.field.appliances", "Hinweise zu den Geräten", "Notes on the appliances"),
        ("guestguide.field.appliancesHelp", "Klimaanlage, Herd, Waschmaschine, Pool … Am besten als Liste mit „- “.", "Air conditioning, stove, washing machine, pool … Best as a list with \"- \"."),
        ("guestguide.field.wifiName", "WLAN-Name", "Wi-Fi name"),
        ("guestguide.field.wifiPass", "WLAN-Passwort", "Wi-Fi password"),
        ("guestguide.field.wifiQr", "WLAN-QR-Code auf der Karte (das Handy verbindet sich direkt)", "Wi-Fi QR code on the card (the phone joins directly)"),
        ("guestguide.field.access", "Zugang", "Access"),
        ("guestguide.field.accessHelp", "Schlüsselbox-Code, Türcode, wo der Schlüssel liegt. Sehen nur Gäste mit dem QR-Link.", "Key box code, door code, where the key is. Only guests with the QR link see it."),
        ("guestguide.field.secretMode", "WLAN-Passwort und Zugang zeigen", "Show Wi-Fi password and access"),
        ("guestguide.field.secretKey", "Nur mit dem QR-Link der Karte (empfohlen)", "Only with the card's QR link (recommended)"),
        ("guestguide.field.secretOpen", "Jedem mit der Adresse", "To everybody with the address"),
        ("guestguide.field.secretHelp", "Die Adresse /guide/… ist leicht zu raten und wird geteilt; der QR-Link trägt einen Schlüssel, den nur die Karte in der Unterkunft hat.",
            "The address /guide/… is easy to guess and gets shared; the QR link carries a key only the card in the unit has."),
        ("guestguide.field.active", "Unterkunft ist sichtbar", "Unit is visible"),
        ("guestguide.field.activeSection", "Abschnitt ist eingeschaltet", "Section is switched on"),
        ("guestguide.field.activeEntry", "Eintrag ist sichtbar", "Entry is visible"),
        ("guestguide.field.title", "Titel", "Title"),
        ("guestguide.field.titleHelp", "Leer = der Standardtitel, in der Sprache des Gastes.", "Empty = the default title, in the guest's language."),
        ("guestguide.field.kind", "Art", "Kind"),
        ("guestguide.field.icon", "Symbol", "Icon"),
        ("guestguide.field.iconHelp", "Wird gezeigt, solange der Eintrag kein Bild hat.", "Shown while the entry has no picture."),
        ("guestguide.field.intro", "Einleitung", "Intro"),
        ("guestguide.field.introHelp", "Ein, zwei Sätze oben im Abschnitt.", "One or two sentences at the top of the section."),
        ("guestguide.field.body", "Text unten", "Text below"),
        ("guestguide.field.text", "Text", "Text"),
        ("guestguide.field.textHelp", "Absätze, Listen mit „- “, **fett**, [Link](https://…).", "Paragraphs, lists with \"- \", **bold**, [link](https://…)."),
        ("guestguide.field.address", "Adresse", "Address"),
        ("guestguide.field.entryAddressHelp", "Optional: zeigt einen Routen-Knopf (z. B. zum Parkplatz).", "Optional: shows a directions button (e.g. to the car park)."),
        ("guestguide.field.mapUrl", "Karten-Link", "Map link"),
        ("guestguide.field.mapUrlHelp", "Nur bei „Eigener Link“: ein https-Link, z. B. aus „Teilen“ in Google Maps.", "Only with \"Own link\": an https link, e.g. from \"Share\" in Google Maps."),
        ("guestguide.field.hostName", "Name", "Name"),
        ("guestguide.field.hostNameHelp", "Wer für die Gäste da ist, z. B. „Andrea“ – erscheint in der Schnellleiste und auf den Knöpfen („Andrea anrufen“).", "Who is there for the guests, e.g. \"Andrea\" – shown in the quick bar and on the buttons (\"Call Andrea\")."),
        ("guestguide.field.hostPhone", "Telefon des Gastgebers", "Host's phone"),
        ("guestguide.field.hostWhatsapp", "WhatsApp des Gastgebers", "Host's WhatsApp"),
        ("guestguide.field.whatsappHelp", "Nur bei „Eigene WhatsApp-Nummer“. Mit Ländervorwahl (+385 …).", "Only with \"Own WhatsApp number\". With the country code (+385 …)."),
        ("guestguide.field.emergency", "Notrufnummer", "Emergency number"),
        ("guestguide.field.phone", "Telefon", "Phone"),
        ("guestguide.field.phoneHelp", "Mit Ländervorwahl (+385 …), damit es aus jedem Netz klappt.", "With the country code (+385 …), so it works from any network."),
        ("guestguide.field.whatsapp", "WhatsApp", "WhatsApp"),
        ("guestguide.field.webUrl", "Website", "Website"),
        ("guestguide.field.category", "Kategorie", "Category"),
        ("guestguide.field.distance", "Entfernung", "Distance"),
        ("guestguide.field.distancePlaceholder", "350 m · 5 min zu Fuß", "350 m · 5 min on foot"),
        ("guestguide.field.hours", "Öffnungszeiten", "Opening hours"),
        ("guestguide.field.hoursPlaceholder", "täglich 8–22 Uhr", "daily 8 am – 10 pm"),
        ("guestguide.field.discount", "Rabatt-Hinweis", "Discount note"),
        ("guestguide.field.discountHelp", "z. B. „10 % mit dieser Gästemappe“ – erscheint als Abzeichen.", "e.g. \"10 % with this guest guide\" – shown as a badge."),
        ("guestguide.field.reviewUrl", "Link zur Bewertung", "Link to the review"),
        ("guestguide.field.reviewUrlHelp", "https-Link zur Bewertungsseite (Google, Booking.com, Airbnb …).", "https link to the review page (Google, Booking.com, Airbnb …)."),
        ("guestguide.field.bookUrl", "Link „Direkt wieder buchen“", "\"Book again directly\" link"),
        ("guestguide.field.bookUrlHelp", "z. B. /buchen oder die Anfrage-Seite der Website.", "e.g. /book or the site's request page."),
        ("guestguide.field.code", "Stammgast-Code", "Returning-guest code"),
        ("guestguide.field.codeHelp", "Optional: ein Code für die nächste Direktbuchung, den Gäste kopieren können.", "Optional: a code for the next direct booking that guests can copy."),

        // errors
        ("guestguide.err.nameMissing", "Bitte einen Namen eingeben.", "Please enter a name."),
        ("guestguide.err.noUnit", "Diese Unterkunft gibt es nicht (mehr).", "This unit does not exist (any more)."),
        ("guestguide.err.noSection", "Diesen Abschnitt gibt es nicht (mehr).", "This section does not exist (any more)."),
        ("guestguide.err.noEntry", "Diesen Eintrag gibt es nicht (mehr).", "This entry does not exist (any more)."),
        ("guestguide.err.kind", "Unbekannte Art von Abschnitt.", "Unknown kind of section."),
        ("guestguide.err.noEntries", "Dieser Abschnitt hat keine Einträge.", "This section has no entries."),

        // icons
        ("guestguide.icon.noSmoking", "Nichtraucher", "No smoking"), ("guestguide.icon.noPets", "Keine Haustiere", "No pets"), ("guestguide.icon.pets", "Haustiere", "Pets"),
        ("guestguide.icon.quiet", "Ruhezeiten", "Quiet hours"), ("guestguide.icon.noParty", "Keine Partys", "No parties"), ("guestguide.icon.visitors", "Besuch", "Visitors"),
        ("guestguide.icon.pool", "Pool", "Pool"), ("guestguide.icon.waste", "Müll trennen", "Recycling"), ("guestguide.icon.energy", "Strom sparen", "Save energy"),
        ("guestguide.icon.aircon", "Klimaanlage", "Air conditioning"), ("guestguide.icon.shoes", "Schuhe", "Shoes"), ("guestguide.icon.towels", "Handtücher", "Towels"),
        ("guestguide.icon.grill", "Grill", "Barbecue"), ("guestguide.icon.noFire", "Kein offenes Feuer", "No open fire"), ("guestguide.icon.key", "Schlüssel", "Key"),
        ("guestguide.icon.time", "Uhrzeit", "Time"), ("guestguide.icon.children", "Kinder", "Children"), ("guestguide.icon.parking", "Parken", "Parking"),
        ("guestguide.icon.info", "Info", "Info"), ("guestguide.icon.car", "Auto", "Car"), ("guestguide.icon.plane", "Flugzeug", "Plane"), ("guestguide.icon.bus", "Bus", "Bus"),
        ("guestguide.icon.ferry", "Fähre / Boot", "Ferry / boat"), ("guestguide.icon.door", "Tür", "Door"), ("guestguide.icon.place", "Ort", "Place"),
        ("guestguide.icon.google", "Google", "Google"), ("guestguide.icon.airbnb", "Airbnb", "Airbnb"), ("guestguide.icon.star", "Stern", "Star"), ("guestguide.icon.web", "Website", "Website"),
        ("guestguide.icon.home", "Haus", "House"), ("guestguide.icon.rules", "Liste", "List"), ("guestguide.icon.help", "Rettungsring", "Lifebuoy"), ("guestguide.icon.beach", "Strand", "Beach"),
        ("guestguide.icon.shopping", "Einkaufen", "Shopping"), ("guestguide.icon.food", "Essen", "Food"), ("guestguide.icon.bar", "Bar", "Bar"), ("guestguide.icon.coffee", "Café", "Café"),
        ("guestguide.icon.trip", "Ausflug", "Trip"), ("guestguide.icon.bike", "Fahrrad", "Bike"), ("guestguide.icon.hiking", "Wandern", "Hiking"), ("guestguide.icon.pharmacy", "Apotheke", "Pharmacy"),
        ("guestguide.icon.doctor", "Arzt", "Doctor"), ("guestguide.icon.heart", "Herz", "Heart"), ("guestguide.icon.sun", "Sonne", "Sun"), ("guestguide.icon.sights", "Sehenswürdigkeit", "Sights"),
        ("guestguide.icon.wifi", "WLAN", "Wi-Fi"),

        // what guests read (also in the further languages below)
        ("guestguide.pub.title", "Gästemappe", "Guest Guide"),
        ("guestguide.pub.welcome", "Willkommen", "Welcome"),
        ("guestguide.pub.houseLead", "Alles für Ihren Aufenthalt – WLAN, Hausregeln, Tipps und Hilfe.", "Everything for your stay – Wi-Fi, house rules, tips and help."),
        ("guestguide.pub.chooseUnit", "Ihre Unterkunft", "Your accommodation"),
        ("guestguide.pub.sections", "Themen", "Topics"),
        ("guestguide.pub.empty", "Die Gästemappe wird gerade vorbereitet.", "The guest guide is being prepared."),
        ("guestguide.pub.back", "Übersicht", "Overview"),
        ("guestguide.pub.language", "Sprache", "Language"),
        ("guestguide.pub.wifi", "WLAN", "Wi-Fi"),
        ("guestguide.pub.password", "Passwort", "Password"),
        ("guestguide.pub.copyPassword", "Passwort kopieren", "Copy password"),
        ("guestguide.pub.noPassword", "Ohne Passwort", "No password"),
        ("guestguide.pub.copied", "Kopiert", "Copied"),
        ("guestguide.pub.copy", "Kopieren", "Copy"),
        ("guestguide.pub.locked", "Steht auf der Karte in Ihrer Unterkunft – bitte dort den QR-Code scannen.", "It's on the card in your accommodation – please scan the QR code there."),
        ("guestguide.pub.wifiQr", "QR-Code zum Verbinden zeigen", "Show QR code to connect"),
        ("guestguide.pub.checkIn", "Check-in", "Check-in"),
        ("guestguide.pub.checkOut", "Check-out", "Check-out"),
        ("guestguide.pub.yourHost", "Ihr Kontakt", "Your host"),
        ("guestguide.pub.call", "Anrufen", "Call"),
        ("guestguide.pub.address", "Adresse", "Address"),
        ("guestguide.pub.route", "Route", "Directions"),
        ("guestguide.pub.copyAddress", "Adresse kopieren", "Copy address"),
        ("guestguide.pub.access", "Zugang", "Getting in"),
        ("guestguide.pub.beforeLeaving", "Vor der Abreise", "Before you leave"),
        ("guestguide.pub.appliances", "Geräte & Hinweise", "Appliances & tips"),
        ("guestguide.pub.callHost", "Gastgeber anrufen", "Call your host"),
        ("guestguide.pub.writeHost", "Nachricht an den Gastgeber", "Message your host"),
        ("guestguide.pub.callName", "{0} anrufen", "Call {0}"),
        ("guestguide.pub.switchUnit", "Andere Unterkunft wählen", "Choose another accommodation"),
        ("guestguide.pub.writeName", "Nachricht an {0}", "Message {0}"),
        ("guestguide.pub.emergency", "Notruf {0}", "Emergency {0}"),
        ("guestguide.pub.emergencyText", "Polizei, Feuerwehr, Rettungsdienst", "Police, fire brigade, ambulance"),
        ("guestguide.pub.all", "Alle", "All"),
        ("guestguide.pub.website", "Website", "Website"),
        ("guestguide.pub.review", "Hat es Ihnen gefallen?", "Did you enjoy your stay?"),
        ("guestguide.pub.bookAgain", "Direkt wieder buchen", "Book again directly"),
        ("guestguide.pub.bookAgainText", "Beim nächsten Mal direkt bei uns buchen – ohne Umweg über ein Portal.", "Next time, book directly with us – no booking portal in between."),
        ("guestguide.pub.code", "Ihr Stammgast-Code", "Your returning-guest code"),
        ("guestguide.pub.bookNow", "Jetzt anfragen", "Check availability"),
        ("guestguide.pub.scanHint", "Scannen Sie den QR-Code in Ihrer Unterkunft, um Ihre Gästemappe zu öffnen.", "Scan the QR code in your accommodation to open your guest guide."),
        ("guestguide.card.kicker", "Gästemappe", "Guest Guide"),
        ("guestguide.card.scan", "Scannen: WLAN, Hausregeln & Tipps", "Scan for Wi-Fi, house rules & tips"),
        ("guestguide.card.wifi", "WLAN", "Wi-Fi"),
        ("guestguide.card.password", "Passwort", "Password"),
        ("guestguide.kind.arrival", "Ankommen", "Arrival"),
        ("guestguide.kind.apartment", "Ihr Apartment", "Your apartment"),
        ("guestguide.kind.rules", "Hausregeln", "House rules"),
        ("guestguide.kind.help", "Hilfe & Notfall", "Help & emergency"),
        ("guestguide.kind.places", "Tipps", "Tips"),
        ("guestguide.kind.closing", "Bis bald", "See you soon"),
        ("guestguide.kind.text", "Info", "Info"),
        ("guestguide.preset.beaches", "Strände", "Beaches"),
        ("guestguide.preset.shopping", "Einkaufen", "Shopping"),
        ("guestguide.preset.food", "Essen & Bars", "Food & bars"),
        ("guestguide.preset.trips", "Ausflüge", "Day trips"),
    ];

    /// <summary>The keys a guest reads, in the order of <see cref="PublicTexts"/>' columns.</summary>
    public static readonly string[] PublicKeys =
    {
        "guestguide.pub.title", "guestguide.pub.welcome", "guestguide.pub.houseLead", "guestguide.pub.chooseUnit", "guestguide.pub.sections", "guestguide.pub.empty",
        "guestguide.pub.back", "guestguide.pub.language", "guestguide.pub.wifi", "guestguide.pub.password", "guestguide.pub.copyPassword", "guestguide.pub.noPassword",
        "guestguide.pub.copied", "guestguide.pub.copy", "guestguide.pub.locked", "guestguide.pub.wifiQr", "guestguide.pub.checkIn", "guestguide.pub.checkOut",
        "guestguide.pub.yourHost", "guestguide.pub.call", "guestguide.pub.address", "guestguide.pub.route", "guestguide.pub.copyAddress", "guestguide.pub.access",
        "guestguide.pub.beforeLeaving", "guestguide.pub.appliances", "guestguide.pub.callHost", "guestguide.pub.writeHost", "guestguide.pub.emergency",
        "guestguide.pub.emergencyText", "guestguide.pub.all", "guestguide.pub.website", "guestguide.pub.review", "guestguide.pub.bookAgain", "guestguide.pub.bookAgainText",
        "guestguide.pub.code", "guestguide.pub.bookNow", "guestguide.card.kicker", "guestguide.card.scan", "guestguide.card.wifi", "guestguide.card.password",
        "guestguide.kind.arrival", "guestguide.kind.apartment", "guestguide.kind.rules", "guestguide.kind.help", "guestguide.kind.places", "guestguide.kind.closing",
        "guestguide.kind.text", "guestguide.preset.beaches", "guestguide.preset.shopping", "guestguide.preset.food", "guestguide.preset.trips", "guestguide.pub.scanHint", "guestguide.pub.callName", "guestguide.pub.writeName", "guestguide.pub.switchUnit"
    };

    /// <summary>The guests' labels in further languages, one array per language in the order of <see cref="PublicKeys"/>.</summary>
    public static readonly Dictionary<string, string[]> PublicTexts = new()
    {
        ["hr"] = new[]
        {
            "Vodič za goste", "Dobro došli", "Sve za vaš boravak – Wi-Fi, kućni red, savjeti i pomoć.", "Vaš smještaj", "Teme", "Vodič za goste upravo se priprema.",
            "Pregled", "Jezik", "Wi-Fi", "Lozinka", "Kopiraj lozinku", "Bez lozinke",
            "Kopirano", "Kopiraj", "Nalazi se na kartici u vašem smještaju – skenirajte ondje QR kod.", "Prikaži QR kod za spajanje", "Prijava", "Odjava",
            "Vaš kontakt", "Nazovi", "Adresa", "Ruta", "Kopiraj adresu", "Ulaz",
            "Prije odlaska", "Uređaji i savjeti", "Nazovite domaćina", "Poruka domaćinu", "Hitni broj {0}",
            "Policija, vatrogasci, hitna pomoć", "Sve", "Web stranica", "Je li vam se svidjelo?", "Rezervirajte ponovno izravno", "Sljedeći put rezervirajte izravno kod nas – bez posrednika.",
            "Vaš kod za stalne goste", "Pošaljite upit", "Vodič za goste", "Skenirajte: Wi-Fi, kućni red i savjeti", "Wi-Fi", "Lozinka",
            "Dolazak", "Vaš apartman", "Kućni red", "Pomoć i hitni slučajevi", "Savjeti", "Do skorog viđenja",
            "Informacije", "Plaže", "Kupovina", "Hrana i barovi", "Izleti", "Skenirajte QR kod u svom smještaju kako biste otvorili vodič za goste.", "Nazovite: {0}", "Poruka za: {0}", "Odaberite drugi smještaj"
        },
        ["sk"] = new[]
        {
            "Sprievodca pre hostí", "Vitajte", "Všetko pre váš pobyt – Wi-Fi, domový poriadok, tipy a pomoc.", "Vaše ubytovanie", "Témy", "Sprievodca pre hostí sa práve pripravuje.",
            "Prehľad", "Jazyk", "Wi-Fi", "Heslo", "Kopírovať heslo", "Bez hesla",
            "Skopírované", "Kopírovať", "Nájdete ho na karte vo vašom ubytovaní – naskenujte tam QR kód.", "Zobraziť QR kód na pripojenie", "Príchod", "Odchod",
            "Váš kontakt", "Zavolať", "Adresa", "Trasa", "Kopírovať adresu", "Vstup",
            "Pred odchodom", "Spotrebiče a tipy", "Zavolať hostiteľovi", "Správa hostiteľovi", "Tiesňové volanie {0}",
            "Polícia, hasiči, záchranná služba", "Všetko", "Webová stránka", "Páčilo sa vám u nás?", "Rezervujte znova priamo", "Nabudúce rezervujte priamo u nás – bez sprostredkovateľa.",
            "Váš kód pre stálych hostí", "Poslať dopyt", "Sprievodca pre hostí", "Naskenujte: Wi-Fi, domový poriadok a tipy", "Wi-Fi", "Heslo",
            "Príchod", "Váš apartmán", "Domový poriadok", "Pomoc a núdzové situácie", "Tipy", "Dovidenia",
            "Informácie", "Pláže", "Nákupy", "Jedlo a bary", "Výlety", "Naskenujte QR kód vo svojom ubytovaní a otvorte si sprievodcu pre hostí.", "Zavolať: {0}", "Správa pre: {0}", "Vybrať iné ubytovanie"
        },
        ["es"] = new[]
        {
            "Guía para huéspedes", "Bienvenidos", "Todo para su estancia: wifi, normas de la casa, consejos y ayuda.", "Su alojamiento", "Temas", "La guía para huéspedes se está preparando.",
            "Inicio", "Idioma", "Wifi", "Contraseña", "Copiar contraseña", "Sin contraseña",
            "Copiado", "Copiar", "Está en la tarjeta de su alojamiento: escanee allí el código QR.", "Mostrar código QR para conectarse", "Entrada", "Salida",
            "Su contacto", "Llamar", "Dirección", "Cómo llegar", "Copiar dirección", "Acceso",
            "Antes de irse", "Aparatos y consejos", "Llamar al anfitrión", "Mensaje al anfitrión", "Emergencias {0}",
            "Policía, bomberos, ambulancia", "Todos", "Sitio web", "¿Le ha gustado?", "Vuelva a reservar directamente", "La próxima vez, reserve directamente con nosotros, sin intermediarios.",
            "Su código de cliente habitual", "Consultar disponibilidad", "Guía para huéspedes", "Escanee: wifi, normas de la casa y consejos", "Wifi", "Contraseña",
            "Llegada", "Su apartamento", "Normas de la casa", "Ayuda y emergencias", "Consejos", "Hasta pronto",
            "Información", "Playas", "Compras", "Comer y beber", "Excursiones", "Escanee el código QR de su alojamiento para abrir su guía.", "Llamar a {0}", "Mensaje a {0}", "Elegir otro alojamiento"
        },
        ["it"] = new[]
        {
            "Guida per gli ospiti", "Benvenuti", "Tutto per il vostro soggiorno: Wi-Fi, regole della casa, consigli e aiuto.", "Il vostro alloggio", "Argomenti", "La guida per gli ospiti è in preparazione.",
            "Panoramica", "Lingua", "Wi-Fi", "Password", "Copia password", "Senza password",
            "Copiato", "Copia", "Si trova sulla scheda nel vostro alloggio: scansionate lì il codice QR.", "Mostra il codice QR per connettersi", "Check-in", "Check-out",
            "Il vostro contatto", "Chiama", "Indirizzo", "Percorso", "Copia indirizzo", "Accesso",
            "Prima della partenza", "Elettrodomestici e consigli", "Chiama l'host", "Messaggio all'host", "Emergenza {0}",
            "Polizia, vigili del fuoco, ambulanza", "Tutti", "Sito web", "Vi è piaciuto?", "Prenotate di nuovo direttamente", "La prossima volta prenotate direttamente da noi, senza intermediari.",
            "Il vostro codice cliente abituale", "Verifica disponibilità", "Guida per gli ospiti", "Scansiona: Wi-Fi, regole della casa e consigli", "Wi-Fi", "Password",
            "Arrivo", "Il vostro appartamento", "Regole della casa", "Aiuto ed emergenze", "Consigli", "A presto",
            "Informazioni", "Spiagge", "Shopping", "Cibo e bar", "Escursioni", "Scansionate il codice QR nel vostro alloggio per aprire la guida.", "Chiama {0}", "Messaggio a {0}", "Scegli un altro alloggio"
        },
        ["fr"] = new[]
        {
            "Livret d'accueil", "Bienvenue", "Tout pour votre séjour : Wi-Fi, règlement intérieur, conseils et aide.", "Votre logement", "Rubriques", "Le livret d'accueil est en préparation.",
            "Accueil", "Langue", "Wi-Fi", "Mot de passe", "Copier le mot de passe", "Sans mot de passe",
            "Copié", "Copier", "Il figure sur la carte dans votre logement : scannez-y le code QR.", "Afficher le code QR pour se connecter", "Arrivée", "Départ",
            "Votre contact", "Appeler", "Adresse", "Itinéraire", "Copier l'adresse", "Accès",
            "Avant de partir", "Équipements et conseils", "Appeler votre hôte", "Écrire à votre hôte", "Urgences {0}",
            "Police, pompiers, ambulance", "Tous", "Site web", "Votre séjour vous a plu ?", "Réservez à nouveau en direct", "La prochaine fois, réservez directement chez nous, sans intermédiaire.",
            "Votre code fidélité", "Vérifier les disponibilités", "Livret d'accueil", "Scannez : Wi-Fi, règlement et bons plans", "Wi-Fi", "Mot de passe",
            "Arrivée", "Votre appartement", "Règlement intérieur", "Aide et urgences", "Bons plans", "À bientôt",
            "Infos", "Plages", "Courses", "Restaurants et bars", "Excursions", "Scannez le code QR de votre logement pour ouvrir votre livret d'accueil.", "Appeler {0}", "Message à {0}", "Choisir un autre logement"
        },
        ["nl"] = new[]
        {
            "Gastenmap", "Welkom", "Alles voor uw verblijf – wifi, huisregels, tips en hulp.", "Uw accommodatie", "Onderwerpen", "De gastenmap wordt voorbereid.",
            "Overzicht", "Taal", "Wifi", "Wachtwoord", "Wachtwoord kopiëren", "Zonder wachtwoord",
            "Gekopieerd", "Kopiëren", "Staat op de kaart in uw accommodatie – scan daar de QR-code.", "QR-code tonen om te verbinden", "Inchecken", "Uitchecken",
            "Uw contactpersoon", "Bellen", "Adres", "Route", "Adres kopiëren", "Toegang",
            "Voor vertrek", "Apparaten en tips", "Gastheer bellen", "Bericht aan de gastheer", "Noodnummer {0}",
            "Politie, brandweer, ambulance", "Alle", "Website", "Heeft u genoten?", "Direct opnieuw boeken", "Boek de volgende keer direct bij ons – zonder tussenpersoon.",
            "Uw vaste-gastcode", "Beschikbaarheid bekijken", "Gastenmap", "Scan: wifi, huisregels en tips", "Wifi", "Wachtwoord",
            "Aankomst", "Uw appartement", "Huisregels", "Hulp en noodgevallen", "Tips", "Tot ziens",
            "Info", "Stranden", "Winkelen", "Eten en drinken", "Uitstapjes", "Scan de QR-code in uw accommodatie om uw gastenmap te openen.", "{0} bellen", "Bericht aan {0}", "Andere accommodatie kiezen"
        },
        ["pl"] = new[]
        {
            "Przewodnik dla gości", "Witamy", "Wszystko na czas pobytu – Wi-Fi, regulamin, wskazówki i pomoc.", "Zakwaterowanie", "Tematy", "Przewodnik dla gości jest w przygotowaniu.",
            "Przegląd", "Język", "Wi-Fi", "Hasło", "Kopiuj hasło", "Bez hasła",
            "Skopiowano", "Kopiuj", "Znajduje się na karcie w miejscu zakwaterowania – zeskanuj tam kod QR.", "Pokaż kod QR do połączenia", "Zameldowanie", "Wymeldowanie",
            "Kontakt", "Zadzwoń", "Adres", "Trasa", "Kopiuj adres", "Wejście",
            "Przed wyjazdem", "Urządzenia i wskazówki", "Zadzwoń do gospodarza", "Wiadomość do gospodarza", "Numer alarmowy {0}",
            "Policja, straż pożarna, pogotowie", "Wszystkie", "Strona internetowa", "Podobało się?", "Zarezerwuj ponownie bezpośrednio", "Następnym razem zarezerwuj bezpośrednio u nas – bez pośredników.",
            "Kod stałego gościa", "Sprawdź dostępność", "Przewodnik dla gości", "Zeskanuj: Wi-Fi, regulamin i wskazówki", "Wi-Fi", "Hasło",
            "Przyjazd", "Twój apartament", "Regulamin", "Pomoc i nagłe wypadki", "Wskazówki", "Do zobaczenia",
            "Informacje", "Plaże", "Zakupy", "Jedzenie i bary", "Wycieczki", "Zeskanuj kod QR w miejscu zakwaterowania, aby otworzyć przewodnik.", "Zadzwoń: {0}", "Wiadomość do: {0}", "Wybierz inne zakwaterowanie"
        }
    };

    private static Dictionary<string, Dictionary<string, string>>? _publicTables;
    private static Dictionary<string, Dictionary<string, string>> PublicTables => _publicTables ??= PublicTexts.ToDictionary(
        kv => kv.Key, kv => PublicKeys.Select((k, i) => (k, i)).Where(x => x.i < kv.Value.Length).Select(x => (Key: x.k, Value: kv.Value[x.i]))
            .Concat(GuestPublic.TryGetValue(kv.Key, out var g) ? g.Select(p => (Key: p.Key, Value: p.Value)) : Enumerable.Empty<(string Key, string Value)>())
            .ToDictionary(x => x.Key, x => x.Value));
}
