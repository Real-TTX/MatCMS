using System.Text;
using System.Text.RegularExpressions;

namespace MatCMS.Shared;

/// <summary>
/// The mails MatCMS knows how to send, and what may be put into each of them.
/// <para>This is the single list the code, the seeder and the editor all read. A mail that is not
/// declared here has no placeholder documentation and no default text, so it cannot be sent by key —
/// which is the point: the editor must be able to tell an operator what they may write, and the only
/// honest source for that is the code that fills it in.</para>
/// </summary>
public static class MailTemplates
{
    /// <summary>A placeholder the editor offers and the sender fills.</summary>
    /// <param name="Token">Written as <c>{{token}}</c> in subject and body.</param>
    /// <param name="Description">What it will contain, shown next to the insert button.</param>
    public sealed record Placeholder(string Token, string Description);

    /// <summary>
    /// A repeatable block: <c>{{#name}} … {{/name}}</c> is written once and rendered once per item.
    /// <para>Same syntax as the template engine's menu loops, on purpose — an operator who has laid
    /// out a navigation already knows this one.</para>
    /// </summary>
    /// <param name="Name">Loop name, used as <c>{{#name}}</c>.</param>
    /// <param name="Description">What one pass represents.</param>
    /// <param name="Fields">The placeholders available INSIDE the block.</param>
    public sealed record Loop(string Name, string Description, IReadOnlyList<Placeholder> Fields);

    /// <param name="Key">Identity. Never renamed once shipped.</param>
    public sealed record Definition(
        string Key, string Name, string Description,
        string Subject, string Body, IReadOnlyList<Placeholder> Placeholders,
        IReadOnlyList<Loop> Loops, string HtmlBody);

    public const string FormSubmission = "form.submission";
    /// <summary>Asks a new customer to confirm the address of the account.</summary>
    public const string MemberConfirm = "member.confirm";
    /// <summary>Carries the link to choose a new password.</summary>
    public const string MemberReset = "member.reset";

    /// <summary>The key of a template's version in a further language: <c>member.reset@en</c>. Its own row, edited like any other; the main
    /// template's switch decides for all its languages.</summary>
    public static string Localized(string key, string locale) => key + "@" + locale;

