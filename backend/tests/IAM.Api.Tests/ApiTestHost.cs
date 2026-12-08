using System.Security.Claims;
using System.Security.Cryptography;
using IAM.TestSupport;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace IAM.Api.Tests;

/// <summary>
/// In-memory IAM.Api with a test issuer. Signing keys are generated per run; no network, no real IdP.
/// Tokens are minted here only to exercise validation — this is test code, not an identity provider.
/// </summary>
public sealed class ApiTestHost : IDisposable
{
    public const string Issuer = "https://idp.test/realms/test";
    public const string Audience = "iam-api";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly WebApplicationFactory<Program> _factory;

    private readonly TestSecretFiles _secrets = new();

    /// <summary>Placeholder connection string; the API never opens it in these tests.</summary>
    public const string UnusedConnectionString = "Host=unused.invalid;Database=iam";

    public ApiTestHost(
        string environment = "Testing",
        string authority = Issuer,
        bool requireHttpsMetadata = true,
        string? databaseProvider = "PostgreSql",
        string? identityConnectionString = UnusedConnectionString,
        Action<IServiceCollection>? configureServices = null,
        IReadOnlyDictionary<string, string>? settings = null)
    {
        SigningKey = new RsaSecurityKey(_rsa) { KeyId = "test-key-1" };
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Authentication:Jwt:Authority", authority);
            builder.UseSetting("Authentication:Jwt:Audience", Audience);
            builder.UseSetting("Authentication:Jwt:RequireHttpsMetadata", requireHttpsMetadata ? "true" : "false");
            builder.UseSetting("IAM_DB_PROVIDER", databaseProvider);

            // P0-013b (DL-121): the API doesn't start without the audit keys. Made up, used by no deployment.
            builder.UseSetting("Audit:Integrity:ActiveKeyId", "api-test-1");
            // DL-124: secrets reach the host as secret files, as in a deployment.
            _secrets.Add("Audit:Integrity:Keys:api-test-1", Convert.ToBase64String([.. Enumerable.Range(1, 32).Select(i => (byte)i)]));
            builder.UseSetting("Secrets:Directory", _secrets.Directory);
            builder.UseSetting("ConnectionStrings:identity", identityConnectionString);
            builder.UseSetting("ConnectionStrings:configuration", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:catalog", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:organization", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:account", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:policy", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:request", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:provisioning", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:workflow", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:lifecycle", UnusedConnectionString);
            builder.UseSetting("ConnectionStrings:audit", UnusedConnectionString);
            foreach (var (key, value) in settings ?? new Dictionary<string, string>())
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    configuration.SigningKeys.Add(SigningKey);
                    options.Configuration = configuration;
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                });
                configureServices?.Invoke(services);
            });
        });
    }

    public RsaSecurityKey SigningKey { get; }

    public HttpClient CreateClient() => _factory.CreateClient();

    /// <summary>The built host's services (builds the host on first use).</summary>
    public IServiceProvider Services => _factory.Services;

    public static string CreateToken(
        SigningCredentials? credentials,
        string issuer = Issuer,
        string audience = Audience,
        string? subject = "subject-123",
        DateTime? expires = null)
    {
        var now = DateTime.UtcNow;
        var exp = expires ?? now.AddMinutes(5);
        var claims = new List<Claim>();
        if (subject is not null)
        {
            claims.Add(new Claim("sub", subject));
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = exp.AddMinutes(-10),
            NotBefore = exp.AddMinutes(-10),
            Expires = exp,
            SigningCredentials = credentials,
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public string CreateValidToken(string? subject = "subject-123") =>
        CreateToken(new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256), subject: subject);

    public void Dispose()
    {
        _factory.Dispose();
        _rsa.Dispose();
        _secrets.Dispose();
    }
}
