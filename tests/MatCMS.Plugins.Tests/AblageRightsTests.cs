using System.Text;
using System.Text.RegularExpressions;
using MatCMS.Plugin.Ablage;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// The rights of the store (plugins/ablage, AblageRights) as pure functions: a new store is closed, a folder inherits until it sets its own, a public
/// folder under a closed one is public, roles from any source count, writing implies reading, the trash hides a whole subtree, the second factor is asked.
/// </summary>
public class AblageRightsTests
{
    private static Folder F(long id, long parent, string read = "", string readRoles = "", string write = "", string writeRoles = "", bool trashed = false) =>
        new(id, parent, "F" + id, "", id * 10, read, readRoles, write, writeRoles, DateTime.UtcNow, "", "", DateTime.UtcNow, trashed ? DateTime.UtcNow : null, "", "");

    private static Viewer Member(params string[] roles) => new() { MemberId = 7, Name = "Eva", Roles = new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase) };

    // 1 Verein (members read, board writes) > 2 Vorstand (board reads) > 3 Öffentlich (public)
    // 4 Satzung (public, top level) · 5 ohne Rechte (top level) > 6 Unterordner
    private static FolderTree Tree(bool trashVorstand = false) => new(new[]
    {
        F(1, 0, "members", "", "roles", "vorstand"),
        F(2, 1, "roles", "vorstand", trashed: trashVorstand),
        F(3, 2, "public"),
        F(4, 0, "public"),
        F(5, 0),
        F(6, 5),
    });

    [Fact]
    public void A_new_store_is_closed_and_inheritance_runs_down_the_tree()
    {
        var t = Tree();
        Assert.Equal(Access.None, AblageRights.CanRead(t, Member("vorstand"), 5));
        Assert.Equal(Access.None, AblageRights.CanRead(t, Member("vorstand"), 6));
        Assert.Equal(AblageRights.None, AblageRights.Read(t, 6).Mode);
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, Viewer.Backoffice, 6));
        // the board's folder inherits the write rule of "Verein"
        Assert.Equal(1, AblageRights.Write(t, 2).From);
        Assert.Equal(2, AblageRights.Read(t, 2).From);
    }

    [Fact]
    public void Read_rules_by_mode()
    {
        var t = Tree();
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, Viewer.Anonymous, 4));
        Assert.Equal(Access.None, AblageRights.CanRead(t, Viewer.Anonymous, 1));
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, Member(), 1));
        Assert.Equal(Access.None, AblageRights.CanRead(t, Member(), 2));
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, Member("VORSTAND"), 2));       // roles compare without case
        // an own setting wins over the inherited one, also towards MORE open
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, Viewer.Anonymous, 3));
    }

    [Fact]
    public void Writing_needs_a_role_and_implies_reading()
    {
        var t = new FolderTree(new[] { F(1, 0, "none", "", "roles", "kasse") });
        Assert.Equal(Access.None, AblageRights.CanWrite(t, Member("vorstand"), 1));
        Assert.Equal(Access.Allowed, AblageRights.CanWrite(t, Member("Kasse"), 1));
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, Member("kasse"), 1));
        Assert.Equal(Access.None, AblageRights.CanWrite(t, Viewer.Anonymous, 1));
        // "roles" without any role is nobody
        var empty = new FolderTree(new[] { F(1, 0, "roles", "", "roles", "") });
        Assert.Equal(Access.None, AblageRights.CanRead(empty, Member("x"), 1));
    }

    [Fact]
    public void The_trash_hides_the_whole_subtree_but_not_for_taking_things_back()
    {
        var t = Tree(trashVorstand: true);
        Assert.Equal(Access.None, AblageRights.CanRead(t, Member("vorstand"), 2));
        Assert.Equal(Access.None, AblageRights.CanRead(t, Viewer.Anonymous, 3));
        Assert.Equal(Access.None, AblageRights.CanRead(t, Viewer.Backoffice, 3));
        Assert.True(t.IsGone(3));
        Assert.Equal(Access.Allowed, AblageRights.CanWriteIgnoringTrash(t, Member("vorstand"), 2));
    }

    [Fact]
    public void A_second_factor_is_asked_where_the_site_wants_it()
    {
        var t = Tree();
        var noTwoFa = new Viewer { MemberId = 7, Roles = new HashSet<string> { "vorstand" }, TwoFactorRule = "write" };
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, noTwoFa, 2));
        Assert.Equal(Access.NeedsTwoFactor, AblageRights.CanWrite(t, noTwoFa, 2));
        var all = new Viewer { MemberId = 7, Roles = new HashSet<string> { "vorstand" }, TwoFactorRule = "all" };
        Assert.Equal(Access.NeedsTwoFactor, AblageRights.CanRead(t, all, 2));
        Assert.Equal(Access.Allowed, AblageRights.CanRead(t, all, 4));          // public stays public
        var withTwoFa = new Viewer { MemberId = 7, Roles = new HashSet<string> { "vorstand" }, TwoFactorRule = "all", TwoFactor = true };
        Assert.Equal(Access.Allowed, AblageRights.CanWrite(t, withTwoFa, 2));
    }

    [Fact]
    public void Roots_are_the_readable_folders_whose_parent_is_not()
    {
        var t = Tree();
        // the public folder below the closed board folder is public — and a root of its own
        Assert.Equal(new long[] { 3, 4 }, AblageRights.Roots(t, Viewer.Anonymous).Select(f => f.Id).OrderBy(x => x));
        // signed in without the board role, the public folder below the board folder is a root of its own
        Assert.Contains(3L, AblageRights.Roots(t, Member()).Select(f => f.Id));
        Assert.Equal(new long[] { 1, 4 }, AblageRights.Roots(t, Member("vorstand")).Select(f => f.Id).OrderBy(x => x));
    }

    [Fact]
    public void Modes_from_outside_are_cleaned_and_loops_are_found()
    {
        Assert.Equal("", AblageRights.CleanRead("everyone"));
        Assert.Equal("", AblageRights.CleanWrite("public"));
        Assert.Equal(new[] { "a", "b c" }, AblageRights.CleanRoles(" a, ,b c,A "));
        var t = Tree();
        Assert.True(t.WouldLoop(1, 3));
        Assert.True(t.WouldLoop(2, 2));
        Assert.False(t.WouldLoop(3, 4));
        // a loop in the data (a broken restore) does not hang anything
        var loop = new FolderTree(new[] { F(1, 2), F(2, 1, "public") });
        Assert.Equal(Access.Allowed, AblageRights.CanRead(loop, Viewer.Anonymous, 1));
        Assert.Equal(2, loop.Path(1).Count);
    }
}

