using MatCMS.Data;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Services;

/// <summary>
/// <c>GET|HEAD /api/health</c> — is this site alive? For whoever runs the container (MatHosting, a healthcheck in Compose, an uptime monitor):
/// 200 while the site answers and its database can be read, else 503.
/// <para>
/// It answers BEFORE everything else, because everything after it reads the settings on every request: with a broken database the page is a bare 500 there,
/// and a site in maintenance answers 503 although it is alive — its container would be started again and again. That also keeps the checks, which come
/// day and night, out of the request log and the statistics.
/// </para>
/// <para>
/// The answer has the form of the platform contract (MatDesign <c>docs/PLATFORM.md</c>), of which a site has nothing else under <c>/api</c>. It is open to
/// everybody, so it names no version — a public website does not tell strangers which build it runs — and not what exactly went wrong: that is in the log.
/// </para>
/// </summary>
public static class SiteHealth
{
    public const string Path = "/api/health";

    public static void UseSiteHealth(this WebApplication app)
    {
        var broken = false;   // said once in the log, not at every check
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.Equals(Path, StringComparison.OrdinalIgnoreCase) || !(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
            {
                await next();
                return;
            }

            Exception? error = null;
            try { await ReadAsync(ctx.RequestServices.GetRequiredService<AppDbContext>(), ctx.RequestAborted); }
            catch (Exception ex) when (!ctx.RequestAborted.IsCancellationRequested) { error = ex; }

            var down = error is not null;
            if (down && !broken) app.Logger.LogError(error, "The database cannot be read; {Path} answers 503 until it can", Path);
            broken = down;

            ctx.Response.Headers.CacheControl = "no-store";
            object check = down ? new { name = "database", status = "down", message = "The database cannot be read." } : new { name = "database", status = "ok" };
            await Results.Json(new { status = down ? "down" : "ok", app = "matcms", time = DateTimeOffset.UtcNow, checks = new[] { check } },
                statusCode: down ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK).ExecuteAsync(ctx);
        });
    }

    /// <summary>
    /// A real row and not <c>CanConnectAsync</c>: that one is content with a file which is there, whatever is in it. And not through EF: it writes every command
    /// into the log, and every failed one as an error, so the checks would push out what happened before the database broke.
    /// </summary>
    private static async Task ReadAsync(AppDbContext db, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();   // the context closes it with itself
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"Id\" FROM \"SiteSettings\" LIMIT 1";
        await command.ExecuteScalarAsync(ct);
    }
}
