using IAM.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IAM.Persistence.PostgreSql;

/// <summary>PostgreSQL provider. No automatic retry: only idempotent units may retry (ADR-0017).</summary>
public sealed class PostgreSqlDatabaseProvider : IIamDatabaseProvider
{
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DatabaseProvider Provider => DatabaseProvider.PostgreSql;

    public void Configure(DbContextOptionsBuilder options, string connectionString, string schema)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        IamDbContext.ValidateSchemaName(schema);

        options.UseNpgsql(connectionString, npgsql =>
        {
            npgsql.MigrationsAssembly(typeof(PostgreSqlDatabaseProvider).Assembly.GetName().Name);
            npgsql.MigrationsHistoryTable(MigrationsHistoryTable, schema);
            npgsql.CommandTimeout(30);
        });
        options.UseIamDefaults();
    }

    public bool IsUniqueViolation(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return true;
            }
        }

        return false;
    }

    public bool IsConcurrencyFailure(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.SerializationFailure or Npgsql.PostgresErrorCodes.DeadlockDetected })
            {
                return true;
            }
        }

        return false;
    }

    public string WithPassword(string connectionString, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrEmpty(password);
        var builder = Parse(connectionString);
        if (!string.IsNullOrEmpty(builder.Password))
        {
            throw new InvalidOperationException("A connection string carries a password and a password setting is given too; give the password once, in the secret file.");
        }

        builder.Password = password;
        return builder.ConnectionString;
    }

    public string LoginOf(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return Parse(connectionString).Username ?? string.Empty;
    }

    public IReadOnlyList<string> HostsOf(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var hosts = Parse(connectionString).Host;
        if (string.IsNullOrWhiteSpace(hosts))
        {
            return [];
        }

        // Npgsql takes a list (h1:5432,h2); an IPv6 address is written in brackets ([::1]:5432).
        return [.. hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(HostPart)];
    }

    private static string HostPart(string entry)
    {
        if (entry.StartsWith('['))
        {
            var close = entry.IndexOf(']', StringComparison.Ordinal);
            return close > 0 ? entry[1..close] : entry;
        }

        var colon = entry.LastIndexOf(':');
        return colon > 0 && entry.IndexOf(':', StringComparison.Ordinal) == colon ? entry[..colon] : entry;
    }

    // DL-124(k): the driver's own parser, so a check reads the login and password the driver will use. Whatever it throws on a malformed
    // string, the message never carries the string.
    private static NpgsqlConnectionStringBuilder Parse(string connectionString)
    {
        try
        {
            return new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidCastException or KeyNotFoundException or OverflowException or NotSupportedException)
        {
            throw new InvalidOperationException("A connection string could not be read.");
        }
    }
}
