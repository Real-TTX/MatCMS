using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Services;

/// <summary>
/// Manages scheduled backups: loads/saves the schedule config (stored in a SiteSetting),
/// writes backup ZIPs to a persisted folder (appdata/backups), and lists/reads/deletes them.
/// Used both by the admin Backup page and by <see cref="BackupSchedulerService"/>.
/// </summary>
public class BackupManager
{
    public const string ConfigKey = "backup.schedule";

    private readonly AppDbContext _db;
    private readonly ContentTransferService _transfer;
    private readonly IWebHostEnvironment _env;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    public BackupManager(AppDbContext db, ContentTransferService transfer, IWebHostEnvironment env)
    {
        _db = db;
        _transfer = transfer;
        _env = env;
    }

    /// <summary>Folder where scheduled backups live (persisted via the appdata volume, outside wwwroot).</summary>
    public string BackupsDir
    {
        get
        {
            var dir = Path.Combine(_env.ContentRootPath, "appdata", "backups");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public async Task<BackupScheduleConfig> GetConfigAsync()
    {
        var row = await _db.SiteSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == ConfigKey);
        if (row is null || string.IsNullOrWhiteSpace(row.Value)) return new BackupScheduleConfig();
        try { return JsonSerializer.Deserialize<BackupScheduleConfig>(row.Value) ?? new(); }
        catch { return new BackupScheduleConfig(); }
    }

    public async Task SaveConfigAsync(BackupScheduleConfig cfg)
    {
        var json = JsonSerializer.Serialize(cfg, JsonOpts);
        var row = await _db.SiteSettings.FirstOrDefaultAsync(s => s.Key == ConfigKey);
        if (row is null) _db.SiteSettings.Add(new SiteSetting { Key = ConfigKey, Value = json });
        else row.Value = json;
        await _db.SaveChangesAsync();
    }

    public static bool IsDue(BackupScheduleConfig cfg, DateTime nowUtc)
    {
        if (!cfg.Enabled) return false;
        if (string.IsNullOrWhiteSpace(cfg.LastRunUtc)) return true;
        if (!DateTime.TryParse(cfg.LastRunUtc, null,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out var last))
            return true;
        return nowUtc - last >= TimeSpan.FromHours(Math.Max(1, cfg.IntervalHours));
    }

    public ContentTransferService.BackupOptions ToOptions(BackupScheduleConfig cfg) => new()
    {
        Templates = cfg.Templates,
        Pages = cfg.Pages,
        Menus = cfg.Menus,
        Settings = cfg.Settings,
        Submissions = cfg.Submissions,
        Forms = cfg.Forms,
        Assets = cfg.Assets,
        Plugins = cfg.Plugins,
        PluginAssets = cfg.PluginAssets,
        Members = cfg.Members,
        TemplateNames = cfg.TemplateNames is { Count: > 0 } ? cfg.TemplateNames : null,
        PageKeys = cfg.PageKeys is { Count: > 0 } ? cfg.PageKeys : null,
        FormSlugs = cfg.FormSlugs is { Count: > 0 } ? cfg.FormSlugs : null
    };

    /// <summary>The site name as a safe filename slug (used as the backup filename prefix).</summary>
    public async Task<string> SiteSlugAsync()
    {
        var name = (await _db.SiteSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingKeys.SiteName))?.Value;
        var slug = FileSlug(name);
        return string.IsNullOrEmpty(slug) ? "backup" : slug;
    }

    /// <summary>Normalises text to a lowercase, ASCII, filename-safe slug (umlauts transliterated,
    /// everything else collapsed to single underscores).</summary>
    public static string FileSlug(string? s)
    {
        s = (s ?? "").Trim().ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            sb.Append(ch < 128 && char.IsLetterOrDigit(ch) ? ch : '_');
        return Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
    }

