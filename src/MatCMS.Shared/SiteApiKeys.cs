using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MatCMS.Shared;

/// <summary>
/// A site API key the CLOUD made for one site (<see cref="InstanceConfig.SiteApiKeys"/>). The cloud makes the key, shows it to its operator
/// once and sends the site only what the site stores anyway: the SHA-256, the prefix for the list, the rights. The key in clear exists on
/// neither side afterwards — the site cannot leak it in a backup, the cloud cannot leak it in its database.
/// </summary>
public sealed class ConfigSiteApiKey
{
    /// <summary>The cloud's id of the key — what the site matches a delivered key by (a renamed key stays the same row).</summary>
    public int CloudId { get; set; }
    public string Name { get; set; } = "";
    public string Prefix { get; set; } = "";
    /// <summary>SHA-256 of the whole key, lower-case hex (<see cref="SiteKeyRights.Hash"/>).</summary>
    public string Hash { get; set; } = "";
    /// <summary>Comma-separated, as the site stores them (<see cref="SiteKeyRights.Clean"/>); the site cleans them again.</summary>
    public string Rights { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }
}

/// <summary>
/// The shape of a site API key and its rights — ONE definition for the site (which checks them) and the cloud (which can make them).
/// A key is <c>msk_</c> + 40 random characters. Rights: <c>{plugin}:{read|write|personal}</c> and the site's own areas
/// <c>core.{area}:{read|write}</c> (its MCP server); write includes read, personal stands alone.
/// </summary>
public static class SiteKeyRights
{
    public const string KeyStart = "msk_";

    /// <summary>The site's OWN areas a key may be given, each as <c>core.{area}:{read|write}</c>. The dot keeps them apart from plugin keys,
    /// which are slugs and never hold one. There is no "personal" for these: what a core area carries is the site's content.</summary>
    public static readonly string[] CoreAreas = ["core.pages", "core.media", "core.forms", "core.design", "core.settings"];

    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    /// <summary>A new key in clear — show it once, store <see cref="Hash"/> and the first 10 characters.</summary>
    public static string NewKey()
    {
        const string alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return KeyStart + RandomNumberGenerator.GetString(alphabet, 40);
    }

    /// <summary>The rights, cleaned: known shapes only, lower case, no duplicates, sorted.</summary>
    public static string Clean(IEnumerable<string> rights) => string.Join(",", rights
        .Select(r => r.Trim().ToLowerInvariant())
        .Where(r => Regex.IsMatch(r, "^[a-z][a-z0-9_-]{0,63}:(read|write|personal)$")
                 || (Regex.IsMatch(r, "^core\\.[a-z]+:(read|write)$") && CoreAreas.Contains(r[..r.IndexOf(':')])))
        .Distinct().OrderBy(r => r, StringComparer.Ordinal));

    /// <summary>A delivered hash must look like one — anything else would be a row no key can ever match, or worse, a guessable one.</summary>
    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
