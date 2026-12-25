using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MatCMS.Content;
using MatCMS.Data;
using MatCMS.Models;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Services;

/// <summary>
/// Backup &amp; Restore of the site. A backup is a ZIP containing <c>content.json</c>
/// (Templates, Pages incl. ContentBlocks, Menu items, Settings, contact submissions, Plugins) and,
/// optionally, an <c>assets/</c> folder with the uploaded media (appdata/uploads) plus a
/// <c>plugin-assets/{key}/</c> folder per plugin with the files uploaded into that plugin.
/// Admin users (incl. password hashes) are an OPT-IN section (off by default) — sensitive, meant for
/// full migrations; on restore they UPSERT by username so the current admin can't be locked out.
/// Plugins UPSERT by <c>Key</c> and come back switched on or off exactly as in the backup (see the import below).
/// On restore, only the sections present are replaced; missing sections/assets are left untouched.
/// Legacy plain-JSON backups are also accepted.
/// </summary>
public class ContentTransferService
{
    private const int CurrentVersion = 2;

    private readonly AppDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly PluginRunner _plugins;
    private readonly MatCMS.Services.Plugins.PluginDataService _pluginData;

    public ContentTransferService(AppDbContext db, IWebHostEnvironment env, PluginRunner plugins, MatCMS.Services.Plugins.PluginDataService pluginData)
    {
        _db = db;
        _env = env;
        _plugins = plugins;
        _pluginData = pluginData;
    }

