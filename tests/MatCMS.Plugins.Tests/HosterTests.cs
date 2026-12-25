using System.Net;
using System.Text.Json;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using MatCMS.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// What whoever runs the container may tell a new site (<c>MATCMS_ADMIN_PASSWORD</c>, <c>MATCMS_SITE_NAME</c>) and ask any site (<c>/api/health</c>). Without the variables a new site is
/// the old one: every other test of the whole application holds that down, they sign in with admin/admin.
/// </summary>
public class HosterTests
{
    [Fact]
    public async Task A_new_site_begins_with_the_password_and_the_name_it_was_given()
    {
        const string password = " ein Leerzeichen gehört dazu ";
        using var app = new AppFactory { Variables = new() { [DbSeeder.AdminPasswordVariable] = password + "\n", [DbSeeder.SiteNameVariable] = "  Blumen <Hafenstern>  " } };

        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(app, "admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(app, password.Trim())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(app, password)).StatusCode);

        // its name stands in the title and in the footer, as text and not as markup
        var page = await app.Browser().GetStringAsync("/");
        Assert.Contains("Blumen &lt;Hafenstern&gt;", page);
        Assert.Contains("© Blumen &lt;Hafenstern&gt;", page);
        Assert.DoesNotContain("<Hafenstern>", page);
    }

    /// <summary>A company has one footer for all its websites, in a profile that only fills in what is missing: the one a new site made from its name is nobody's own.</summary>
    [Fact]
    public async Task The_footer_from_the_name_makes_way_for_the_one_of_the_company()
    {
        using var app = new AppFactory { Variables = new() { [DbSeeder.SiteNameVariable] = "Blumenladen" } };
        Assert.Equal(("Blumenladen", "© Blumenladen"), await ApplyAsync(app, "")); // a profile with an empty footer has nothing to put in its place
        Assert.Equal(("Blumenladen", "© Muster GmbH"), await ApplyAsync(app, "© Muster GmbH"));

        // what somebody has typed stays, also in a site that got a name, and also when it is the words it began with
        foreach (var typed in new[] { "Seit 1950", "© Blumenladen" })
        {
            await SetAsync(app, SettingKeys.FooterText, typed);
            Assert.Equal(("Blumenladen", typed), await ApplyAsync(app, "© Muster GmbH"));
        }

        // and a site that is there already has typed all of it: there is no mark
        using var old = new AppFactory();
        await SetAsync(old, SettingKeys.SiteName, "Blumenladen");
        await SetAsync(old, SettingKeys.FooterText, "© Blumenladen");
        Assert.Equal(("Blumenladen", "© Blumenladen"), await ApplyAsync(old, "© Muster GmbH"));
    }

    /// <summary>A site that moves in may bring the same words, typed by somebody: the mark of the new site says nothing about them. That of the backup does.</summary>
    [Fact]
    public async Task A_moved_site_keeps_the_footer_it_brings()
    {
        using var typed = new AppFactory();
        await SetAsync(typed, SettingKeys.SiteName, "Blumenladen");
        await SetAsync(typed, SettingKeys.FooterText, "© Blumenladen");
        using var booked = new AppFactory { Variables = new() { [DbSeeder.SiteNameVariable] = "Blumenladen" } };
        using var moved = new AppFactory { Variables = new() { [DbSeeder.SiteNameVariable] = "Blumenladen" } };

        await MoveAsync(typed, moved);
        Assert.Equal(("Blumenladen", "© Blumenladen"), await ApplyAsync(moved, "© Muster GmbH"));
        await MoveAsync(booked, moved);
        Assert.Equal(("Blumenladen", "© Muster GmbH"), await ApplyAsync(moved, "© Muster GmbH"));

        static async Task MoveAsync(AppFactory from, AppFactory to)
        {
            using var there = from.Services.CreateScope();
            using var here = to.Services.CreateScope();
            var backup = await there.ServiceProvider.GetRequiredService<ContentTransferService>().ExportAsync(new ContentTransferService.BackupOptions());
            await here.ServiceProvider.GetRequiredService<ContentTransferService>().ImportAsync(backup);
        }
    }

    /// <summary>What a profile of the cloud does that fills in what is missing: the name and the footer of the site after it.</summary>
    private static async Task<(string, string)> ApplyAsync(AppFactory app, string footer)
    {
        using var scope = app.Services.CreateScope();
        var config = new InstanceConfig { Revision = 1, ProfileId = 1, ProfileName = "Firma", SettingsMode = "add", Settings = new() { [SettingKeys.FooterText] = footer } };
        var result = await scope.ServiceProvider.GetRequiredService<CloudSyncService>().ApplyAsync(config, (_, _) => Task.FromResult<byte[]?>(null));
        Assert.True(result.Ok, result.Error);
        using var after = app.Services.CreateScope();
        var site = after.ServiceProvider.GetRequiredService<SiteContext>();
        return (site.SiteName, site.FooterText);
    }

    /// <summary>An account that has an owner keeps its password in every restore. Whoever moves a site has to hear it: they would try the password of there.</summary>
    [Fact]
    public async Task A_moved_site_says_that_the_start_password_stays()
    {
        using var old = new AppFactory { Variables = new() { [DbSeeder.AdminPasswordVariable] = "das alte Passwort" } };
        using var moved = new AppFactory { Variables = new() { [DbSeeder.AdminPasswordVariable] = "das neue Passwort" } };
        byte[] backup;
        using (var scope = old.Services.CreateScope())
            backup = await scope.ServiceProvider.GetRequiredService<ContentTransferService>().ExportAsync(new ContentTransferService.BackupOptions { Users = true });
        using (var scope = moved.Services.CreateScope())
            Assert.Contains("1 Benutzer (Passwort und zweiter Faktor bleiben, wie sie hier sind: admin)", await scope.ServiceProvider.GetRequiredService<ContentTransferService>().ImportAsync(backup));
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(moved, "das alte Passwort")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(moved, "das neue Passwort")).StatusCode);

