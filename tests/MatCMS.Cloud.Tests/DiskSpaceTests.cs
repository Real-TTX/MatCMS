using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using MatCMS.Cloud.Services.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MatCMS.Cloud.Tests;

/// <summary>Disk space per host: the levels the bars, the attention list and the mail share; one mail per RISE, not per
/// monitor tick; the same file system measured twice is shown once; what an agent reports is cleaned before it is stored;
/// and the new notification event reaches whoever already hears about a node going offline.</summary>
public sealed class DiskSpaceTests : IDisposable
{
    private const long GB = 1L << 30;

    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public DiskSpaceTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private static HostDisk Disk(long total, long used, long free, params string[] roles) =>
        new() { Total = total, Used = used, Free = free, Roles = roles.ToList(), Path = "/var/lib/docker" };

    [Fact]
    public void Levels_follow_the_share_as_df_counts_it_and_a_hard_floor_of_free_space()
    {
        Assert.Equal(DiskSpace.Ok, DiskSpace.Level(Disk(100 * GB, 50 * GB, 50 * GB)));
        Assert.Equal(DiskSpace.Warn, DiskSpace.Level(Disk(100 * GB, 85 * GB, 15 * GB)));
        Assert.Equal(DiskSpace.Err, DiskSpace.Level(Disk(100 * GB, 95 * GB, 5 * GB)));
        // The root reserve: used + available < total. df counts used / (used + available) — so does the level.
        var reserved = Disk(100 * GB, 80 * GB, 14 * GB);
        Assert.Equal(86, reserved.Percent);
        Assert.Equal(DiskSpace.Warn, DiskSpace.Level(reserved));
        // A small disk with little left is an error whatever its share says.
        Assert.Equal(DiskSpace.Err, DiskSpace.Level(Disk(10 * GB, 8 * GB + GB / 2, GB)));
        // Not measured: nothing to warn about.
        Assert.Equal(DiskSpace.Ok, DiskSpace.Level(new HostDisk()));
        Assert.Equal(DiskSpace.Ok, DiskSpace.Worst(new List<HostDisk>()));
        Assert.Equal(DiskSpace.Err, DiskSpace.Worst(new[] { Disk(100 * GB, 10 * GB, 90 * GB), Disk(100 * GB, 99 * GB, GB) }));
    }

    [Fact]
    public void A_mail_goes_out_once_per_rise_and_re_arms_when_the_disk_has_room_again()
    {
        Assert.Equal((false, (string?)null), DiskSpace.Transition(null, DiskSpace.Ok));
        Assert.Equal((true, DiskSpace.Warn), DiskSpace.Transition(null, DiskSpace.Warn));
        Assert.Equal((false, DiskSpace.Warn), DiskSpace.Transition(DiskSpace.Warn, DiskSpace.Warn));     // next tick: quiet
        Assert.Equal((true, DiskSpace.Err), DiskSpace.Transition(DiskSpace.Warn, DiskSpace.Err));       // worse: again
        Assert.Equal((false, DiskSpace.Warn), DiskSpace.Transition(DiskSpace.Err, DiskSpace.Warn));     // a little better: quiet
        Assert.Equal((true, DiskSpace.Err), DiskSpace.Transition(DiskSpace.Warn, DiskSpace.Err));       // …and worse again: mail
        Assert.Equal((false, (string?)null), DiskSpace.Transition(DiskSpace.Err, DiskSpace.Ok));        // room again: re-armed
        Assert.Equal((true, DiskSpace.Err), DiskSpace.Transition(null, DiskSpace.Err));
    }

    [Fact]
    public void The_same_file_system_measured_for_docker_and_appdata_is_one_entry()
    {
        var merged = DiskSpace.Merge(new[]
        {
            Disk(500 * GB, 200 * GB, 280 * GB, DiskSpace.RoleDocker),
            Disk(500 * GB, 200 * GB + 10 * (1L << 20), 280 * GB - 10 * (1L << 20), DiskSpace.RoleAppData),   // moved a little between the calls
            Disk(100 * GB, 10 * GB, 90 * GB, DiskSpace.RoleAppData),                                       // another disk
            new HostDisk { Roles = { DiskSpace.RoleAppData } },                                             // could not be measured
        });
        Assert.Equal(2, merged.Count);
        Assert.Equal(new[] { DiskSpace.RoleDocker, DiskSpace.RoleAppData }, merged[0].Roles);
        Assert.Equal("Docker + appdata", HostFmt.DiskRoles(merged[0]));
        Assert.Equal(new[] { DiskSpace.RoleAppData }, merged[1].Roles);
    }

    [Fact]
    public void Probing_this_machine_measures_at_least_one_file_system()
    {
        var disks = DiskSpace.Probe(null, Directory.GetCurrentDirectory());
        var d = Assert.Single(disks);
        Assert.True(d.Total > 0);
        Assert.True(d.Used >= 0 && d.Free >= 0 && d.Used + d.Free <= d.Total);
        Assert.Contains(DiskSpace.RoleAppData, d.Roles);
    }

