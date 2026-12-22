using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MatCMS.Models;
using MatCMS.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// A backup is written to a file and read from a file, never held in memory. It used to be built as one block of bytes: 300 MB of
/// pictures cost 1.4 GB, which the process kept until its next restart — a round of backups over all sites of a server filled its
/// memory and took every site on it down (22.12.2026).
/// </summary>
public class BackupStreamingTests : IDisposable
{
    private readonly Harness _site = new();
    public void Dispose() => _site.Dispose();

    private ContentTransferService Transfer => new(_site.Db, _site.Env, _site.Runner, _site.Data);
    private BackupManager Manager => new(_site.Db, Transfer, _site.Env);
    private string BackupsDir => Manager.BackupsDir;

    private string Upload(string name, int bytes)
    {
        var dir = StoragePaths.Uploads(_site.Env);
        Directory.CreateDirectory(dir);
        var data = new byte[bytes];
        new Random(name.GetHashCode()).NextBytes(data);   // like a picture: does not shrink
        File.WriteAllBytes(Path.Combine(dir, name), data);
        return Path.Combine(dir, name);
    }

    private string[] Files() => new DirectoryInfo(BackupsDir).GetFiles().Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private string OldBackup(string name, int hoursAgo)
    {
        var path = Path.Combine(BackupsDir, name);
        File.WriteAllText(path, "old");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hoursAgo));
        return name;
    }

    /// <summary>Counts what arrives, and how much at once.</summary>
    private sealed class Meter : Stream
    {
        public long Total { get; private set; }
        public int Largest { get; private set; }
        private void Count(int n) { Total += n; Largest = Math.Max(Largest, n); }
        public override void Write(byte[] buffer, int offset, int count) => Count(count);
        public override void Write(ReadOnlySpan<byte> buffer) => Count(buffer.Length);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) { Count(count); return Task.CompletedTask; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { Count(buffer.Length); return default; }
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

    [Fact]
    public async Task The_media_goes_out_in_small_pieces_and_not_as_one_block()
    {
        Upload("a.jpg", 6_000_000);
        Upload("b.jpg", 6_000_000);
        var meter = new Meter();
        await Transfer.ExportAsync(meter, new ContentTransferService.BackupOptions());
        Assert.True(meter.Total > 12_000_000);
        Assert.True(meter.Largest < 1_000_000, $"{meter.Largest} bytes in one piece");
    }

    /// <summary>The trap was a comfortable signature: whoever gets bytes back has the whole site in memory. So there is none.</summary>
    [Fact]
    public void Nothing_that_makes_or_reads_a_backup_deals_in_byte_arrays()
    {
        foreach (var type in new[] { typeof(ContentTransferService), typeof(BackupManager), typeof(CloudBackupService) })
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Assert.False(Bytes(m.ReturnType), $"{type.Name}.{m.Name} returns bytes");
                Assert.DoesNotContain(m.GetParameters(), p => Bytes(p.ParameterType));
            }

        static bool Bytes(Type t) => t == typeof(byte[]) || (t.IsGenericType && t.GetGenericArguments().Any(Bytes));
    }

    [Fact]
    public async Task The_content_keeps_its_shape_a_BOM_and_indented_lines()
    {
        var backup = await Transfer.ExportAsync(new ContentTransferService.BackupOptions());
        using var zip = new ZipArchive(new MemoryStream(backup));
        using var content = new MemoryStream();
        zip.GetEntry("content.json")!.Open().CopyTo(content);
        var bytes = content.ToArray();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.NotEqual(0xEF, bytes[3]);                                   // one, not two
        Assert.Matches("^\\{\r?\n  \"", Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public async Task A_stored_backup_restores_from_its_file_and_a_plain_JSON_file_still_does()
    {
        var picture = Upload("bild.jpg", 300_000);
        var original = File.ReadAllBytes(picture);
        _site.Db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.SiteName, Value = "Käse & Söhne" });
        _site.Db.SaveChanges();

        var name = await Manager.RunAsync(new BackupScheduleConfig());
        Assert.StartsWith("kaese_soehne_auto_", name);
        Assert.Equal(new[] { name }, Files());

        string json;
        using (var zip = ZipFile.OpenRead(Path.Combine(BackupsDir, name)))
        using (var r = new StreamReader(zip.GetEntry("content.json")!.Open())) json = r.ReadToEnd();

        async Task ChangeAsync()
        {
            _site.Db.ChangeTracker.Clear();
            _site.Db.SiteSettings.Single(s => s.Key == SettingKeys.SiteName).Value = "Anders";
            await _site.Db.SaveChangesAsync();
            _site.Db.ChangeTracker.Clear();
        }
        string NameNow() { _site.Db.ChangeTracker.Clear(); return _site.Db.SiteSettings.Single(s => s.Key == SettingKeys.SiteName).Value!; }

        await ChangeAsync();
        File.Delete(picture);
        await using (var stored = Manager.OpenStored(name)!)
        {
            Assert.True((await Transfer.InspectAsync(stored)).HasAssets);
            await Transfer.ImportAsync(stored);                            // the same stream again: it starts from the beginning
        }
        Assert.Equal("Käse & Söhne", NameNow());
        Assert.Equal(original, File.ReadAllBytes(picture));

        await ChangeAsync();
        await Transfer.ImportAsync(new MemoryStream(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(json)).ToArray()));
        Assert.Equal("Käse & Söhne", NameNow());

        Assert.Null(Manager.OpenStored("gibt-es-nicht.zip"));
        Assert.Null(Manager.OpenStored("../" + name + ".txt"));
    }

    [Fact]
    public async Task An_empty_file_is_refused_and_a_stream_that_cannot_be_rewound_too()
    {
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => Transfer.ImportAsync(new MemoryStream()));
        Assert.Equal("Die Datei ist leer.", empty.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Transfer.InspectAsync(new MemoryStream()));
        // ZipArchive would read such a stream into memory without a word — exactly what must not come back.
        using var forward = new GZipStream(new MemoryStream(), CompressionMode.Decompress);
        await Assert.ThrowsAsync<ArgumentException>(() => Transfer.ImportAsync(forward));
    }

    [Fact]
    public async Task A_backup_that_fails_half_way_costs_no_older_one_and_leaves_nothing_behind()
    {
        var old = OldBackup("site_auto_alt.zip", 24);
        var picture = Upload("gesperrt.jpg", 100_000);
        using (new FileStream(picture, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => Manager.RunAsync(new BackupScheduleConfig { Retain = 1 }));
        Assert.Equal(new[] { old }, Files());

        var name = await Manager.RunAsync(new BackupScheduleConfig { Retain = 1 });      // and the next one takes its place
        Assert.Equal(new[] { name }, Files());
    }

    [Fact]
    public async Task What_a_stopped_process_left_half_written_is_cleared_away_and_never_counts_as_a_backup()
    {
        var left = OldBackup("site_auto_2026-12-01-020000.zip.part", 48);
        Assert.Empty(Manager.ListStored());
        Assert.Null(Manager.OpenStored(left));
        var running = Path.Combine(BackupsDir, "gerade.zip.part");                        // one that is being written right now
        File.WriteAllText(running, "x");
        var name = await Manager.RunAsync(new BackupScheduleConfig());
        Assert.Equal(new[] { "gerade.zip.part", name }.OrderBy(n => n, StringComparer.Ordinal), Files());
    }

    /// <summary>A site on a disk with as much room as the test says.</summary>
    private sealed class OnADisk(Harness h, ContentTransferService transfer, Func<long> free) : BackupManager(h.Db, transfer, h.Env)
    {
        protected override long FreeBytes() => free();
    }

    private const int MB = 1024 * 1024;

    private string OldBackupOf(int bytes)
    {
        var name = OldBackup("site_auto_alt.zip", 24);
        File.WriteAllBytes(Path.Combine(BackupsDir, name), new byte[bytes]);
        File.SetLastWriteTimeUtc(Path.Combine(BackupsDir, name), DateTime.UtcNow.AddHours(-24));
        return name;
    }

    [Fact]
    public async Task On_a_full_disk_the_old_backup_makes_room_for_one_that_will_fit()
    {
        OldBackupOf(15 * MB);
        Upload("bild.jpg", 2 * MB);
        var name = await new OnADisk(_site, Transfer, () => 1 * MB).RunAsync(new BackupScheduleConfig { Retain = 1 });
        Assert.Equal(new[] { name }, Files());
    }

    [Fact]
    public async Task On_a_full_disk_no_old_backup_is_given_up_for_one_that_would_not_fit_or_fails()
    {
        var old = OldBackupOf(3 * MB);
        var picture = Upload("bild.jpg", 4 * MB);
        var disk = new OnADisk(_site, Transfer, () => 1 * MB);
        var full = await Assert.ThrowsAsync<IOException>(() => disk.RunAsync(new BackupScheduleConfig { Retain = 1 }));
        Assert.Contains("nicht genug Platz", full.Message);
        Assert.Equal(new[] { old }, Files());

        OldBackupOf(40 * MB);                                                             // now it would fit, but cannot be made
        using (new FileStream(picture, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => disk.RunAsync(new BackupScheduleConfig { Retain = 1 }));
        Assert.Equal(new[] { old }, Files());
    }

    [Fact]
    public async Task What_a_killed_backup_left_is_cleared_before_the_space_is_measured()
    {
        var old = OldBackupOf(15 * MB);
        OldBackup("site_auto_x.zip.1234.part", 2);
        // Room enough as soon as the leftover is gone: then nobody has to give up a backup early.
        long low = long.MaxValue;
        long Free() { var f = Directory.GetFiles(BackupsDir, "*.part").Length == 0 ? 900L * MB : 1L * MB; low = Math.Min(low, f); return f; }
        var name = await new OnADisk(_site, Transfer, Free).RunAsync(new BackupScheduleConfig { Retain = 2 });
        Assert.Equal(900L * MB, low);
        Assert.Equal(new[] { old, name }.OrderBy(n => n, StringComparer.Ordinal), Files());
    }

    [Fact]
    public async Task A_download_that_would_fill_the_disk_is_refused()
    {
        Upload("bild.jpg", 2 * MB);
        await Assert.ThrowsAsync<IOException>(() => new OnADisk(_site, Transfer, () => 11 * MB).ExportToTempFileAsync(new ContentTransferService.BackupOptions()));
        Assert.Empty(Files());
        await using var fits = await new OnADisk(_site, Transfer, () => 13 * MB).ExportToTempFileAsync(new ContentTransferService.BackupOptions());
        Assert.True(fits.Length > 2 * MB);
    }

    [Fact]
    public async Task Two_backups_in_the_same_second_do_not_disturb_each_other()
    {
        Upload("bild.jpg", 2_000_000);
        using var other = new Harness();                                                  // a second request has a database context of its own
        var env = _site.Env;
        var second = new BackupManager(other.Db, new ContentTransferService(other.Db, env, other.Runner, other.Data), env);
        var names = await Task.WhenAll(Task.Run(() => Manager.RunAsync(new BackupScheduleConfig(), "manual")), Task.Run(() => second.RunAsync(new BackupScheduleConfig(), "manual")));
        Assert.Equal(names.Distinct().OrderBy(n => n, StringComparer.Ordinal), Files());
        foreach (var n in names)
        {
            using var zip = ZipFile.OpenRead(Path.Combine(BackupsDir, n));
            Assert.Equal(2_000_000, zip.GetEntry("assets/bild.jpg")!.Length);
        }
    }

    [Fact]
    public async Task A_download_is_a_file_that_is_gone_once_it_was_sent()
    {
        Upload("bild.jpg", 200_000);
        var file = await Manager.ExportToTempFileAsync(new ContentTransferService.BackupOptions());
        Assert.Single(Files());
        Assert.Empty(Manager.ListStored());                                               // not offered as a stored backup meanwhile
        using (var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true)) Assert.NotNull(zip.GetEntry("assets/bild.jpg"));
        await file.DisposeAsync();
        Assert.Empty(Files());
    }

    [Fact]
    public void The_estimate_counts_the_files_that_are_packed()
    {
        Upload("a.jpg", 1000);
        Upload("b.jpg", 500);
        Directory.CreateDirectory(Path.Combine(StoragePaths.Uploads(_site.Env), "unter"));
        File.WriteAllText(Path.Combine(StoragePaths.Uploads(_site.Env), "unter", "c.jpg"), "is not packed either");
        Assert.Equal(1500, Transfer.EstimateFileBytes(new ContentTransferService.BackupOptions()));
        Assert.Equal(0, Transfer.EstimateFileBytes(new ContentTransferService.BackupOptions { Assets = false }));
    }
}

