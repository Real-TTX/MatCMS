using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using MatCMS.Cloud.Services.Nodes;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Api;

/// <summary>
/// Hosting over the operator API — everything the Hosting UI does, so an AI agent can do it too:
/// the module switch, container status/actions/logs per instance, and the cloud's own self-update. All
/// through the same services as the UI (<see cref="HostingActionsService"/>, <see cref="CloudUpdaterService"/>).
/// <para>Rights: reading status needs any valid key. Container actions and logs need
/// <see cref="ApiKey.CanManageHosting"/> and honour the key's instance scope (unknown and out-of-scope
/// both answer 404). The cloud-wide actions — switching the module, updating the cloud — need
/// <see cref="ApiKey.CanManageHosting"/> AND an all-instances key: they reach further than any scoped
/// list could.</para>
/// </summary>
public static class HostingApi
{
    private static async Task<(ApiKey? key, IResult? error)> CallerAsync(HttpContext ctx, ApiKeyService keys)
    {
        var key = await keys.AuthenticateAsync(ctx.Request.Headers.Authorization.ToString(), ctx.RequestAborted);
        if (key is not null) ctx.Items[Services.Nodes.NodeService.ApiKeyItem] = key;   // "who asked" in node job history
        return key is null
            ? (null, Results.Json(new { error = "Ungültiger oder fehlender API-Schlüssel." }, statusCode: StatusCodes.Status401Unauthorized))
            : (key, null);
    }