    [Fact]
    public void What_an_agent_reports_is_cleaned_before_it_is_stored()
    {
        var cleaned = DiskSpace.Clean(new[]
        {
            new HostDisk { Total = 100, Used = 40, Free = 50, Roles = { "docker", "evil<script>" }, Path = new string('x', 500) },
            new HostDisk { Total = 100, Used = 400, Free = 50, Roles = { "docker" } },   // more used than there is
            new HostDisk { Total = 0, Used = 0, Free = 0 },
            new HostDisk { Total = 100, Used = -1, Free = 50 },
        }.Concat(Enumerable.Range(0, 20).Select(_ => new HostDisk { Total = 10, Used = 1, Free = 9 })));
        Assert.Equal(8, cleaned.Count);
        Assert.Equal(new[] { "docker" }, cleaned[0].Roles);
        Assert.Equal(200, cleaned[0].Path.Length);
        Assert.Empty(DiskSpace.Read("not json"));
        Assert.Empty(DiskSpace.Read(null));
    }

    [Fact]
    public async Task A_heartbeat_with_disks_is_stored_on_the_node_and_one_without_keeps_the_last_report()
    {
        var node = new Node { PublicId = "n1", Name = "fra-1", TokenHash = "x" };
        _db.Nodes.Add(node);
        await _db.SaveChangesAsync();
        var docker = new DockerHostService(new ConfigurationBuilder().Build(), NullLogger<DockerHostService>.Instance);
        var nodes = new NodeService(_db, new SecretProtector(new EphemeralDataProtectionProvider()), new NodeSignal(), new CloudContext(_db),
            new HttpContextAccessor(), NullLogger<NodeService>.Instance, docker, null!);

        await nodes.HeartbeatAsync(node, new NodeHeartbeatRequest
        {
            ProtocolVersion = NodeProtocol.Version, Wait = false,
            Disks = new() { Disk(100 * GB, 90 * GB, 10 * GB, DiskSpace.RoleDocker) },
        }, CancellationToken.None);
        var stored = HostDiskService.ForNode(node, DateTime.UtcNow);
        Assert.NotNull(node.DisksAt);
        var d = Assert.Single(stored.Disks);
        Assert.Equal(90, d.Percent);
        Assert.Equal(DiskSpace.Warn, stored.Level);

        // An older agent sends no disks: the last report stays (and keeps being shown as it was).
        await nodes.HeartbeatAsync(node, new NodeHeartbeatRequest { ProtocolVersion = NodeProtocol.Version, Wait = false }, CancellationToken.None);
        Assert.Single(DiskSpace.Read(node.DisksJson));
    }

    [Fact]
    public void The_mail_names_the_host_and_only_the_full_file_systems()
    {
        var (ev, inst, subject, body) = InstanceMonitorService.DiskMail("Node fra-1", new()
        {
            Disk(100 * GB, 96 * GB, 4 * GB, DiskSpace.RoleDocker, DiskSpace.RoleAppData),
            new HostDisk { Total = 100 * GB, Used = 10 * GB, Free = 90 * GB, Roles = { DiskSpace.RoleAppData }, Path = "/srv/other" },
        });
        Assert.Equal(NotifyEvents.DiskFull, ev);
        Assert.Null(inst);
        Assert.Contains("Node fra-1", subject);
        Assert.Contains("96 %", subject);
        Assert.Contains("Docker + appdata (/var/lib/docker)", body);
        Assert.DoesNotContain("/srv/other", body);
    }

    [Fact]
    public void Disk_space_mails_reach_whoever_hears_about_nodes_going_offline_until_the_matrix_is_saved_again()
    {
        Assert.Contains(NotifyEvents.DiskFull, NotifyEvents.FleetOnly);

        // A matrix saved before the event existed: the admins and an address heard about nodes going offline.
        var old = new NotifyMatrix
        {
            Rows =
            {
                new NotifyRow { Key = NotificationService.GroupAdmins, Events = { NotifyEvents.Offline, NotifyEvents.NodeOffline } },
                new NotifyRow { Key = "e:ops@example.com", Events = { NotifyEvents.NodeOffline } },
                new NotifyRow { Key = "e:sites@example.com", Events = { NotifyEvents.Offline } },
                new NotifyRow { Key = NotificationService.GroupOperators, Events = { NotifyEvents.Offline } },
            },
        };
        var upgraded = NotificationService.Normalise(NotificationService.Upgrade(old));
        Assert.Contains(NotifyEvents.DiskFull, upgraded.Rows.Single(r => r.Key == NotificationService.GroupAdmins).Events);
        Assert.Contains(NotifyEvents.DiskFull, upgraded.Rows.Single(r => r.Key == "e:ops@example.com").Events);
        Assert.DoesNotContain(NotifyEvents.DiskFull, upgraded.Rows.Single(r => r.Key == "e:sites@example.com").Events);
        Assert.DoesNotContain(NotifyEvents.DiskFull, upgraded.Rows.Single(r => r.Key == NotificationService.GroupOperators).Events);
        Assert.Contains(NotifyEvents.DiskFull, upgraded.Known!);

        // Saved again with the box unticked: it stays unticked.
        upgraded.Rows.Single(r => r.Key == "e:ops@example.com").Events.Remove(NotifyEvents.DiskFull);
        var again = NotificationService.Normalise(NotificationService.Upgrade(upgraded));
        Assert.DoesNotContain(NotifyEvents.DiskFull, again.Rows.Single(r => r.Key == "e:ops@example.com").Events);
    }
}
