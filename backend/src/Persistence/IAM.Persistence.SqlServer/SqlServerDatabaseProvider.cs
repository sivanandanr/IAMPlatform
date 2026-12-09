using IAM.BuildingBlocks.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace IAM.Persistence.SqlServer;

/// <summary>SQL Server / Azure SQL MI provider. No automatic retry: only idempotent units may retry (ADR-0017).</summary>
public sealed class SqlServerDatabaseProvider : IIamDatabaseProvider
{
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DatabaseProvider Provider => DatabaseProvider.SqlServer;

    public void Configure(DbContextOptionsBuilder options, string connectionString, string schema)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        IamDbContext.ValidateSchemaName(schema);

        options.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsAssembly(typeof(SqlServerDatabaseProvider).Assembly.GetName().Name);
            sql.MigrationsHistoryTable(MigrationsHistoryTable, schema);
            sql.CommandTimeout(30);
        });
        options.UseIamDefaults();
    }

    public bool IsUniqueViolation(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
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
            if (e is Microsoft.Data.SqlClient.SqlException { Number: 1205 or 1222 or 3960 })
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
        return Parse(connectionString).UserID ?? string.Empty;
    }

    public IReadOnlyList<string> HostsOf(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var source = Parse(connectionString).DataSource?.Trim() ?? string.Empty;
        if (source.Length == 0)
        {
            return [];
        }

        // tcp:host\instance,port: the protocol prefix, the instance name and the port aren't part of the host.
        var colon = source.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && source[..colon] is "tcp" or "np" or "lpc" or "admin")
        {
            source = source[(colon + 1)..];
        }

        var end = source.IndexOfAny([',', '\\']);
        return [(end < 0 ? source : source[..end]).Trim()];
    }

    // DL-124(k): the driver's own parser, so a check reads the login and password the driver will use. Whatever it throws on a malformed
    // string, the message never carries the string.
    private static SqlConnectionStringBuilder Parse(string connectionString)
    {
        try
        {
            return new SqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidCastException or KeyNotFoundException or OverflowException or NotSupportedException)
        {
            throw new InvalidOperationException("A connection string could not be read.");
        }
    }
}
