namespace MatCMS.Plugin.GuestGuide;

/// <summary>New texts of 0.6 (back office polish, docs/guestguide-plugin.md §20) for the area: Units.</summary>
public static partial class GuideStrings
{
    private static readonly (string Key, string De, string En)[] UxUnitsRows =
    [
        // the list
        ("guestguide.unit.visible", "sichtbar", "visible"),
        ("guestguide.unit.hidden", "ausgeblendet", "hidden"),
        ("guestguide.unit.fromSource", "aus {0}", "from {0}"),
        ("guestguide.unit.secretsCol", "WLAN & Zugang", "Wi-Fi & access"),
        ("guestguide.unit.complete", "vollständig", "complete"),
        ("guestguide.unit.wifiMissing", "WLAN fehlt", "Wi-Fi missing"),
        ("guestguide.unit.accessMissing", "Zugang fehlt", "Access missing"),
        ("guestguide.unit.bothMissing", "WLAN und Zugang fehlen", "Wi-Fi and access missing"),
        ("guestguide.unit.importNew", "Neue Unterkünfte aus {0} ({1})", "New units from {0} ({1})"),
        ("guestguide.unit.importNewHelp", "Kopiert werden Name, Bild, Zeiten, WLAN und Zugang. Danach ändern Sie alles hier.",
            "Name, picture, times, Wi-Fi and access are copied. After that you change everything here."),
        ("guestguide.unit.sync", "Aus {0} aktualisieren", "Update from {0}"),
        ("guestguide.unit.syncHelp", "Der Name kommt neu, die Zeiten nur bei „Eigene Zeiten“. Bild, WLAN und Zugang nur, wo sie hier noch leer sind. Ihre Texte bleiben.",
            "The name comes again, the times only with \"Own times\". Picture, Wi-Fi and access only where still empty here. Your texts stay."),
        ("guestguide.unit.syncButton", "Aktualisieren", "Update"),

        // one unit
        ("guestguide.unit.cardArrival", "Ankunft und Abreise", "Arrival and departure"),
        ("guestguide.unit.cardEquipment", "Ausstattung", "Equipment"),
        ("guestguide.unit.checkoutNotesHelp", "Was vor dem Gehen zu tun ist: Müll, Schlüssel, Fenster …", "What to do before leaving: rubbish, keys, windows …"),
        ("guestguide.unit.cardShown", "Adresse und Sichtbarkeit", "Address and visibility"),
        ("guestguide.unit.activeHelp", "Aus: Gäste sehen die Unterkunft nicht, und beim Drucken aller Karten ist sie nicht vorgewählt.",
            "Off: guests do not see the unit, and it is not preselected when printing all cards."),
        ("guestguide.unit.address", "Adresse", "Address"),
        ("guestguide.unit.addressHelp", "Gäste öffnen {0}. Wenn Sie sie ändern, gelten gedruckte Karten nicht mehr.", "Guests open {0}. If you change it, printed cards stop working."),
        ("guestguide.unit.addressNewHelp", "Leer lassen = aus dem Namen. Gäste öffnen dann {0}/…", "Leave empty = from the name. Guests then open {0}/…"),
        ("guestguide.unit.wifiQrHelp", "Das Handy verbindet sich beim Scannen direkt. Nur mit WLAN-Name.", "Scanning joins the phone directly. Needs a Wi-Fi name."),
        ("guestguide.unit.stepsLink", "Schritte und Reihenfolge festlegen", "Choose the steps and their order"),
        ("guestguide.unit.viewAsGuest", "Als Gast ansehen", "View as a guest"),
        ("guestguide.unit.cardAddress", "Adresse auf der Karte", "Address on the card"),
        ("guestguide.unit.lockHelp", "Karte verloren oder abfotografiert? Ein neuer QR-Code sperrt alle alten Karten: Sie zeigen WLAN-Passwort und Zugang nicht mehr.",
            "Card lost or photographed? A new QR code locks all old cards: they no longer show the Wi-Fi password and access."),
        ("guestguide.unit.openWarning", "WLAN-Passwort und Zugang sind für jeden sichtbar, der die Adresse kennt.", "The Wi-Fi password and access are visible to anyone who knows the address."),
        ("guestguide.unit.qrAfterSave", "Die QR-Karte gibt es nach dem ersten Speichern.", "The QR card is available after the first save."),
        ("guestguide.unit.linked", "Übernommen aus {0}", "Taken over from {0}"),
        ("guestguide.unit.linkedThere", "Unterkunft dort", "Unit there"),
        ("guestguide.unit.linkedGone", "In {0} nicht mehr vorhanden – die Gästemappe behält ihre Kopie.", "No longer in {0} – the guide keeps its copy."),
        ("guestguide.unit.syncNow", "Jetzt aktualisieren", "Update now"),
        ("guestguide.unit.synced", "„{0}“ aktualisiert.", "\"{0}\" updated."),
        ("guestguide.unit.format", "Formatierung", "Formatting"),
        ("guestguide.unit.delete", "Unterkunft löschen", "Delete unit"),

        // Wi-Fi and access, the print page
        ("guestguide.unit.protKey", "Nur mit QR-Karte oder Gästelink", "Only with QR card or guest link"),
        ("guestguide.unit.protOpen", "Für jeden sichtbar", "Visible to anyone"),
        ("guestguide.unit.others", "Weitere Unterkünfte", "Other units"),
        ("guestguide.unit.accessLanguages", "Den Zugang in anderen Sprachen übersetzen Sie auf der Seite der Unterkunft.", "You translate the access text into other languages on the unit's page."),
        ("guestguide.unit.col", "Unterkunft", "Unit"),
        ("guestguide.unit.wifiOnCard", "WLAN auf der Karte", "Wi-Fi on the card"),
        ("guestguide.unit.yes", "ja", "yes"),
        ("guestguide.unit.no", "nein", "no"),
        ("guestguide.unit.noWifi", "kein WLAN eingetragen", "no Wi-Fi entered"),
        ("guestguide.unit.protection", "Schutz", "Protection"),
        ("guestguide.unit.printSeveral", "Mehrere Karten in einem PDF", "Several cards in one PDF"),
        ("guestguide.unit.printUnits", "Unterkünfte", "Units"),
    ];
}
