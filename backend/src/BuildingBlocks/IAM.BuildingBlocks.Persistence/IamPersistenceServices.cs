using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IAM.BuildingBlocks.Persistence;

/// <summary>Configures EF Core for one provider. Implemented by IAM.Persistence.SqlServer and IAM.Persistence.PostgreSql.</summary>
public interface IIamDatabaseProvider
{
    DatabaseProvider Provider { get; }

    /// <summary>Applies the provider, migrations assembly and per-schema migrations history table.</summary>
    void Configure(DbContextOptionsBuilder options, string connectionString, string schema);

    /// <summary>
    /// True if <paramref name="exception"/> (or an inner exception) is a unique-key or primary-key violation
    /// (SQL Server 2601/2627, PostgreSQL 23505). Lets modules tell "already exists" from other failures without
    /// referencing a database driver.
    /// </summary>
    bool IsUniqueViolation(Exception exception);

    /// <summary>
    /// True if <paramref name="exception"/> (or an inner exception) means the database chose this transaction as the loser
    /// of a concurrent one (SQL Server deadlock 1205, lock timeout 1222 or snapshot update conflict 3960; PostgreSQL 40001
    /// serialization failure or 40P01 deadlock). Nothing was committed; the caller may report a conflict.
    /// </summary>
    bool IsConcurrencyFailure(Exception exception);

    /// <summary>
    /// Sets <paramref name="password"/> as the login's password in <paramref name="connectionString"/> with the driver's own builder, never
    /// by joining text (DL-124). Throws, without echoing either value, if the connection string already carries a password or can't be read.
    /// </summary>
    string WithPassword(string connectionString, string password);

    /// <summary>
    /// The login <paramref name="connectionString"/> connects as, read by the driver's own builder (DL-124(k)): with duplicate or synonym
    /// keywords the driver's choice wins, not a generic parser's. Empty when it names none; throws, without echoing it, if it can't be read.
    /// </summary>
    string LoginOf(string connectionString);

    /// <summary>
    /// The server host names <paramref name="connectionString"/> connects to, read by the driver's own builder, without ports, protocol
    /// prefixes or instance names (DL-126). Empty when it names none; throws, without echoing it, if it can't be read.
    /// </summary>
    IReadOnlyList<string> HostsOf(string connectionString);
}

/// <summary>
/// Connection strings from <c>ConnectionStrings:&lt;schema&gt;</c>, with the login's password from <c>DatabasePasswords:&lt;schema&gt;</c>
/// (a secret file outside Development, DL-124) set by the driver's builder. Without a password setting the connection string is used as
/// it is: Development and tests, or Integrated Security. Outside Development a connection string with neither a password file nor Integrated
/// Security already stopped the host at startup (<c>SecretSourceGuard</c>, DL-124(k)), so no driver falls back to an environment variable.
/// </summary>
public sealed class SecretConnectionStrings(IConfiguration configuration, IIamDatabaseProvider provider) : IIamConnectionStrings
{
    public string ForSchema(string schema)
    {
        var value = configuration.GetConnectionString(schema);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{schema} is not configured. Each module schema needs its own least-privilege login (ADR-0017).");
        }

        var password = configuration[$"DatabasePasswords:{schema}"];
        return string.IsNullOrEmpty(password) ? value : provider.WithPassword(value, password);
    }
}

/// <summary>Supplies the connection string for a module schema. Each module connects with its own least-privilege login.</summary>
public interface IIamConnectionStrings
{
    /// <summary>Returns the connection string for <paramref name="schema"/>, or throws if none is configured.</summary>
    string ForSchema(string schema);
}

/// <summary>The server-side identity recorded in audit columns. Never taken from request payloads.</summary>
public interface IAuditActorAccessor
{
    /// <summary>The acting subject (for example the token <c>sub</c> or <c>system:&lt;worker&gt;</c>), or null if there is none.</summary>
    string? CurrentActor { get; }
}

/// <summary>Records which module schemas have a DbContext, so the host can verify their configuration at startup.</summary>
public sealed class IamPersistenceRegistry
{
    private readonly HashSet<string> _schemas = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Schemas => _schemas;

    internal void Add(string schema) => _schemas.Add(schema);
}

public static class IamPersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers a module DbContext. The provider, connection string and actor come from the host; the module never
    /// sees a database driver. Sensitive data logging is always off here (ADR-0017).
    /// </summary>
    public static IServiceCollection AddIamDbContext<TContext>(this IServiceCollection services, string schema)
        where TContext : IamDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        IamDbContext.ValidateSchemaName(schema);

        var registry = services
            .Where(d => d.ServiceType == typeof(IamPersistenceRegistry))
            .Select(d => d.ImplementationInstance)
            .OfType<IamPersistenceRegistry>()
            .FirstOrDefault();
        if (registry is null)
        {
            registry = new IamPersistenceRegistry();
            services.AddSingleton(registry);
        }

        registry.Add(schema);
        services.AddDbContext<TContext>((sp, options) =>
        {
            var provider = sp.GetRequiredService<IIamDatabaseProvider>();
            var connectionString = sp.GetRequiredService<IIamConnectionStrings>().ForSchema(schema);
            provider.Configure(options, connectionString, schema);
            options.AddInterceptors(new AuditingSaveChangesInterceptor(
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IAuditActorAccessor>()));
            options.EnableSensitiveDataLogging(false);
        });
        return services;
    }

    /// <summary>
    /// Common options every provider applies: the model cache is keyed by provider as well as context type, so one
    /// process can never reuse a SQL Server model for PostgreSQL or the reverse.
    /// </summary>
    public static DbContextOptionsBuilder UseIamDefaults(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ReplaceService<IModelCacheKeyFactory, ProviderAwareModelCacheKeyFactory>();
    }
}

internal sealed class ProviderAwareModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        (context.GetType(), context.Database.ProviderName, designTime);
}