/// <summary>The same through the pages of the back office: make, download, look into and restore a backup.</summary>
public class BackupPagesTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient c, string url, Dictionary<string, string> form)
    {
        form["__RequestVerificationToken"] = AppFactory.Token(await c.GetStringAsync("/admin/backup"))!;
        return await AppFactory.PostAsync(c, url, form);
    }

    [Fact]
    public async Task A_backup_is_made_downloaded_inspected_and_restored_through_the_page()
    {
        var c = _app.Browser();
        await AppFactory.LoginAsync(c);
        var dir = Path.Combine(_app.Root, "appdata", "backups");

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(c, "/admin/backup?handler=RunNow", new())).StatusCode);
        var name = Path.GetFileName(Assert.Single(Directory.GetFiles(dir)));
        Assert.EndsWith(".zip", name);

        var stored = await c.GetAsync("/admin/backup?handler=Download&name=" + name);
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        Assert.Equal("application/zip", stored.Content.Headers.ContentType!.MediaType);
        Assert.Equal(name, stored.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(dir, name)), await stored.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/admin/backup?handler=Download&name=nein.zip")).StatusCode);

        var direct = await PostAsync(c, "/admin/backup?handler=Export", new() { ["IncPages"] = "true", ["IncSettings"] = "true" });
        Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        var bytes = await direct.Content.ReadAsByteArrayAsync();
        using (var zip = new ZipArchive(new MemoryStream(bytes))) Assert.NotNull(zip.GetEntry("content.json"));
        Assert.Equal(new[] { name }, Directory.GetFiles(dir).Select(Path.GetFileName));      // the download's own file is gone

        async Task<HttpResponseMessage> SendAsync(string handler, bool confirm)
        {
            var token = AppFactory.Token(await c.GetStringAsync("/admin/backup"))!;
            var file = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("application/zip") } };
            var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { file, "ImportFile", "sicherung.zip" } };
            if (confirm) form.Add(new StringContent("true"), "Confirm");
            return await c.PostAsync("/admin/backup?handler=" + handler, form);
        }
        var info = await (await SendAsync("Inspect", false)).Content.ReadAsStringAsync();
        Assert.Contains("\"ok\":true", info);
        Assert.Matches("\"pages\":[1-9]", info);

        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync("Import", true)).StatusCode);
        Assert.Contains("Restored", Regex.Replace(await c.GetStringAsync("/admin/backup?tab=restore"), "<script.*?</script>", "", RegexOptions.Singleline));

        await PostAsync(c, "/admin/backup?handler=RestoreStored", new() { ["name"] = name });
        Assert.Contains("Restored", await c.GetStringAsync("/admin/backup?tab=schedule"));
        using var scope = _app.Services.CreateScope();
        Assert.NotEmpty(scope.ServiceProvider.GetRequiredService<Data.AppDbContext>().Pages);
    }
}
