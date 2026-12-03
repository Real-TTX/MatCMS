using System.Text.Json;
using MatCMS.Cloud.Models;
using Microsoft.Extensions.Caching.Memory;

namespace MatCMS.Cloud.Services;

/// <summary>One file system of a host as measured (statfs): what holds the Docker data (every site's appdata volume, the
/// images, the containers' layers) and the cloud's own appdata. Also the wire shape of the agent's heartbeat and the JSON
/// stored on <see cref="Node.DisksJson"/> — so it is a class with settable properties.</summary>
public sealed class HostDisk
{
    /// <summary>What lives on it: <see cref="DiskSpace.RoleDocker"/>, <see cref="DiskSpace.RoleAppData"/> (one file system
    /// can carry both — the usual case: the cloud's appdata is a named volume inside the Docker data root).</summary>
    public List<string> Roles { get; set; } = new();

    /// <summary>The path it was measured for (Docker's data root as the daemon names it, or the appdata folder) — for
    /// display only.</summary>
    public string Path { get; set; } = "";

    public long Total { get; set; }
    public long Used { get; set; }

    /// <summary>Available to an unprivileged writer (statfs <c>f_bavail</c>) — what a site can still write. Used + Free can
    /// be less than Total: the file system keeps a reserve for root.</summary>
    public long Free { get; set; }

    /// <summary>Used share like <c>df</c> prints it: used / (used + available), rounded up.</summary>
    public int Percent => Used + Free <= 0 ? 0 : (int)Math.Ceiling(Used * 100.0 / (Used + Free));
}

/// <summary>
/// Disk space of the hosts — "Dieser Host" measured here, a node by its agent (<c>Disks</c> on the heartbeat, about once a
/// minute). The measurement is a statfs of a path (<see cref="DriveInfo"/>), no Docker call: inside a container <c>/</c> is
/// the container's overlay, whose statfs answers for the file system holding Docker's data root — where every site's
/// appdata volume lives. Docker's own <c>/system/df</c> would add up sizes but cannot say how much room is LEFT.
/// <para>The thresholds are fixed on purpose (no setting): a disk that runs full stops every site on it at once — SQLite
/// cannot write, uploads fail, an update cannot pull its image.</para>
/// </summary>
public static class DiskSpace
{
    public const string RoleDocker = "docker";
    public const string RoleAppData = "appdata";

    /// <summary>From this share on: a warning (attention list, notification).</summary>
    public const int WarnPercent = 85;

    /// <summary>From this share on — or below <see cref="CritFreeBytes"/> left, whatever the share — an error.</summary>
    public const int CritPercent = 95;
    public const long CritFreeBytes = 2L << 30;

    public const string Ok = "ok", Warn = "warn", Err = "err";

    public static string Level(HostDisk d) =>
        d.Total <= 0 ? Ok
        : d.Percent >= CritPercent || d.Free < CritFreeBytes ? Err
        : d.Percent >= WarnPercent ? Warn
        : Ok;

    public static int Rank(string? level) => level switch { Err => 2, Warn => 1, _ => 0 };

    /// <summary>The worst level of a host's file systems (no measurement = ok).</summary>
    public static string Worst(IEnumerable<HostDisk> disks) =>
        disks.Select(Level).OrderByDescending(Rank).FirstOrDefault() ?? Ok;

    /// <summary>The fullest file system (highest share), or null.</summary>
    public static HostDisk? Fullest(IEnumerable<HostDisk> disks) =>
        disks.OrderByDescending(d => Rank(Level(d))).ThenByDescending(d => d.Percent).FirstOrDefault();

    /// <summary>
    /// Whether a host's state is worth a mail, and what to remember. <paramref name="notified"/> is the level last mailed
    /// (null = none). A mail goes out when the level RISES (ok → warn, ok/warn → err) — once per rise, not once per tick;
    /// back to ok re-arms it; falling from err to warn remembers warn quietly, so climbing back to err mails again.
    /// </summary>
    public static (bool Send, string? Remember) Transition(string? notified, string level)
    {
        var was = Rank(notified);
        var now = Rank(level);
        if (now == 0) return (false, null);
        return (now > was, level);
    }