    /// <summary>Runs a backup with the config's selection, writes it to disk, prunes old files, and
    /// records the run time. Returns the created file name.</summary>
    public async Task<string> RunAsync(BackupScheduleConfig cfg, string prefix = "auto", bool includeUsers = false)
    {
        var options = ToOptions(cfg);
        // User accounts only on explicit request (a move to another server) — never in the schedule's own backups.
        if (includeUsers) options.Users = true;
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd-HHmmss");
        var name = $"{await SiteSlugAsync()}_{prefix}_{stamp}.zip";

        // With room enough the old backups stay until the new one is complete: one that fails half-way costs nothing.
        ClearLeftovers();
        if (FreeBytes() < _transfer.EstimateFileBytes(options) + PlentyBytes)
            await MakeRoomAsync(options, Math.Max(0, cfg.Retain - 1));

        // Under a name of its own until it is complete: a half-written file must never look like a backup — in the list,
        // to the retention, or to an upload to the cloud. Random too: two runs within one second (a double click) must not
        // write into — or clear away — each other's file.
        var path = Path.Combine(BackupsDir, name);
        var part = path + "." + Guid.NewGuid().ToString("N")[..8] + PartSuffix;
        try
        {
            await using (var file = NewPart(part))
                await _transfer.ExportAsync(file, options);
            lock (Finishing) File.Move(part, path, overwrite: true);   // same second = same name: the later one stays
        }
        catch
        {
            try { File.Delete(part); } catch { /* the next backup clears it away */ }
            throw;
        }

        Prune(cfg.Retain);   // normal-case trim / safety once the new file is on disk

        cfg.LastRunUtc = DateTime.UtcNow.ToString("o");
        await SaveConfigAsync(cfg);
        return name;
    }

    /// <summary>
    /// The disk is (nearly) full: gives up the backups the retention would remove anyway BEFORE the new one is written —
    /// otherwise the write fails, the cleanup after it never runs, and it stays that way every night. Keeps the newest
    /// <paramref name="keep"/>; with a retention of 1 that is none.
    /// <para>So the new one is first packed into nothing. That proves it works before an old one is given up for it, and says
    /// how big it gets: when it would not even fit then, nothing is deleted at all. Twice the work, but only here.</para>
    /// </summary>
    private async Task MakeRoomAsync(ContentTransferService.BackupOptions options, int keep)
    {
        var size = new CountingStream();
        await _transfer.ExportAsync(size, options);
        var need = size.Total + ReserveBytes;
        if (FreeBytes() >= need) return;
        if (FreeBytes() + Beyond(keep).Sum(f => f.Length) < need)
            throw new IOException($"Auf dem Server ist nicht genug Platz für ein neues Backup (nötig: rund {need / 1024 / 1024 + 1} MB). Die vorhandenen Backups bleiben erhalten.");
        PruneToKeep(keep);
    }

