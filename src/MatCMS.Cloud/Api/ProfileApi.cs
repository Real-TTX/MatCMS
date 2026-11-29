using System.IO.Compression;
using System.Text.Json;
using MatCMS.Cloud.Models;
using MatCMS.Cloud.Services;
using MatCMS.Shared;
using Microsoft.AspNetCore.Http.Features;

namespace MatCMS.Cloud.Api;

/// <summary>
/// The profile-management surface of the operator API (<c>/api/v1/profiles</c> and the instance↔profile
/// assignment endpoints). The work is <see cref="ProfileOpsService"/>, shared with the MCP profile tools; this file
/// is transport only — the key, its rights, the status codes, and the plugin ZIP up/download, which stays REST.
/// Reads need a valid key, but the join code takes the profile right and a scoped key sees only its instances' profiles
/// (ProfileOpsService); writes need <see cref="ApiKey.CanManageProfiles"/>; an instance call additionally
/// honours the key's instance scope.
/// </summary>
public static class ProfileApi
{
    // ---- auth helpers ----
    private static async Task<(ApiKey? key, IResult? error)> CallerAsync(HttpContext ctx, ApiKeyService keys)
    {
        var key = await keys.AuthenticateAsync(ctx.Request.Headers.Authorization.ToString(), ctx.RequestAborted);
        return key is null
            ? (null, Results.Json(new { error = "Ungültiger oder fehlender API-Schlüssel." }, statusCode: StatusCodes.Status401Unauthorized))
            : (key, null);
    }

    private static IResult? RequireManage(ApiKey key) =>
        key.CanManageProfiles ? null
            : Results.Json(new { error = "Dieser Schlüssel darf keine Profile verwalten." }, statusCode: StatusCodes.Status403Forbidden);