    /// <summary>
    /// Folds measurements of the same file system into one entry — the appdata volume usually sits inside Docker's data
    /// root, and showing the same disk twice reads like two disks. statfs gives no device id through .NET, so "same" is
    /// the same size and (nearly) the same room left: two different file systems of exactly the same byte size are
    /// rare, and the room left moves between two calls.
    /// </summary>
    public static List<HostDisk> Merge(IEnumerable<HostDisk> measured)
    {
        var result = new List<HostDisk>();
        foreach (var d in measured.Where(d => d.Total > 0))
        {
            var same = result.FirstOrDefault(r => r.Total == d.Total && Math.Abs(r.Free - d.Free) <= Math.Max(64L << 20, d.Total / 1000));
            if (same is null) { result.Add(new HostDisk { Roles = d.Roles.ToList(), Path = d.Path, Total = d.Total, Used = d.Used, Free = d.Free }); continue; }
            foreach (var r in d.Roles.Where(r => !same.Roles.Contains(r))) same.Roles.Add(r);
        }
        return result;
    }

    /// <summary>
    /// Measures this machine. <paramref name="dockerRoot"/>: Docker's data root as the daemon reports it (only a label —
    /// what is measured is <c>/</c> inside the container); <paramref name="appData"/>: the cloud's appdata folder (null on
    /// a node — the agent has none). Outside a container (development) only the appdata folder, or the working folder.
    /// Never throws: a path that cannot be measured is left out.
    /// </summary>
    public static List<HostDisk> Probe(string? dockerRoot, string? appData)
    {
        var measured = new List<HostDisk>();
        if (InContainer() && Measure("/") is { } root)
        {
            root.Roles.Add(RoleDocker);
            root.Path = string.IsNullOrWhiteSpace(dockerRoot) ? "/var/lib/docker" : dockerRoot;
            measured.Add(root);
        }
        if (!string.IsNullOrEmpty(appData) && Directory.Exists(appData) && Measure(appData) is { } data)
        {
            data.Roles.Add(RoleAppData);
            data.Path = appData;
            measured.Add(data);
        }
        if (measured.Count == 0 && Measure(Directory.GetCurrentDirectory()) is { } cwd)
        {
            cwd.Roles.Add(RoleAppData);
            cwd.Path = Directory.GetCurrentDirectory();
            measured.Add(cwd);
        }
        return Merge(measured);
    }

    private static bool InContainer() =>
        string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase)
        || File.Exists("/.dockerenv");

    private static HostDisk? Measure(string path)
    {
        try
        {
            // On Unix DriveInfo is a statvfs of the path itself (any path, not only a mount point); on Windows its root.
            var d = new DriveInfo(path);
            if (!d.IsReady || d.TotalSize <= 0) return null;
            return new HostDisk { Total = d.TotalSize, Used = Math.Max(0, d.TotalSize - d.TotalFreeSpace), Free = d.AvailableFreeSpace };
        }
        catch { return null; }
    }

    /// <summary>A node's last report (stored on its row), cleaned: at most 8 entries, known roles only, sane numbers. Used
    /// for the heartbeat (what the agent sends is not trusted) and for reading the row back.</summary>
    public static List<HostDisk> Clean(IEnumerable<HostDisk>? disks) =>
        (disks ?? Enumerable.Empty<HostDisk>())
            .Where(d => d is not null && d.Total > 0 && d.Used >= 0 && d.Free >= 0 && d.Used <= d.Total && d.Free <= d.Total)
            .Take(8)
            .Select(d => new HostDisk
            {
                Roles = (d.Roles ?? new()).Where(r => r is RoleDocker or RoleAppData).Distinct().ToList(),
                Path = (d.Path ?? "").Length > 200 ? d.Path![..200] : d.Path ?? "",
                Total = d.Total, Used = d.Used, Free = d.Free,
            })
            .ToList();

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? Serialize(List<HostDisk> disks) => disks.Count == 0 ? null : JsonSerializer.Serialize(disks, Json);

    public static List<HostDisk> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return Clean(JsonSerializer.Deserialize<List<HostDisk>>(json, Json)); } catch { return new(); }
    }
}