    /// <summary>
    /// Every mail the product can send. Today that is one; the shape exists so the next one is a
    /// list entry rather than another hard-coded string in a page handler.
    /// </summary>
    public static readonly IReadOnlyList<Definition> All =
    [
        new Definition(
            FormSubmission,
            "Formular-Benachrichtigung",
            "Geht an die im Formular hinterlegten Empfänger, sobald jemand es absendet.",
            "Neue Einsendung: {{form_name}}",
            """
            Neue Einsendung über das Formular „{{form_name}}“:
            --------------------------------------------
            {{fields}}

            Gesendet am {{date}} über {{site_name}}.
            """,
            [
                new Placeholder("form_name", "Name des Formulars"),
                new Placeholder("fields", "Alle ausgefüllten Felder, eines je Zeile"),
                new Placeholder("site_name", "Name der Website"),
                new Placeholder("date", "Zeitpunkt der Einsendung"),
            ],
            [
                new Loop("fields", "Einmal je ausgefülltem Feld",
                [
                    new Placeholder("label", "Beschriftung des Feldes"),
                    new Placeholder("value", "Was der Besucher eingetragen hat"),
                ]),
            ],
            // The starting point when somebody switches a template to HTML. A table rather than divs
            // because that is what mail clients still lay out reliably, and inline styles because
            // most of them drop a <style> block.
            """
            <div style="font-family:Arial,Helvetica,sans-serif;font-size:15px;color:#1a1a1a;">
              <p>Neue Einsendung über das Formular <strong>{{form_name}}</strong>:</p>
              <table cellpadding="6" cellspacing="0" border="0" style="border-collapse:collapse;">
                {{#fields}}
                <tr>
                  <td style="border-bottom:1px solid #e5e5e5;color:#666;vertical-align:top;">{{label}}</td>
                  <td style="border-bottom:1px solid #e5e5e5;"><strong>{{value}}</strong></td>
                </tr>
                {{/fields}}
              </table>
              <p style="color:#888;font-size:13px;">Gesendet am {{date}} über {{site_name}}.</p>
            </div>
            """),

        new Definition(
            MemberConfirm,
            "Konto bestätigen",
            "Geht an einen Besucher, der ein Konto angelegt hat, damit er seine E-Mail-Adresse bestätigt.",
            "Bitte bestätigen Sie Ihre E-Mail-Adresse – {{site_name}}",
            """
            Hallo {{name}},

            Sie haben bei {{site_name}} ein Konto angelegt. Bitte bestätigen Sie Ihre E-Mail-Adresse mit diesem Link:

            {{link}}

            Der Link ist {{hours}} Stunden gültig. Haben Sie das Konto nicht angelegt, können Sie diese Nachricht ignorieren.
            """,
            [
                new Placeholder("name", "Name des Kontos"),
                new Placeholder("link", "Der Bestätigungslink"),
                new Placeholder("hours", "Wie lange der Link gilt"),
                new Placeholder("site_name", "Name der Website"),
            ],
            [],
            ""),

        new Definition(
            MemberReset,
            "Passwort zurücksetzen",
            "Geht an einen Besucher, der sein Passwort vergessen hat, mit dem Link für ein neues.",
            "Neues Passwort für {{site_name}}",
            """
            Hallo {{name}},

            für Ihr Konto bei {{site_name}} wurde ein neues Passwort angefordert. Sie können es hier festlegen:

            {{link}}

            Der Link ist {{hours}} Stunden gültig und lässt sich nur einmal verwenden. Haben Sie das nicht angefordert, ändert sich nichts — ignorieren Sie diese Nachricht.
            """,
            [
                new Placeholder("name", "Name des Kontos"),
                new Placeholder("link", "Der Link zum Festlegen eines neuen Passworts"),
                new Placeholder("hours", "Wie lange der Link gilt"),
                new Placeholder("site_name", "Name der Website"),
            ],
            [],
            ""),

        // English versions of the visitor mails (a guest of an English page reads English). Placeholders as above.
        new Definition(
            MemberConfirm + "@en",
            "Konto bestätigen (English)",
            "Englische Fassung von „Konto bestätigen“ – für Besucher der englischen Seiten.",
            "Please confirm your e-mail address – {{site_name}}",
            """
            Hello {{name}},

            you created an account at {{site_name}}. Please confirm your e-mail address with this link:

            {{link}}

            The link is valid for {{hours}} hours. If you did not create the account, you can ignore this message.
            """,
            [
                new Placeholder("name", "Name des Kontos"),
                new Placeholder("link", "Der Bestätigungslink"),
                new Placeholder("hours", "Wie lange der Link gilt"),
                new Placeholder("site_name", "Name der Website"),
            ],
            [],
            ""),

        new Definition(
            MemberReset + "@en",
            "Passwort zurücksetzen (English)",
            "Englische Fassung von „Passwort zurücksetzen“ – für Besucher der englischen Seiten.",
            "New password for {{site_name}}",
            """
            Hello {{name}},

            a new password was requested for your account at {{site_name}}. You can choose it here:

            {{link}}

            The link is valid for {{hours}} hours and works once. If you did not ask for it, nothing changes – just ignore this message.
            """,
            [
                new Placeholder("name", "Name des Kontos"),
                new Placeholder("link", "Der Link zum Festlegen eines neuen Passworts"),
                new Placeholder("hours", "Wie lange der Link gilt"),
                new Placeholder("site_name", "Name der Website"),
            ],
            [],
            ""),
    ];

    /// <summary>
    /// Mails that a plugin declares. They live next to <see cref="All"/> rather than in it: <c>All</c> is what the cloud seeds into every profile
    /// and what a fresh site starts with, and a plugin's mail must exist only on a site that has the plugin. The host registers a plugin's
    /// definitions when it loads and takes them out again when it unloads; <see cref="Find"/> and <see cref="Declared"/> see both lists.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Definition> Extra = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Makes a plugin's mail known (replacing an earlier declaration under the same key).</summary>
    public static void Register(Definition definition) => Extra[definition.Key] = definition;

