using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatHosting.Modules;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MatCMS.HostingModule.Tests;

/// <summary>
/// The way of a company once, with both real apps: it books a cloud, then a website that belongs to it. Everything that MatHosting and the server do is done here as well, with what stands
/// in the module and nothing else. So a variable that an app calls differently, a health address that is gone or a cloud that offers something else is noticed in this repository.
/// </summary>
public sealed class BookedTests : IDisposable
{
    private const string CloudPassword = "Wolken über Freudental ", SitePassword = "blumen=$HOME \"fein\""; // a blank at the end and what a shell would like to change belong to them
    private const string CloudUrl = "https://k7m2qx9r.apps.example", SiteUrl = "https://p4t8wz2c.apps.example";
    private const string SiteName = "Blumen Hafenstern & Töchter";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matcms-hosting-" + Guid.NewGuid().ToString("N"));
    private readonly Blueprint _cloudPlan = Blueprints.Newest(MatCmsModule.Cloud), _sitePlan = Blueprints.Newest(MatCmsModule.Website);

    [Fact]
    public async Task A_company_books_a_cloud_and_a_website()
    {
        // the cloud: it opens with the password from the form, and the well-known one is worth nothing
        var secrets = new Dictionary<string, string> { ["api"] = RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32) };
        var key = secrets["api"];
        var cloudGiven = new Given("Meine Cloud", CloudUrl, new Dictionary<string, string> { ["password"] = CloudPassword }, secrets, new Dictionary<string, string>());
        await using var cloud = await RunningApp.StartAsync("MatCMS.Cloud", Path.Combine(_folder, "cloud"), _cloudPlan, cloudGiven);
        Assert.False(await cloud.SignInAsync("admin", "admin"));
        Assert.True(await cloud.SignInAsync("admin", CloudPassword));

        // it has no Docker of its own, and that is no fault the company would have to look after
        foreach (var page in new[] { "/admin", "/admin/hosting", "/admin/hosting/nodes", "/admin/hosting/nodes/details", "/admin/hosting/nodes/details?handler=Images" })
        {
            var text = Regex.Replace(await cloud.PageAsync(page), "<script.*?</script>", "", RegexOptions.Singleline); // a script holds the words for a broken connection
            Assert.Contains("nicht konfiguriert", text, StringComparison.Ordinal);
            Assert.DoesNotContain("nicht erreichbar", text, StringComparison.Ordinal);
            Assert.DoesNotContain("stat is-err", text, StringComparison.Ordinal);
            if (page != "/admin") Assert.DoesNotContain("badge-err", text, StringComparison.Ordinal); // that page rightly says that no mail goes out yet
        }

        // the server connects the website that is to come, as the agent of MatHosting does it
        var capability = Assert.Single(_sitePlan.Connections).Capability;
        Assert.Contains(capability, _cloudPlan.Api!.Provides);
        Assert.Equal("MAT_API_KEY", _cloudPlan.Api.KeyVariable);
        var consumer = Guid.NewGuid();
        var answer = await cloud.AskAsync(HttpMethod.Put, $"/api/bindings/{capability}/{consumer}", key, JsonContent.Create(new
        {
            managedBy = "mathosting",
            consumer = new { id = consumer, name = new Uri(SiteUrl).Host, url = SiteUrl },
            provider = new { url = CloudUrl, internalUrl = cloud.Address },
        }));
        var connections = JsonDocument.Parse(answer).RootElement.GetProperty("variables").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString()!);
        Assert.Equal((CloudUrl, cloud.Address), (connections["MAT_CMS_CLOUD_URL"], connections["MAT_CMS_CLOUD_INTERNAL_URL"]));

        // the website: online with its own password and its own name, closed to everybody else from the first second on
        var siteFolder = Path.Combine(_folder, "site");
        var siteGiven = new Given(SiteName, SiteUrl, new Dictionary<string, string> { ["password"] = SitePassword }, new Dictionary<string, string>(), connections);
        await using (var site = await RunningApp.StartAsync("MatCMS", siteFolder, _sitePlan, siteGiven))
        {
            Assert.Contains($"– {SiteName}</title>", await site.PageAsync("/login"), StringComparison.Ordinal);
            Assert.False(await site.SignInAsync("admin", "admin"));
            Assert.True(await site.SignInAsync("admin", SitePassword));

            // it has found its cloud without anybody's help, and there it is known by its name and its address
            await site.UntilAsync("it has reported to its cloud", async () => await NumberAsync(cloud, key, "online") == 1);
            Assert.Equal((1, 0), (await NumberAsync(cloud, key, "instances"), await NumberAsync(cloud, key, "pending"))); // "pending" is what the note of the module reads
            var list = await cloud.PageAsync("/admin/instances");
            Assert.Contains(SiteName, list, StringComparison.Ordinal);
            Assert.Contains(SiteUrl, list, StringComparison.Ordinal);

            // "sign in with the cloud" leads a browser to the address in the internet, not into the network of the server
            await site.UntilAsync("it knows the address of its cloud", () => Task.FromResult(Setting(siteFolder, "cloud.publicUrl") == CloudUrl));
        }

        // after any change both start again, now without what was only for the first time: the passwords stay what they were
        await using (var site = await RunningApp.StartAsync("MatCMS", siteFolder, _sitePlan, siteGiven with { ServiceName = "Ganz anders", Settings = new Dictionary<string, string>() }, first: false))
        {
            Assert.Contains($"– {SiteName}</title>", await site.PageAsync("/login"), StringComparison.Ordinal);
            Assert.True(await site.SignInAsync("admin", SitePassword));
        }

        await cloud.DisposeAsync();
        await using var again = await RunningApp.StartAsync("MatCMS.Cloud", Path.Combine(_folder, "cloud"), _cloudPlan, cloudGiven with { Settings = new Dictionary<string, string>() }, first: false);
        Assert.False(await again.SignInAsync("admin", "admin"));
        Assert.True(await again.SignInAsync("admin", CloudPassword));
        Assert.Equal(1, await NumberAsync(again, key, "instances"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a virus scanner may still look at a file; the folder is in the folder for temporary files
        }
    }

    private static async Task<int> NumberAsync(RunningApp cloud, string key, string name) =>
        JsonDocument.Parse(await cloud.AskAsync(HttpMethod.Get, "/api/state", key)).RootElement.GetProperty("values").GetProperty(name).GetProperty("value").GetInt32();

    private static string? Setting(string folder, string key)
    {
        using var file = new SqliteConnection($"Data Source={Path.Combine(folder, "appdata", "matcms.db")};Mode=ReadOnly");
        file.Open();
        using var command = file.CreateCommand();
        command.CommandText = "SELECT Value FROM SiteSettings WHERE Key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }
}