    public static void MapProfileApi(this WebApplication app)
    {
        // ---- Profiles: list + read ------------------------------------------------
        app.MapGet("/api/v1/profiles", async (HttpContext ctx, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            return Results.Ok(new { canManageProfiles = key!.CanManageProfiles, profiles = await ops.ListAsync(key) });
        }).RequireRateLimiting("operatorApi");

        app.MapGet("/api/v1/profiles/{id:int}", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var r = await ops.GetAsync(id, key);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Profiles: create / update / delete / lifecycle -----------------------
        app.MapPost("/api/v1/profiles", async (HttpContext ctx, ProfileCreateDto body, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.CreateAsync(body.Name, body.Description);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPatch("/api/v1/profiles/{id:int}", async (HttpContext ctx, int id, ProfileOpsService.Patch b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.PatchAsync(id, b);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // The backup group (Profil → Backup): saving it puts the policy into the profile and rolls it out.
        app.MapPut("/api/v1/profiles/{id:int}/backup", async (HttpContext ctx, int id, ProfileBackupDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var s = new BackupSchedule
            {
                Enabled = b.Enabled ?? true, IntervalHours = b.IntervalHours ?? 24, Retain = b.Retain ?? 7,
                Templates = b.Templates ?? true, Pages = b.Pages ?? true, Menus = b.Menus ?? true, Settings = b.Settings ?? true,
                Submissions = b.Submissions ?? true, Forms = b.Forms ?? true, Assets = b.Assets ?? true, Plugins = b.Plugins ?? true,
                PluginAssets = b.PluginAssets ?? true,
            };
            return Send(await ops.SetBackupAsync(id, s, b.ToCloud ?? true));
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/backup", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            return Send(await ops.RemoveBackupAsync(id));
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/profiles/{id:int}/ai", async (HttpContext ctx, int id, ProfileAiDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.SetAiAsync(id, b.SyncAi, b.AiMonthlyTokenBudget, b.AiInstruction, b.BackupBeforeAiChange);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeleteAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/profiles/{id:int}/duplicate", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DuplicateAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/profiles/{id:int}/make-default", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.MakeDefaultAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/profiles/{id:int}/rotate-join-code", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.RotateJoinCodeAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/profiles/{id:int}/touch", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.TouchAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Recommended settings: what is missing, and add it (existing rows are never changed) ----
        app.MapGet("/api/v1/profiles/{id:int}/settings/recommended", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var r = await ops.RecommendedAsync(id, key);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/profiles/{id:int}/settings/recommended", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.AddRecommendedAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Free settings --------------------------------------------------------
        app.MapPost("/api/v1/profiles/{id:int}/settings", async (HttpContext ctx, int id, SettingDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.SetSettingAsync(id, b.Key, b.Value);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/settings/{settingKey}", async (HttpContext ctx, int id, string settingKey, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeleteSettingAsync(id, settingKey);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Users (add-only on instances; hashed here) ---------------------------
        app.MapPost("/api/v1/profiles/{id:int}/users", async (HttpContext ctx, int id, ProfileUserDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.UpsertUserAsync(id, b.Username, b.Email, b.DisplayName, b.Password, b.PasswordHash, b.Role);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/users/{username}", async (HttpContext ctx, int id, string username, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeleteUserAsync(id, username);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Components -----------------------------------------------------------
        app.MapPost("/api/v1/profiles/{id:int}/components", async (HttpContext ctx, int id, ComponentDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.UpsertComponentAsync(id, b.Type, b.Name, b.Description, b.Icon, b.FieldsJson, b.TemplateHtml);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/components/{type}", async (HttpContext ctx, int id, string type, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeleteComponentAsync(id, type);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Templates ------------------------------------------------------------
        app.MapPost("/api/v1/profiles/{id:int}/templates", async (HttpContext ctx, int id, ProfileOpsService.Template b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.UpsertTemplateAsync(id, b);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/templates/{name}", async (HttpContext ctx, int id, string name, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeleteTemplateAsync(id, name);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Mail templates -------------------------------------------------------
        app.MapPost("/api/v1/profiles/{id:int}/mail-templates", async (HttpContext ctx, int id, MailTemplateDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.UpsertMailTemplateAsync(id, b.Key, b.Name, b.Description, b.Subject, b.Body, b.Enabled, b.IsHtml);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/mail-templates/{mailKey}", async (HttpContext ctx, int id, string mailKey, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeleteMailTemplateAsync(id, mailKey);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- SMTP / Translation groups -------------------------------------------
        app.MapPut("/api/v1/profiles/{id:int}/smtp", async (HttpContext ctx, int id, SmtpDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.SetSmtpAsync(id, b.MailSource, b.Host, b.Port, b.User, b.Password, b.FromEmail, b.FromName, b.Ssl, b.FromSiteName);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/smtp", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DisableSmtpAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/profiles/{id:int}/translation", async (HttpContext ctx, int id, TranslationDto b, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.SetTranslationAsync(id, b.Provider, b.ApiKey, b.Url);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/profiles/{id:int}/translation", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DisableTranslationAsync(id);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Plugins (raw ZIP bundle) --------------------------------------------
        app.MapGet("/api/v1/profiles/{id:int}/plugins/{pluginKey}/download", async (HttpContext ctx, int id, string pluginKey, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (!await ops.MayReadAsync(id, key)) return Results.NotFound(); // a scoped key: only its instances' profiles
            var row = await ops.GetPluginAsync(id, pluginKey);
            if (row is null) return Results.NotFound();
            return Results.File(row.Bundle, "application/zip", $"{row.Key}.zip");
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/profiles/{id:int}/plugins", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            if (!await ops.ProfileExistsAsync(id)) return NotFoundProfile();

            var sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = 64L * 1024 * 1024;
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            var bytes = ms.ToArray();
            if (bytes.Length == 0) return BadReq("Kein Bundle im Body.");

            return Send(await ops.UploadPluginAsync(id, bytes));
        }).RequireRateLimiting("operatorApi").DisableAntiforgery();

        app.MapDelete("/api/v1/profiles/{id:int}/plugins/{pluginKey}", async (HttpContext ctx, int id, string pluginKey, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var r = await ops.DeletePluginAsync(id, pluginKey);
            return Send(r);
        }).RequireRateLimiting("operatorApi");

        // ---- Instance ↔ profile assignment + sync --------------------------------
        app.MapGet("/api/v1/instances/{publicId}/profile", async (HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.AssignmentAsync(inst));
        }).RequireRateLimiting("operatorApi");

        app.MapPut("/api/v1/instances/{publicId}/profile", async (HttpContext ctx, string publicId, AssignDto b, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.AssignAsync(inst, b.ProfileId));
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/instances/{publicId}/profile", async (HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.UnassignAsync(inst));
        }).RequireRateLimiting("operatorApi");

        app.MapPost("/api/v1/instances/{publicId}/sync", async (HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.ResyncAsync(inst));
        }).RequireRateLimiting("operatorApi");

        // { "nativePlugins": "allow" | "deny" | "" } — this site's own decision about compiled plugins, over its profile's ("" = follow the profile).
        app.MapPut("/api/v1/instances/{publicId}/native-plugins", async (HttpContext ctx, string publicId, NativePluginsBody body, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.SetNativePluginsAsync(inst, body.NativePlugins));
        }).RequireRateLimiting("operatorApi");

        // { "matcmsStore": "allow" | "deny" | "" } — whether this site may install from the MatCMS Store itself, over its profile ("" = follow the profile).
        app.MapPut("/api/v1/instances/{publicId}/matcms-store", async (HttpContext ctx, string publicId, MatcmsStoreBody body, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.SetMatcmsStoreAsync(inst, body.MatcmsStore));
        }).RequireRateLimiting("operatorApi");

        // { "siteMcp": "allow" | "deny" | "" } — this site's own MCP server (/mcp) on or off, over its profile ("" = follow the profile).
        app.MapPut("/api/v1/instances/{publicId}/site-mcp", async (HttpContext ctx, string publicId, SiteMcpBody body, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.SetSiteMcpAsync(inst, body.SiteMcp));
        }).RequireRateLimiting("operatorApi");

        // Site API keys the cloud makes for one site (its MCP server and /api/v1). The key in clear is in the POST answer only.
        app.MapGet("/api/v1/instances/{publicId}/site-keys", async (HttpContext ctx, string publicId, ApiKeyService keys, InstanceService instances, SiteKeyService siteKeys) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!, track: false);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Results.Ok(new { keys = (await siteKeys.ListAsync(inst, ctx.RequestAborted)).Select(SiteKeyService.Describe) });
        }).RequireRateLimiting("operatorApi");

        // { "name": "Claude Code", "rights": ["core.pages:write", …] or "a,b", "expiresAt": null } — needs the restore right as well: the key can change content.
        app.MapPost("/api/v1/instances/{publicId}/site-keys", async (HttpContext ctx, string publicId, SiteKeyBody body, ApiKeyService keys, InstanceService instances, SiteKeyService siteKeys) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            if (!key!.CanRestore) return Results.Json(new { error = "Dieser Schlüssel darf keine Site-Schlüssel anlegen (Wiederherstellen-Recht fehlt)." }, statusCode: StatusCodes.Status403Forbidden);
            var inst = await instances.FindForKeyAsync(publicId, key);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            var rights = body.Rights is { } r ? r.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Array => r.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString() ?? "").ToList(),
                System.Text.Json.JsonValueKind.String => (r.GetString() ?? "").Split(',').ToList(),
                _ => []
            } : [];
            var (made, problem) = await siteKeys.CreateAsync(inst, body.Name, rights, body.ExpiresAt, "api:" + key.Name, ctx.RequestAborted);
            if (made is null) return BadReq(problem ?? "Fehlgeschlagen.");
            return Results.Ok(new { key = made.Key, mcp = (inst.Url ?? "").TrimEnd('/') + "/mcp", details = SiteKeyService.Describe(made.Row),
                message = "Der Schlüssel wird nur jetzt angezeigt. Die Site übernimmt ihn beim nächsten Kontakt (etwa eine Minute)." });
        }).RequireRateLimiting("operatorApi");

        app.MapDelete("/api/v1/instances/{publicId}/site-keys/{keyId:int}", async (HttpContext ctx, string publicId, int keyId, ApiKeyService keys, InstanceService instances, SiteKeyService siteKeys) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return await siteKeys.RevokeAsync(inst, keyId, ctx.RequestAborted)
                ? Results.Ok(new { ok = true, message = "Widerrufen. Die Site übernimmt das beim nächsten Kontakt." })
                : Results.Json(new { error = "Schlüssel nicht gefunden oder schon widerrufen." }, statusCode: StatusCodes.Status404NotFound);
        }).RequireRateLimiting("operatorApi");

        // { "name": "Schalksteinnarren Besigheim" } — the sender NAME of this site's mails, over its profile ("" = the profile's).
        app.MapPut("/api/v1/instances/{publicId}/mail-sender", async (HttpContext ctx, string publicId, MailSenderBody body, ApiKeyService keys, InstanceService instances, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            if (RequireManage(key!) is { } g) return g;
            var inst = await instances.FindForKeyAsync(publicId, key!);
            if (inst is null) return Send(ProfileOpsService.InstanceNotFound);
            return Send(await ops.SetMailSenderAsync(inst, body.Name));
        }).RequireRateLimiting("operatorApi");

        // What a profile's instances actually get — with everything it inherits, and where each item comes from.
        app.MapGet("/api/v1/profiles/{id:int}/effective", async (HttpContext ctx, int id, ApiKeyService keys, ProfileOpsService ops) =>
        {
            var (key, error) = await CallerAsync(ctx, keys);
            if (error is not null) return error;
            return Send(await ops.EffectiveAsync(id, key));
        }).RequireRateLimiting("operatorApi");
    }

    private sealed record NativePluginsBody(string? NativePlugins);
    private sealed record MatcmsStoreBody(string? MatcmsStore);
    private sealed record MailSenderBody(string? Name);
    private sealed record SiteMcpBody(string? SiteMcp);
    private sealed record SiteKeyBody(string? Name, System.Text.Json.JsonElement? Rights, DateTime? ExpiresAt);

    /// <summary>A service result as HTTP: the data on success, <c>{ error }</c> with its status otherwise.</summary>
    private static IResult Send(ProfileOpsService.Result r) =>
        r.Ok ? Results.Ok(r.Data) : Results.Json(new { error = r.Error }, statusCode: r.Code);

    // ---- helpers ----
    private static IResult BadReq(string msg) => Results.Json(new { error = msg }, statusCode: StatusCodes.Status400BadRequest);
    private static IResult NotFoundProfile() => Results.Json(new { error = "Profil nicht gefunden." }, statusCode: StatusCodes.Status404NotFound);

    // ---- request DTOs ----
    public record ProfileCreateDto(string Name, string? Description);
    /// <summary>Omitted = the default (on / 24 h / 7 kept / everything / to the cloud).</summary>
    public record ProfileBackupDto(bool? Enabled, int? IntervalHours, int? Retain, bool? Templates, bool? Pages, bool? Menus, bool? Settings,
        bool? Submissions, bool? Forms, bool? Assets, bool? Plugins, bool? PluginAssets, bool? ToCloud);
    public record ProfileAiDto(bool? SyncAi, int? AiMonthlyTokenBudget, string? AiInstruction, bool? BackupBeforeAiChange);
    public record SettingDto(string Key, string? Value);
    public record ProfileUserDto(string Username, string? Email, string? DisplayName, string? Password, string? PasswordHash, string? Role);
    public record ComponentDto(string Type, string Name, string? Description, string? Icon, string? FieldsJson, string? TemplateHtml);
    public record MailTemplateDto(string Key, string? Name, string? Description, string Subject, string? Body, bool? Enabled, bool? IsHtml);
    public record SmtpDto(string? MailSource, string? Host, int? Port, string? User, string? Password, string? FromEmail, string? FromName, bool? Ssl, bool? FromSiteName = null);
    public record TranslationDto(string? Provider, string? ApiKey, string? Url);
    public record AssignDto(int? ProfileId);
}
