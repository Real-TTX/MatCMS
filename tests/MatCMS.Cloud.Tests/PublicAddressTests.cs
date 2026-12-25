using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using MatCMS.Cloud.Services.Nodes;
using MatCMS.Shared;
using MatPlatform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MatCMS.Cloud.Tests;

/// <summary>
/// Where people open the cloud (<see cref="CloudContext.PublicUrl"/>): what an operator entered, else what whoever runs the container gave it (<c>MAT_PUBLIC_URL</c>). A cloud that MatOS or
/// MatHosting started has nothing in its settings. It told its sites no address, and "Mit der Cloud anmelden" sent the browser into the Docker network.
/// </summary>
public sealed class PublicAddressTests : IDisposable
{
    private const string Given = "https://cloud.apps.example", Entered = "https://cloud.firma.example";

    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public PublicAddressTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private CloudContext Cloud(string? given) => new(_db, MatPlatformSettings.From(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["MAT_PUBLIC_URL"] = given }).Build(), "matcmscloud"));

    private async Task EnterAsync(string? address)
    {
        _db.CloudSettings.Add(new CloudSetting { Key = SettingKeys.CanonicalUrl, Value = address });
        await _db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(null, null, null)]                       // nobody said anything: as before, the address of the request counts
    [InlineData(null, Given, Given)]
    [InlineData("", Given, Given)]
    [InlineData("  ", Given + "/", Given)]
    [InlineData(Entered + "/", Given, Entered)]          // a domain of its own beats the address the hoster made up
    [InlineData(Entered, null, Entered)]
    [InlineData(null, "matcms-cloud:8080", null)]        // no address for a browser
    [InlineData(null, "ftp://cloud.apps.example", null)]
    public async Task What_somebody_entered_counts_else_what_the_container_was_given(string? entered, string? given, string? expected)
    {
        if (entered is not null) await EnterAsync(entered);
        var cloud = Cloud(given);
        Assert.Equal(expected, cloud.PublicUrl);

        var http = new DefaultHttpContext();
        (http.Request.Scheme, http.Request.Host) = ("http", new HostString("matcms-cloud", 8080));
        Assert.Equal(expected ?? "http://matcms-cloud:8080", cloud.CanonicalBaseUrl(http.Request));
        Assert.Equal(expected ?? "", cloud.CanonicalBaseUrl(null));
    }

    [Fact]
    public async Task A_site_hears_it_with_every_heartbeat()
    {
        var instance = new Instance { PublicId = "site1", Name = "Blumen Hafenstern", TokenHash = "x", Status = InstanceStatus.Approved };
        _db.Instances.Add(instance);
        await _db.SaveChangesAsync();
        Assert.Equal(Given, await HeardAsync(Cloud(Given)));
        Assert.Null(await HeardAsync(Cloud(null)));
        await EnterAsync(Entered);
        Assert.Equal(Entered, await HeardAsync(Cloud(Given)));

        async Task<string?> HeardAsync(CloudContext cloud)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["MatCmsCloud:Docker:Endpoint"] = "" }).Build();
            var instances = new InstanceService(_db, new DockerHostService(config, NullLogger<DockerHostService>.Instance),
                new ReleaseWatcher(new GhcrClient(new NoHttp(), NullLogger<GhcrClient>.Instance), NullLogger<ReleaseWatcher>.Instance),
                new ProfileService(_db, new SecretProtector(new EphemeralDataProtectionProvider())), cloud, null!);
            return (await instances.RecordHeartbeatAsync(instance, new HeartbeatRequest { ProtocolVersion = CloudProtocol.Version, SiteName = "Blumen Hafenstern" })).CloudPublicUrl;
        }
    }

    [Fact]
    public void A_node_gets_it_in_its_start_command()
    {
        var node = new Node { PublicId = "n1", Name = "fra-1", TokenHash = "x" };
        Assert.Contains("MatCmsNode__CloudUrl=" + Given, Nodes(Cloud(Given)).AgentCommand(node));
        Assert.Contains("MatCmsNode__CloudUrl=<CLOUD-URL>", Nodes(Cloud(null)).AgentCommand(node));

        NodeService Nodes(CloudContext cloud) => new(_db, new SecretProtector(new EphemeralDataProtectionProvider()), new NodeSignal(), cloud, new HttpContextAccessor(),
            NullLogger<NodeService>.Instance, new DockerHostService(new ConfigurationBuilder().Build(), NullLogger<DockerHostService>.Instance), null!);
    }
}
