using System.Globalization;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Blog;

/// <summary>
/// The blog's operations for the cloud, MCP and the site's AI assistant: list, read, write, change and delete posts. Every write answers with
/// an <c>undo</c> — the operation that puts things back (the assistant journals it, its "Rückgängig" runs it) — and every body an AI sends goes
/// through the site's HTML cleaner (<see cref="IPluginSite.SanitizeHtml"/>), because posts are shown raw on the public site. A teaser is
/// stored as plain text: it is printed encoded everywhere, so markup or an entity from an AI would show as text.
/// <para>Languages: without <c>locale</c> everything works in the site's default language, exactly as the cloud's <c>post.create</c> always did.
/// <c>translationOf</c> (an id) makes the new post a translation of that one.</para>
/// </summary>
internal static class BlogOps
{
    public static readonly PluginOperationSpec List = new("post.list",
        "Blogbeiträge auflisten (neueste zuerst): id, Titel, Adresse, Sprache, veröffentlicht, Datum, Schlagwörter, Anriss. locale: nur diese Sprache.",
        """{"search"?: "text", "tag"?: "…", "locale"?: "en", "limit"?: 30}""", Writes: false);
    public static readonly PluginOperationSpec Read = new("post.read",
        "Einen Blogbeitrag vollständig lesen, mit Inhalt (HTML) und seinen Übersetzungen.", """{"id": 12} oder {"slug": "…", "locale"?: "en"}""", Writes: false);
    public static readonly PluginOperationSpec Create = new("post.create",
        "Neuen Blogbeitrag schreiben. contentHtml: Absätze, Überschriften (h2/h3), Listen, Links, Bilder aus der Mediathek. titleImage: url aus der Mediathek. " +
        "locale: Sprache des Beitrags (Standard: Hauptsprache der Website); translationOf: id des Beitrags, dessen Übersetzung dies ist.",
        """{"title": "…", "slug"?: "…", "excerpt"?: "kurzer Anriss", "contentHtml": "<p>…</p>", "tags"?: "A, B", "titleImage"?: "/uploads/…", "publish"?: true, "locale"?: "en", "translationOf"?: 12}""");
    public static readonly PluginOperationSpec Update = new("post.update",
        "Einen Blogbeitrag ändern; nicht genannte Felder bleiben.",
        """{"id": 12, "title"?, "slug"?, "excerpt"?, "contentHtml"?, "tags"?, "titleImage"?, "publish"?: true|false}""");
    public static readonly PluginOperationSpec Delete = new("post.delete", "Einen Blogbeitrag löschen.", """{"id": 12}""");
    public static readonly PluginOperationSpec Restore = new("post.restore", "Stellt einen Beitrag aus einer Rückgängig-Aufzeichnung wieder her.", Internal: true);

    private static JsonObject Answer(string status, string message, JsonNode? data = null, JsonNode? undo = null)
    {
        var o = new JsonObject { ["status"] = status, ["message"] = message };
        if (data is not null) o["data"] = data;
        if (undo is not null) o["undo"] = undo;
        return o;
    }

