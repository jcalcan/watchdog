using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// Helpers that apply PostgreSQL-specific column types only when the active
/// provider is Npgsql, so the same configurations stay valid under SQLite in
/// tests. All timestamps are stored in UTC.
/// </summary>
internal static class TimestampConventions
{
    /// <summary>
    /// Store the property as <c>timestamptz</c> on Npgsql. On other providers
    /// (SQLite in tests) the default mapping is used.
    /// </summary>
    public static PropertyBuilder<DateTimeOffset> AsUtcTimestamp(
        this PropertyBuilder<DateTimeOffset> builder, bool isNpgsql)
    {
        if (isNpgsql)
        {
            builder.HasColumnType("timestamptz");
        }

        return builder;
    }

    /// <summary>Nullable overload of <see cref="AsUtcTimestamp(PropertyBuilder{DateTimeOffset}, bool)"/>.</summary>
    public static PropertyBuilder<DateTimeOffset?> AsUtcTimestamp(
        this PropertyBuilder<DateTimeOffset?> builder, bool isNpgsql)
    {
        if (isNpgsql)
        {
            builder.HasColumnType("timestamptz");
        }

        return builder;
    }
}