        // back into the site it comes from there is nothing to say
        using (var scope = old.Services.CreateScope())
        {
            var answer = await scope.ServiceProvider.GetRequiredService<ContentTransferService>().ImportAsync(backup);
            Assert.Contains("1 Benutzer", answer);
            Assert.DoesNotContain("zweiter Faktor", answer);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Without_them_it_is_the_old_one(string? empty)
    {
        using var app = new AppFactory { Variables = empty is null ? null : new() { [DbSeeder.AdminPasswordVariable] = empty, [DbSeeder.SiteNameVariable] = empty } };
        await AppFactory.LoginAsync(app.Browser());
        using var scope = app.Services.CreateScope();
        var site = scope.ServiceProvider.GetRequiredService<SiteContext>();
        Assert.Equal(("MatCMS", "© MatCMS"), (site.SiteName, site.FooterText));
    }

    /// <summary>MatHosting keeps the variable until the next change, and a person has long since chosen another password.</summary>
    [Fact]
    public async Task A_site_that_is_there_does_not_look_at_them_again()
    {
        using var app = new AppFactory { Variables = new() { [DbSeeder.AdminPasswordVariable] = "das erste Passwort", [DbSeeder.SiteNameVariable] = "Der erste Name" } };
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Users.SingleAsync()).PasswordHash = scope.ServiceProvider.GetRequiredService<AuthService>().HashPassword("das eigene Passwort");
            (await db.SiteSettings.SingleAsync(x => x.Key == SettingKeys.SiteName)).Value = "Der eigene Name";
            await db.SaveChangesAsync();
            await DbSeeder.SeedAsync(scope.ServiceProvider);
        }

        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(app, "das erste Passwort")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(app, "das eigene Passwort")).StatusCode);
        Assert.Contains("Der eigene Name", await app.Browser().GetStringAsync("/"));

        // somebody who has locked himself out deletes the accounts in the database: the first password holds again, the name stays
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.ExecuteDeleteAsync();
            await DbSeeder.SeedAsync(scope.ServiceProvider);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(app, "das erste Passwort")).StatusCode);
        Assert.Contains("Der eigene Name", await app.Browser().GetStringAsync("/"));
    }

    [Fact]
    public async Task Whoever_runs_the_container_can_ask_whether_the_site_is_alive()
    {
        using var app = new AppFactory();
        var anybody = app.Browser();
        var answer = await anybody.GetAsync("/api/health");
        Assert.Equal((HttpStatusCode.OK, "application/json", true), (answer.StatusCode, answer.Content.Headers.ContentType?.MediaType, answer.Headers.CacheControl?.NoStore));
        var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(("ok", "matcms"), (json.GetProperty("status").GetString(), json.GetProperty("app").GetString()));
        Assert.False(json.TryGetProperty("version", out _));   // a public website does not tell which build it runs
        Assert.Equal(HttpStatusCode.OK, (await anybody.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/health"))).StatusCode);

        // the server asks the container by its address in the Docker network, whatever address the site has
        Assert.Equal(HttpStatusCode.OK, (await anybody.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/health") { Headers = { Host = "172.18.0.4:8080" } })).StatusCode);

        // a site in maintenance is alive, and one that belongs to a domain of its own answers there too
        await SetAsync(app, SettingKeys.MaintenanceEnabled, "1");
        await SetAsync(app, SettingKeys.DomainRouting, "docs.example.org | /docs");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await anybody.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anybody.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anybody.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/health") { Headers = { Host = "docs.example.org" } })).StatusCode);

        // only this one address: what else stands below it is not open during maintenance
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await anybody.GetAsync("/api/health/more")).StatusCode);
    }

    /// <summary>Every other address is a bare 500 then: the settings are read on every request, long before a page could say anything.</summary>
    [Fact]
    public async Task A_site_whose_database_cannot_be_read_says_so()
    {
        using var app = new AppFactory();
        var anybody = app.Browser();
        Assert.Equal(HttpStatusCode.OK, (await anybody.GetAsync("/api/health")).StatusCode);

        await RunAsync(app, "ALTER TABLE SiteSettings RENAME TO Elsewhere");
        var answer = await anybody.GetAsync("/api/health");
        var text = await answer.Content.ReadAsStringAsync();
        Assert.Equal((HttpStatusCode.ServiceUnavailable, true), (answer.StatusCode, answer.Headers.CacheControl?.NoStore));
        var json = JsonDocument.Parse(text).RootElement;
        var check = Assert.Single(json.GetProperty("checks").EnumerateArray().ToList());
        Assert.Equal(("down", "database", "down", "The database cannot be read."),
            (json.GetProperty("status").GetString(), check.GetProperty("name").GetString(), check.GetProperty("status").GetString(), check.GetProperty("message").GetString()));
        Assert.DoesNotContain("SiteSettings", text);   // what exactly went wrong is for the log
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await anybody.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/api/health"))).StatusCode);

        await RunAsync(app, "ALTER TABLE Elsewhere RENAME TO SiteSettings");
        Assert.Equal(HttpStatusCode.OK, (await anybody.GetAsync("/api/health")).StatusCode);
    }

    /// <summary>The log of a container is short: what happened before the database broke must not be pushed out by the checks.</summary>
    [Fact]
    public async Task The_checks_write_nothing_and_a_broken_database_once()
    {
        using var app = new AppFactory();
        var anybody = app.Browser();
        await anybody.GetAsync("/api/health");
        var log = new Listener();
        app.Services.GetRequiredService<ILoggerFactory>().AddProvider(log);
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await anybody.GetAsync("/api/health")).StatusCode);
        Assert.Empty(log.Heard());

        await RunAsync(app, "ALTER TABLE SiteSettings RENAME TO Elsewhere");
        log.Heard();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.ServiceUnavailable, (await anybody.GetAsync("/api/health")).StatusCode);
        Assert.StartsWith("The database cannot be read", Assert.Single(log.Heard()));
        await RunAsync(app, "ALTER TABLE Elsewhere RENAME TO SiteSettings");
    }

    [Fact]
    public async Task The_checks_do_not_fill_the_log_of_all_requests()
    {
        using var app = new AppFactory();
        await SetAsync(app, SettingKeys.LogRequests, "on");
        var anybody = app.Browser();
        await anybody.GetAsync("/api/health");
        await anybody.GetAsync("/");
        using var scope = app.Services.CreateScope();
        var logged = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Logs.Where(x => x.Category == "webrequest").Select(x => x.Path).ToListAsync();
        Assert.Contains("/", logged);
        Assert.DoesNotContain("/api/health", logged);
    }

    /// <summary>What the database and the health check write from information on. The application has jobs of its own, which are not meant.</summary>
    private sealed class Listener : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        /// <summary>The lines since the last time.</summary>
        public List<string> Heard()
        {
            var heard = new List<string>();
            while (_lines.TryDequeue(out var line)) if (line.Contains("SiteSettings") || line.Contains("The database cannot be read")) heard.Add(line);
            return heard;
        }

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => _lines.Enqueue(formatter(state, exception));
        public void Dispose() { }
    }

    private static async Task<HttpResponseMessage> SignInAsync(AppFactory app, string password)
    {
        var browser = app.Browser();
        var token = AppFactory.Token(await browser.GetStringAsync("/login")) ?? "";
        return await AppFactory.PostAsync(browser, "/login", new() { ["Username"] = "admin", ["Password"] = password, ["__RequestVerificationToken"] = token });
    }

    private static async Task RunAsync(AppFactory app, string sql)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task SetAsync(AppFactory app, string key, string value)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.SiteSettings.FirstOrDefaultAsync(x => x.Key == key) is { } row) row.Value = value;
        else db.SiteSettings.Add(new SiteSetting { Key = key, Value = value });
        await db.SaveChangesAsync();
    }
}