    private static JsonObject Undo(string name, JsonObject args) => new() { ["name"] = name, ["args"] = args };
    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToString()) : null;
    private static bool? Flag(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    private static long? Id(JsonObject o, string key) => o[key] is JsonValue v && (v.TryGetValue<long>(out var id) || long.TryParse(v.ToString(), out id)) ? id : null;

    /// <summary>A title picture is a library picture or an https address — never a script or data address.</summary>
    private static string? Image(string? url)
    {
        url = (url ?? "").Trim();
        return url.Length == 0 ? null : url.StartsWith("/uploads/", StringComparison.Ordinal) && !url.Contains("..") || url.StartsWith("https://", StringComparison.Ordinal) ? url : null;
    }

    /// <summary>The language an operation names, when the site publishes in it; otherwise the default one.</summary>
    private static string LocaleOf(IPluginContext ctx, JsonObject o) =>
        (Str(o, "locale") ?? "").Trim().ToLowerInvariant() is { Length: > 0 } l && BlogUrls.Publishes(ctx, l) ? l : BlogUrls.Default(ctx);

    private static JsonObject Short(IPluginContext ctx, BlogPost p) => new()
    {
        ["id"] = p.Id, ["title"] = p.Title, ["slug"] = p.Slug, ["url"] = BlogUrls.Post(ctx, p), ["locale"] = p.Locale, ["published"] = p.IsPublished,
        ["date"] = p.PublishedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["tags"] = p.Tags,
        ["excerpt"] = p.Excerpt.Length > 160 ? p.Excerpt[..160] + "…" : p.Excerpt,
    };

    /// <summary>Everything a post is — also what <c>post.restore</c> takes back. Gallery, attachments, source and the day it was written are
    /// in it too: the undo of a DELETE has no row left to take them from.</summary>
    private static JsonObject Full(IPluginContext ctx, BlogPost p) => new()
    {
        ["id"] = p.Id, ["title"] = p.Title, ["slug"] = p.Slug, ["url"] = BlogUrls.Post(ctx, p), ["published"] = p.IsPublished,
        ["publishedAt"] = p.PublishedAt.ToString("o", CultureInfo.InvariantCulture), ["tags"] = p.Tags, ["excerpt"] = p.Excerpt,
        ["contentHtml"] = p.ContentHtml, ["titleImage"] = p.TitleImage, ["locale"] = p.Locale, ["translationGroup"] = p.TranslationGroup,
        ["gallery"] = p.GalleryJson, ["galleryLayout"] = p.GalleryLayout, ["attachments"] = p.AttachmentsJson,
        ["sourceUrl"] = p.SourceUrl, ["sourceName"] = p.SourceName, ["createdAt"] = p.CreatedAt.ToString("o", CultureInfo.InvariantCulture),
    };

    private static async Task<BlogPost?> FindAsync(IPluginContext ctx, IDataTable posts, JsonObject o, CancellationToken ct)
    {
        if (Id(o, "id") is { } id) return await BlogStore.GetAsync(posts, id, ct);
        return Str(o, "slug") is { Length: > 0 } slug ? await BlogStore.BySlugAsync(posts, slug.Trim(), LocaleOf(ctx, o), ct) : null;
    }

    public static async Task<JsonNode?> ListAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? new JsonObject();
        var search = (Str(o, "search") ?? "").Trim();
        var tag = (Str(o, "tag") ?? "").Trim();
        var locale = (Str(o, "locale") ?? "").Trim().ToLowerInvariant();
        var limit = o["limit"] is JsonValue lv && lv.TryGetValue<int>(out var l) ? Math.Clamp(l, 1, 200) : 30;
        var all = await BlogStore.AllAsync(ctx.Data.Table("posts"), ct);
        var hits = all.Where(p => search.Length == 0 || p.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || p.Excerpt.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Where(p => tag.Length == 0 || BlogText.SplitTags(p.Tags).Contains(tag, StringComparer.OrdinalIgnoreCase))
            .Where(p => locale.Length == 0 || p.Locale == locale).ToList();
        return Answer("applied", $"{hits.Count} Beiträge", new JsonArray(hits.Take(limit).Select(p => (JsonNode)Short(ctx, p)).ToArray()));
    }

    public static async Task<JsonNode?> ReadAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var posts = ctx.Data.Table("posts");
        var p = await FindAsync(ctx, posts, args as JsonObject ?? new JsonObject(), ct);
        if (p is null) return Answer("failed", "Beitrag nicht gefunden.");
        var data = Full(ctx, p);
        data["translations"] = new JsonArray((await BlogStore.TranslationsAsync(posts, p.TranslationGroup, ct)).Where(t => t.Id != p.Id)
            .Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["locale"] = t.Locale, ["title"] = t.Title, ["url"] = BlogUrls.Post(ctx, t) }).ToArray());
        return Answer("applied", p.Title, data);
    }

    /// <summary>Add-only by address: a post whose address exists in its language is skipped, never overwritten.</summary>
    public static async Task<JsonNode?> CreateAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var title = (Str(o, "title") ?? "").Trim();
        var slug = PluginText.Slugify(Str(o, "slug") ?? title);
        var publish = Flag(o, "publish") ?? Flag(o, "published") ?? true;
        if (string.IsNullOrWhiteSpace(title)) return Answer("failed", ctx.T("blog.noTitle"));
        if (string.IsNullOrWhiteSpace(slug)) return Answer("failed", ctx.T("blog.noSlug"));
        var posts = ctx.Data.Table("posts");
        // A language named but not published here is refused — written into the default language instead, a French text would stand on the German blog.
        if ((Str(o, "locale") ?? "").Trim().ToLowerInvariant() is { Length: > 0 } asked && !BlogUrls.Publishes(ctx, asked))
            return Answer("failed", ctx.T("blog.localeOff", asked));
        var locale = LocaleOf(ctx, o);
        if (await BlogStore.SlugTakenAsync(posts, slug, locale, 0, ct)) return Answer("skipped-exists", ctx.T("blog.exists", slug));

        // A translation joins the original's group (the original gets one if it had none yet); one post per language and group.
        var group = "";
        if (Id(o, "translationOf") is { } of)
        {
            if (await BlogStore.GetAsync(posts, of, ct) is not { } original) return Answer("failed", ctx.T("blog.notFound"));
            if (original.Locale == locale) return Answer("failed", ctx.T("blog.translation.sameLocale"));
            group = await EnsureGroupAsync(posts, original, ct);
            if ((await BlogStore.TranslationsAsync(posts, group, ct)).Any(t => t.Locale == locale)) return Answer("skipped-exists", ctx.T("blog.translation.exists", locale));
        }

        var post = new BlogPost
        {
            Title = title, Slug = slug,
            Excerpt = BlogText.PlainLine(Str(o, "excerpt")),
            ContentHtml = ctx.Site.SanitizeHtml(Str(o, "contentHtml")),
            Tags = BlogText.NormalizeTags(Str(o, "tags")),
            TitleImage = Image(Str(o, "titleImage")),
            Locale = locale, IsPublished = publish, PublishedAt = DateTime.UtcNow, TranslationGroup = group
        };
        var id = await BlogStore.SaveAsync(posts, post, ct);
        return Answer("applied", ctx.T("blog.created", slug, ctx.T(publish ? "blog.createdPublished" : "blog.createdDraft")),
            new JsonObject { ["id"] = id, ["url"] = BlogUrls.Post(ctx, post) }, Undo("post.delete", new JsonObject { ["id"] = id }));
    }

    /// <summary>The post's translation group, given one (and saved) when it has none yet.</summary>
    internal static async Task<string> EnsureGroupAsync(IDataTable posts, BlogPost p, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(p.TranslationGroup)) return p.TranslationGroup;
        var group = BlogStore.NewGroup();
        await posts.UpdateAsync(p.Id, new Dictionary<string, object?> { ["TranslationGroup"] = group }, ct);
        return group;
    }

    public static async Task<JsonNode?> UpdateAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var posts = ctx.Data.Table("posts");
        if (await FindAsync(ctx, posts, o, ct) is not { } p) return Answer("failed", "Beitrag nicht gefunden.");
        var before = Full(ctx, p);
        var slug = p.Slug;
        if (Str(o, "slug") is { } s)
        {
            slug = PluginText.Slugify(s);
            if (slug.Length == 0) return Answer("failed", ctx.T("blog.noSlug"));
            if (await BlogStore.SlugTakenAsync(posts, slug, p.Locale, p.Id, ct)) return Answer("failed", ctx.T("blog.exists", slug));
        }
        var title = Str(o, "title")?.Trim();
        if (title is { Length: 0 }) return Answer("failed", ctx.T("blog.noTitle"));
        var image = p.TitleImage;
        if (o.ContainsKey("titleImage")) image = Image(Str(o, "titleImage"));
        var published = Flag(o, "publish") ?? Flag(o, "published") ?? p.IsPublished;
        var changed = p with
        {
            Title = title ?? p.Title, Slug = slug,
            Excerpt = Str(o, "excerpt") is { } ex ? BlogText.PlainLine(ex) : p.Excerpt,
            ContentHtml = Str(o, "contentHtml") is { } ch ? ctx.Site.SanitizeHtml(ch) : p.ContentHtml,
            Tags = Str(o, "tags") is { } tg ? BlogText.NormalizeTags(tg) : p.Tags,
            TitleImage = image, IsPublished = published,
            PublishedAt = published && !p.IsPublished ? DateTime.UtcNow : p.PublishedAt, UpdatedAt = DateTime.UtcNow,
        };
        await BlogStore.SaveAsync(posts, changed, ct);
        return Answer("applied", $"Beitrag „{title ?? p.Title}“ geändert.", new JsonObject { ["id"] = p.Id, ["url"] = BlogUrls.Post(ctx, changed) },
            Undo("post.restore", before));
    }

    public static async Task<JsonNode?> DeleteAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var posts = ctx.Data.Table("posts");
        if (await FindAsync(ctx, posts, args as JsonObject ?? new JsonObject(), ct) is not { } p) return Answer("failed", "Beitrag nicht gefunden.");
        await posts.DeleteAsync(p.Id, ct);
        return Answer("applied", $"Beitrag „{p.Title}“ gelöscht.", null, Undo("post.restore", Full(ctx, p)));
    }

    /// <summary>Puts a post back as it was (undo of a change or a delete). INTERNAL: it writes what the journal recorded, unsanitised — an
    /// admin's own post may carry markup the AI filter would strip, and an undo must not lose it.</summary>
    public static async Task<JsonNode?> RestoreAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var posts = ctx.Data.Table("posts");
        var id = o["id"] is JsonValue v && v.TryGetValue<long>(out var i) ? i : 0;
        var slug = Str(o, "slug") ?? "";
        var locale = Str(o, "locale") ?? BlogUrls.Default(ctx);
        static DateTime? When(string? s) => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
        // The row as it is now: by id, else by address — an undo of a delete brought the post back under a NEW id, and an older undo of the
        // same post must find it there. But only when it provably IS that post (the day it was written, which the record carries and the
        // delete's undo put back): another post may have taken the free address meanwhile, and it must never be overwritten.
        var existing = id > 0 ? await BlogStore.GetAsync(posts, id, ct) : null;
        if (existing is null && slug.Length > 0 && await BlogStore.BySlugAsync(posts, slug, locale, ct) is { } atAddress)
        {
            if (When(Str(o, "createdAt")) is not { } written || Math.Abs((atAddress.CreatedAt - written).TotalSeconds) >= 1)
                return Answer("failed", $"Die Adresse „{slug}“ gehört inzwischen einem anderen Beitrag – nichts geändert.");
            existing = atAddress;
        }
        var post = new BlogPost
        {
            Id = existing?.Id ?? 0, Title = Str(o, "title") ?? "", Slug = slug, Excerpt = Str(o, "excerpt") ?? "",
            ContentHtml = Str(o, "contentHtml") ?? "", Tags = Str(o, "tags") ?? "", TitleImage = Str(o, "titleImage"),
            Locale = locale, IsPublished = Flag(o, "published") ?? false, PublishedAt = When(Str(o, "publishedAt")) ?? DateTime.UtcNow,
            // what a record written before these fields were journalled does not carry is taken from the row, as before
            AttachmentsJson = Str(o, "attachments") ?? existing?.AttachmentsJson ?? "[]", GalleryJson = Str(o, "gallery") ?? existing?.GalleryJson ?? "[]",
            GalleryLayout = BlogStore.NormaliseGalleryLayout(Str(o, "galleryLayout") ?? existing?.GalleryLayout),
            SourceUrl = o.ContainsKey("sourceUrl") ? Str(o, "sourceUrl") : existing?.SourceUrl,
            SourceName = o.ContainsKey("sourceName") ? Str(o, "sourceName") : existing?.SourceName,
            CreatedAt = When(Str(o, "createdAt")) ?? existing?.CreatedAt ?? DateTime.UtcNow,
            TranslationGroup = Str(o, "translationGroup") ?? existing?.TranslationGroup ?? "",
        };
        await BlogStore.SaveAsync(posts, post, ct);
        return Answer("applied", $"Beitrag „{post.Title}“ wiederhergestellt.");
    }
}
