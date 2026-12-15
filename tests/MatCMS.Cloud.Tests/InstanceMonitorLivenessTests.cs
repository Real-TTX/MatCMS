using MatCMS.Cloud.Data;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatCMS.Cloud.Tests;

/// <summary>
/// The watchdog judges "offline" by the heartbeat time as it is NOW, not as it was when its tick started. A tick that spent
/// minutes waiting for a slow Docker daemon reported every site offline that had beaten in the meantime — half of cloud2's
/// fleet every eight minutes, while all of it was beating (14.12.2026).
/// </summary>
[Collection("InstanceClock")]
public sealed class InstanceMonitorLivenessTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");

    public InstanceMonitorLivenessTests()
    {
        _conn.Open();
        using var db = NewDb();
        db.Database.EnsureCreated();
        InstanceService.StartedUtc = DateTime.UtcNow - TimeSpan.FromHours(1);   // no start-up window
    }

    public void Dispose() => _conn.Dispose();

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);

    [Fact]
    public async Task A_beat_during_the_tick_keeps_the_site_online_and_is_not_written_back()
    {
        int id;
        using (var setup = NewDb())
        {
            var i = new Instance { PublicId = "p1", TokenHash = "h", Name = "Site", LastHeartbeatUtc = DateTime.UtcNow - TimeSpan.FromMinutes(1) };
            setup.Instances.Add(i);
            setup.SaveChanges();
            id = i.Id;
        }

        // The tick loads its list ...
        using var tick = NewDb();
        var all = await tick.Instances.ToListAsync();
        var site = all.Single();

        // ... then spends minutes on Docker, while the site keeps beating (another request, another context) ...
        var beat = DateTime.UtcNow;
        using (var request = NewDb())
        {
            var i = request.Instances.Single(x => x.Id == id);
            i.LastHeartbeatUtc = beat;
            i.OfflineNotified = false;
            request.SaveChanges();
        }
        site.LastHeartbeatUtc = DateTime.UtcNow - TimeSpan.FromMinutes(4);   // what an old reading looks like by now
        Assert.False(InstanceService.IsOnline(site));                        // the bug: judged from the old reading

        // ... and reads it again before judging.
        site.Name = "Renamed by the reclassification";                       // a change of the tick's own must survive
        await InstanceMonitorService.RefreshLivenessAsync(tick, all, default);
        Assert.True(InstanceService.IsOnline(site));
        Assert.Equal(beat, site.LastHeartbeatUtc);
        Assert.False(tick.Entry(site).Property(x => x.LastHeartbeatUtc).IsModified);
        Assert.True(tick.Entry(site).Property(x => x.Name).IsModified);

        // A beat landing after the refresh is not overwritten by the tick's save.
        var later = beat + TimeSpan.FromSeconds(30);
        using (var request = NewDb())
        {
            request.Instances.Single(x => x.Id == id).LastHeartbeatUtc = later;
            request.SaveChanges();
        }
        await tick.SaveChangesAsync();
        using var check = NewDb();
        var stored = check.Instances.Single(x => x.Id == id);
        Assert.Equal(later, stored.LastHeartbeatUtc);
        Assert.Equal("Renamed by the reclassification", stored.Name);
    }

    [Fact]
    public async Task A_site_that_really_stopped_beating_is_still_offline()
    {
        using (var setup = NewDb())
        {
            setup.Instances.Add(new Instance { PublicId = "p2", TokenHash = "h", Name = "Gone", LastHeartbeatUtc = DateTime.UtcNow - TimeSpan.FromMinutes(5) });
            setup.SaveChanges();
        }
        using var tick = NewDb();
        var all = await tick.Instances.ToListAsync();
        await InstanceMonitorService.RefreshLivenessAsync(tick, all, default);
        Assert.False(InstanceService.IsOnline(all.Single()));
    }
}