    /// <summary>Forgets every declared mail whose key starts with <paramref name="prefix"/> (<c>shop.</c>).</summary>
    public static void Unregister(string prefix)
    {
        foreach (var key in Extra.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList()) Extra.TryRemove(key, out _);
    }

    /// <summary>The core mails and the ones plugins declare right now.</summary>
    public static IReadOnlyList<Definition> Declared => All.Concat(Extra.Values.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase)).ToList();

    public static Definition? Find(string key) =>
        All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase))
        ?? (Extra.TryGetValue(key ?? "", out var extra) ? extra : null);

    /// <summary>One pass of a loop: the placeholders available inside the block, filled.</summary>
    public sealed class Item : Dictionary<string, string>
    {
        public Item() : base(StringComparer.OrdinalIgnoreCase) { }
    }

    private static readonly Regex LoopPattern = new(
        @"\{\{#(?<name>[a-zA-Z0-9_]+)\}\}(?<body>.*?)\{\{/\k<name>\}\}",
        RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>
    /// Fills a template: repeatable blocks first, then the plain placeholders.
    /// <para>Loops before scalars, because a block's contents are written by the loop and only then
    /// have their own <c>{{label}}</c>-style tokens replaced — the other way round, a scalar named
    /// like a field would be substituted into the block before it was ever repeated.</para>
    /// <para>Unknown tokens are left standing rather than blanked: an operator who mistypes one sees
    /// it in the mail and can fix it, whereas a silently emptied line just looks like missing data.</para>
    /// </summary>
    /// <param name="html">Escapes every value that is put in. Form values come from the public, so in
    /// an HTML mail an unescaped one would let a visitor put markup into somebody's inbox.</param>
    public static string Render(
        string text,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, IReadOnlyList<Item>>? lists = null,
        bool html = false)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var body = LoopPattern.Replace(text, m =>
        {
            var name = m.Groups["name"].Value;
            // A block whose loop nothing supplies is left exactly as written. Removing it would be
            // the other option, and it would hide a typo in the loop name instead of showing it.
            if (lists is null || !lists.TryGetValue(name, out var items)) return m.Value;

            var inner = m.Groups["body"].Value;
            var sb = new StringBuilder();
            foreach (var item in items)
            {
                var pass = inner;
                foreach (var (k, v) in item)
                    pass = pass.Replace("{{" + k + "}}", Encode(v, html));
                sb.Append(pass);
            }
            return sb.ToString();
        });

        var result = new StringBuilder(body);
        foreach (var (token, value) in values)
            result.Replace("{{" + token + "}}", Encode(value, html));
        return result.ToString();
    }

    private static string Encode(string? value, bool html) =>
        html ? System.Net.WebUtility.HtmlEncode(value ?? "") : value ?? "";

    /// <summary>
    /// A plain-text version of an HTML body, for the alternative part of the message.
    /// <para>Sent alongside rather than instead: a mail with only an HTML part is treated worse by
    /// spam filters and unreadable in a client that shows text only. Derived rather than asked for,
    /// because nobody wants to write every notification twice.</para>
    /// </summary>
    public static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";

        var s = Regex.Replace(html, @"<(script|style)\b.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        // Block-level ends become line breaks, or the whole mail arrives as one paragraph.
        s = Regex.Replace(s, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"</(p|div|tr|h[1-6]|li)>", "\n", RegexOptions.IgnoreCase);
        // A table row's cells are one line with its parts separated, which is what the text version
        // of a two-column "label / value" table should look like.
        s = Regex.Replace(s, @"</t[dh]>", "  ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]+>", "");
        s = System.Net.WebUtility.HtmlDecode(s);

        var lines = s.Split('\n').Select(l => l.Trim()).ToList();
        // Collapse runs of blank lines that the tag stripping leaves behind.
        var outp = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 && (outp.Count == 0 || outp[^1].Length == 0)) continue;
            outp.Add(line);
        }
        return string.Join("\n", outp).Trim();
    }
}