    private static IResult? RequireHosting(ApiKey key) => key.CanManageHosting ? null
        : Results.Json(new { error = "Dieser Schlüssel darf kein Hosting steuern." }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult? RequireCloudWide(ApiKey key) => key.CanManageHosting && key.AllInstances ? null
        : Results.Json(new { error = "Cloud-weite Hosting-Aktionen brauchen das Hosting-Recht UND einen Schlüssel für alle Instanzen." },
            statusCode: StatusCodes.Status403Forbidden);

    private static IResult NotFoundInstance() =>
        Results.Json(new { error = "Instanz nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);

    private static object ContainerJson(Instance i, DockerHostService.ContainerDetails? d) => new
    {
        hosting = i.Hosting.ToString().ToLowerInvariant(),
        local = HostingActionsService.IsLocal(i),
        onNode = HostingActionsService.IsOnNode(i),
        canAct = HostingActionsService.CanAct(i),
        cloudManaged = i.CloudManaged,
        containerState = i.ContainerState,
        localPort = i.LocalPort,
        container = d is null ? null : new
        {
            id = d.Id, name = d.Name, image = d.Image, imageId = d.ImageId, state = d.State,
            startedAt = d.StartedAt, restartCount = d.RestartCount, publishedPort = d.PublishedPort,
            cloudManaged = d.CloudManaged, health = d.Health,
        },
    };

    public static void MapHostingApi(this WebApplication app)
    {
        // ---- Module switch ---------------------------------------------------------------------------
        app.MapGet("/api/v1/hosting", async (HttpContext ctx, ApiKeyService keys, CloudContext cloud, DockerHostService docker) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            return Results.Ok(new
            {
                enabled = cloud.Flag(SettingKeys.HostingEnabled),
                dockerConfigured = docker.Configured,
                dockerReachable = await docker.IsReachableAsync(ctx.RequestAborted),
                canManageHosting = key!.CanManageHosting,
            });
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/hosting", async (HttpContext ctx, ApiKeyService keys, CloudContext cloud, HostingSwitchDto b) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            await cloud.SaveAsync(new Dictionary<string, string?> { [SettingKeys.HostingEnabled] = b.Enabled ? "1" : "0" });
            return Results.Ok(new { ok = true, enabled = b.Enabled });
        }).RequireRateLimiting("operatorApi");

        // ---- Container per instance ------------------------------------------------------------------
        app.MapGet("/api/v1/instances/{publicId}/container", async (HttpContext ctx, string publicId, ApiKeyService keys,
            InstanceService instances, HostingActionsService hosting) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            await hosting.RefreshAsync(inst, ctx.RequestAborted);
            return Results.Ok(ContainerJson(inst, await hosting.DetailsAsync(inst, ctx.RequestAborted)));
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/instances/{publicId}/container/{action}", async (HttpContext ctx, string publicId, string action,
            ApiKeyService keys, InstanceService instances, HostingActionsService hosting) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            await hosting.RefreshAsync(inst, ctx.RequestAborted);

            HostingActionsService.ActionResult r;
            if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
                r = await hosting.UpdateAsync(inst, ctx.RequestAborted);
            else if (HostingActionsService.ParsePower(action) is { } p)
                r = await hosting.PowerAsync(inst, p, ctx.RequestAborted);
            else
                return Results.Json(new { error = "Unbekannte Aktion. Erlaubt: start, stop, restart, update." }, statusCode: StatusCodes.Status400BadRequest);

            return r.Ok
                ? Results.Ok(new { ok = true, message = r.Message, containerState = inst.ContainerState })
                : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        app.MapGet("/api/v1/instances/{publicId}/container/logs", async (HttpContext ctx, string publicId, int? tail,
            ApiKeyService keys, InstanceService instances, HostingActionsService hosting) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            // Logs can carry request paths, stack traces and the like — reading them is an operator matter.
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            await hosting.RefreshAsync(inst, ctx.RequestAborted);
            var (ok, text) = await hosting.LogsAsync(inst, tail ?? 200, ctx.RequestAborted);
            return ok ? Results.Ok(new { ok = true, tail = tail ?? 200, logs = text })
                      : Results.Json(new { ok = false, error = text }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        // ---- Removing an instance (same four ways and guards as Instances/Delete) -----------------------
        // `mode` is required and has no default: unregister (the site keeps running), keep-data (container goes, volumes
        // stay), full (container + volumes) or backup-first (backup arrives, THEN full — answered 202, the watchdog finishes
        // it). EVERY way deletes the instance's cloud-side backups — even unregister, their rows cascade with the record — so
        // every way asks for the restore right as well.
        app.MapDelete("/api/v1/instances/{publicId}", async (HttpContext ctx, string publicId, string? mode,
            ApiKeyService keys, InstanceService instances, InstanceRemovalService removals) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            if (!InstanceRemovalService.IsKnownMode(mode))
                return Results.Json(new { error = "Der Parameter mode ist Pflicht. Erlaubt: unregister, keep-data, full, backup-first." }, statusCode: StatusCodes.Status400BadRequest);
            if (!key!.CanRestore)
                return Results.Json(new { error = "Dieser Schlüssel darf keine Instanzen entfernen (fehlendes Restore-Recht)." }, statusCode: StatusCodes.Status403Forbidden);
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var r = await removals.RemoveByModeAsync(inst, mode, ctx.RequestAborted, by: "api:" + key!.Name);
            if (!r.Ok) return Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
            return r.Removed ? Results.Ok(new { ok = true, removed = true, message = r.Message })
                             : Results.Json(new { ok = true, removed = false, message = r.Message }, statusCode: StatusCodes.Status202Accepted);
        }).RequireRateLimiting("operatorApi");

        // Takes a removal back that waits on its backup — the only way out of the wait other than the backup arriving.
        app.MapDelete("/api/v1/instances/{publicId}/removal", async (HttpContext ctx, string publicId,
            ApiKeyService keys, InstanceService instances, InstanceRemovalService removals) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            if (!inst.RemovalPending)
                return Results.Json(new { ok = false, error = "Für diese Instanz ist kein Entfernen vorgemerkt." }, statusCode: StatusCodes.Status409Conflict);
            var r = await removals.CancelPendingAsync(inst, ctx.RequestAborted);
            return Results.Ok(new { ok = true, message = r.Message });
        }).RequireRateLimiting("operatorApi");

        // ---- Provisioning (increment 4: here or on a node) -------------------------------------------
        app.MapPost("/api/v1/hosting/instances", async (HttpContext ctx, ApiKeyService keys, NodeService nodes, ProfileService profiles, HostingService hosting,
            ProvisionDto b) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            // Creates a site no scope list could name yet — cloud-wide.
            if (RequireCloudWide(key!) is { } g) return g;

            int? nodeId = null;
            if (!string.IsNullOrWhiteSpace(b.NodeId) && b.NodeId != "local")
            {
                var node = await nodes.FindByPublicIdAsync(b.NodeId, track: false);
                if (node is null) return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
                nodeId = node.Id;
            }
            var profileId = b.ProfileId ?? (await profiles.DefaultProfileAsync())?.Id ?? 0;
            var r = await hosting.ProvisionAsync(b.Name, profileId, b.Domain, b.ImageTag, nodeId, b.PushCanonical ?? true, ctx.RequestAborted);
            return r.Ok
                ? Results.Ok(new { ok = true, containerName = r.ContainerName, port = r.Port, domainFailed = r.DomainFailed, message = r.Message })
                : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        // ---- Moving between hosts (increment 5) ---------------------------------------------------------
        app.MapPost("/api/v1/instances/{publicId}/migrate", async (HttpContext ctx, string publicId, MigrateDto b,
            ApiKeyService keys, InstanceService instances, NodeService nodes, Services.Nodes.MigrationService migrations) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            // Removing the old copy deletes its data volume — the destructive half needs the restore right too.
            if (b.RemoveSource == true && !key!.CanRestore)
                return Results.Json(new { error = "Die alte Kopie entfernen braucht zusätzlich das Wiederherstellen-Recht." }, statusCode: StatusCodes.Status403Forbidden);
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            Node? node = null;
            if (!string.IsNullOrWhiteSpace(b.Target) && b.Target != "local")
            {
                node = await nodes.FindByPublicIdAsync(b.Target);
                if (node is null) return Results.Json(new { error = "Ziel-Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            }
            var (m, err) = await migrations.StartAsync(inst, node, b.RemoveSource ?? false, "api:" + key!.Name, ctx.RequestAborted);
            return m is null
                ? Results.Json(new { ok = false, error = err }, statusCode: StatusCodes.Status409Conflict)
                : Results.Json(new { ok = true, migration = Services.Nodes.MigrationService.Json(m) }, statusCode: StatusCodes.Status202Accepted);
        }).RequireRateLimiting("operatorApi");

        app.MapGet("/api/v1/instances/{publicId}/migrations", async (HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances,
            Services.Nodes.MigrationService migrations) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var inst = await instances.FindForKeyAsync(publicId, key!, track: false);
            if (inst is null) return NotFoundInstance();
            return Results.Ok((await migrations.HistoryAsync(inst.Id, 10, ctx.RequestAborted)).Select(Services.Nodes.MigrationService.Json));
        }).RequireRateLimiting("operatorApi");

        // ---- Reverse proxy (increment 3) --------------------------------------------------------------
        // Hosting dashboard data: every host with its size and load, every MatCMS container with what it uses.
        // Cloud-wide (it lists every site), so it needs the hosting right on an all-instances key.
        app.MapGet("/api/v1/hosting/overview", async (HttpContext ctx, ApiKeyService keys, HostingOverviewService overview) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            if (RequireCloudWide(key!) is { } denied) return denied;
            return Results.Json(HostingOverviewJson.Overview(await overview.BuildAsync(ctx.RequestAborted)));
        }).RequireRateLimiting("operatorApi");

        // Disk space per host: ?node=<node id> for one node, "local" for this cloud's host, absent = every host. This host
        // is measured now, a node as its agent last reported it (about once a minute). Same right as the overview.
        app.MapGet("/api/v1/hosting/disks", async (HttpContext ctx, ApiKeyService keys, NodeService nodes, HostDiskService disks, string? node) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            if (RequireCloudWide(key!) is { } denied) return denied;
            var (hosts, missing) = await disks.QueryAsync(nodes, node, ctx.RequestAborted);
            if (missing) return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            return Results.Json(HostDiskService.Json(hosts!));
        }).RequireRateLimiting("operatorApi");

        // The MatCMS images of ONE host: ?node=<node id> (as in /api/v1/nodes), absent or "local" = this cloud's host.
        app.MapGet("/api/v1/hosting/images", async (HttpContext ctx, ApiKeyService keys, NodeService nodes, HostImagesService images, string? node) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            if (RequireCloudWide(key!) is { } denied) return denied;
            var (n, missing) = await nodes.ResolveHostAsync(node);
            if (missing) return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            var r = await images.ListAsync(n, ctx.RequestAborted);
            return r.Images is null ? Results.Json(new { error = r.Error }, statusCode: StatusCodes.Status503ServiceUnavailable)
                : Results.Json(HostingOverviewJson.Images(r.Images, r.Versions));
        }).RequireRateLimiting("operatorApi");

        // Removes only old, untagged MatCMS images no container uses — the same call as the host page's Docker tab.
        app.MapPost("/api/v1/hosting/images/prune", async (HttpContext ctx, ApiKeyService keys, NodeService nodes, HostImagesService images, string? node) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            if (RequireCloudWide(key!) is { } denied) return denied;
            var (n, missing) = await nodes.ResolveHostAsync(node);
            if (missing) return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            var (ok, message, r) = await images.PruneAsync(n, ctx.RequestAborted);
            return ok ? Results.Json(new { removed = r?.Removed ?? 0, bytesReclaimed = r?.BytesReclaimed ?? 0 })
                : Results.Json(new { error = message }, statusCode: StatusCodes.Status502BadGateway);
        }).RequireRateLimiting("operatorApi");

        // Instance updates: the candidates, a run for a chosen subset, its progress. Scoped to the key — a scoped key
        // sees and updates only its own instances. Starting needs the hosting right.
        app.MapGet("/api/v1/hosting/updates", async (HttpContext ctx, ApiKeyService keys, InstanceUpdatesService updates, ReleaseWatcher releases) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            var list = await updates.CandidatesAsync(i => ApiKeyService.CanAccess(key!, i), ctx.RequestAborted);
            return Results.Json(new
            {
                latest = releases.LatestVersion,
                instances = list.Select(i => new { instanceId = i.PublicId, name = i.Name, node = i.Node?.Name, version = i.Version }),
            });
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/updates", async (HttpContext ctx, StartUpdatesDto? b, ApiKeyService keys, InstanceUpdatesService updates) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            if (RequireHosting(key!) is { } denied) return denied;
            var r = await updates.StartAsync(b?.InstanceIds, i => ApiKeyService.CanAccess(key!, i), ctx.RequestAborted);
            return r.Ok ? Results.Json(new { runId = r.RunId, count = r.Count })
                : Results.Json(new { error = r.Error }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        app.MapGet("/api/v1/hosting/updates/{runId}", async (HttpContext ctx, string runId, ApiKeyService keys, InstanceUpdatesService updates) =>
        {
            var (key, err) = await CallerAsync(ctx, keys);
            if (err is not null) return err;
            return updates.Progress(runId) is { } p ? Results.Json(p) : Results.Json(new { error = "Lauf nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
        }).RequireRateLimiting("operatorApi");

        app.MapGet("/api/v1/hosting/proxy", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            return Results.Ok(proxy.PublicConfig());
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/hosting/proxy", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy,
            Services.Proxy.ProxyService.ProxyConfigInput b) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            // The proxy setting decides where EVERY published site is routed — cloud-wide.
            if (RequireCloudWide(key!) is { } g) return g;
            await proxy.UpdateSettingsAsync(b);
            return Results.Ok(proxy.PublicConfig());
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/proxy/test", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var r = await proxy.TestAsync(null, ctx.RequestAborted);
            return Results.Ok(new { ok = r.Ok, provider = r.Kind, message = r.Message });
        }).RequireRateLimiting("operatorApi");

        app.MapGet("/api/v1/instances/{publicId}/domain", async (HttpContext ctx, string publicId, bool? check,
            ApiKeyService keys, InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var s = await proxy.StatusAsync(inst, check ?? true, ctx.RequestAborted);
            return Results.Ok(Services.Proxy.ProxyService.StatusJson(s));
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/instances/{publicId}/domain", async (HttpContext ctx, string publicId, DomainDto b,
            ApiKeyService keys, InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            if (Services.Proxy.ProxyService.NormaliseDomain(b.Domain) is null)
                return Results.Json(new { ok = false, error = "Keine gültige Domain (nur ein Hostname, z. B. shop.example.de — ohne Pfad, Port oder *)." },
                    statusCode: StatusCodes.Status400BadRequest);
            var r = await proxy.PublishAsync(inst, b.Domain, b.PushCanonical ?? true, ctx.RequestAborted, b.Www ?? false);
            return r.Ok ? Results.Ok(new { ok = true, domain = r.Domain, message = r.Message })
                        : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/instances/{publicId}/domain", async (HttpContext ctx, string publicId, bool? pushCanonical,
            ApiKeyService keys, InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var r = await proxy.UnpublishAsync(inst, pushCanonical ?? true, ctx.RequestAborted);
            return r.Ok ? Results.Ok(new { ok = true, message = r.Message })
                        : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        // ---- Further domains of one instance (www.…, old domains) — they live where the main domain lives ----------
        static object ExtraJson(Models.InstanceDomain d) => new
        {
            domain = d.Domain, mode = d.Mode, via = d.Via, provider = d.Provider, routeId = d.RouteId, error = d.Error, publishedAt = d.PublishedAt,
        };

        app.MapGet("/api/v1/instances/{publicId}/domains", async (HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances,
            Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            return Results.Ok(new { main = inst.ProxyDomain, extra = (await proxy.ExtraDomainsAsync(inst.Id, ctx.RequestAborted)).Select(ExtraJson) });
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/instances/{publicId}/domains", async (HttpContext ctx, string publicId, ExtraDomainDto b, ApiKeyService keys,
            InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var r = await proxy.AddExtraDomainAsync(inst, b.Domain, b.Mode, ctx.RequestAborted);
            return r.Ok ? Results.Ok(new { ok = true, domain = r.Domain, message = r.Message })
                        : Results.Json(new { ok = false, domain = r.Domain, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/instances/{publicId}/domains/{domain}", async (HttpContext ctx, string publicId, string domain, ApiKeyService keys,
            InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var r = await proxy.RemoveExtraDomainAsync(inst, domain, ctx.RequestAborted);
            return r.Ok ? Results.Ok(new { ok = true, message = r.Message })
                        : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        // ---- Automatic host address of one instance ----------------------------------------------------
        app.MapPost("/api/v1/instances/{publicId}/host-address", async (HttpContext ctx, string publicId, bool? pushCanonical,
            ApiKeyService keys, InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var r = await proxy.PublishHostAddressAsync(inst, pushCanonical ?? true, ct: ctx.RequestAborted);
            return r.Ok ? Results.Ok(new { ok = true, hostAddress = r.Domain, message = r.Message })
                        : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/instances/{publicId}/host-address", async (HttpContext ctx, string publicId, bool? pushCanonical,
            ApiKeyService keys, InstanceService instances, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return NotFoundInstance();
            var r = await proxy.RemoveHostAddressAsync(inst, pushCanonical ?? true, ctx.RequestAborted);
            return r.Ok ? Results.Ok(new { ok = true, message = r.Message })
                        : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        // ---- Automatic addresses of "Dieser Host" + backfill (nodes: PUT /api/v1/nodes/{id} autoDomainEnabled/-Base) ----
        app.MapGet("/api/v1/hosting/auto-domain", async (HttpContext ctx, ApiKeyService keys, CloudContext cloud, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            return Results.Ok(new
            {
                enabled = cloud.Flag(SettingKeys.HostingAutoDomainEnabled), baseDomain = cloud.Get(SettingKeys.HostingAutoDomainBase),
                missing = await proxy.MissingHostAddressCountAsync(null, ctx.RequestAborted)
            });
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/hosting/auto-domain", async (HttpContext ctx, AutoDomainDto b, ApiKeyService keys, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            if (b.Enabled && Services.Proxy.ProxyService.NormaliseDomain(b.BaseDomain) is null)
                return Results.Json(new { ok = false, error = "Keine gültige Domain für die Instanz-Adressen (z. B. sites.example.de)." }, statusCode: StatusCodes.Status400BadRequest);
            await proxy.SetAutoDomainAsync(b.Enabled, b.BaseDomain);
            var sync = await ctx.RequestServices.GetRequiredService<Services.Proxy.MatcadAdminService>().SyncBaseDomainAsync(ctx.RequestAborted);
            if (!sync.Ok) return Results.Json(new { ok = false, error = sync.Message }, statusCode: StatusCodes.Status409Conflict);
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/host-addresses", async (HttpContext ctx, string? nodeId, ApiKeyService keys, NodeService nodes, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            Node? node = null;
            if (!string.IsNullOrEmpty(nodeId))
            {
                node = await nodes.FindByPublicIdAsync(nodeId);
                if (node is null) return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            }
            var r = await proxy.PublishMissingHostAddressesAsync(node, ctx.RequestAborted);
            return Results.Ok(new { created = r.Created, failed = r.Failed, errors = r.Errors });
        }).RequireRateLimiting("operatorApi");

        // ---- Matcad of "Dieser Host": settings, DNS providers, domains (MatcadAdminService) ------------------
        // Cloud-wide like the proxy itself. Provider secrets are never returned; a route the cloud created for an
        // instance is listed with managedBy and refused for edit/delete (409) — it is changed on the instance.
        static IResult MatcadResult(Services.Proxy.MatcadAdminService.Result r) => r.Ok
            ? Results.Ok(new { ok = true, id = r.Id, message = r.Message })
            : Results.Json(new { ok = false, id = r.Id, error = r.Message }, statusCode: StatusCodes.Status409Conflict);

        app.MapGet("/api/v1/hosting/matcad", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            try { return Results.Ok(await matcad.OverviewAsync(ctx.RequestAborted)); }
            catch (Services.Proxy.MatcadException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/hosting/matcad/settings", async (HttpContext ctx, MatcadSettingsDto b, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            return MatcadResult(await matcad.SaveSettingsAsync(null, b.AcmeEmail, b.PropagationDelay, b.PropagationTimeout, ctx.RequestAborted));
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/matcad/providers", async (HttpContext ctx, MatcadProviderDto b, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            return MatcadResult(await matcad.SaveProviderAsync(b.Id, b.Name, b.Type, b.Credentials, ctx.RequestAborted));
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/matcad/providers/test", async (HttpContext ctx, MatcadProviderDto b, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            var r = await matcad.TestProviderAsync(b.Id, b.Type, b.Credentials, ctx.RequestAborted);
            return Results.Ok(new { ok = r.Ok, message = r.Message });
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/hosting/matcad/providers/{id:long}", async (HttpContext ctx, long id, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            return MatcadResult(await matcad.DeleteProviderAsync(id, ctx.RequestAborted));
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/matcad/routes", async (HttpContext ctx, MatcadRouteDto b, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            return MatcadResult(await matcad.SaveRouteAsync(new(b.Id, b.Host, b.Name, b.Target, b.Upstream, b.FallbackUrl, b.Wildcard,
                b.ProviderId, b.Enabled ?? true, b.AllowEmbedding), ctx.RequestAborted));
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/hosting/matcad/routes/{id:long}", async (HttpContext ctx, long id, ApiKeyService keys, Services.Proxy.MatcadAdminService matcad) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            return MatcadResult(await matcad.DeleteRouteAsync(id, ctx.RequestAborted));
        }).RequireRateLimiting("operatorApi");

        // ---- Wildcard certificate per host (nodeId omitted = this cloud's own host) ------------------------
        app.MapGet("/api/v1/hosting/wildcard", async (HttpContext ctx, string? nodeId, ApiKeyService keys, NodeService nodes, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            Node? node = null;
            if (!string.IsNullOrEmpty(nodeId) && (node = await nodes.FindByPublicIdAsync(nodeId)) is null)
                return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            var w = proxy.WildcardFor(node);
            return Results.Ok(new { enabled = w.Enabled, dnsProvider = w.DnsProvider, credentialsSet = w.CredentialsSet, id = w.RouteId, error = w.Error });
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/hosting/wildcard", async (HttpContext ctx, string? nodeId, WildcardDto b, ApiKeyService keys, NodeService nodes, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            Node? node = null;
            if (!string.IsNullOrEmpty(nodeId) && (node = await nodes.FindByPublicIdAsync(nodeId)) is null)
                return Results.Json(new { error = "Node nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);
            var creds = b.Credentials is null ? null : string.Join("\n", b.Credentials.Select(kv => kv.Key + "=" + kv.Value));
            var r = await proxy.SetWildcardAsync(node, b.Enabled, b.DnsProvider, creds, ctx.RequestAborted);
            return r.Ok ? Results.Ok(new { ok = true, message = r.Message }) : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");

        // ---- Edge proxy for customer domains ------------------------------------------------------------
        app.MapGet("/api/v1/hosting/edge", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            return Results.Ok(proxy.PublicEdgeConfig());
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/hosting/edge", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy,
            Services.Proxy.ProxyService.EdgeConfigInput b) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            await proxy.UpdateEdgeAsync(b);
            var trustErrors = await proxy.ApplyTrustEverywhereAsync(ctx.RequestAborted);
            return Results.Ok(new { ok = true, edge = proxy.PublicEdgeConfig(), domainsOnOtherWay = await proxy.CustomerDomainsOnOtherWayCountAsync(ctx.RequestAborted), trustErrors });
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/hosting/edge/test", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireHosting(key!) is { } g) return g;
            var r = await proxy.TestEdgeAsync(ctx.RequestAborted);
            return Results.Ok(new { ok = r.Ok, provider = r.Kind, message = r.Message });
        }).RequireRateLimiting("operatorApi");

        // Moves customer domains published before the switch onto the way it now says (edge on → edge, off → host).
        app.MapPost("/api/v1/hosting/edge/move", async (HttpContext ctx, ApiKeyService keys, Services.Proxy.ProxyService proxy) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            var r = await proxy.MoveCustomerDomainsToCurrentWayAsync(ctx.RequestAborted);
            return Results.Ok(new { moved = r.Created, failed = r.Failed, errors = r.Errors });
        }).RequireRateLimiting("operatorApi");

        // ---- Cloud self-update -----------------------------------------------------------------------
        app.MapGet("/api/v1/cloud/update", async (HttpContext ctx, bool? check, ApiKeyService keys, CloudUpdaterService updater) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var s = await updater.StatusAsync(check ?? true, ctx.RequestAborted);
            return Results.Ok(new
            {
                current = s.Current, latest = s.Latest, updateAvailable = s.UpdateAvailable, checkError = s.CheckError,
                canSelfUpdate = s.CanSelfUpdate, blocker = s.Blocker,
                lastRun = s.LastRun is null ? null : new
                {
                    state = s.LastRun.State, message = s.LastRun.Message, startedAt = s.LastRun.StartedAt,
                    finishedAt = s.LastRun.FinishedAt, fromVersion = s.LastRun.FromVersion, toImage = s.LastRun.ToImage,
                    log = s.LastRun.Log,
                },
            });
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/cloud/update", async (HttpContext ctx, ApiKeyService keys, CloudUpdaterService updater) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireCloudWide(key!) is { } g) return g;
            var r = await updater.StartAsync(ctx.RequestAborted);
            // 202: the swap happens after this response — poll GET /api/v1/cloud/update for lastRun.
            return r.Ok ? Results.Json(new { ok = true, message = r.Message }, statusCode: StatusCodes.Status202Accepted)
                        : Results.Json(new { ok = false, error = r.Message }, statusCode: StatusCodes.Status409Conflict);
        }).RequireRateLimiting("operatorApi");
    }

    public record HostingSwitchDto(bool Enabled);
    /// <param name="Www">Also add www.&lt;domain&gt; as a further domain redirecting to it.</param>
    public record DomainDto(string Domain, bool? PushCanonical, bool? Www = null);
    /// <param name="Mode">"redirect" (default, to the main domain) or "alias" (same site).</param>
    public record ExtraDomainDto(string? Domain, string? Mode);
    /// <param name="Target">A node id, or "local" for this cloud's own host.</param>
    public record MigrateDto(string Target, bool? RemoveSource);
    /// <param name="NodeId">A node's id, or null/"local" for this cloud's own host.</param>
    /// <param name="ProfileId">Null = the default profile.</param>
    public record ProvisionDto(string Name, int? ProfileId, string? Domain, string? ImageTag, string? NodeId, bool? PushCanonical);
}

/// <summary>Body of <c>POST /api/v1/hosting/updates</c>. <c>InstanceIds</c> null or missing = every candidate.</summary>
public sealed record StartUpdatesDto(List<string>? InstanceIds);

/// <summary>Body of <c>PUT /api/v1/hosting/auto-domain</c>.</summary>
public sealed record AutoDomainDto(bool Enabled, string? BaseDomain);
/// <summary>Null = unchanged, "" = clear.</summary>
/// <remarks>Matcad's base domain is not settable: it follows PUT /api/v1/hosting/auto-domain.</remarks>
public sealed record MatcadSettingsDto(string? AcmeEmail, int? PropagationDelay = null, int? PropagationTimeout = null);
/// <summary>No id = create. An empty secret credential keeps the stored value.</summary>
public sealed record MatcadProviderDto(long? Id, string? Name, string? Type, Dictionary<string, string?>? Credentials);
/// <summary>No id = create. <c>target</c> = "proxy" (to <c>upstream</c>) or "redirect" (to <c>fallbackUrl</c>).</summary>
public sealed record MatcadRouteDto(long? Id, string? Host, string? Name, string? Target, string? Upstream, string? FallbackUrl,
    bool Wildcard = false, long? ProviderId = null, bool? Enabled = null, bool AllowEmbedding = false);

/// <summary>Body of <c>PUT /api/v1/hosting/wildcard</c>. <c>Credentials</c> null = keep the stored ones.</summary>
public sealed record WildcardDto(bool Enabled, string? DnsProvider, Dictionary<string, string>? Credentials);