/// <summary>The file checks of the store: allowed types by name AND content, names, the download header, keywords, the size limit while writing.</summary>
public class AblageTextTests
{
    [Fact]
    public void Content_must_fit_the_extension()
    {
        Assert.True(AblageText.LooksLike(".pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n")));
        Assert.False(AblageText.LooksLike(".pdf", Encoding.ASCII.GetBytes("<html><script>")));
        Assert.True(AblageText.LooksLike(".docx", new byte[] { 0x50, 0x4B, 3, 4, 0 }));
        Assert.False(AblageText.LooksLike(".docx", Encoding.ASCII.GetBytes("MZ\x90\0")));
        Assert.True(AblageText.LooksLike(".doc", new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }));
        Assert.True(AblageText.LooksLike(".png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.True(AblageText.LooksLike(".csv", Encoding.UTF8.GetBytes("a;b\n1;2")));
        Assert.False(AblageText.LooksLike(".txt", new byte[] { 0x41, 0, 0x42 }));
    }

    [Fact]
    public void Only_safe_types_are_allowed()
    {
        Assert.Equal(".pdf", AblageText.AllowedExt("Satzung 2026.PDF"));
        Assert.Equal("", AblageText.AllowedExt("seite.html"));
        Assert.Equal("", AblageText.AllowedExt("logo.svg"));
        Assert.Equal("", AblageText.AllowedExt("tool.exe"));
        Assert.Equal("", AblageText.AllowedExt("ohne-endung"));
        Assert.True(AblageText.Inline(".pdf"));
        Assert.False(AblageText.Inline(".docx"));
    }

    [Fact]
    public void Names_are_cleaned_and_the_header_carries_the_exact_name()
    {
        Assert.Equal("Protokoll.pdf", AblageText.CleanName(@"C:\Users\x\Protokoll.pdf"));
        Assert.Equal("evil.pdf", AblageText.CleanName("../../evil.pdf"));
        Assert.Equal("ab.pdf", AblageText.CleanName("a\"<b>.pdf"));
        Assert.Equal("Protokoll.pdf", AblageText.WithExt("Protokoll.docx", ".pdf"));
        var d = AblageText.Disposition(false, "Übersicht \"neu\".pdf");
        Assert.StartsWith("attachment; filename=\"", d);
        Assert.Contains("filename*=UTF-8''%C3%9Cbersicht%20%22neu%22.pdf", d);
        Assert.DoesNotContain("\"neu\"", d);
        Assert.StartsWith("inline;", AblageText.Disposition(true, "a.pdf"));
    }

    [Fact]
    public void Keywords_keep_their_spelling_without_doubles()
    {
        Assert.Equal(new[] { "Protokoll", "2026" }, AblageText.SplitTags("Protokoll, 2026, protokoll,  "));
        Assert.Equal("Mitglied 5", AblageText.MemberName(new PluginMember(5, "a@b.de", "a@b.de", "a@b.de", Array.Empty<string>())));
        Assert.Equal("Eva", AblageText.MemberName(new PluginMember(5, "eva@b.de", "Eva", "eva@b.de", Array.Empty<string>())));
    }

    [Fact]
    public async Task The_checked_stream_hashes_keeps_the_head_and_stops_at_the_limit()
    {
        var data = Encoding.ASCII.GetBytes("%PDF-1.4 hello");
        using (var s = new CheckedStream(new MemoryStream(data), 100))
        {
            await s.CopyToAsync(Stream.Null);
            Assert.Equal(data.Length, s.Length);
            Assert.True(AblageText.LooksLike(".pdf", s.Head));
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant(), s.Sha256Hex());
        }
        using var big = new CheckedStream(new MemoryStream(new byte[1000]), 999);
        await Assert.ThrowsAsync<TooLargeException>(() => big.CopyToAsync(Stream.Null));
    }
}

