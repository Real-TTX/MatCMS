namespace MatCMS.Plugin.GuestGuide;

/// <summary>Texts of the host's own fields (0.9, docs/guestguide-plugin.md §23).</summary>
public static partial class GuideStrings
{
    private static readonly (string Key, string De, string En)[] FieldRows =
    [
        ("guestguide.admin.fields", "Eigene Felder", "Custom fields"),
        ("guestguide.admin.fieldsHelp", "Hier legen Sie die Felder fest. Den Wert tragen Sie bei der Unterkunft ein, abweichend für einen Gast beim Gästelink.",
            "Define the fields here. Enter the value on the unit, or on the guest link when a guest gets a different one."),
        ("guestguide.admin.noFields", "Noch keine eigenen Felder. Beispiele: Parkplatz, Tor-Code, Fahrradraum.", "No custom fields yet. Examples: parking space, gate code, bike room."),
        ("guestguide.admin.newField", "Neues Feld", "New field"),
        ("guestguide.admin.kind.field", "Eigenes Feld", "Custom field"),
        ("guestguide.field.namePlaceholderField", "z. B. Parkplatz", "e.g. Parking space"),
        ("guestguide.field.iconStandard", "Standard", "Default"),
        ("guestguide.field.visibility", "Wer sieht es", "Who sees it"),
        ("guestguide.field.secretBadge", "Geheim", "Secret"),
        ("guestguide.field.publicBadge", "Für alle", "Everyone"),
        ("guestguide.field.filledUnits", "{0} von {1} ausgefüllt", "{0} of {1} filled in"),
        ("guestguide.field.secret", "Geheim (z. B. ein Code)", "Secret (e.g. a code)"),
        ("guestguide.field.secretFieldHelp", "Gäste sehen den Wert nur mit der QR-Karte oder über ihren Gästelink ab dem Tag vor der Anreise.",
            "Guests see the value only with the QR card, or through their guest link from the day before arrival."),
        ("guestguide.field.created", "„{0}“ angelegt. Tragen Sie den Wert jetzt bei der Unterkunft ein.", "“{0}” created. Now enter its value on the unit."),
        ("guestguide.field.deleteConfirm", "„{0}“ mit allen Werten bei Unterkünften und Gästen löschen? Das lässt sich nicht rückgängig machen.",
            "Delete “{0}” with all its values on units and guests? This cannot be undone."),
        ("guestguide.field.backToFields", "Zurück zu den Feldern", "Back to the fields"),
        ("guestguide.field.cardEmpty", "Für alles, was sonst keinen Platz hat, z. B. Parkplatz oder Tor-Code.", "For anything without a place of its own, e.g. parking space or gate code."),
        ("guestguide.field.manage", "Felder verwalten", "Manage fields"),
        ("guestguide.err.noField", "Dieses Feld gibt es nicht.", "This field does not exist."),
        ("guestguide.icon.gate", "Tor", "Gate"),
        ("guestguide.icon.lock", "Schloss", "Lock"),
        ("guestguide.icon.elevator", "Aufzug", "Lift"),
        ("guestguide.icon.storage", "Lagerraum", "Storage room"),
        ("guestguide.icon.bell", "Klingel", "Doorbell")
    ];
}
