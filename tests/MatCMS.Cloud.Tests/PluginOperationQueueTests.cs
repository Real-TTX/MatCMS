using System.Text.Json;
using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using MatCMS.Shared;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MatCMS.Cloud.Tests;

/// <summary>
/// A plugin operation really reaches the queue. REST and MCP read the instance WITHOUT tracking; the log line of the queueing used to hang that
/// untracked instance on its navigation, EF then tried to insert the instance a second time, and every run_plugin_operation failed — on the
/// REST route as an empty 400, on MCP as "An error occurred". Nothing tested it past the refusals.
/// </summary>
public sealed class PluginOperationQueueTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public PluginOperationQueueTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private InstanceService Instances()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["MatCmsCloud:Docker:Endpoint"] = "" }).Build();
        var protector = new SecretProtector(new EphemeralDataProtectionProvider());
        return new InstanceService(_db, new DockerHostService(config, NullLogger<DockerHostService>.Instance),
            new ReleaseWatcher(new GhcrClient(new NoHttp(), NullLogger<GhcrClient>.Instance), NullLogger<ReleaseWatcher>.Instance),
            new ProfileService(_db, protector), new CloudContext(_db), null!);
    }

    [Fact]
    public async Task An_operation_on_an_instance_read_without_tracking_is_queued()
    {
        var ops = new List<PluginOperationInfo>
        {
            new() { Name = "guestguide.unit.list", Plugin = "guestguide", PluginName = "Guest Guide", Writes = false },
            new() { Name = "guestguide.unit.create", Plugin = "guestguide", PluginName = "Guest Guide", Writes = true }
        };
        _db.Instances.Add(new Instance
        {
            PublicId = "site1", Name = "Villa", Status = InstanceStatus.Approved, PluginOperationsJson = JsonSerializer.Serialize(ops), PluginOperationsAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var instances = Instances();
        var key = new ApiKey { Name = "test", AllInstances = true, CanRestore = true };
        var instance = await instances.FindForKeyAsync("site1", key, track: false);
        Assert.NotNull(instance);
        var service = new PluginOperationService(instances);

        var read = await service.RunAsync(instance!, key, "guestguide.unit.list", "{}", by: "api:test");
        Assert.True(read.Ok, read.Error);
        var write = await service.RunAsync(instance!, key, "guestguide.unit.create", """{"name":"Nada"}""", by: "mcp:test");
        Assert.True(write.Ok, write.Error);

        _db.ChangeTracker.Clear();
        Assert.Equal(1, await _db.Instances.CountAsync());                                   // not inserted a second time
        var queued = await _db.ContentOps.OrderBy(o => o.Id).ToListAsync();
        Assert.Equal(new[] { "guestguide.unit.list", "guestguide.unit.create" }, queued.Select(o => o.Kind));
        Assert.False(queued[0].Overwrite);
        Assert.True(queued[1].Overwrite);
        Assert.Equal(2, await _db.InstanceEvents.CountAsync(e => e.Kind == InstanceEventKind.ContentOpQueued));
    }
}
