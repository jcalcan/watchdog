using Npgsql;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// Converts a <c>DATABASE_URL</c> connection URI (e.g.
/// <c>postgres://user:pass@host:5432/dbname?sslmode=require</c>) into an Npgsql
/// connection string. Many hosts (and the project's .env.example) supply the URI
/// form, which Npgsql does not accept directly.
/// </summary>
public static class DatabaseUrl
{
    /// <summary>
    /// Returns an Npgsql connection string. If <paramref name="value"/> already
    /// looks like a key/value connection string (no URI scheme), it is returned
    /// unchanged.
    /// </summary>
    public static string ToNpgsqlConnectionString(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("DATABASE_URL is empty.", nameof(value));
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            // Already a plain Npgsql key/value connection string.
            return value;
        }

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
        };

        if (userInfo.Length > 0 && userInfo[0].Length > 0)
        {
            builder.Username = Uri.UnescapeDataString(userInfo[0]);
        }

        if (userInfo.Length > 1 && userInfo[1].Length > 0)
        {
            builder.Password = Uri.UnescapeDataString(userInfo[1]);
        }

        // Pass through query-string options (e.g. sslmode) when present.
        if (!string.IsNullOrEmpty(uri.Query))
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                var key = Uri.UnescapeDataString(kv[0]);
                var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : string.Empty;
                builder[key] = val;
            }
        }

        return builder.ConnectionString;
    }
}
