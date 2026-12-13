using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;

namespace MatCMS.Data;

/// <summary>
/// A Unicode-aware lower case for SQLite: <c>matcms_fold(x)</c>. SQLite's own <c>LIKE</c> and <c>lower()</c> fold ASCII only, so a plugin's
/// <c>Contains("äpfel")</c> missed "Äpfel" and "Šogi" did not find "šogi" — the shop wrote every search term in several spellings to work
/// around it. The plugin data layer compares <c>matcms_fold(column) LIKE folded-term</c> instead (case only: "Sogi" still does not find "Šogi").
/// Registered per connection the first time a plugin command runs on it (a connection opened by somebody else — the tests' in-memory one — is
/// covered as well as EF's own); <see cref="ConditionalWeakTable{TKey,TValue}"/> remembers it without keeping a closed connection alive.
/// Folding runs in .NET with invariant globalization, which maps case for all of Unicode since .NET 8.
/// </summary>
public static class SqliteFold
{
    public const string Function = "matcms_fold";
    private static readonly ConditionalWeakTable<SqliteConnection, object> Registered = new();

    public static string? Fold(object? v) => v switch
    {
        null or DBNull => null,
        string s => s.ToLowerInvariant(),
        byte[] => null,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture).ToLowerInvariant(),
        _ => v.ToString()?.ToLowerInvariant()
    };

    public static void Ensure(System.Data.Common.DbConnection connection)
    {
        if (connection is not SqliteConnection s || Registered.TryGetValue(s, out _)) return;
        s.CreateFunction<object?, string?>(Function, Fold, isDeterministic: true);
        Registered.AddOrUpdate(s, new object());
    }
}