/// <summary>Every text key the store's code uses has its German and English text (AblageStrings); counted keys have both forms; every log action and message has words.</summary>
public class AblageStringsTests
{
    private static string Dir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MatCMS.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "plugins", "ablage");
    }

    private static IEnumerable<string> Code(string dir) => Directory.GetFiles(dir, "*.cs").Where(f => !f.EndsWith("AblageStrings.cs")).Select(File.ReadAllText);

    [Fact]
    public void Every_key_the_code_uses_has_both_languages()
    {
        var rows = AblageStrings.All.ToDictionary(r => r.Key, r => r);
        Assert.Equal(AblageStrings.All.Length, rows.Count);   // no key twice
        Assert.All(AblageStrings.All, r => Assert.True(r.De.Length > 0 && r.En.Length > 0, r.Key));
        var missing = Code(Dir()).SelectMany(t => Regex.Matches(t, @"""(ablage\.[a-z][a-zA-Z0-9.]*[a-zA-Z0-9])""").Select(m => m.Groups[1].Value))
            .Where(k => !rows.ContainsKey(k)).Distinct().ToList();
        Assert.True(missing.Count == 0, "without text: " + string.Join(", ", missing));
    }

    [Fact]
    public void Counted_keys_log_actions_and_messages_have_their_words()
    {
        var rows = AblageStrings.All.Select(r => r.Key).ToHashSet();
        var code = string.Concat(Code(Dir()));
        foreach (Match m in Regex.Matches(code, @"""(ablage\.count\.[a-z]+\.)"""))
        {
            Assert.Contains(m.Groups[1].Value + "1", rows);
            Assert.Contains(m.Groups[1].Value + "n", rows);
        }
        // every action written to the log: LogAsync(store, who, "<action>", …)
        foreach (Match m in Regex.Matches(code, @"LogAsync\([^,]+,\s*[^,]+,\s*(?:\w+ \? )?""([a-z.]+)""(?:\s*:\s*""([a-z.]+)"")?"))
            for (var g = 1; g <= 2; g++)
                if (m.Groups[g].Success) Assert.Contains("ablage.log." + m.Groups[g].Value, rows);
        // what a new file is logged as when it was not uploaded: UploadAsync(…, ct, "<action>")
        foreach (Match m in Regex.Matches(code, @"\bct,\s*""([a-z]+\.[a-z]+)""\)"))
            Assert.Contains("ablage.log." + m.Groups[1].Value, rows);
        foreach (var action in new[] { "upload", "version", "doc.create", "doc.pdf" }) Assert.Contains("ablage.log." + action, rows);
        foreach (var msg in new[] { "uploaded", "versionUploaded", "versionRestored", "folderCreated", "saved", "trashed", "restored", "nothing",
                                    "docCreated", "docSaved", "docUnchanged", "pdfStored" })
            Assert.Contains("ablage.msg." + msg, rows);
    }
}