    /// <summary>
    /// A backup to be sent straight to the browser: written to a file that disappears when it is closed, positioned at its
    /// start. The caller hands it to the response (which closes it) — also when the visitor breaks the download off.
    /// <para>In the backups' folder rather than the system's temp folder, which is kept in MEMORY on some machines. Refused
    /// when it would fill the disk: the site's database lives there too, and other sites' may.</para>
    /// </summary>
    public async Task<Stream> ExportToTempFileAsync(ContentTransferService.BackupOptions options)
    {
        ClearLeftovers();
        if (FreeBytes() < _transfer.EstimateFileBytes(options) + ReserveBytes)
            throw new IOException("Auf dem Server ist nicht genug Platz frei, um das Backup zusammenzustellen.");
        var file = NewPart(Path.Combine(BackupsDir, "download-" + Guid.NewGuid().ToString("N") + PartSuffix), FileOptions.DeleteOnClose);
        try
        {
            await _transfer.ExportAsync(file, options);
            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private static readonly Lock Finishing = new();

    /// <summary>The ending of a backup that is still being written.</summary>
    private const string PartSuffix = ".part";

    /// <summary>With this much beyond the files themselves nobody has to look closer (the texts of the site come on top).</summary>
    private const long PlentyBytes = 200L * 1024 * 1024;

    /// <summary>What stays free in any case: the site goes on writing into its database while the backup is made.</summary>
    private const long ReserveBytes = 10L * 1024 * 1024;

    /// <summary>When this process first had to do with backups — an unfinished file older than that was left by a process that
    /// was stopped while writing; nobody will finish it. (A few seconds of slack: a file system's clock is coarser.)</summary>
    private static readonly DateTime StartedUtc = DateTime.UtcNow.AddSeconds(-5);

    /// <summary>Removes unfinished files nobody writes any more. First of all in a run: such a file can be what fills the disk.</summary>
    private void ClearLeftovers()
    {
        // Read here and not inside the loop: .NET sets a static field when it is first read, and that must be before this
        // process begins its first file — or a run could take another one that is still going for a leftover.
        var started = StartedUtc;
        foreach (var old in new DirectoryInfo(BackupsDir).GetFiles("*" + PartSuffix))
            if (old.LastWriteTimeUtc < started)
                try { old.Delete(); } catch { /* the next backup tries again */ }
    }

    private static FileStream NewPart(string path, FileOptions extra = FileOptions.None) =>
        new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | extra);

    /// <summary>Free space where the backups lie; "plenty" when the system does not say. (Virtual for the tests.)</summary>
    protected virtual long FreeBytes()
    {
        try { return new DriveInfo(Path.GetFullPath(BackupsDir)).AvailableFreeSpace; }
        catch { return long.MaxValue; }
    }

    /// <summary>Takes everything, keeps only the count.</summary>
    private sealed class CountingStream : Stream
    {
        public long Total { get; private set; }
        public override void Write(byte[] buffer, int offset, int count) => Total += count;
        public override void Write(ReadOnlySpan<byte> buffer) => Total += buffer.Length;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) { Total += count; return Task.CompletedTask; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { Total += buffer.Length; return default; }
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Deletes the oldest scheduled backups beyond the retention count (always keeps ≥ 1).</summary>
    public void Prune(int retain) => PruneToKeep(retain < 1 ? 1 : retain);

    /// <summary>Keeps the <paramref name="keep"/> newest scheduled backups and deletes the rest. Unlike
    /// <see cref="Prune"/>, <paramref name="keep"/> may be 0 — used to clear room before a new write.</summary>
    private void PruneToKeep(int keep)
    {
        foreach (var f in Beyond(keep))
            try { f.Delete(); } catch { /* ignore */ }
    }

    /// <summary>The stored backups beyond the <paramref name="keep"/> newest.</summary>
    private List<FileInfo> Beyond(int keep) => new DirectoryInfo(BackupsDir).GetFiles("*.zip")
        .OrderByDescending(f => f.LastWriteTimeUtc).Skip(Math.Max(0, keep)).ToList();

    public record StoredBackup(string Name, long SizeBytes, DateTime ModifiedUtc);

    public List<StoredBackup> ListStored() =>
        new DirectoryInfo(BackupsDir).GetFiles("*.zip")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new StoredBackup(f.Name, f.Length, f.LastWriteTimeUtc))
            .ToList();

    /// <summary>Resolves a stored-backup path safely (file name only, must live in BackupsDir).</summary>
    private string? ResolvePath(string name)
    {
        var safe = Path.GetFileName(name ?? "");
        if (string.IsNullOrWhiteSpace(safe) || !safe.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return null;
        var path = Path.Combine(BackupsDir, safe);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Opens a stored backup for reading (null = no such file). Deleting it meanwhile stays possible: the retention
    /// may run while somebody downloads.</summary>
    public Stream? OpenStored(string name)
    {
        var path = ResolvePath(name);
        if (path is null) return null;
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920,
                FileOptions.Asynchronous);
        }
        catch (FileNotFoundException) { return null; }
    }

    public bool DeleteStored(string name)
    {
        var path = ResolvePath(name);
        if (path is null) return false;
        try { File.Delete(path); return true; } catch { return false; }
    }
}
