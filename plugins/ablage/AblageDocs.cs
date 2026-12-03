using System.Globalization;
using System.Text;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// Documents written in the browser (phase 2): a document is an ordinary file of the store with the extension <c>.md</c> — Markdown text, saved as a
/// VERSION like every upload, so it has the history, the trash and the rights of any file and needs no table of its own. Saving checks the version the
/// writer started from: two people editing at once never overwrite each other silently. Templates are the <c>.md</c> files of folders marked as
/// template folders; their placeholders (<c>{{datum}}</c>, <c>{{titel}}</c> …) are filled when a new document is made from one.
/// </summary>
public static class AblageDocs
{
    public const string Ext = ".md";

    /// <summary>The longest text a document may have (about 100 pages).</summary>
    public const int MaxTextChars = 200_000;

    public static bool IsDoc(FileItem f) => string.Equals(f.Ext, Ext, StringComparison.OrdinalIgnoreCase);

    /// <summary>The text of a document's version (0 = current), or null when it cannot be read. Read up to a limit; a UTF-8 BOM is dropped.</summary>
    public static async Task<string?> ReadTextAsync(IPluginContext ctx, AblageStore store, FileItem f, long version = 0, CancellationToken ct = default)
    {
        var ver = await store.VersionAsync(f.Id, version > 0 ? version : f.Version, ct);
        if (ver is null || !ctx.Files.IsValidName(ver.Store)) return null;
        await using var stream = await ctx.Files.OpenAsync(ver.Store, ct);
        if (stream is null) return null;
        var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0 && buffer.Length < MaxTextChars * 4L) buffer.Write(chunk, 0, n);
        var text = new UTF8Encoding(false, false).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        return Normalize(text);
    }

    /// <summary>Line ends as "\n", no NUL characters (a text file must stay a text file).</summary>
    public static string Normalize(string? text) => (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "");

    public sealed record SaveResult(FileItem? File, bool Changed, string? Error);

    /// <summary>
    /// Saves a document's text as its next version. <paramref name="baseVersion"/> = the version the writer started from (0 = do not check): when somebody
    /// saved in between, nothing is written and the answer says so — the writer keeps their text and can compare. An unchanged text writes nothing.
    /// </summary>
    public static async Task<SaveResult> SaveAsync(IPluginContext ctx, AblageStore store, Actor who, FileItem file, string text, long baseVersion, string note,
        CancellationToken ct = default)
    {
        text = Normalize(text);
        if (text.Length > MaxTextChars) return new(file, false, ctx.T("ablage.err.docTooLong", I(MaxTextChars)));
        if (!IsDoc(file)) return new(file, false, ctx.T("ablage.err.notDoc"));
        if (file.IsTrashed) return new(file, false, ctx.T("ablage.err.noFile"));
        var current = await ReadTextAsync(ctx, store, file, 0, ct);
        if (current is not null && current == text) return new(file, false, null);
        // the version is checked against the row as it is NOW, right before writing (the file was read at the start of the request; reading the
        // text took time) — two saves in the very same moment can still both pass, then both stay in the versions and the later one is current
        if (await store.FileAsync(file.Id, ct) is not { } now || now.IsTrashed) return new(file, false, ctx.T("ablage.err.noFile"));
        if (baseVersion > 0 && baseVersion != now.Version) return new(now, false, ctx.T("ablage.err.docChanged", I(now.Version), now.UpdatedName));
        var r = await WriteAsync(ctx, store, who, now.FolderId, now.Name, text, now, note, ct);
        return new(r.File ?? now, r.Error is null, r.Error);
    }

    /// <summary>
    /// The file name a title gives: <c>Titel.md</c>, cleaned and shortened exactly as an upload would (so the check for an existing name and the
    /// upload see the SAME name), a slash turned into a dash (a name keeps nothing before a slash: "Sitzung 2025/26" would become "26.md").
    /// </summary>
    public static string NameFor(IPluginContext ctx, string title)
    {
        var baseName = CleanName(Line(title, 120).Replace('/', '-').Replace('\\', '-')).TrimEnd('.');
        if (baseName.EndsWith(Ext, StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^Ext.Length].TrimEnd('.');
        if (baseName.Length == 0) baseName = ctx.T("ablage.doc.defaultName");
        return CleanName(baseName + Ext);
    }

    /// <summary>Makes a new document in a folder: its title becomes its file name (<c>Titel.md</c>) and its title. A name that exists already is refused (never a silent version).</summary>
    public static async Task<(FileItem? File, string? Error)> CreateAsync(IPluginContext ctx, AblageStore store, Actor who, long folderId, string title, string text,
        CancellationToken ct = default)
    {
        title = Line(title, 120);
        if (title.Length == 0) return (null, ctx.T("ablage.err.nameMissing"));
        var name = NameFor(ctx, title);
        var baseName = name[..^Ext.Length];
        if (await store.FileByNameAsync(folderId, name, ct) is not null) return (null, ctx.T("ablage.err.docExists", name));
        text = Normalize(text);
        if (text.Trim().Length == 0) text = "# " + title + "\n\n";
        if (text.Length > MaxTextChars) return (null, ctx.T("ablage.err.docTooLong", I(MaxTextChars)));
        var r = await WriteAsync(ctx, store, who, folderId, name, text, null, "", ct, "doc.create");
        if (r.Error is not null || r.File is null) return (null, r.Error ?? ctx.T("ablage.err.noFile"));
        if (title != baseName)
        {
            await store.Files.UpdateAsync(r.File.Id, new Dictionary<string, object?> { ["title"] = title }, ct);
            return (await store.FileAsync(r.File.Id, ct), null);
        }
        return (r.File, null);
    }

    private static async Task<AblageActions.UploadResult> WriteAsync(IPluginContext ctx, AblageStore store, Actor who, long folderId, string name, string text,
        FileItem? into, string note, CancellationToken ct, string createdAction = "upload")
    {
        var bytes = Encoding.UTF8.GetBytes(text.Length == 0 ? "\n" : text);   // an empty file would be refused as "empty"
        using var stream = new MemoryStream(bytes, writable: false);
        return await AblageActions.UploadAsync(ctx, store, who, folderId, name, stream, into, Line(note, 200), long.MaxValue, ct, createdAction);
    }

    // ---- PDF ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes the document as a PDF file beside it (<c>Name.pdf</c> in the same folder): a new file the first time, the next VERSION of that file after
    /// that — so the paper that went out stays in the history.
    /// </summary>
    public static async Task<AblageActions.UploadResult> StorePdfAsync(IPluginContext ctx, AblageStore store, Actor who, FileItem doc, CancellationToken ct = default)
    {
        var text = await ReadTextAsync(ctx, store, doc, 0, ct);
        if (text is null) return new(null, false, ctx.T("ablage.err.noVersion"));
        var pdf = await AblagePrint.DocumentAsync(ctx, doc, text, ct);
        using var stream = new MemoryStream(pdf, writable: false);
        var name = AblagePrint.StripExt(doc.Name) + ".pdf";
        return await AblageActions.UploadAsync(ctx, store, who, doc.FolderId, name, stream, null, ctx.T("ablage.note.fromDoc", I(doc.Version)), long.MaxValue, ct, "doc.pdf");
    }

    // ---- templates ------------------------------------------------------------------------------------------------------

    /// <summary>The templates a viewer may use: the documents in template folders they may read, by folder and name.</summary>
    public static async Task<IReadOnlyList<FileItem>> TemplatesAsync(AblageStore store, FolderTree tree, Viewer v, CancellationToken ct = default)
    {
        var list = new List<FileItem>();
        foreach (var f in tree.All.Where(f => f.Templates && !tree.IsGone(f.Id) && AblageRights.CanRead(tree, v, f.Id) == Access.Allowed))
            list.AddRange((await store.FilesInAsync(f.Id, ct)).Where(IsDoc));
        return list;
    }

    /// <summary>The text of a template with its placeholders filled; an unknown placeholder stays as it is.</summary>
    public static string Fill(IPluginContext ctx, string template, string title, string author, DateTime? nowUtc = null)
    {
        var now = Local(nowUtc ?? DateTime.UtcNow);
        var date = LongDate(ctx, now);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["datum"] = date, ["date"] = date,
            ["titel"] = title, ["title"] = title,
            ["jahr"] = now.Year.ToString(CultureInfo.InvariantCulture), ["year"] = now.Year.ToString(CultureInfo.InvariantCulture),
            ["uhrzeit"] = now.ToString("HH:mm", CultureInfo.InvariantCulture), ["time"] = now.ToString("HH:mm", CultureInfo.InvariantCulture),
            ["name"] = author, ["author"] = author,
            ["seite"] = ctx.Site.Name ?? "", ["site"] = ctx.Site.Name ?? ""
        };
        return System.Text.RegularExpressions.Regex.Replace(template ?? "", @"\{\{\s*([A-Za-z]+)\s*\}\}",
            m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }

    private static readonly string[] MonthsDe = { "Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember" };
    private static readonly string[] MonthsEn = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };

    /// <summary>"3. Dezember 2026" / "3 December 2026" — by hand: the image runs with invariant globalization.</summary>
    public static string LongDate(IPluginContext ctx, DateTime local) => En(ctx)
        ? local.Day.ToString(CultureInfo.InvariantCulture) + " " + MonthsEn[local.Month - 1] + " " + local.Year.ToString(CultureInfo.InvariantCulture)
        : local.Day.ToString(CultureInfo.InvariantCulture) + ". " + MonthsDe[local.Month - 1] + " " + local.Year.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Lays out the starter templates (minutes, invitation, circular) in a top-level folder "Vorlagen" that every signed-in member may read and only the back
    /// office may change. Only on the administrator's click; a starter whose name is there already is left alone, so a second click adds what is missing
    /// and never overwrites an edited template.
    /// </summary>
    public static async Task<(long FolderId, int Created)> CreateStartersAsync(IPluginContext ctx, AblageStore store, Actor who, CancellationToken ct = default)
    {
        var folderName = ctx.T("ablage.starter.folder");
        var tree = await store.TreeAsync(ct);
        var folder = tree.Children(0).FirstOrDefault(f => !f.IsTrashed && string.Equals(f.Name, folderName, StringComparison.OrdinalIgnoreCase));
        long folderId;
        if (folder is null)
        {
            var (id, problem) = await AblageActions.CreateFolderAsync(ctx, store, who, 0, folderName, ctx.T("ablage.starter.folderDescription"),
                new AblageActions.Rights(AblageRights.Members, "", AblageRights.None, ""), ct);
            if (problem is not null) return (0, 0);
            folderId = id;
        }
        else folderId = folder.Id;
        await AblageActions.SetTemplatesAsync(store, who, folderId, true, ct);
        var created = 0;
        foreach (var (title, text) in Starters(ctx))
        {
            if (await store.FileByNameAsync(folderId, CleanName(title) + Ext, ct) is not null) continue;
            var (file, _) = await CreateAsync(ctx, store, who, folderId, title, text, ct);
            if (file is not null) created++;
        }
        return (folderId, created);
    }

    /// <summary>The starter templates in the language of the request.</summary>
    public static IReadOnlyList<(string Title, string Text)> Starters(IPluginContext ctx) => En(ctx) ? StartersEn : StartersDe;

    private static readonly (string, string)[] StartersDe =
    {
        ("Protokoll", """
            # Protokoll der Vorstandssitzung

            **Datum:** {{datum}} \
            **Ort:** \
            **Beginn:** {{uhrzeit}} · **Ende:** \
            **Protokoll:** {{name}}

            ## Anwesend

            | Name | Funktion |
            | --- | --- |
            |  |  |

            ## Tagesordnung

            1. Begrüßung und Feststellung der Beschlussfähigkeit
            2. Genehmigung des letzten Protokolls
            3. Berichte
            4. Anträge
            5. Verschiedenes

            ## TOP 1 – Begrüßung

            ## TOP 2 – Genehmigung des letzten Protokolls

            ## Beschlüsse

            | Nr. | Beschluss | Ja | Nein | Enthaltung |
            | --- | --- | --- | --- | --- |
            | 1 |  |  |  |  |

            ## Aufgaben

            - [ ] Aufgabe – wer – bis wann

            ---

            Sitzungsleitung: ____________________ · Protokoll: ____________________
            """),
        ("Einladung", """
            # Einladung zur Mitgliederversammlung

            Liebe Mitglieder,

            hiermit laden wir euch herzlich zur ordentlichen Mitgliederversammlung ein.

            **Wann:** \
            **Wo:**

            ## Tagesordnung

            1. Begrüßung
            2. Bericht des Vorstands
            3. Kassenbericht und Bericht der Kassenprüfung
            4. Entlastung des Vorstands
            5. Wahlen
            6. Anträge
            7. Verschiedenes

            Anträge zur Tagesordnung bitte bis spätestens … schriftlich an den Vorstand.

            Mit freundlichen Grüßen \
            {{name}} \
            {{seite}}, {{datum}}
            """),
        ("Rundschreiben", """
            # {{titel}}

            {{seite}} · {{datum}}

            Liebe Mitglieder,

            …

            ## Termine

            -
            -

            Viele Grüße \
            {{name}}
            """)
    };

    private static readonly (string, string)[] StartersEn =
    {
        ("Minutes", """
            # Minutes of the board meeting

            **Date:** {{date}} \
            **Place:** \
            **Start:** {{time}} · **End:** \
            **Minutes taken by:** {{author}}

            ## Present

            | Name | Role |
            | --- | --- |
            |  |  |

            ## Agenda

            1. Welcome and quorum
            2. Approval of the last minutes
            3. Reports
            4. Motions
            5. Any other business

            ## Item 1 – Welcome

            ## Item 2 – Approval of the last minutes

            ## Resolutions

            | No. | Resolution | Yes | No | Abstentions |
            | --- | --- | --- | --- | --- |
            | 1 |  |  |  |  |

            ## Tasks

            - [ ] Task – who – by when

            ---

            Chair: ____________________ · Minutes: ____________________
            """),
        ("Invitation", """
            # Invitation to the general meeting

            Dear members,

            we cordially invite you to the annual general meeting.

            **When:** \
            **Where:**

            ## Agenda

            1. Welcome
            2. Report of the board
            3. Treasurer's report and auditors' report
            4. Discharge of the board
            5. Elections
            6. Motions
            7. Any other business

            Please send motions for the agenda to the board in writing by …

            Kind regards \
            {{author}} \
            {{site}}, {{date}}
            """),
        ("Newsletter", """
            # {{title}}

            {{site}} · {{date}}

            Dear members,

            …

            ## Dates

            -
            -

            Best regards \
            {{author}}
            """)
    };
}
