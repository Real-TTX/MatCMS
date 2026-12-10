namespace MatCMS.Plugin.GuestGuide;

/// <summary>New texts of 0.6 (back office polish, docs/guestguide-plugin.md §20) for the area: Sections.</summary>
public static partial class GuideStrings
{
    private static readonly (string Key, string De, string En)[] UxSectionsRows =
    [
        // what a guest sees of a section or an entry, and the row action that changes it
        ("guestguide.sec.visible", "sichtbar", "visible"),
        ("guestguide.sec.hidden", "ausgeblendet", "hidden"),
        ("guestguide.sec.empty", "leer – unsichtbar", "empty – not shown"),
        ("guestguide.sec.show", "Einblenden", "Show"),
        ("guestguide.sec.hide", "Ausblenden", "Hide"),

        // making a section from the list
        ("guestguide.sec.create", "Abschnitt anlegen", "Create section"),
        ("guestguide.sec.created", "Abschnitt „{0}“ angelegt – jetzt Einträge hinzufügen.", "Section \"{0}\" created – now add its entries."),
        ("guestguide.sec.createdPlain", "Abschnitt „{0}“ angelegt.", "Section \"{0}\" created."),
        ("guestguide.sec.unitData", "Daten der Unterkünfte bearbeiten", "Edit the units' data"),

        // the place in a list, the section of an entry
        ("guestguide.sec.position", "Position in der Liste", "Position in the list"),
        ("guestguide.sec.posFirst", "Ganz oben", "At the top"),
        ("guestguide.sec.posAfter", "Nach „{0}“", "After \"{0}\""),
        ("guestguide.sec.section", "Abschnitt", "Section"),
        ("guestguide.sec.movedTo", "Gespeichert und nach „{0}“ verschoben.", "Saved and moved to \"{0}\"."),
        ("guestguide.sec.categoryUsed", "Schon verwendet: {0}. Gleiche Schreibweise = ein Filter-Knopf für Gäste.", "Already used: {0}. Same spelling = one filter button for guests."),

        // the section's address
        ("guestguide.sec.cardAddress", "Adresse", "Address"),
        ("guestguide.sec.slug", "Name in der Adresse", "Name in the address"),
        ("guestguide.sec.slugHelp", "Ergibt {0}. Nach einer Änderung führen Links, die Gäste schon haben, ins Leere.", "Gives {0}. After a change, links guests already have lead nowhere."),

        // the language tabs
        ("guestguide.sec.langDefault", "{0} (Standard)", "{0} (default)"),
        ("guestguide.sec.langOpen", "{0} · {1} offen", "{0} · {1} to do"),
        ("guestguide.sec.translated", "übersetzt", "translated"),

        // the cheat sheet of the text format
        ("guestguide.fmt.paragraph", "Neuer Absatz", "New paragraph"),
        ("guestguide.fmt.paragraphHow", "eine Leerzeile", "an empty line"),
        ("guestguide.fmt.list", "Aufzählung", "List"),
        ("guestguide.fmt.listHow", "„- “ am Zeilenanfang", "\"- \" at the start of a line"),
        ("guestguide.fmt.bold", "Fett", "Bold"),
        ("guestguide.fmt.boldHow", "**Wort**", "**word**"),
        ("guestguide.fmt.link", "Link", "Link"),
        ("guestguide.fmt.linkHow", "[Text](https://…)", "[text](https://…)"),
        ("guestguide.fmt.callMail", "Anruf, E-Mail", "Call, e-mail"),
        ("guestguide.fmt.callMailHow", "[Anrufen](tel:+385…) · [Schreiben](mailto:…)", "[Call](tel:+385…) · [Write](mailto:…)"),
    ];
}
