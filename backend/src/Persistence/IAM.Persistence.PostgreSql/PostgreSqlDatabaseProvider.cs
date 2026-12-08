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
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("A connection string could not be read.");
        }

        if (!string.IsNullOrEmpty(builder.Password))
        {
            throw new InvalidOperationException("A connection string carries a password and a password setting is given too; give the password once, in the secret file.");
        }

        builder.Password = password;
        return builder.ConnectionString;
    }
}