    private static readonly JsonSerializerOptions WriteOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions ReadOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] AllowedAssetExtensions =
        [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg",
         ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".zip"];

    /// <summary>Which sections to include in a backup.</summary>
    public sealed class BackupOptions
    {
        public bool Templates { get; set; } = true;
        public bool Pages { get; set; } = true;
        public bool Menus { get; set; } = true;
        public bool Settings { get; set; } = true;
        public bool Submissions { get; set; } = true;
        public bool Forms { get; set; } = true;
        public bool Assets { get; set; } = true;
        /// <summary>User-authored plugins (code + further script files + config). ON by default: a plugin
        /// only exists in this database, so a backup without it is the one thing a nightly backup cannot
        /// bring back.</summary>
        public bool Plugins { get; set; } = true;
        /// <summary>
        /// The files uploaded into the plugins' own asset folders (<c>appdata/plugin-assets/{Key}/</c>).
        /// ON by default, because a restored plugin without its images and stylesheets is a plugin that
        /// looks installed and renders broken.
        /// <para>Its OWN switch, next to the other sections rather than folded into "Plugins": these are
        /// binaries and can make a backup noticeably bigger, backups sit unencrypted in the cloud volume
        /// and there is a per-instance storage quota. Anything that can grow a backup has to be
        /// switchable where everything else about a backup is decided — not ride along quietly.</para>
        /// </summary>
        public bool PluginAssets { get; set; } = true;
        /// <summary>Admin users incl. password hashes. OFF by default — sensitive; only for full migrations.</summary>
        public bool Users { get; set; } = false;
        /// <summary>
        /// The site's member accounts (<see cref="SiteMember"/> — the guest area, a shop's customers, a club's members) WITH their numbers, and the
        /// role names they hold. ON by default: plugin data refers to accounts by number (orders, a club's member area, forum posts, a guest area),
        /// and a backup without the accounts, restored into another site, made those numbers point at whoever got them there next — a guest opened
        /// another household's photos. Password hashes ride along (never a password), one-time links (confirmation, reset) do not.
        /// </summary>
        public bool Members { get; set; } = true;

        /// <summary>
        /// Granular selection within a section (non-empty = only these items; null/empty = the whole
        /// section). Restore treats such a backup as "partial" and upserts the items by their key
        /// instead of replacing the whole table.
        /// </summary>
        public List<string>? TemplateNames { get; set; } // by template Name
        public List<string>? PageKeys { get; set; }      // by "slug|locale" (see PageKey)
        public List<string>? FormSlugs { get; set; }     // by form Slug

        public bool Any => Templates || Pages || Menus || Settings || Submissions || Forms || Assets
                           || Plugins || PluginAssets || Users || Members;
    }

    /// <summary>Stable identity of a page for granular backup/restore: slug + content locale.</summary>
    public static string PageKey(string? slug, string? locale) =>
        $"{(slug ?? "").Trim()}|{(string.IsNullOrWhiteSpace(locale) ? Localizer.DefaultCulture : locale!.Trim())}";

    /// <summary>What a backup file contains — shown before a restore so nothing is overwritten blind.</summary>
    public sealed class BackupInfo
    {
        public string? ExportedAtUtc { get; set; }
        public int Version { get; set; }
        public List<string> TemplateNames { get; set; } = new();
        public int Pages { get; set; }
        public int Menus { get; set; }
        public int MenuItems { get; set; }
        public int Settings { get; set; }
        public int Submissions { get; set; }
        public int Forms { get; set; }
        public int Media { get; set; }
        public int Components { get; set; }
        public int Plugins { get; set; }
        public int Users { get; set; }
        /// <summary>Member accounts in the backup (0 for a backup from before they were carried).</summary>
        public int Members { get; set; }
        public bool HasAssets { get; set; }
        /// <summary>How many plugin-asset files the ZIP carries. Shown before a restore like every other
        /// section — a number nobody sees is a section that gets restored blind.</summary>
        public int PluginAssets { get; set; }
        // True when that section restores as a per-item UPSERT (others survive); false = replace-all.
        public bool TemplatesPartial { get; set; }
        public bool PagesPartial { get; set; }
        public bool FormsPartial { get; set; }
    }

    private string UploadsDir => StoragePaths.Uploads(_env);
    private string PluginAssetsDir => StoragePaths.PluginAssets(_env);
    private string PluginFilesRoot => StoragePaths.PluginFiles(_env);

    /// <summary>Where a plugin's PRIVATE files (product downloads, invoices) live inside the ZIP: <c>plugin-files/{key}/{path}</c>, the shape they have on disk.
    /// They ride on the same switch as the plugin uploads (<see cref="BackupOptions.PluginAssets"/>): both are the binaries a restored plugin needs, and a
    /// shop restored without its downloads looks complete and delivers nothing.</summary>
    private const string PluginFilesFolder = "plugin-files/";

    /// <summary>
    /// Folder the plugins' uploaded files live under inside the ZIP — one level deeper than the media,
    /// because they belong to a plugin: <c>plugin-assets/{key}/{file}</c>, the same shape as on disk.
    /// <para>Deliberately the same MECHANISM as <c>assets/</c> and not a second one: entries in the same
    /// zip, an extension allow-list, and "restore what is in the file, leave the rest alone". What
    /// differs is only the allow-list — the plugin one from <c>PluginBundle</c>, which excludes SVG
    /// because a plugin asset is served from the site's own origin.</para>
    /// </summary>
    private const string PluginAssetFolder = "plugin-assets/";

    /// <summary>Folder of the native plugins' compiled files inside the backup ZIP:
    /// <c>plugins-native/{key}/{version}/{path under src/}</c>.</summary>
    private const string NativePluginFolder = "plugins-native/";

    /// <summary>
    /// Writes a ZIP backup (content.json + optional assets/) to <paramref name="output"/> while it is being built.
    /// <para>There is deliberately no version that returns the bytes. It used to be one: a site's media was packed into a
    /// growing buffer and copied once more at the end, so 300 MB of pictures cost 1.4 GB of memory — and the process kept
    /// it until its next restart, because nothing asked for memory afterwards. With many sites on one server that took
    /// the whole server down. <paramref name="output"/> is a FILE (see <see cref="BackupManager"/>).</para>
    /// </summary>
    public async Task ExportAsync(Stream output, BackupOptions options, string? exportedAtUtc = null)
    {
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            await WriteContentAsync(zip, options, exportedAtUtc);

            if (options.Assets && Directory.Exists(UploadsDir))
            {
                foreach (var file in Directory.GetFiles(UploadsDir))
                {
                    var name = Path.GetFileName(file);
                    var entry = zip.CreateEntry("assets/" + name, CompressionLevel.Optimal);
                    await using var es = entry.Open();
                    await using var fs = File.OpenRead(file);
                    await fs.CopyToAsync(es);
                }
            }

            // The compiled files of NATIVE plugins, with the plugin rows (options.Plugins): a row without its DLLs is a
            // shell that looks complete and does nothing — the same trap as a script that `#load`s files the backup left
            // out. Only the version the row names; one folder per key and version, as on disk.
            if (options.Plugins)
            {
                foreach (var p in await _db.Plugins.AsNoTracking().Where(p => p.Kind == PluginKind.Native).ToListAsync())
                {
                    var src = StoragePaths.PluginSrc(_env, p.Key, p.Version);
                    if (!Directory.Exists(src)) continue;
                    foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                    {
                        var rel = MatCMS.Shared.PluginBundle.NormalizeSourcePath(Path.GetRelativePath(src, file));
                        if (rel is null) continue;
                        var entry = zip.CreateEntry(NativePluginFolder + StoragePaths.SafeSegment(p.Key) + "/"
                            + StoragePaths.SafeSegment(p.Version) + "/" + rel, CompressionLevel.Optimal);
                        await using var es = entry.Open();
                        await using var fs = File.OpenRead(file);
                        await fs.CopyToAsync(es);
                    }
                }
            }

            // The plugins' own uploaded files. One folder per plugin key, exactly as on disk — the key
            // has to travel, or a restore would not know which plugin a stylesheet belongs to.
            // A plugin's private files (product downloads …), every level of its folder.
            if (options.PluginAssets && Directory.Exists(PluginFilesRoot))
            {
                foreach (var pluginDir in Directory.GetDirectories(PluginFilesRoot))
                {
                    var key = Path.GetFileName(pluginDir);
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    foreach (var file in Directory.EnumerateFiles(pluginDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(pluginDir, file).Replace('\\', '/');
                        if (rel.EndsWith(".part", StringComparison.Ordinal)) continue;     // a download still being written
                        var entry = zip.CreateEntry(PluginFilesFolder + key + "/" + rel, CompressionLevel.Optimal);
                        await using var es = entry.Open();
                        await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        await fs.CopyToAsync(es);
                    }
                }
            }

            if (options.PluginAssets && Directory.Exists(PluginAssetsDir))
            {
                foreach (var pluginDir in Directory.GetDirectories(PluginAssetsDir))
                {
                    var key = Path.GetFileName(pluginDir);
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    foreach (var file in Directory.GetFiles(pluginDir))
                    {
                        var entry = zip.CreateEntry(
                            PluginAssetFolder + key + "/" + Path.GetFileName(file), CompressionLevel.Optimal);
                        await using var es = entry.Open();
                        await using var fs = File.OpenRead(file);
                        await fs.CopyToAsync(es);
                    }
                }
            }
        }
        await output.FlushAsync();
    }

    /// <summary>content.json — in a method of its own, so the whole site's texts are free again before the media is packed.
    /// UTF-8 with a BOM, as it always was (docs/api/README.md promises it to whoever edits a backup by hand).</summary>
    private async Task WriteContentAsync(ZipArchive zip, BackupOptions options, string? exportedAtUtc)
    {
        var dto = await BuildContentAsync(options, exportedAtUtc);
        await using var entry = zip.CreateEntry("content.json", CompressionLevel.Optimal).Open();
        await entry.WriteAsync(Encoding.UTF8.GetPreamble());
        await JsonSerializer.SerializeAsync(entry, dto, WriteOpts);
    }

    /// <summary>How many bytes of files a backup with these options packs — media hardly shrinks, so this is about the size
    /// of the ZIP. Lets <see cref="BackupManager"/> look at the free space BEFORE it writes. Only a hint, so nothing in it may
    /// stop a backup: a folder nobody may read is left out, a file deleted this moment counts nothing.</summary>
    public long EstimateFileBytes(BackupOptions options)
    {
        static long Size(FileInfo f) { try { return f.Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } }
        static long Sum(string dir, bool deep) => Directory.Exists(dir)
            ? new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true, AttributesToSkip = 0 }).Sum(Size)
            : 0;
        return (options.Assets ? Sum(UploadsDir, deep: false) : 0)
             + (options.PluginAssets ? Sum(PluginFilesRoot, deep: true) + Sum(PluginAssetsDir, deep: true) : 0);
    }

    private async Task<TransferDto> BuildContentAsync(BackupOptions options, string? exportedAtUtc)
    {
        var dto = new TransferDto
        {
            Version = CurrentVersion,
            ExportedAtUtc = exportedAtUtc ?? DateTime.UtcNow.ToString("o"),
            TemplatesPartial = options.Templates && options.TemplateNames is { Count: > 0 },
            PagesPartial = options.Pages && options.PageKeys is { Count: > 0 },
            FormsPartial = options.Forms && options.FormSlugs is { Count: > 0 }
        };

        if (options.Templates)
        {
            var tplQuery = await _db.Templates.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            if (options.TemplateNames is { Count: > 0 })
            {
                var wanted = new HashSet<string>(options.TemplateNames, StringComparer.OrdinalIgnoreCase);
                tplQuery = tplQuery.Where(t => wanted.Contains(t.Name)).ToList();
            }
            // Attached files, grouped by template — carried in the backup (bytes and all) so a self-hosted
            // script/font is not lost on restore. Only for the templates actually being exported.
            var exportIds = tplQuery.Select(t => t.Id).ToHashSet();
            var assetsByTpl = (await _db.TemplateAssets.AsNoTracking()
                    .Where(a => exportIds.Contains(a.TemplateId)).ToListAsync())
                .GroupBy(a => a.TemplateId)
                .ToDictionary(g => g.Key, g => g.ToList());
            dto.Templates = tplQuery
                .Select(t => new TemplateDto
                {
                    Name = t.Name, IsActive = t.IsActive, AccentColor = t.AccentColor,
                    HeadingFont = t.HeadingFont, BodyFont = t.BodyFont, ButtonStyle = t.ButtonStyle,
                    SecondaryColor = t.SecondaryColor, HeadingColor = t.HeadingColor, TextColor = t.TextColor,
                    BackgroundColor = t.BackgroundColor, AltBackground = t.AltBackground,
                    ContainerWidth = t.ContainerWidth, ButtonRadius = t.ButtonRadius,
                    HeaderBackground = t.HeaderBackground, HeaderTextColor = t.HeaderTextColor, HeaderPadding = t.HeaderPadding,
                    CustomCss = t.CustomCss, CustomJs = t.CustomJs, LayoutHtml = t.LayoutHtml,
                    LoginHtml = t.LoginHtml,
                    Assets = assetsByTpl.TryGetValue(t.Id, out var al)
                        ? al.Select(a => new TemplateAssetDto
                        {
                            Name = a.Name, ContentType = a.ContentType, Base64 = Convert.ToBase64String(a.Bytes)
                        }).ToList()
                        : null,
                    MenuMapJson = t.MenuMapJson,
                    ParametersJson = t.ParametersJson, ParamValuesJson = t.ParamValuesJson,
                    SchemaVersion = t.SchemaVersion, PartsJson = t.PartsJson
                }).ToList();

            // Component-designer components travel with the full template section, but not when the
            // user narrowed the export to specific templates (then they want just those templates).
            if (options.TemplateNames is null or { Count: 0 })
            {
                dto.Components = (await _db.Components.AsNoTracking().OrderBy(c => c.Name).ToListAsync())
                    .Select(c => new ComponentDto
                    {
                        Type = c.Type, Name = c.Name, Description = c.Description,
                        FieldsJson = c.FieldsJson, TemplateHtml = c.TemplateHtml, CreatedAt = c.CreatedAt
                    }).ToList();
            }
        }

        if (options.Pages)
        {
            var pages = await _db.Pages.AsNoTracking().Include(p => p.Blocks).OrderBy(p => p.Id).ToListAsync();
            if (options.PageKeys is { Count: > 0 })
            {
                var wanted = new HashSet<string>(options.PageKeys, StringComparer.OrdinalIgnoreCase);
                pages = pages.Where(p => wanted.Contains(PageKey(p.Slug, p.Locale))).ToList();
            }
            // Resolve a page's TemplateId to the template NAME for the export (ids shift on restore).
            var tplNameById = await _db.Templates.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name);
            dto.Pages = pages.Select(p => new PageDto
            {
                Title = p.Title, Slug = p.Slug, NavLabel = p.NavLabel,
                Locale = p.Locale, TranslationGroup = p.TranslationGroup,
                IsPublished = p.IsPublished, ShowInNav = p.ShowInNav, ShowInFooter = p.ShowInFooter,
                NavOrder = p.NavOrder, FooterOrder = p.FooterOrder, MetaDescription = p.MetaDescription,
                CustomCss = p.CustomCss,
                TemplateName = p.TemplateId is int tid && tplNameById.TryGetValue(tid, out var tn) ? tn : null,
                Access = p.Access, RequiredRole = p.RequiredRole, TemplateParamsJson = p.TemplateParamsJson,
                OwnerPlugin = p.OwnerPlugin, PluginRole = p.PluginRole,
                CreatedAt = p.CreatedAt, UpdatedAt = p.UpdatedAt,
                // Preserve the block hierarchy: top-level blocks with their children nested inside.
                Blocks = BuildBlockDtos(p.Blocks, null)
            }).ToList();
        }

        if (options.Menus)
        {
            dto.Menus = (await _db.Menus.AsNoTracking().OrderBy(m => m.SortOrder).ThenBy(m => m.Id).ToListAsync())
                .Select(m => new MenuDto { Key = m.Key, Name = m.Name, SortOrder = m.SortOrder, BuiltIn = m.BuiltIn })
                .ToList();
            dto.MenuItems = (await _db.MenuItems.AsNoTracking().OrderBy(m => m.Menu).ThenBy(m => m.SortOrder).ToListAsync())
                .Select(m => new MenuItemDto
                {
                    Id = m.Id, ParentId = m.ParentId,
                    Menu = m.Menu, Label = m.Label, Url = m.Url, SortOrder = m.SortOrder,
                    OpenInNewTab = m.OpenInNewTab, Locale = m.Locale, Icon = m.Icon, Visibility = m.Visibility
                }).ToList();
        }

        if (options.Settings)
        {
            // The site's own AI connection (API key, ChatGPT sign-in) stays with this installation: encrypted with its keys, and a
            // ChatGPT refresh token copied elsewhere would kill the sign-in here on its first renewal.
            dto.Settings = (await _db.SiteSettings.AsNoTracking().OrderBy(s => s.Key).ToListAsync())
                .Where(s => !SettingKeys.NotInBackup(s.Key))   // nor the maintenance PIN's hash (a short PIN is guessed offline)
                .Select(s => new SettingDto { Key = s.Key, Value = s.Value }).ToList();
        }

        if (options.Submissions)
        {
            dto.Submissions = (await _db.ContactSubmissions.AsNoTracking().OrderBy(s => s.Id).ToListAsync())
                .Select(s => new SubmissionDto
                {
                    Name = s.Name, Email = s.Email, Category = s.Category,
                    Message = s.Message, IsRead = s.IsRead, CreatedAt = s.CreatedAt
                }).ToList();
        }

        if (options.Forms)
        {
            var forms = await _db.Forms.AsNoTracking().OrderBy(f => f.Id).ToListAsync();
            if (options.FormSlugs is { Count: > 0 })
            {
                var wanted = new HashSet<string>(options.FormSlugs, StringComparer.OrdinalIgnoreCase);
                forms = forms.Where(f => wanted.Contains(f.Slug)).ToList();
            }
            dto.Forms = forms.Select(f => new FormDto
            {
                Name = f.Name, Slug = f.Slug, DefinitionJson = f.DefinitionJson, CreatedAt = f.CreatedAt,
                SuccessMessage = f.SuccessMessage, SubmitLabel = f.SubmitLabel,
                NotifyEnabled = f.NotifyEnabled, NotifyJson = f.NotifyJson
            }).ToList();

            var idToSlug = forms.ToDictionary(f => f.Id, f => f.Slug);
            var subs = await _db.FormSubmissions.AsNoTracking().OrderBy(s => s.Id).ToListAsync();
            dto.FormSubmissions = subs
                .Where(s => idToSlug.ContainsKey(s.FormId))
                .Select(s => new FormSubmissionDto
                {
                    FormSlug = idToSlug[s.FormId], DataJson = s.DataJson, IsRead = s.IsRead, CreatedAt = s.CreatedAt
                }).ToList();
        }

        // Media-library records travel with the asset files.
        if (options.Assets)
        {
            // Everything a picture carries besides its file: the focal point (it used to be left out, so every restore put the
            // subject of every cropped picture back in the middle), the edit and its original, the size, and — by URL, ids are
            // renumbered on import — the picture a copy was made from.
            var allMedia = await _db.Media.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
            var urlOf = allMedia.ToDictionary(m => m.Id, m => m.Url);
            dto.Media = allMedia
                .Select(m => new MediaDto
                {
                    Url = m.Url, FileName = m.FileName, Alt = m.Alt, Tags = m.Tags,
                    ContentType = m.ContentType, SizeBytes = m.SizeBytes, SortOrder = m.SortOrder, CreatedAt = m.CreatedAt,
                    FocalX = m.FocalX, FocalY = m.FocalY, CropJson = m.CropJson, OriginalUrl = m.OriginalUrl, Width = m.Width, Height = m.Height,
                    SourceUrl = m.SourceMediaId is int sid && urlOf.TryGetValue(sid, out var su) ? su : null,
                }).ToList();
        }

        // Blog posts travel with the full Pages section (not a granular page subset).
        if (options.Pages && (options.PageKeys is null || options.PageKeys.Count == 0))
        {
            // The posts are a CORE table (the blog plugin adopts it): read here without the plugin, so a backup carries them whether the
            // blog is installed, switched off or gone. Same fields as ever — a backup keeps its shape (TranslationGroup is new and optional).
            dto.Posts = (await (await PostsTable.EnsureAsync(_pluginData, _db)).QueryAsync(
                    MatCMS.Plugin.DataQuery.Everything.OrderBy("PublishedAt", descending: true).OrderBy("Id")))
                .Select(r => new PostDto
                {
                    Title = r.Text("Title"), Slug = r.Text("Slug"), TitleImage = r.IsNull("TitleImage") ? null : r.Text("TitleImage"),
                    Excerpt = r.Text("Excerpt"), ContentHtml = r.Text("ContentHtml"), Tags = r.Text("Tags"),
                    AttachmentsJson = r.Text("AttachmentsJson") is { Length: > 0 } a ? a : "[]",
                    GalleryJson = r.Text("GalleryJson") is { Length: > 0 } g ? g : "[]",
                    GalleryLayout = PostsTable.NormaliseGalleryLayout(r.Text("GalleryLayout")),
                    SourceUrl = r.IsNull("SourceUrl") ? null : r.Text("SourceUrl"), SourceName = r.IsNull("SourceName") ? null : r.Text("SourceName"),
                    Locale = r.Text("Locale") is { Length: > 0 } l ? l : "de", IsPublished = r.Bool("IsPublished"),
                    PublishedAt = r.Timestamp("PublishedAt") ?? DateTime.UtcNow, CreatedAt = r.Timestamp("CreatedAt") ?? DateTime.UtcNow,
                    UpdatedAt = r.Timestamp("UpdatedAt") ?? DateTime.UtcNow,
                    TranslationGroup = r.Text("TranslationGroup") is { Length: > 0 } tg ? tg : null
                }).ToList();
        }

        // Plugins. Their code lives NOWHERE but this database — no file on disk, no image layer — so a
        // backup that leaves them out makes a deleted plugin unrecoverable however many nightly copies
        // exist. FilesJson travels with Code: a plugin whose entry file `#load`s further script files
        // would otherwise come back as a broken shell that still looks complete.
        if (options.Plugins)
        {
            var pluginRows = await _db.Plugins.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            // The tables a plugin keeps its data in travel with it: without them a restore brings back a shop with no products.
            var pluginData = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in pluginRows)
            {
                var tables = await _pluginData.ExportAsync(_db, p.Key);
                if (tables.Count > 0) pluginData[p.Key] = tables.ToJsonString();
            }
            dto.Plugins = pluginRows
                .Select(p => new PluginDto
                {
                    DataJson = pluginData.GetValueOrDefault(p.Key),
                    Key = p.Key, Name = p.Name, Description = p.Description,
                    Version = p.Version, DataVersion = p.DataVersion,
                    Code = p.Code, FilesJson = p.FilesJson, MappingJson = p.MappingJson,
                    ConfigJson = p.ConfigJson,
                    Kind = PluginKind.Normalize(p.Kind), Entry = p.Entry, Sha256 = p.Sha256, Api = p.Api, CodeSignature = p.CodeSignature,
                    Enabled = p.Enabled, CreatedAt = p.CreatedAt
                }).ToList();
        }

        // Admin users (opt-in) — includes password hashes; only for full migrations.
        if (options.Users)
        {
            dto.Users = (await _db.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync())
                .Select(u => new UserDto
                {
                    Username = u.Username, PasswordHash = u.PasswordHash, Role = u.Role,
                    DisplayName = u.DisplayName, Email = u.Email, CreatedAt = u.CreatedAt,
                    TwoFactorEnabled = u.TwoFactorEnabled, TotpSecret = u.TotpSecret, RecoveryCodes = u.RecoveryCodes
                }).ToList();
        }

        if (options.Members)
        {
            dto.Members = (await _db.SiteMembers.AsNoTracking().OrderBy(m => m.Id).ToListAsync())
                .Select(m => new MemberDto
                {
                    Id = m.Id, Username = m.Username, DisplayName = m.DisplayName, PasswordHash = m.PasswordHash, RolesCsv = m.RolesCsv,
                    IsActive = m.IsActive, CreatedAt = m.CreatedAt, Email = m.Email, EmailConfirmedAt = m.EmailConfirmedAt,
                    TwoFactorEnabled = m.TwoFactorEnabled, TotpSecret = m.TotpSecret, RecoveryCodes = m.RecoveryCodes
                }).ToList();
            dto.MemberRoles = await _db.SiteRoles.AsNoTracking().OrderBy(r => r.Name).Select(r => r.Name).ToListAsync();
        }

        return dto;
    }

    /// <summary>
    /// Restores a backup. Accepts a ZIP (content.json + assets/) or a legacy plain-JSON file.
    /// <para>Read where it lies: <paramref name="data"/> is an open FILE (a stored backup, an upload ASP.NET put on disk),
    /// never a copy in memory. It must be seekable — a ZIP's table of contents is at its end, and
    /// <see cref="ZipArchive"/> would read a stream that is not into memory without a word.</para>
    /// </summary>
    public async Task<string> ImportAsync(Stream data)
    {
        if (!IsZip(data))
            return await ImportJsonAsync(await ReadTextAsync(data));

        using var zip = new ZipArchive(data, ZipArchiveMode.Read, leaveOpen: true);

        var contentEntry = zip.GetEntry("content.json")
            ?? throw new InvalidOperationException("Das ZIP enthält keine content.json.");

        string json;
        await using (var content = contentEntry.Open())
            json = await ReadTextAsync(content);

        var summary = await ImportJsonAsync(json, zip);

        // Restore assets into wwwroot/uploads (filename only -> no path traversal; image types only).
        var assetCount = 0;
        var uploads = UploadsDir;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileName(entry.FullName);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (!AllowedAssetExtensions.Contains(ext)) continue;

            Directory.CreateDirectory(uploads);
            var dest = Path.Combine(uploads, name);
            await using (var es = entry.Open())
                await WriteReplacingAsync(es, dest);
            assetCount++;
            // The original was just OVERWRITTEN (File.Create truncates). Any cached thumbnail of that
            // name now shows the previous picture, and it would keep showing it forever because the
            // cache is keyed by file name and never expires. Drop it; the next request rebuilds it.
            DropThumbnails(name);
        }

        var pluginAssetCount = await RestorePluginAssetsAsync(zip) + await RestorePluginFilesAsync(zip);

        var extra = new List<string>();
        if (assetCount > 0) extra.Add($"{assetCount} Medien");
        if (pluginAssetCount > 0) extra.Add($"{pluginAssetCount} Plugin-Dateien");
        return extra.Count > 0 ? $"{summary} ({string.Join(", ", extra)})" : summary;
    }

    /// <summary>Whether the file starts like a ZIP ("PK\x03\x04"); leaves it at its beginning. An empty one is refused.</summary>
    private static bool IsZip(Stream data)
    {
        if (!data.CanSeek) throw new ArgumentException("A backup is read from a file (a seekable stream).", nameof(data));
        if (data.Length == 0) throw new InvalidOperationException("Die Datei ist leer.");
        Span<byte> head = stackalloc byte[4];
        data.Position = 0;
        var read = data.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        data.Position = 0;
        return read == head.Length && head.SequenceEqual((ReadOnlySpan<byte>)[0x50, 0x4B, 0x03, 0x04]);
    }

    private static async Task<string> ReadTextAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// Forgets every cached thumbnail of one upload, across all widths and including a "could not be
    /// scaled" marker — the replacement file may well be decodable where the old one was not.
    /// <para>Note what is NOT here: an export side. Thumbnails live in <c>appdata/thumbs</c>, a sibling
    /// of <c>uploads/</c>, so the flat <c>Directory.GetFiles(UploadsDir)</c> above never sees them and
    /// they stay out of the ZIP. That is deliberate. Backups sit unencrypted in the cloud volume
    /// against a per-instance quota, and a thumbnail carries no information the original does not — it
    /// is rebuilt from it in milliseconds. Packing them would roughly double a media-heavy backup to
    /// transport nothing.</para>
    /// </summary>
    private void DropThumbnails(string name)
    {
        var root = StoragePaths.Thumbs(_env);
        if (!Directory.Exists(root)) return;
        foreach (var width in ThumbnailService.Widths)
        {
            var file = Path.Combine(root, width.ToString(), name + ".webp");
            try { if (File.Exists(file)) File.Delete(file); } catch { /* a stale thumbnail must never fail a restore */ }
            try { if (File.Exists(file + ".failed")) File.Delete(file + ".failed"); } catch { /* same */ }
        }
    }

    /// <summary>
    /// Puts the compiled files of native plugins back under <c>appdata/plugins/{key}/{version}/src/</c>.
    /// <para>Only for a (key, version) the backup's own plugin list names as native: a crafted ZIP cannot park files for a
    /// plugin the restore did not create. Every path goes through the bundle's rule (no "..", no hidden names, only
    /// the allowed types), the plugin API assembly is refused as in an import, and sizes are counted while reading.
    /// A plugin that is running is unloaded first — its DLLs are about to be replaced — and started again by the caller.</para>
    /// </summary>
    /// <summary>
    /// Puts the plugins' tables back. Done BEFORE the plugins start: a plugin that loads finds its tables (and only adds what its newer
    /// version declares). The destination of every table is computed from the plugin's key — the backup never names it — and a plugin
    /// whose key is not in the backup's plugin list is not touched; see <see cref="MatCMS.Services.Plugins.PluginDataService.ImportAsync"/>.
    /// A failing table is reported in the log and does not stop the rest of the restore.
    /// </summary>
    private async Task RestorePluginDataAsync(List<PluginDto> plugins)
    {
        foreach (var p in plugins)
        {
            var key = (p.Key ?? "").Trim();
            if (key.Length == 0 || string.IsNullOrWhiteSpace(p.DataJson)) continue;
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(p.DataJson) is not System.Text.Json.Nodes.JsonObject tables) continue;
                // A running plugin is stopped first: its handlers must not write into a table that is being replaced.
                await _plugins.UnloadAsync(key);
                // A table a plugin ADOPTED (the blog's posts) is never in this blob and never restored from it: the core backup
                // carries those in their own, older shape (see the Posts section), so an empty allow-list is exactly right.
                await _pluginData.ImportAsync(_db, key, tables, Array.Empty<string>());
            }
            catch (Exception ex)
            {
                _db.Logs.Add(new LogEntry { Level = "Error", Message = $"Wiederherstellung der Plugin-Daten von „{key}“ fehlgeschlagen: {ex.Message}", CreatedAt = DateTime.UtcNow });
                await _db.SaveChangesAsync();
            }
        }
    }

    private async Task RestoreNativePluginFilesAsync(ZipArchive zip, List<PluginDto> plugins)
    {
        var wanted = plugins
            .Where(p => PluginKind.Normalize(p.Kind) == PluginKind.Native && !string.IsNullOrWhiteSpace(p.Key))
            .Select(p => (Key: (p.Key ?? "").Trim(), Version: p.Version ?? ""))
            .ToList();
        if (wanted.Count == 0) return;

        long total = 0;
        var count = 0;
        var unloaded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            var norm = entry.FullName.Replace('\\', '/');
            if (!norm.StartsWith(NativePluginFolder, StringComparison.OrdinalIgnoreCase) || norm.EndsWith('/')) continue;

            var parts = norm[NativePluginFolder.Length..].Split('/', 3);
            if (parts.Length < 3) continue;                                  // key/version/file at least
            var plugin = wanted.FirstOrDefault(w =>
                StoragePaths.SafeSegment(w.Key) == StoragePaths.SafeSegment(parts[0])
                && StoragePaths.SafeSegment(w.Version) == StoragePaths.SafeSegment(parts[1]));
            if (plugin.Key is null) continue;

            var rel = MatCMS.Shared.PluginBundle.NormalizeSourcePath(parts[2]);
            if (rel is null) continue;
            if (string.Equals(Path.GetFileName(rel), "MatCMS.Plugin.Abstractions.dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (++count > MatCMS.Shared.PluginBundle.MaxSourceFiles * Math.Max(1, wanted.Count)) break;

            var src = StoragePaths.PluginSrc(_env, plugin.Key, plugin.Version);
            var dest = Path.GetFullPath(Path.Combine(src, rel));
            if (!dest.StartsWith(Path.GetFullPath(src) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;

            if (unloaded.Add(plugin.Key)) await _plugins.UnloadAsync(plugin.Key);   // before the first file is replaced
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

            // Counted while copying, never from the length the ZIP claims.
            var tmp = dest + ".restoretmp";
            long written = 0;
            try
            {
                await using (var es = entry.Open())
                await using (var fs = File.Create(tmp))
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = await es.ReadAsync(buffer)) > 0)
                    {
                        written += n; total += n;
                        if (written > MatCMS.Shared.PluginBundle.MaxSourceFileBytes || total > MatCMS.Shared.PluginBundle.MaxSourceTotalBytes * Math.Max(1, wanted.Count))
                            throw new InvalidOperationException("Ein Plugin im Backup ist zu groß.");
                        await fs.WriteAsync(buffer.AsMemory(0, n));
                    }
                }
                File.Move(tmp, dest, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                throw;
            }
        }
    }

    /// <summary>
    /// Puts the plugins' uploaded files back under <c>appdata/plugin-assets/{key}/</c>.
    /// <para>Both path parts are rebuilt rather than trusted, which is the whole security of this: the
    /// key is re-slugified to a single folder name and the file name is stripped of any directory part,
    /// so a crafted backup cannot write one byte outside the plugin-assets tree — a restore runs as the
    /// server, and a backup is a file somebody hands us.</para>
    /// <para>Nothing is removed. A file that is no longer in the backup stays where it is, exactly as a
    /// restore leaves untouched sections alone: a restore is not a synchronisation.</para>
    /// </summary>
    private async Task<int> RestorePluginAssetsAsync(ZipArchive zip)
    {
        var count = 0;
        foreach (var entry in zip.Entries)
        {
            var norm = entry.FullName.Replace('\\', '/');
            if (!norm.StartsWith(PluginAssetFolder, StringComparison.OrdinalIgnoreCase)) continue;

            var rest = norm[PluginAssetFolder.Length..];
            var slash = rest.IndexOf('/');
            if (slash <= 0) continue;                                   // no plugin folder → not ours

            var key = Pages.Admin.Pages.IndexModel.Slugify(rest[..slash]);
            var name = PluginPackager.SanitizeFileName(rest[(slash + 1)..]);
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(name)) continue;

            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (!MatCMS.Shared.PluginBundle.AllowedAssetExt.Contains(ext)) continue;
            if (entry.Length > MatCMS.Shared.PluginBundle.MaxAssetBytes) continue;

            var dir = StoragePaths.PluginAssetDir(_env, key);
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, name);
            await using (var es = entry.Open())
                await WriteReplacingAsync(es, dest);
            count++;
        }
        return count;
    }

    /// <summary>
    /// Puts the plugins' private files back under <c>appdata/plugin-files/{key}/</c>. As with the uploads, both parts are REBUILT, not trusted: the key is
    /// slugified to one folder name and the rest must pass the same name rule the plugin API enforces (<see cref="PluginFilesAccess"/>), so a crafted
    /// backup cannot write outside the folder. Nothing is removed — a restore is not a synchronisation.
    /// </summary>
    private async Task<int> RestorePluginFilesAsync(ZipArchive zip)
    {
        var count = 0;
        foreach (var entry in zip.Entries)
        {
            var norm = entry.FullName.Replace('\\', '/');
            if (!norm.StartsWith(PluginFilesFolder, StringComparison.OrdinalIgnoreCase) || norm.EndsWith('/')) continue;
            var rest = norm[PluginFilesFolder.Length..];
            var slash = rest.IndexOf('/');
            if (slash <= 0) continue;

            var key = Pages.Admin.Pages.IndexModel.Slugify(rest[..slash]);
            var rel = rest[(slash + 1)..];
            if (string.IsNullOrEmpty(key) || !MatCMS.Services.Plugins.PluginFilesAccess.IsValidRelativeName(rel)) continue;

            var dest = Path.GetFullPath(Path.Combine(StoragePaths.PluginFilesDir(_env, key), rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(Path.GetFullPath(StoragePaths.PluginFilesDir(_env, key)) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await using var es = entry.Open();
            await WriteReplacingAsync(es, dest);
            count++;
        }
        return count;
    }

    /// <summary>
    /// Makes sure the next member account made on this site gets a number ABOVE <paramref name="top"/>. The table is AUTOINCREMENT, which keeps
    /// its counter in <c>sqlite_sequence</c> (a row there exists only once an account was ever made); raising it never lowers it.
    /// </summary>
    private async Task RaiseMemberNumbersAsync(int top)
    {
        await _db.Database.ExecuteSqlRawAsync("UPDATE sqlite_sequence SET seq = {0} WHERE name = 'SiteMembers' AND seq < {0}", top);
        await _db.Database.ExecuteSqlRawAsync(
            "INSERT INTO sqlite_sequence (name, seq) SELECT 'SiteMembers', {0} WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'SiteMembers')", top);
    }

    /// <summary>The seeded "admin" account whose password is still "admin".</summary>
    private static bool IsUntouchedDefaultAdmin(User u) =>
        string.Equals(u.Username, "admin", StringComparison.OrdinalIgnoreCase)
        && new Microsoft.AspNetCore.Identity.PasswordHasher<User>().VerifyHashedPassword(u, u.PasswordHash, "admin")
            is Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success or Microsoft.AspNetCore.Identity.PasswordVerificationResult.SuccessRehashNeeded;

    /// <summary>
    /// Writes <paramref name="src"/> to <paramref name="dest"/>, replacing an existing file even while somebody reads
    /// it. Overwriting in place (File.Create) fails on Linux when the file is open — a visitor's request or the
    /// thumbnail service holding it was enough to abort a whole restore half-way ("being used by another process"),
    /// after the database part had already been committed. So: write a temp file next to it, then rename over the
    /// target — a rename does not care about open handles, a reader just keeps the old content.
    /// </summary>
    private static async Task WriteReplacingAsync(Stream src, string dest)
    {
        var tmp = dest + ".restore-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await src.CopyToAsync(fs);
            // Windows (dev) refuses the rename while a handle without FILE_SHARE_DELETE is open — a short retry
            // covers a request that is just finishing; Linux (the container) renames at once.
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(tmp, dest, overwrite: true); break; }
                catch (IOException) when (attempt < 5) { await Task.Delay(200 * (attempt + 1)); }
            }
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Restores the sections present in the JSON (transactional). Each present section replaces
    /// the corresponding table; sections not in the file are left untouched.
    /// </summary>
    private async Task<string> ImportJsonAsync(string json, ZipArchive? zip = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Die Datei ist leer.");

        TransferDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<TransferDto>(json, ReadOpts);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Ungültige JSON-Datei: {ex.Message}");
        }

        if (dto is null || (dto.Templates is null && dto.Pages is null && dto.Menus is null
                            && dto.MenuItems is null && dto.Settings is null && dto.Submissions is null
                            && dto.Forms is null && dto.FormSubmissions is null
                            && dto.Media is null && dto.Components is null && dto.Users is null
                            && dto.Posts is null && dto.Plugins is null))
            throw new InvalidOperationException(
                "Die Datei hat kein bekanntes Backup-Format (keine Abschnitte gefunden).");

        var summary = new List<string>();

        await using var tx = await _db.Database.BeginTransactionAsync();

        if (dto.Templates is not null && dto.TemplatesPartial)
        {
            // Granular restore: upsert each template by name, leaving the site's other themes and the
            // currently-active template untouched (unless nothing is active afterwards).
            var existing = await _db.Templates.ToListAsync();
            foreach (var t in dto.Templates)
            {
                var name = string.IsNullOrWhiteSpace(t.Name) ? "Template" : t.Name!;
                var row = existing.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    row = new Template { Name = name };
                    _db.Templates.Add(row);
                    existing.Add(row);   // same-named entries in one backup map to one row, no duplicate insert
                }
                ApplyTemplate(row, t); // fields only — the active theme is deliberately left as-is
            }
            await _db.SaveChangesAsync();
            var all = await _db.Templates.ToListAsync();
            if (all.Count > 0 && all.All(t => !t.IsActive)) all[0].IsActive = true;
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Templates.Count} Templates (aktualisiert)");
        }
        else if (dto.Templates is not null)
        {
            _db.Templates.RemoveRange(_db.Templates);
            await _db.SaveChangesAsync();
            foreach (var t in dto.Templates)
            {
                var row = new Template
                {
                    Name = t.Name ?? "Template",
                    IsActive = t.IsActive,
                    AccentColor = string.IsNullOrWhiteSpace(t.AccentColor) ? "#2563eb" : t.AccentColor!,
                    HeadingFont = string.IsNullOrWhiteSpace(t.HeadingFont) ? "Geologica" : t.HeadingFont!,
                    BodyFont = string.IsNullOrWhiteSpace(t.BodyFont) ? "Inter" : t.BodyFont!,
                    ButtonStyle = string.IsNullOrWhiteSpace(t.ButtonStyle) ? "solid" : t.ButtonStyle!,
                    SecondaryColor = t.SecondaryColor ?? "",
                    HeadingColor = string.IsNullOrWhiteSpace(t.HeadingColor) ? "#010101" : t.HeadingColor!,
                    TextColor = string.IsNullOrWhiteSpace(t.TextColor) ? "#1a1a1a" : t.TextColor!,
                    BackgroundColor = string.IsNullOrWhiteSpace(t.BackgroundColor) ? "#ffffff" : t.BackgroundColor!,
                    AltBackground = string.IsNullOrWhiteSpace(t.AltBackground) ? "#f6f7f9" : t.AltBackground!,
                    ContainerWidth = string.IsNullOrWhiteSpace(t.ContainerWidth) ? "1180" : t.ContainerWidth!,
                    ButtonRadius = string.IsNullOrWhiteSpace(t.ButtonRadius) ? "0" : t.ButtonRadius!,
                    HeaderBackground = t.HeaderBackground ?? "",
                    HeaderTextColor = t.HeaderTextColor ?? "",
                    HeaderPadding = string.IsNullOrWhiteSpace(t.HeaderPadding) ? "16" : t.HeaderPadding!,
                    CustomCss = t.CustomCss ?? "",
                    CustomJs = t.CustomJs ?? "",
                    LayoutHtml = t.LayoutHtml ?? "",
                    LoginHtml = t.LoginHtml ?? "",
                    MenuMapJson = string.IsNullOrWhiteSpace(t.MenuMapJson) ? "{}" : t.MenuMapJson!,
                    // This branch builds a BRAND NEW row, so there is nothing to preserve: an older
                    // backup that carries neither field lands on the column defaults, exactly as before.
                    ParametersJson = string.IsNullOrWhiteSpace(t.ParametersJson) ? "[]" : t.ParametersJson!,
                    ParamValuesJson = string.IsNullOrWhiteSpace(t.ParamValuesJson) ? "{}" : t.ParamValuesJson!,
                    SchemaVersion = t.SchemaVersion <= 0 ? 1 : t.SchemaVersion,
                    PartsJson = string.IsNullOrWhiteSpace(t.PartsJson) ? "{}" : t.PartsJson!
                };
                // Bring a template from an older backup up to the current format immediately.
                MatCMS.Content.TemplateSchema.Upgrade(row);
                _db.Templates.Add(row);
            }
            await _db.SaveChangesAsync();
            var all = await _db.Templates.ToListAsync();
            if (all.Count > 0 && all.All(t => !t.IsActive)) all[0].IsActive = true;
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Templates.Count} Templates");
        }

        // Template files: applied after the templates themselves exist (either branch), matched to their
        // now-saved row by name. Each template's set is replaced wholesale from the backup — a template
        // the backup carries with no files ends up with none, mirroring how its style fields restore.
        if (dto.Templates is not null && dto.Templates.Any(t => t.Assets is { Count: > 0 }))
        {
            var rowsByName = await _db.Templates.ToDictionaryAsync(
                t => t.Name, t => t, StringComparer.OrdinalIgnoreCase);
            var assetCount = 0;
            foreach (var t in dto.Templates)
            {
                var name = string.IsNullOrWhiteSpace(t.Name) ? "Template" : t.Name!;
                if (t.Assets is null || !rowsByName.TryGetValue(name, out var row)) continue;
                var old = await _db.TemplateAssets.Where(a => a.TemplateId == row.Id).ToListAsync();
                _db.TemplateAssets.RemoveRange(old);
                foreach (var a in t.Assets)
                {
                    if (string.IsNullOrWhiteSpace(a.Name)) continue;
                    _db.TemplateAssets.Add(new TemplateAsset
                    {
                        TemplateId = row.Id,
                        Name = a.Name!.Trim(),
                        ContentType = string.IsNullOrWhiteSpace(a.ContentType) ? "application/octet-stream" : a.ContentType!,
                        Bytes = string.IsNullOrEmpty(a.Base64) ? Array.Empty<byte>() : Convert.FromBase64String(a.Base64)
                    });
                    assetCount++;
                }
            }
            await _db.SaveChangesAsync();
            if (assetCount > 0) summary.Add($"{assetCount} Template-Dateien");
        }

        if (dto.Components is not null)
        {
            _db.Components.RemoveRange(_db.Components);
            await _db.SaveChangesAsync();
            foreach (var c in dto.Components)
            {
                if (string.IsNullOrWhiteSpace(c.Type)) continue;
                _db.Components.Add(new Component
                {
                    Type = c.Type!,
                    Name = c.Name ?? c.Type!,
                    Description = c.Description ?? "",
                    FieldsJson = string.IsNullOrWhiteSpace(c.FieldsJson) ? "[]" : c.FieldsJson!,
                    TemplateHtml = c.TemplateHtml ?? "",
                    CreatedAt = c.CreatedAt == default ? DateTime.UtcNow : c.CreatedAt
                });
            }
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Components.Count} Komponenten");
        }

        if (dto.Pages is not null)
        {
            var blockCount = 0;

            // Re-link each page to its own template by NAME — template ids changed on restore, and the
            // templates were imported just above. Unknown/absent name → no per-page template (active one).
            var tplIdByName = await _db.Templates.AsNoTracking()
                .ToDictionaryAsync(t => t.Name, t => t.Id, StringComparer.OrdinalIgnoreCase);
            int? ResolveTpl(string? name) =>
                !string.IsNullOrWhiteSpace(name) && tplIdByName.TryGetValue(name!, out var id) ? id : (int?)null;

            if (dto.PagesPartial)
            {
                // Granular restore: upsert each page by (slug, locale); its blocks are replaced.
                // Pages not in the backup are left untouched.
                var existing = await _db.Pages.Include(p => p.Blocks).ToListAsync();
                foreach (var p in dto.Pages)
                {
                    var slug = (p.Slug ?? "").Trim();
                    var locale = (string.IsNullOrWhiteSpace(p.Locale) ? Localizer.DefaultCulture : p.Locale!).Trim();
                    var row = existing.FirstOrDefault(x =>
                        string.Equals(x.Slug, slug, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.Locale, locale, StringComparison.OrdinalIgnoreCase));
                    if (row is null)
                    {
                        row = new Page();
                        ApplyPageFields(row, p, locale);
                        _db.Pages.Add(row);
                        existing.Add(row);   // so a duplicate (slug,locale) in the same backup upserts, not double-inserts
                    }
                    else
                    {
                        _db.ContentBlocks.RemoveRange(row.Blocks); // drop the page's old blocks (all levels)
                        ApplyPageFields(row, p, locale);
                    }
                    row.TemplateId = ResolveTpl(p.TemplateName);
                    await _db.SaveChangesAsync();               // ensure page Id exists + old blocks removed
                    blockCount += await InsertBlockTreeAsync(p.Blocks, row.Id, null);
                }
                summary.Add($"{dto.Pages.Count} Seiten (aktualisiert, {blockCount} Blöcke)");
            }
            else
            {
                _db.ContentBlocks.RemoveRange(_db.ContentBlocks);
                _db.Pages.RemoveRange(_db.Pages);
                await _db.SaveChangesAsync();
                foreach (var p in dto.Pages)
                {
                    var row = new Page();
                    ApplyPageFields(row, p, string.IsNullOrWhiteSpace(p.Locale) ? Localizer.DefaultCulture : p.Locale!);
                    row.TemplateId = ResolveTpl(p.TemplateName);
                    row.CreatedAt = p.CreatedAt == default ? DateTime.UtcNow : p.CreatedAt;
                    _db.Pages.Add(row);
                    await _db.SaveChangesAsync();               // page Id
                    blockCount += await InsertBlockTreeAsync(p.Blocks, row.Id, null);
                }
                summary.Add($"{dto.Pages.Count} Seiten ({blockCount} Blöcke)");
            }
        }

        if (dto.Menus is not null)
        {
            var existing = await _db.Menus.ToListAsync();
            var kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (var md in dto.Menus)
            {
                if (string.IsNullOrWhiteSpace(md.Key)) continue;
                var m = existing.FirstOrDefault(x => x.Key == md.Key);
                if (m is null)
                {
                    m = new Menu { Key = md.Key!, BuiltIn = md.BuiltIn };
                    _db.Menus.Add(m);
                    existing.Add(m);   // dedupe same-key entries within one backup
                }
                m.Name = md.Name ?? md.Key!;
                m.SortOrder = md.SortOrder;
                kept.Add(md.Key!);
            }
            // Full-restore replace semantics: drop custom menus the backup did not carry (never the
            // built-in header/footer/toolbar). Their items are wiped by the MenuItems replace below.
            var orphans = existing.Where(x => !x.BuiltIn && !kept.Contains(x.Key)).ToList();
            if (orphans.Count > 0) _db.Menus.RemoveRange(orphans);
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Menus.Count} Menüs");
        }

        if (dto.MenuItems is not null)
        {
            _db.MenuItems.RemoveRange(_db.MenuItems);
            await _db.SaveChangesAsync();
            // Pass 1: insert every item, tracking original id → new row.
            var menuMap = new Dictionary<int, MenuItem>();
            foreach (var m in dto.MenuItems)
            {
                var row = new MenuItem
                {
                    Menu = string.IsNullOrWhiteSpace(m.Menu) ? "header" : m.Menu!,
                    Label = m.Label ?? "", Url = m.Url ?? "", SortOrder = m.SortOrder, OpenInNewTab = m.OpenInNewTab,
                    Locale = string.IsNullOrWhiteSpace(m.Locale) ? Localizer.DefaultCulture : m.Locale!,
                    Icon = MenuIcons.IsValid(m.Icon) ? m.Icon : null,
                    Visibility = MenuItem.NormaliseVisibility(m.Visibility)
                };
                _db.MenuItems.Add(row);
                if (m.Id != 0) menuMap[m.Id] = row;
            }
            await _db.SaveChangesAsync();
            // Pass 2: re-link ParentId via the id map (legacy backups without ids stay flat).
            var relinked = false;
            foreach (var m in dto.MenuItems)
                if (m.ParentId is int pid && menuMap.TryGetValue(m.Id, out var child) && menuMap.TryGetValue(pid, out var parent))
                { child.ParentId = parent.Id; relinked = true; }
            if (relinked) await _db.SaveChangesAsync();
            summary.Add($"{dto.MenuItems.Count} Menüeinträge");
        }

        if (dto.Settings is not null)
        {
            // The cloud link survives a restore, whatever the backup says.
            //
            // Everything under `cloud.*` describes THIS container's connection — its token, which
            // revision it is on, what it has already seeded once. A backup carries the values from
            // the moment it was taken, so restoring one used to rewind all of that: a token rotated
            // since would be replaced by a dead one and the site would drop off the cloud seconds
            // after a restore the cloud itself had just triggered.
            //
            // It also stops a backup from carrying an identity between sites. Restoring another
            // instance's ZIP by hand would otherwise hand this container that instance's token, and
            // two sites reporting as the same instance is not a state anything downstream expects.
            //
            // The permission for NATIVE plugins is the same kind of key: it is what THIS site's operator decided,
            // and a backup that brings compiled code must not also be able to switch on running it. It is kept as
            // it is here and never read from the file — absent here means off.
            var keep = await _db.SiteSettings
                .Where(s => SettingKeys.Protected.Contains(s.Key) || s.Key.StartsWith(SettingKeys.AiChatGptTokensPrefix))
                .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase);
            // without the mark of the footer: the one of here goes, and that of the backup may be the same words, typed by somebody
            var offeredHere = DbSeeder.WithoutStartFooter((await _db.SiteSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingKeys.SeedOffered))?.Value);
            var offeredThere = dto.Settings.FirstOrDefault(s => s.Key == SettingKeys.SeedOffered)?.Value ?? "";
            var offered = string.Join('\n', (offeredHere + "\n" + offeredThere)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

            _db.SiteSettings.RemoveRange(_db.SiteSettings);
            await _db.SaveChangesAsync();
            foreach (var s in dto.Settings.Where(s => !string.IsNullOrWhiteSpace(s.Key)))
            {
                if (string.Equals(s.Key, SettingKeys.AllowNativePlugins, StringComparison.OrdinalIgnoreCase)) continue;
                if (keep.ContainsKey(s.Key!)) continue;
                // A backup from elsewhere (or an old one) may carry another site's AI keys or sign-ins: they are never taken over.
                if (SettingKeys.IsProtected(s.Key)) continue;
                if (s.Key == SettingKeys.SeedOffered) continue;
                _db.SiteSettings.Add(new SiteSetting { Key = s.Key!, Value = s.Value ?? "" });
            }
            if (offered.Length > 0) _db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.SeedOffered, Value = offered });
            foreach (var (key, value) in keep)
            {
                // The applied profile revision is the one cloud key that must NOT survive as it was. The
                // restore just replaced every setting the profile had rolled out (mail route, backup
                // schedule, SSO …); keeping "revision N applied" told the next heartbeat there was nothing
                // to do, and a site rebuilt from a backup stayed without its profile for good — every new
                // instance, since they are filled by a restore. "0" makes the next beat apply it again.
                var v = string.Equals(key, SettingKeys.CloudAppliedRevision, StringComparison.OrdinalIgnoreCase) ? "0" : value;
                _db.SiteSettings.Add(new SiteSetting { Key = key, Value = v });
            }
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Settings.Count} Einstellungen");
        }

        if (dto.Submissions is not null)
        {
            _db.ContactSubmissions.RemoveRange(_db.ContactSubmissions);
            await _db.SaveChangesAsync();
            foreach (var s in dto.Submissions)
                _db.ContactSubmissions.Add(new ContactSubmission
                {
                    Name = s.Name ?? "", Email = s.Email ?? "", Category = s.Category,
                    Message = s.Message ?? "", IsRead = s.IsRead,
                    CreatedAt = s.CreatedAt == default ? DateTime.UtcNow : s.CreatedAt
                });
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Submissions.Count} Anfragen");
        }

        var partialForms = dto.Forms is not null && dto.FormsPartial;

        if (partialForms)
        {
            // Granular restore: upsert forms by slug; forms not in the backup are left untouched.
            var existing = await _db.Forms.ToListAsync();
            var newlyCreated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in dto.Forms!.Where(f => !string.IsNullOrWhiteSpace(f.Slug)))
            {
                var row = existing.FirstOrDefault(x => string.Equals(x.Slug, f.Slug, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    row = new Form { Slug = f.Slug! };
                    _db.Forms.Add(row);
                    existing.Add(row);          // so a duplicate slug in the same backup upserts, not double-inserts
                    newlyCreated.Add(f.Slug!);
                }
                row.Name = string.IsNullOrWhiteSpace(f.Name) ? (string.IsNullOrWhiteSpace(row.Name) ? "Formular" : row.Name) : f.Name!;
                row.DefinitionJson = string.IsNullOrWhiteSpace(f.DefinitionJson) ? "[]" : f.DefinitionJson!;
                row.SuccessMessage = f.SuccessMessage;
                row.SubmitLabel = f.SubmitLabel;
                row.NotifyEnabled = f.NotifyEnabled;
                row.NotifyJson = f.NotifyJson ?? "";
                if (row.CreatedAt == default) row.CreatedAt = f.CreatedAt == default ? DateTime.UtcNow : f.CreatedAt;
            }
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Forms!.Count} Formulare (aktualisiert)");

            // Restore submissions ONLY for forms this restore just CREATED. For forms that already
            // existed we deliberately leave their live submissions untouched — reverting a form's
            // definition must never destroy answers collected since the backup was taken.
            if (dto.FormSubmissions is not null && newlyCreated.Count > 0)
            {
                var slugToId = (await _db.Forms.ToListAsync())
                    .Where(f => newlyCreated.Contains(f.Slug))
                    .ToDictionary(f => f.Slug, f => f.Id, StringComparer.OrdinalIgnoreCase);
                var count = 0;
                foreach (var s in dto.FormSubmissions)
                {
                    if (s.FormSlug is null || !slugToId.TryGetValue(s.FormSlug, out var fid)) continue;
                    _db.FormSubmissions.Add(new FormSubmission
                    {
                        FormId = fid,
                        DataJson = string.IsNullOrWhiteSpace(s.DataJson) ? "[]" : s.DataJson!,
                        IsRead = s.IsRead,
                        CreatedAt = s.CreatedAt == default ? DateTime.UtcNow : s.CreatedAt
                    });
                    count++;
                }
                if (count > 0) { await _db.SaveChangesAsync(); summary.Add($"{count} Formular-Einsendungen"); }
            }
        }
        else if (dto.Forms is not null)
        {
            // Removing forms cascades to their submissions; re-added below if present.
            _db.FormSubmissions.RemoveRange(_db.FormSubmissions);
            _db.Forms.RemoveRange(_db.Forms);
            await _db.SaveChangesAsync();
            foreach (var f in dto.Forms.Where(f => !string.IsNullOrWhiteSpace(f.Slug)))
                _db.Forms.Add(new Form
                {
                    Name = f.Name ?? "Formular",
                    Slug = f.Slug!,
                    DefinitionJson = string.IsNullOrWhiteSpace(f.DefinitionJson) ? "[]" : f.DefinitionJson!,
                    SuccessMessage = f.SuccessMessage,
                    SubmitLabel = f.SubmitLabel,
                    NotifyEnabled = f.NotifyEnabled,
                    NotifyJson = f.NotifyJson ?? "",
                    CreatedAt = f.CreatedAt == default ? DateTime.UtcNow : f.CreatedAt
                });
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Forms.Count} Formulare");
        }

        // Generic submissions restore — skipped when a partial forms restore already handled them.
        if (dto.FormSubmissions is not null && !partialForms)
        {
            var slugToId = await _db.Forms.ToDictionaryAsync(f => f.Slug, f => f.Id);
            // If forms were part of this import, their old submissions are already gone.
            // Otherwise replace all submissions to keep the import deterministic.
            if (dto.Forms is null)
            {
                _db.FormSubmissions.RemoveRange(_db.FormSubmissions);
                await _db.SaveChangesAsync();
            }
            var count = 0;
            foreach (var s in dto.FormSubmissions)
            {
                if (s.FormSlug is null || !slugToId.TryGetValue(s.FormSlug, out var fid)) continue;
                _db.FormSubmissions.Add(new FormSubmission
                {
                    FormId = fid,
                    DataJson = string.IsNullOrWhiteSpace(s.DataJson) ? "[]" : s.DataJson!,
                    IsRead = s.IsRead,
                    CreatedAt = s.CreatedAt == default ? DateTime.UtcNow : s.CreatedAt
                });
                count++;
            }
            await _db.SaveChangesAsync();
            summary.Add($"{count} Formular-Einsendungen");
        }

        if (dto.Media is not null)
        {
            _db.Media.RemoveRange(_db.Media);
            await _db.SaveChangesAsync();
            foreach (var m in dto.Media)
            {
                if (string.IsNullOrWhiteSpace(m.Url)) continue;
                _db.Media.Add(new Media
                {
                    Url = m.Url!,
                    FileName = m.FileName ?? "",
                    Alt = m.Alt,
                    Tags = m.Tags ?? "",
                    ContentType = m.ContentType ?? "",
                    SizeBytes = m.SizeBytes,
                    SortOrder = m.SortOrder,
                    CreatedAt = m.CreatedAt == default ? DateTime.UtcNow : m.CreatedAt,
                    FocalX = m.FocalX is int fx ? Math.Clamp(fx, 0, 100) : null,
                    FocalY = m.FocalY is int fy ? Math.Clamp(fy, 0, 100) : null,
                    CropJson = m.CropJson,
                    OriginalUrl = m.OriginalUrl is { } ou && ou.StartsWith("/uploads/", StringComparison.Ordinal) && !ou.Contains("..") ? ou : null,
                    Width = m.Width,
                    Height = m.Height,
                });
            }
            await _db.SaveChangesAsync();
            // The copies find their source again by URL.
            var byUrl = await _db.Media.ToDictionaryAsync(x => x.Url, x => x);
            foreach (var m in dto.Media.Where(m => !string.IsNullOrWhiteSpace(m.SourceUrl) && !string.IsNullOrWhiteSpace(m.Url)))
                if (byUrl.TryGetValue(m.Url!, out var copy) && byUrl.TryGetValue(m.SourceUrl!, out var source) && source.Id != copy.Id)
                    copy.SourceMediaId = source.Id;
            await _db.SaveChangesAsync();
            summary.Add($"{dto.Media.Count} Medien");
        }

        if (dto.Posts is not null)
        {
            // Written by the core, not the blog plugin: a site without the plugin restores its posts all the same.
            var postsTable = await PostsTable.EnsureAsync(_pluginData, _db);
            await postsTable.DeleteWhereAsync(MatCMS.Plugin.DataQuery.Everything);
            // (Slug, Locale) is unique in the table: a hand-edited backup naming one twice keeps the first instead of failing the restore.
            var seenPosts = new HashSet<(string, string)>();
            foreach (var p in dto.Posts)
            {
                if (string.IsNullOrWhiteSpace(p.Slug)) continue;
                var postLocale = string.IsNullOrWhiteSpace(p.Locale) ? "de" : p.Locale!;
                if (!seenPosts.Add((p.Slug!, postLocale))) continue;
                await postsTable.InsertAsync(new Dictionary<string, object?>
                {
                    ["Title"] = p.Title ?? "", ["Slug"] = p.Slug!, ["TitleImage"] = p.TitleImage,
                    ["Excerpt"] = p.Excerpt ?? "", ["ContentHtml"] = p.ContentHtml ?? "", ["Tags"] = p.Tags ?? "",
                    ["AttachmentsJson"] = string.IsNullOrWhiteSpace(p.AttachmentsJson) ? "[]" : p.AttachmentsJson!,
                    // Backups older than the gallery carry none of these four — they read as "no gallery, no source".
                    ["GalleryJson"] = string.IsNullOrWhiteSpace(p.GalleryJson) ? "[]" : p.GalleryJson!,
                    ["GalleryLayout"] = PostsTable.NormaliseGalleryLayout(p.GalleryLayout),
                    ["SourceUrl"] = p.SourceUrl, ["SourceName"] = p.SourceName,
                    ["Locale"] = postLocale,
                    ["IsPublished"] = p.IsPublished,
                    ["PublishedAt"] = p.PublishedAt == default ? DateTime.UtcNow : p.PublishedAt,
                    ["CreatedAt"] = p.CreatedAt == default ? DateTime.UtcNow : p.CreatedAt,
                    ["UpdatedAt"] = p.UpdatedAt == default ? DateTime.UtcNow : p.UpdatedAt,
                    // Backups from before the multilingual blog have none: every post stands on its own.
                    ["TranslationGroup"] = string.IsNullOrWhiteSpace(p.TranslationGroup) ? null : p.TranslationGroup!.Trim()
                });
            }
            summary.Add($"{dto.Posts.Count} Beiträge");
        }

        // Plugins: UPSERT by Key — the same identity the cloud rollout uses (PluginPackager.ImportAsync),
        // so a plugin restored here and the same plugin pushed from a profile land on one row.
        //
        // Deliberately NOT a replace-all like the sections above: plugin code is the one payload that can
        // be authored on the site itself, and wiping the ones a backup happens not to carry would destroy
        // exactly the work this section was added to protect.
        //
        // A restore restores the site AS IT WAS — including whether each plugin was switched on. It used
        // to land every new plugin disabled and leave existing ones as they were, which made a restore
        // anything but a restore: a site rebuilt from its own backup came back with its reviews block
        // or its booking form missing until somebody found the switch. Whoever may restore may already
        // replace every page, user-visible script and template of the site, so the switch is no extra
        // privilege on top. Bundle imports and the cloud rollout are a different matter (code arriving
        // from outside) and still land disabled. A backup that does not say (no "Enabled" field) keeps
        // the old behaviour: new = off, existing = unchanged.
        if (dto.Plugins is not null)
        {
            var existingPlugins = await _db.Plugins.ToListAsync();
            var n = 0;
            var enabled = 0;
            foreach (var p in dto.Plugins)
            {
                var key = (p.Key ?? "").Trim();
                if (key.Length == 0) continue;
                var row = existingPlugins.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
                // A plugin that ships with the CMS: a restore brings back whether it was on and its configuration, never its
                // identity — name, kind and code come from this image. (An operator's own plugin under that key is left alone.)
                // ... unless the backup comes from a site where the MatCMS Store's signed package had already taken the built-in's
                // place: then it is restored as the native plugin it was (its files follow below; the loader checks the signature
                // against them, so a row that only CLAIMS to be signed does not run without "Native Plugins erlauben").
                var signedNative = PluginKind.Normalize(p.Kind) == PluginKind.Native && !string.IsNullOrWhiteSpace(p.CodeSignature);
                if (!signedNative && MatCMS.Services.Plugins.BuiltInPlugins.Find(key) is { } builtIn)
                {
                    if (row is not null && PluginKind.Normalize(row.Kind) != PluginKind.BuiltIn) continue;
                    if (row is null)
                    {
                        row = new Models.Plugin { Key = builtIn.Key, Name = builtIn.Name, Description = builtIn.Description, Version = builtIn.Version, Kind = PluginKind.BuiltIn, Enabled = true };
                        _db.Plugins.Add(row);
                        existingPlugins.Add(row);
                    }
                    if (p.Enabled is bool builtInOn) row.Enabled = builtInOn;
                    row.ConfigJson = string.IsNullOrWhiteSpace(p.ConfigJson) ? "{}" : p.ConfigJson!;
                    if (row.Enabled) enabled++;
                    n++;
                    continue;
                }
                // A plugin that USED to ship with the CMS and has left the image (the blog): the backup's built-in row brings its state, never
                // code. Where the store's package already runs here, it takes the state; where nothing is installed yet, the row comes back as
                // the "no longer in the image" placeholder, so the package that arrives later finds on/off and settings waiting for it.
                if (!signedNative && MatCMS.Services.Plugins.BuiltInPlugins.IsFormerKey(key) && PluginKind.Normalize(p.Kind) == PluginKind.BuiltIn)
                {
                    if (row is not null && PluginKind.Normalize(row.Kind) == PluginKind.Script) continue;
                    if (row is null)
                    {
                        row = new Models.Plugin
                        {
                            Key = key.ToLowerInvariant(), Name = string.IsNullOrWhiteSpace(p.Name) ? key : p.Name!, Description = p.Description ?? "",
                            Version = p.Version ?? "", Kind = PluginKind.BuiltIn, Enabled = true, FilesJson = "{}"
                        };
                        _db.Plugins.Add(row);
                        existingPlugins.Add(row);
                    }
                    if (p.Enabled is bool formerOn) row.Enabled = formerOn;
                    row.ConfigJson = string.IsNullOrWhiteSpace(p.ConfigJson) ? "{}" : p.ConfigJson!;
                    if (row.Enabled) enabled++;
                    n++;
                    continue;
                }
                if (row is null)
                {
                    row = new Models.Plugin { Key = key, Enabled = false, CreatedAt = p.CreatedAt == default ? DateTime.UtcNow : p.CreatedAt };
                    _db.Plugins.Add(row);
                    existingPlugins.Add(row);   // same key twice in one backup updates one row, no duplicate insert
                }
                if (p.Enabled is bool on) row.Enabled = on;
                if (row.Enabled) enabled++;
                row.Name = string.IsNullOrWhiteSpace(p.Name) ? key : p.Name!;
                row.Description = p.Description ?? "";
                row.Version = p.Version ?? "";
                row.DataVersion = p.DataVersion ?? "";
                row.Code = p.Code ?? "";
                row.FilesJson = string.IsNullOrWhiteSpace(p.FilesJson) ? "{}" : p.FilesJson!;
                // LEER bleibt leer: eine leere Rollenkarte heißt „nie geschrieben“ und wird als
                // Bestand gelesen. Sie hier auf „{}“ zu setzen hieße, jedem alten Backup beim
                // Einspielen den Assets-Ordner wegzunehmen.
                row.MappingJson = p.MappingJson ?? "";
                row.ConfigJson = string.IsNullOrWhiteSpace(p.ConfigJson) ? "{}" : p.ConfigJson!;
                row.Kind = PluginKind.Normalize(p.Kind);
                row.Entry = row.Kind == PluginKind.Native ? (p.Entry ?? "") : "";
                row.Sha256 = row.Kind == PluginKind.Native ? (p.Sha256 ?? "") : "";
                row.Api = row.Kind == PluginKind.Native ? p.Api : 0;
                row.CodeSignature = row.Kind == PluginKind.Native ? (p.CodeSignature ?? "").Trim() : "";
                if (row.Kind == PluginKind.Native) row.FilesJson = "{}";
                n++;
            }
            await _db.SaveChangesAsync();
            summary.Add($"{n} Plugins ({enabled} aktiv)");
        }

        // Member accounts: ADD-ONLY and BY NUMBER. Plugin data refers to accounts by their number, so a missing account comes back under the very
        // number it had. An account that exists here keeps everything of its own: a restore can come from a foreign backup, and it must never set
        // a password or strip a second factor (the same rule as for admin accounts). A number that belongs to SOMEBODY ELSE here is not taken over
        // but reported — plugin data with that number would otherwise open the other person's area.
        if (dto.Members is not null)
        {
            var roleNames = (await _db.SiteRoles.Select(r => r.Name).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = (dto.MemberRoles ?? new List<string>())
                .Concat(dto.Members.SelectMany(m => (m.RolesCsv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            foreach (var role in wanted)
            {
                var name = role.Trim();
                if (name.Length is 0 or > 100 || !roleNames.Add(name)) continue;
                _db.SiteRoles.Add(new SiteRole { Name = name });
            }
            var accounts = await _db.SiteMembers.ToListAsync();
            int added = 0, kept = 0;
            var conflicts = new List<string>();
            foreach (var m in dto.Members.Where(m => m.Id > 0).OrderBy(m => m.Id))
            {
                var username = (m.Username ?? "").Trim();
                if (username.Length == 0) continue;
                var email = (m.Email ?? "").Trim().ToLowerInvariant();
                var same = accounts.FirstOrDefault(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase) || (email.Length > 0 && a.Email == email));
                if (same is not null)
                {
                    if (same.Id == m.Id) kept++;
                    else conflicts.Add($"„{username}“ hat hier die Nummer {same.Id}, im Backup {m.Id}");
                    continue;
                }
                if (accounts.FirstOrDefault(a => a.Id == m.Id) is SiteMember other)
                {
                    conflicts.Add($"Nummer {m.Id} gehört hier „{other.Username}“, „{username}“ nicht übernommen");
                    continue;
                }
                var row = new SiteMember
                {
                    Id = m.Id, Username = username, DisplayName = m.DisplayName ?? "", PasswordHash = m.PasswordHash ?? "", RolesCsv = m.RolesCsv ?? "",
                    IsActive = m.IsActive, CreatedAt = m.CreatedAt == default ? DateTime.UtcNow : m.CreatedAt, Email = email, EmailConfirmedAt = m.EmailConfirmedAt,
                    TwoFactorEnabled = m.TwoFactorEnabled, TotpSecret = m.TotpSecret, RecoveryCodes = m.RecoveryCodes
                };
                _db.SiteMembers.Add(row);
                accounts.Add(row);
                added++;
            }
            await _db.SaveChangesAsync();
            // No account made here afterwards may get a number the backup's data still refers to — also the numbers not taken over above.
            if (dto.Members.Count > 0) await RaiseMemberNumbersAsync(dto.Members.Max(m => m.Id));
            var line = $"{added} Mitgliederkonten übernommen" + (kept > 0 ? $", {kept} schon vorhanden" : "");
            if (conflicts.Count > 0)
                line += $"; {conflicts.Count} NICHT übernommen, weil ihre Nummer hier jemand anderem gehört ({string.Join("; ", conflicts.Take(5))}{(conflicts.Count > 5 ? " …" : "")})";
            summary.Add(line);
        }

        // Users: UPSERT by username (never a replace-all) so the current admin can't be locked out.
        if (dto.Users is not null)
        {
            var existingUsers = await _db.Users.ToListAsync();
            var n = 0;
            var kept = new List<string>();
            foreach (var u in dto.Users)
            {
                var uname = (u.Username ?? "").Trim();
                if (uname.Length == 0 || string.IsNullOrWhiteSpace(u.PasswordHash)) continue;
                var row = existingUsers.FirstOrDefault(x => string.Equals(x.Username, uname, StringComparison.OrdinalIgnoreCase));
                // The one exception to "an existing account keeps its own": the seeded "admin" that still has the
                // DEFAULT password. It is not anybody's account yet — anyone can sign in with it — so taking over the
                // moved site's real "admin" (its hash, role, 2FA) replaces an open door, not an owner. The same test
                // the cloud's "remove default admin" uses.
                var isNew = row is null || IsUntouchedDefaultAdmin(row);
                if (row is null)
                {
                    row = new User { Username = uname };
                    _db.Users.Add(row);
                    existingUsers.Add(row);
                }
                // Add-only for the security-critical fields: a restore can be triggered with an
                // arbitrary — even foreign — backup (a cloud operator, or an API key with CanRestore),
                // so it must NOT reset an EXISTING admin's password/role or strip their second factor;
                // that would be a takeover path and would silently defeat a 2FA mandate. A fresh full
                // migration creates the accounts, so they still get their complete state; an existing
                // account keeps its own. Mirrors the "users are add-only" rollout rule.
                if (isNew)
                {
                    row.PasswordHash = u.PasswordHash!;
                    row.Role = string.IsNullOrWhiteSpace(u.Role) ? "Admin" : u.Role!;
                    row.TwoFactorEnabled = u.TwoFactorEnabled;
                    row.TotpSecret = u.TotpSecret;
                    row.RecoveryCodes = u.RecoveryCodes;
                    if (u.CreatedAt != default) row.CreatedAt = u.CreatedAt;
                }
                // Said in the answer: whoever moves a site to a new one that was given a start password would try the old one,
                // and take a second factor for granted that this account does not have.
                else if (row.PasswordHash != u.PasswordHash || row.TwoFactorEnabled != u.TwoFactorEnabled) kept.Add(row.Username);
                row.DisplayName = u.DisplayName;
                row.Email = u.Email;
                n++;
            }
            await _db.SaveChangesAsync();
            summary.Add($"{n} Benutzer" + (kept.Count == 0 ? "" : $" (Passwort und zweiter Faktor bleiben, wie sie hier sind: {string.Join("; ", kept.Take(5))}{(kept.Count > 5 ? " …" : "")})"));
        }

        await tx.CommitAsync();

        // The plugin registry is filled by RUNNING the plugins, not read from the table. Without a
        // re-run the site kept serving the code from before the restore — and a plugin the backup
        // switched on stayed absent — until the next restart or plugin save.
        if (dto.Plugins is not null)
        {
            // The compiled files first: the plugins are STARTED right below, and a native plugin whose DLL is not on
            // disk yet would fail to load and sit in that error until somebody reloads it.
            if (zip is not null) await RestoreNativePluginFilesAsync(zip, dto.Plugins);
            await RestorePluginDataAsync(dto.Plugins);
            await _plugins.RunAllAsync();
        }

        return summary.Count == 0 ? "Nichts importiert" : string.Join(", ", summary) + " wiederhergestellt";
    }

    /// <summary>Copies a backed-up template's style fields onto an entity (Name set; IsActive left to the caller).</summary>
    private static void ApplyTemplate(Template row, TemplateDto t)
    {
        if (!string.IsNullOrWhiteSpace(t.Name)) row.Name = t.Name!;
        row.AccentColor = string.IsNullOrWhiteSpace(t.AccentColor) ? "#2563eb" : t.AccentColor!;
        row.HeadingFont = string.IsNullOrWhiteSpace(t.HeadingFont) ? "Geologica" : t.HeadingFont!;
        row.BodyFont = string.IsNullOrWhiteSpace(t.BodyFont) ? "Inter" : t.BodyFont!;
        row.ButtonStyle = string.IsNullOrWhiteSpace(t.ButtonStyle) ? "solid" : t.ButtonStyle!;
        row.SecondaryColor = t.SecondaryColor ?? "";
        row.HeadingColor = string.IsNullOrWhiteSpace(t.HeadingColor) ? "#010101" : t.HeadingColor!;
        row.TextColor = string.IsNullOrWhiteSpace(t.TextColor) ? "#1a1a1a" : t.TextColor!;
        row.BackgroundColor = string.IsNullOrWhiteSpace(t.BackgroundColor) ? "#ffffff" : t.BackgroundColor!;
        row.AltBackground = string.IsNullOrWhiteSpace(t.AltBackground) ? "#f6f7f9" : t.AltBackground!;
        row.ContainerWidth = string.IsNullOrWhiteSpace(t.ContainerWidth) ? "1180" : t.ContainerWidth!;
        row.ButtonRadius = string.IsNullOrWhiteSpace(t.ButtonRadius) ? "0" : t.ButtonRadius!;
        row.HeaderBackground = t.HeaderBackground ?? "";
        row.HeaderTextColor = t.HeaderTextColor ?? "";
        row.HeaderPadding = string.IsNullOrWhiteSpace(t.HeaderPadding) ? "16" : t.HeaderPadding!;
        row.CustomCss = t.CustomCss ?? "";
        row.CustomJs = t.CustomJs ?? "";
        row.LayoutHtml = t.LayoutHtml ?? "";
        // Absent ≠ empty: an older backup carries no LoginHtml, and blanking an existing row's custom
        // login page on that basis would be wrong. Only an included value (empty allowed) is applied.
        if (t.LoginHtml is not null) row.LoginHtml = t.LoginHtml;
        row.MenuMapJson = string.IsNullOrWhiteSpace(t.MenuMapJson) ? "{}" : t.MenuMapJson!;
        // Here the row may already EXIST and carry parameters, so absent ≠ empty: a backup written
        // before these two fields existed contains no such property (null), and overwriting the row
        // with "[]"/"{}" on that basis would destroy exactly what this fix is about. Only a value the
        // backup actually contains is applied — an explicitly empty one included, because clearing
        // the parameters is a legitimate state the operator may have backed up.
        if (t.ParametersJson is not null)
            row.ParametersJson = string.IsNullOrWhiteSpace(t.ParametersJson) ? "[]" : t.ParametersJson;
        if (t.ParamValuesJson is not null)
            row.ParamValuesJson = string.IsNullOrWhiteSpace(t.ParamValuesJson) ? "{}" : t.ParamValuesJson;
        row.SchemaVersion = t.SchemaVersion <= 0 ? 1 : t.SchemaVersion;
        row.PartsJson = string.IsNullOrWhiteSpace(t.PartsJson) ? "{}" : t.PartsJson!;
        MatCMS.Content.TemplateSchema.Upgrade(row); // bring older backups up to the current format
    }

    /// <summary>Builds the nested block DTO tree for a page: top-level blocks (parentId == null),
    /// each carrying its children recursively. Ordered by SortOrder at every level.</summary>
    private static List<BlockDto> BuildBlockDtos(IEnumerable<ContentBlock> all, int? parentId)
    {
        var list = all as IReadOnlyCollection<ContentBlock> ?? all.ToList();
        return list.Where(b => b.ParentId == parentId).OrderBy(b => b.SortOrder).Select(b => new BlockDto
        {
            BlockType = b.BlockType,
            SortOrder = b.SortOrder,
            DataJson = b.DataJson,
            Children = BuildBlockDtos(list, b.Id) is { Count: > 0 } c ? c : null
        }).ToList();
    }

    /// <summary>Inserts a block tree under a page, preserving nesting: each block is saved to obtain
    /// its Id before its children are inserted with that Id as their ParentId. Returns the block count.</summary>
    private async Task<int> InsertBlockTreeAsync(List<BlockDto>? dtos, int pageId, int? parentId)
    {
        var count = 0;
        foreach (var b in dtos ?? new())
        {
            var cb = new ContentBlock
            {
                PageId = pageId,
                ParentId = parentId,
                BlockType = b.BlockType ?? "",
                SortOrder = b.SortOrder,
                DataJson = string.IsNullOrWhiteSpace(b.DataJson) ? "{}" : b.DataJson!
            };
            _db.ContentBlocks.Add(cb);
            await _db.SaveChangesAsync();
            count++;
            if (b.Children is { Count: > 0 })
                count += await InsertBlockTreeAsync(b.Children, pageId, cb.Id);
        }
        return count;
    }

    /// <summary>Copies a backed-up page's scalar fields onto an entity (Blocks handled by the caller).</summary>
    private static void ApplyPageFields(Page row, PageDto p, string locale)
    {
        row.Title = p.Title ?? "";
        row.Slug = (p.Slug ?? "").Trim();
        row.Locale = locale;
        if (string.IsNullOrWhiteSpace(row.TranslationGroup))
            row.TranslationGroup = string.IsNullOrWhiteSpace(p.TranslationGroup)
                ? Guid.NewGuid().ToString("N") : p.TranslationGroup;
        row.NavLabel = p.NavLabel;
        row.IsPublished = p.IsPublished;
        row.ShowInNav = p.ShowInNav;
        row.ShowInFooter = p.ShowInFooter;
        row.NavOrder = p.NavOrder;
        row.FooterOrder = p.FooterOrder;
        row.MetaDescription = p.MetaDescription;
        row.CustomCss = p.CustomCss;
        // Absent Access reads as Public (an older backup has no such property), so an existing members-only
        // page is only ever demoted to public when the backup actually says so. TemplateId is NOT set here
        // — it needs the imported templates' fresh ids and is resolved by name in the page-import loop.
        row.Access = p.Access ?? PageAccess.Public;
        row.OwnerPlugin = string.IsNullOrWhiteSpace(p.OwnerPlugin) ? null : p.OwnerPlugin;
        row.PluginRole = string.IsNullOrWhiteSpace(p.OwnerPlugin) ? null : p.PluginRole;
        row.RequiredRole = p.RequiredRole;
        row.TemplateParamsJson = p.TemplateParamsJson;
        row.UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Reads a backup file (ZIP or legacy JSON) WITHOUT importing it, returning a summary of its
    /// contents so a restore can be reviewed first. Throws on an unreadable file.
    /// </summary>
    public async Task<BackupInfo> InspectAsync(Stream data)
    {
        string json;
        var hasAssets = false;
        var pluginAssets = 0;
        if (IsZip(data))
        {
            using var zip = new ZipArchive(data, ZipArchiveMode.Read, leaveOpen: true);
            var contentEntry = zip.GetEntry("content.json")
                ?? throw new InvalidOperationException("Das ZIP enthält keine content.json.");
            await using (var content = contentEntry.Open())
                json = await ReadTextAsync(content);
            hasAssets = zip.Entries.Any(e => e.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
                                             && !string.IsNullOrWhiteSpace(Path.GetFileName(e.FullName)));
            // Uploads and private files are one figure: both are "the plugins' files" to the person reading the preview.
            pluginAssets = zip.Entries.Count(e => (e.FullName.StartsWith(PluginAssetFolder, StringComparison.OrdinalIgnoreCase)
                                                   || e.FullName.StartsWith(PluginFilesFolder, StringComparison.OrdinalIgnoreCase))
                                                  && !string.IsNullOrWhiteSpace(Path.GetFileName(e.FullName)));
        }
        else
        {
            json = await ReadTextAsync(data);
        }

        TransferDto? dto;
        try { dto = JsonSerializer.Deserialize<TransferDto>(json, ReadOpts); }
        catch (JsonException ex) { throw new InvalidOperationException($"Ungültige JSON-Datei: {ex.Message}"); }
        if (dto is null) throw new InvalidOperationException("Kein bekanntes Backup-Format.");

        return new BackupInfo
        {
            Version = dto.Version,
            ExportedAtUtc = dto.ExportedAtUtc,
            TemplateNames = dto.Templates?.Select(t => t.Name ?? "Template").ToList() ?? new(),
            Pages = dto.Pages?.Count ?? 0,
            Menus = dto.Menus?.Count ?? 0,
            MenuItems = dto.MenuItems?.Count ?? 0,
            Settings = dto.Settings?.Count ?? 0,
            Submissions = dto.Submissions?.Count ?? 0,
            Forms = dto.Forms?.Count ?? 0,
            Media = dto.Media?.Count ?? 0,
            Components = dto.Components?.Count ?? 0,
            Plugins = dto.Plugins?.Count ?? 0,
            Users = dto.Users?.Count ?? 0,
            Members = dto.Members?.Count ?? 0,
            HasAssets = hasAssets,
            PluginAssets = pluginAssets,
            TemplatesPartial = dto.TemplatesPartial,
            PagesPartial = dto.PagesPartial,
            FormsPartial = dto.FormsPartial
        };
    }

    // ------------------------------------------------------------------
    // Transfer DTOs (stable JSON shape, independent of the EF entities)
    // ------------------------------------------------------------------
    private sealed class TransferDto
    {
        public int Version { get; set; }
        public string ExportedAtUtc { get; set; } = "";
        /// <summary>True when the export was narrowed to specific items → restore upserts those items
        /// by their key instead of replacing the whole table (so it can't wipe the untouched rest).</summary>
        public bool TemplatesPartial { get; set; }
        public bool PagesPartial { get; set; }
        public bool FormsPartial { get; set; }
        public List<TemplateDto>? Templates { get; set; }
        public List<PageDto>? Pages { get; set; }
        public List<MenuDto>? Menus { get; set; }
        public List<MenuItemDto>? MenuItems { get; set; }
        public List<SettingDto>? Settings { get; set; }
        public List<SubmissionDto>? Submissions { get; set; }
        public List<FormDto>? Forms { get; set; }
        public List<FormSubmissionDto>? FormSubmissions { get; set; }
        public List<MediaDto>? Media { get; set; }
        public List<ComponentDto>? Components { get; set; }
        public List<UserDto>? Users { get; set; }
        /// <summary>The member accounts with their numbers (null in a backup without them — restore leaves the accounts alone then).</summary>
        public List<MemberDto>? Members { get; set; }
        /// <summary>The role names the members hold (<see cref="SiteRole"/>), so a restored account keeps what its roles open.</summary>
        public List<string>? MemberRoles { get; set; }
        public List<PostDto>? Posts { get; set; }
        public List<PluginDto>? Plugins { get; set; }
    }

    /// <summary>A member account as a backup carries it: its number is its identity for the plugin data that refers to it.</summary>
    private sealed class MemberDto
    {
        public int Id { get; set; }
        public string? Username { get; set; }
        public string? DisplayName { get; set; }
        public string? PasswordHash { get; set; }
        public string? RolesCsv { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; }
        public string? Email { get; set; }
        public DateTime? EmailConfirmedAt { get; set; }
        public bool TwoFactorEnabled { get; set; }
        /// <summary>Encrypted with THIS site's keys: on another site it does not decrypt, so there the account signs in with its recovery codes
        /// (key-independent hashes) until it sets the second factor up again — the same rule as for admin accounts.</summary>
        public string? TotpSecret { get; set; }
        public string? RecoveryCodes { get; set; }
    }

    private sealed class PluginDto
    {
        /// <summary>Identity on restore — the plugin's stable slug, same as the cloud rollout uses.</summary>
        public string? Key { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Version { get; set; }
        public string? DataVersion { get; set; }
        /// <summary>The entry script.</summary>
        public string? Code { get; set; }
        /// <summary>Further script files (path → content) reachable from Code via <c>#load</c>.</summary>
        public string? FilesJson { get; set; }
        /// <summary>Die Rollen der Ordner (Ordnerpfad → Rolle). Leer = nie geschrieben, wird als
        /// Bestand gelesen — siehe <see cref="MatCMS.Services.PluginMapping"/>.</summary>
        public string? MappingJson { get; set; }
        public string? ConfigJson { get; set; }
        /// <summary>The plugin's own tables with schema and rows (a JSON object, kept as text so it survives a rewrite field by field).</summary>
        public string? DataJson { get; set; }
        /// <summary><c>script</c> or <c>native</c>. Absent in a backup from before native plugins: a script.</summary>
        public string? Kind { get; set; }
        /// <summary>Native: main assembly, its checksum and the API major it was built for.</summary>
        public string? Entry { get; set; }
        public string? Sha256 { get; set; }
        public int Api { get; set; }
        /// <summary>Native: the MatCMS Store's code signature as the package brought it (checked against the files at every load, never trusted as stored).</summary>
        public string? CodeSignature { get; set; }
        /// <summary>State at the time of the backup — restored as it was. Nullable on purpose: a file
        /// without the field (hand-built) says nothing, and must not read as "off".</summary>
        public bool? Enabled { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private sealed class PostDto
    {
        public string? Title { get; set; }
        public string? Slug { get; set; }
        public string? TitleImage { get; set; }
        public string? Excerpt { get; set; }
        public string? ContentHtml { get; set; }
        public string? Tags { get; set; }
        public string? AttachmentsJson { get; set; }
        public string? GalleryJson { get; set; }
        public string? GalleryLayout { get; set; }
        public string? SourceUrl { get; set; }
        public string? SourceName { get; set; }
        public string? Locale { get; set; }
        public bool IsPublished { get; set; }
        public DateTime PublishedAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        /// <summary>Posts that are translations of each other share it (multilingual blog, 2026-11); absent in older backups.</summary>
        public string? TranslationGroup { get; set; }
    }

    private sealed class UserDto
    {
        public string? Username { get; set; }
        public string? PasswordHash { get; set; }
        public string? Role { get; set; }
        public string? DisplayName { get; set; }
        public string? Email { get; set; }
        public DateTime CreatedAt { get; set; }

        // Two-factor state travels as stored: the TOTP secret DataProtection-encrypted, the recovery
        // codes as hashes. A same-instance restore round-trips fully; a restore onto a DIFFERENT
        // instance cannot decrypt the secret (different keys), so that admin falls back to recovery
        // codes (portable hashes) or an admin reset — never a hard lock-out.
        public bool TwoFactorEnabled { get; set; }
        public string? TotpSecret { get; set; }
        public string? RecoveryCodes { get; set; }
    }

    private sealed class FormDto
    {
        public string? Name { get; set; }
        public string? Slug { get; set; }
        public string? DefinitionJson { get; set; }
        public string? SuccessMessage { get; set; }
        public string? SubmitLabel { get; set; }
        public bool NotifyEnabled { get; set; }
        public string? NotifyJson { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private sealed class FormSubmissionDto
    {
        public string? FormSlug { get; set; }
        public string? DataJson { get; set; }
        public bool IsRead { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private sealed class TemplateDto
    {
        public string? Name { get; set; }
        public bool IsActive { get; set; }
        public string? AccentColor { get; set; }
        public string? HeadingFont { get; set; }
        public string? BodyFont { get; set; }
        public string? ButtonStyle { get; set; }
        public string? SecondaryColor { get; set; }
        public string? HeadingColor { get; set; }
        public string? TextColor { get; set; }
        public string? BackgroundColor { get; set; }
        public string? AltBackground { get; set; }
        public string? ContainerWidth { get; set; }
        public string? ButtonRadius { get; set; }
        public string? HeaderBackground { get; set; }
        public string? HeaderTextColor { get; set; }
        public string? HeaderPadding { get; set; }
        public string? CustomCss { get; set; }
        public string? CustomJs { get; set; }
        public string? LayoutHtml { get; set; }
        /// <summary>The template's custom /anmelden page. Nullable for the same reason as the fields
        /// below: an older backup has no such property, and "absent" must be read as "leave as default",
        /// not "blank the login page".</summary>
        public string? LoginHtml { get; set; }
        /// <summary>Files attached to the template ({{asset:name}} → /template-assets/{id}/{name}), bytes
        /// and all, so a self-hosted script/font survives backup→restore. Null on an older backup.</summary>
        public List<TemplateAssetDto>? Assets { get; set; }
        public string? MenuMapJson { get; set; }
        /// <summary>The parameter SCHEMA a template designer published ({{param:id}}), and below it the
        /// values this site's admin set on them. Both were missing here while every other carrier of a
        /// template (the editor's JSON export, the wire contract, the cloud's store and profile rows)
        /// took them along — so a full restore, which drops all templates and rebuilds them from this
        /// DTO, silently handed the site back a theme with no parameters and no values.
        /// <para>Deliberately nullable, unlike most fields here: a backup written before these existed
        /// contains no such property, and "not contained" must not be applied as "set it to empty".</para></summary>
        public string? ParametersJson { get; set; }
        /// <inheritdoc cref="ParametersJson"/>
        public string? ParamValuesJson { get; set; }
        public int SchemaVersion { get; set; }
        public string? PartsJson { get; set; }
    }

    private sealed class TemplateAssetDto
    {
        public string? Name { get; set; }
        public string? ContentType { get; set; }
        /// <summary>The file's bytes, Base64-encoded (JSON has no byte type).</summary>
        public string? Base64 { get; set; }
    }

    private sealed class PageDto
    {
        public string? Title { get; set; }
        public string? Slug { get; set; }
        public string? Locale { get; set; }
        public string? TranslationGroup { get; set; }
        public string? NavLabel { get; set; }
        public bool IsPublished { get; set; }
        public bool ShowInNav { get; set; }
        public bool ShowInFooter { get; set; }
        public int NavOrder { get; set; }
        public int FooterOrder { get; set; }
        public string? MetaDescription { get; set; }
        public string? CustomCss { get; set; }
        /// <summary>The page's own template, exported by NAME (not Id): a restore rebuilds templates with
        /// fresh ids, so the link is re-resolved against the imported template names. Null = the site's
        /// active template, exactly as an older backup (which has no such property) restores.</summary>
        public string? TemplateName { get; set; }
        /// <summary>Public vs. members-only, and the required member role — otherwise a restore would
        /// silently make every members-only page public. Nullable Access so absent reads as Public.</summary>
        public PageAccess? Access { get; set; }
        public string? RequiredRole { get; set; }
        /// <summary>Per-page template parameter overrides (JSON). Null on an older backup.</summary>
        public string? TemplateParamsJson { get; set; }
        /// <summary>The plugin the page belongs to and which of its pages it is; null on an ordinary page and on a backup from before plugins owned pages.</summary>
        public string? OwnerPlugin { get; set; }
        public string? PluginRole { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public List<BlockDto>? Blocks { get; set; }
    }

    private sealed class BlockDto
    {
        public string? BlockType { get; set; }
        public int SortOrder { get; set; }
        public string? DataJson { get; set; }
        /// <summary>Nested child blocks (container blocks). Null/absent for leaf and legacy-flat blocks.</summary>
        public List<BlockDto>? Children { get; set; }
    }

    private sealed class ComponentDto
    {
        public string? Type { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? FieldsJson { get; set; }
        public string? TemplateHtml { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private sealed class MediaDto
    {
        public string? Url { get; set; }
        public string? FileName { get; set; }
        public string? Alt { get; set; }
        public string? Tags { get; set; }
        public string? ContentType { get; set; }
        public long SizeBytes { get; set; }
        public int SortOrder { get; set; }
        public DateTime CreatedAt { get; set; }
        public int? FocalX { get; set; }
        public int? FocalY { get; set; }
        public string? CropJson { get; set; }
        public string? OriginalUrl { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        /// <summary>The URL of the picture this one was made from (ids are renumbered on import).</summary>
        public string? SourceUrl { get; set; }
    }

    private sealed class MenuDto
    {
        public string? Key { get; set; }
        public string? Name { get; set; }
        public int SortOrder { get; set; }
        public bool BuiltIn { get; set; }
    }

    private sealed class MenuItemDto
    {
        /// <summary>Original id — used only to re-link ParentId on import (ids regenerate).</summary>
        public int Id { get; set; }
        /// <summary>Original parent id (hierarchical menus); remapped to the new item on import.</summary>
        public int? ParentId { get; set; }
        public string? Menu { get; set; }
        public string? Label { get; set; }
        public string? Url { get; set; }
        public int SortOrder { get; set; }
        public bool OpenInNewTab { get; set; }
        public string? Locale { get; set; }
        public string? Icon { get; set; }
        /// <summary>"", "in" or "out" — absent in an older backup, which reads as everybody.</summary>
        public string? Visibility { get; set; }
    }

    private sealed class SettingDto
    {
        public string? Key { get; set; }
        public string? Value { get; set; }
    }

    private sealed class SubmissionDto
    {
        public string? Name { get; set; }
        public string? Email { get; set; }
        public string? Category { get; set; }
        public string? Message { get; set; }
        public bool IsRead { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