/// <summary>
/// The disk space of every host — "Dieser Host" measured now (cached a few seconds), every node from its agent's last
/// report. One implementation behind the Hosting pages, the attention list, the monitor's notification,
/// <c>/api/v1/hosting/disks</c> and MCP <c>get_disk_space</c>.
/// </summary>
public class HostDiskService
{
    private readonly DockerHostService _docker;
    private readonly IWebHostEnvironment _env;
    private readonly IMemoryCache _cache;

    public HostDiskService(DockerHostService docker, IWebHostEnvironment env, IMemoryCache cache)
    {
        _docker = docker; _env = env; _cache = cache;
    }

    /// <summary>One host. <paramref name="NodeId"/> null = "Dieser Host". <paramref name="SampledAt"/> null = never
    /// reported (an agent older than the field).</summary>
    public sealed record HostDisks(int? NodeId, string? PublicId, string Name, bool Online, DateTime? SampledAt, List<HostDisk> Disks)
    {
        public string Level => DiskSpace.Worst(Disks);
    }

    /// <summary>This machine. Docker's data root is asked once an hour (only a label); the measurement itself is a
    /// statfs and cached 10 s, because the dashboard, the attention card and the Hosting pages all ask.</summary>
    public async Task<List<HostDisk>> LocalAsync(CancellationToken ct = default) =>
        (await _cache.GetOrCreateAsync("hosting.local-disks", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(10);
            return DiskSpace.Probe(await DockerRootAsync(ct), StoragePaths.Root(_env));
        }))!;

    private async Task<string?> DockerRootAsync(CancellationToken ct)
    {
        if (_cache.TryGetValue("hosting.docker-root", out string? root)) return root;
        root = null;
        if (_docker.Configured)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            try { root = (await _docker.HostResourcesAsync(cts.Token))?.DockerRoot; } catch { }
        }
        _cache.Set("hosting.docker-root", root, TimeSpan.FromHours(root is null ? 0.02 : 1));
        return root;
    }

    public static HostDisks ForNode(Node n, DateTime utcNow) =>
        new(n.Id, n.PublicId, n.Name, n.IsOnline(utcNow), n.DisksAt, DiskSpace.Read(n.DisksJson));

    public async Task<List<HostDisks>> AllAsync(IEnumerable<Node> nodes, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var list = new List<HostDisks> { await ThisHostAsync(ct) };
        list.AddRange(nodes.Where(n => !n.Revoked).OrderBy(n => n.Name).Select(n => ForNode(n, now)));
        return list;
    }

    public async Task<HostDisks> ThisHostAsync(CancellationToken ct = default) =>
        new(null, null, "", true, DateTime.UtcNow, await LocalAsync(ct));

    /// <summary>REST and MCP: <paramref name="node"/> absent = every host; "local" = this host; else a node's public id.
    /// Missing = no such node.</summary>
    public async Task<(List<HostDisks>? Hosts, bool Missing)> QueryAsync(Nodes.NodeService nodes, string? node, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(node)) return (await AllAsync(await nodes.ListAsync(ct), ct), false);
        var (n, missing) = await nodes.ResolveHostAsync(node, ct);
        if (missing) return (null, true);
        return (new List<HostDisks> { n is null ? await ThisHostAsync(ct) : ForNode(n, DateTime.UtcNow) }, false);
    }

    /// <summary>The one JSON shape (REST, MCP, the hosting overview).</summary>
    public static object JsonOf(HostDisk d) => new
    {
        roles = d.Roles, path = d.Path, total = d.Total, used = d.Used, free = d.Free, percent = d.Percent, level = DiskSpace.Level(d),
    };

    public static object JsonOf(HostDisks h) => new
    {
        node = h.NodeId is null ? null : h.Name, nodeId = h.PublicId, thisHost = h.NodeId is null, online = h.Online, sampledAt = h.SampledAt,
        level = h.Level, disks = h.Disks.Select(JsonOf),
    };

    public static object Json(List<HostDisks> hosts) => new
    {
        warnPercent = DiskSpace.WarnPercent, critPercent = DiskSpace.CritPercent, critFreeBytes = DiskSpace.CritFreeBytes,
        hosts = hosts.Select(JsonOf),
    };
}
