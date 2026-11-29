using MatCMS.Data;
using MatCMS.Services;
using MatCMS.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// The cloud's way to open a site's MCP server for an AI client without anybody signing in there: the dedicated
/// <see cref="InstanceConfig.SiteMcp"/> field (a free settings row still never reaches <c>mcp.enabled</c>) and the cloud-made keys
/// (<see cref="InstanceConfig.SiteApiKeys"/>: hash and rights only), which the site keeps in line with the cloud's list without ever touching
/// its own keys or reviving a key its admin revoked.
/// </summary>
public class SiteMcpCloudTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _app;
    public SiteMcpCloudTests(AppFactory app) => _app = app;

    private static readonly Func<string, CancellationToken, Task<byte[]?>> NoBundles = (_, _) => Task.FromResult<byte[]?>(null);
    private int _revision = 500;

    private async Task<CloudSyncService.SyncResult> ApplyAsync(InstanceConfig config)
    {
        config.Revision = ++_revision;
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CloudSyncService>().ApplyAsync(config, NoBundles);
    }

    private T Use<T>(Func<AppDbContext, T> f)
    {
        using var scope = _app.Services.CreateScope();
        return f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private string? McpSetting() => Use(db => db.SiteSettings.AsNoTracking().FirstOrDefault(s => s.Key == SettingKeys.McpEnabled)?.Value);

    private static ConfigSiteApiKey Cloud(int id, string key, string name, string rights) =>
        new() { CloudId = id, Name = name, Prefix = key[..10], Hash = SiteKeyRights.Hash(key), Rights = rights };

    private async Task<IList<McpClientTool>?> ToolsAsync(string key)
    {
        var http = _app.CreateClient();
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key },
            }, http, ownsHttpClient: true);
            await using var client = await McpClient.CreateAsync(transport);
            return await client.ListToolsAsync();
        }
        catch (HttpRequestException) { return null; }
    }

    [Fact]
    public async Task The_cloud_switches_the_server_on_and_its_keys_get_in_while_the_sites_own_keys_stay_untouched()
    {
        _app.CreateClient();
        var keyA = SiteKeyRights.NewKey();
        var keyB = SiteKeyRights.NewKey();
        (int Id, string Key) own;
        using (var scope = _app.Services.CreateScope())
        {
            var (row, key) = await scope.ServiceProvider.GetRequiredService<SiteApiKeyService>().CreateAsync("ERP", ["shop:read"], null);
            own = (row.Id, key);
        }

        // A free settings row carrying the switch is refused, as for every protected key.
        await ApplyAsync(new InstanceConfig { Settings = new() { [SettingKeys.McpEnabled] = "1" } });
        Assert.NotEqual("1", McpSetting());

        // The field does it, and the cloud's key is in (with what it may do).
        var on = await ApplyAsync(new InstanceConfig { SiteMcp = "allow", SiteApiKeys = [Cloud(7, keyA, "Claude Code", "core.pages:write,core.media:read,unsinn")] });
        Assert.True(on.Ok, on.Error);
        Assert.Equal("1", McpSetting());
        var tools = await ToolsAsync(keyA);
        Assert.NotNull(tools);
        Assert.Contains(tools!, t => t.Name == "update_block");
        Assert.DoesNotContain(tools!, t => t.Name == "update_theme");          // core.design was not given
        var rowA = Use(db => db.SiteApiKeys.AsNoTracking().Single(k => k.CloudKeyId == 7));
        Assert.Equal("core.media:read,core.pages:write", rowA.Rights);          // cleaned again on the site

        // Same list again: nothing changes (no second row for the same key).
        await ApplyAsync(new InstanceConfig { SiteApiKeys = [Cloud(7, keyA, "Claude Code", "core.pages:write,core.media:read")] });
        Assert.Equal(1, Use(db => db.SiteApiKeys.Count(k => k.CloudKeyId == 7)));

        // A key the cloud no longer lists is revoked; a new one arrives; the site's own key is never touched.
        await ApplyAsync(new InstanceConfig { SiteApiKeys = [Cloud(8, keyB, "Cursor", "core.design:read")] });
        Assert.Null(await ToolsAsync(keyA));
        Assert.NotNull(await ToolsAsync(keyB));
        Assert.Null(Use(db => db.SiteApiKeys.AsNoTracking().Single(k => k.Id == own.Id)).RevokedAt);

        // Revoked HERE by the site's admin: the cloud's list does not bring it back. And a cloud key cannot be deleted (only revoked).
        using (var scope = _app.Services.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<SiteApiKeyService>();
            var idB = Use(db => db.SiteApiKeys.AsNoTracking().Single(k => k.CloudKeyId == 8).Id);
            Assert.True(await svc.RevokeAsync(idB));
            Assert.False(await svc.DeleteAsync(idB));
        }
        await ApplyAsync(new InstanceConfig { SiteApiKeys = [Cloud(8, keyB, "Cursor", "core.design:read")] });
        Assert.Null(await ToolsAsync(keyB));

        // A delivered key that is not a key (bad hash, a known id with another hash) is refused and reported, never stored.
        var bad = await ApplyAsync(new InstanceConfig { SiteApiKeys = [new ConfigSiteApiKey { CloudId = 9, Name = "Kaputt", Hash = "abc", Rights = "core.pages:write" },
                                                                        Cloud(8, SiteKeyRights.NewKey(), "Cursor", "core.design:write")] });
        Assert.Contains(bad.Report, r => r.Kind == "apikey" && r.Outcome == "failed");
        Assert.False(Use(db => db.SiteApiKeys.Any(k => k.CloudKeyId == 9)));
        Assert.Equal("core.design:read", Use(db => db.SiteApiKeys.AsNoTracking().Single(k => k.CloudKeyId == 8).Rights));

        // No word leaves it alone; "deny" switches it off.
        await ApplyAsync(new InstanceConfig { SiteMcp = null });
        Assert.Equal("1", McpSetting());
        await ApplyAsync(new InstanceConfig { SiteMcp = "deny" });
        Assert.Equal("0", McpSetting());
    }
}
