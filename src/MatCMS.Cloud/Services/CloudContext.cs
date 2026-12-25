using MatCMS.Cloud.Data;
using MatPlatform;
using Microsoft.EntityFrameworkCore;

namespace MatCMS.Cloud.Services;

/// <summary>
/// Per-request accessor for the key/value settings, so views can read them without each page model
/// re-querying. Loads the whole (tiny) settings table once per request and caches it.
/// </summary>
public class CloudContext
{
    private readonly AppDbContext _db;
    private readonly MatPlatformSettings? _platform;
    private Dictionary<string, string?>? _settings;

    public CloudContext(AppDbContext db, MatPlatformSettings? platform = null)
    {
        _db = db;
        _platform = platform;
    }

    private Dictionary<string, string?> Settings =>
        _settings ??= _db.CloudSettings.AsNoTracking()
            .ToDictionary(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase);

    private bool? _hasNodes;

    /// <summary>True once a second host exists. Asked once per request, like the settings.</summary>
    public bool HasNodes => _hasNodes ??= _db.Nodes.Any();

    public string? Get(string key) => Settings.TryGetValue(key, out var v) ? v : null;

    public bool Flag(string key) =>
        (Get(key) ?? "").Trim().ToLowerInvariant() is "1" or "true" or "on" or "yes";

    public string CloudName
    {
        get
        {
            var v = Get(SettingKeys.CloudName);
            return string.IsNullOrWhiteSpace(v) ? "MatCMS.Cloud" : v!;
        }
    }

    public string LogoUrl => "/img/logo.svg";

    /// <summary>The tab icon: the logo's mark alone (the full logo is unreadable at 16 px). It once was the cloud glyph, which did not
    /// match the logo beside it; the cloud glyph is left to the installed app's icon (pwa/cloud-*).</summary>
    public string FaviconUrl => "/img/favicon.svg?v=bloecke";   // a new query, or browsers keep showing the cached cloud glyph

    /// <summary>The address people open this cloud at: what an operator entered (Einstellungen → Allgemein), else what whoever runs the container
    /// gave it (<see cref="GivenUrl"/>), else null. EVERYTHING that hands the address on — to a site, a node, a new container — asks here and never the
    /// setting itself: a cloud that MatOS or MatHosting started has nothing in the setting, and its sites sent the people who press "Mit der Cloud
    /// anmelden" to the address inside the Docker network. Only the settings page shows the stored value.</summary>
    public string? PublicUrl => Get(SettingKeys.CanonicalUrl)?.Trim().TrimEnd('/') is { Length: > 0 } entered ? entered : GivenUrl;

    /// <summary><c>MAT_PUBLIC_URL</c> of the platform contract, or null when it is missing or no address for a browser.</summary>
    public string? GivenUrl =>
        Uri.TryCreate(_platform?.AppPublicUrl, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? _platform!.AppPublicUrl : null;

    /// <summary><see cref="PublicUrl"/>, and where there is none the address of the current request, which is only
    /// correct when not behind a scheme-changing proxy.</summary>
    public string CanonicalBaseUrl(HttpRequest? request) =>
        PublicUrl ?? (request is null ? "" : $"{request.Scheme}://{request.Host}");

    /// <summary>Writes a batch of settings and clears the per-request cache. Only the given keys are
    /// touched, so one settings form never wipes another's values.</summary>
    public async Task SaveAsync(IDictionary<string, string?> values)
    {
        var keys = values.Keys.ToList();
        var rows = await _db.CloudSettings.Where(s => keys.Contains(s.Key)).ToListAsync();
        foreach (var (key, value) in values)
        {
            var row = rows.FirstOrDefault(r => r.Key == key);
            if (row is null)
                _db.CloudSettings.Add(new Models.CloudSetting { Key = key, Value = value });
            else
                row.Value = value;
        }
        await _db.SaveChangesAsync();
        _settings = null;
    }
}
