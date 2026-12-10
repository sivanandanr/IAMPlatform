using IAM.BuildingBlocks.Persistence;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// The development users of the local identity provider (infra/docker/keycloak/import/iam-dev-realm.json). Their ids are fixed there, so
/// they are the subjects (<c>sub</c>) the API sees and the access model holds (DL-127). Synthetic people; never real accounts.
/// </summary>
internal static class DevUsers
{
    /// <summary>The first IAM Administrator: proposes access changes.</summary>
    public const string Admin = "0193f1c0-de70-7000-8000-00000000d003";

    /// <summary>The first IAM Manager: approves them.</summary>
    public const string Approver = "0193f1c0-de70-7000-8000-00000000d002";

    /// <summary>The seed's maker: Policy author and Application administrator.</summary>
    public const string Author = "0193f1c0-de70-7000-8000-00000000d004";

    /// <summary>The seed's checker: Policy checker and Application checker.</summary>
    public const string Checker = "0193f1c0-de70-7000-8000-00000000d005";

    /// <summary>Owner of the seed's applications and entitlements; no role.</summary>
    public const string Requester = "0193f1c0-de70-7000-8000-00000000d001";

    public static readonly IReadOnlyDictionary<string, string> ByUsername = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["dev.admin"] = Admin,
        ["dev.approver"] = Approver,
        ["dev.author"] = Author,
        ["dev.checker"] = Checker,
        ["dev.requester"] = Requester,
    };

    /// <summary>
    /// The roles the setup asks for, each proposed by the administrator and approved by the manager. Nobody may give themselves a role
    /// (DL-062), so the seed's maker and checker are two further people, not the administrator and manager.
    /// </summary>
    public static readonly IReadOnlyList<(string Subject, string Role)> Roles =
    [
        (Author, "policy-author"),
        (Author, "application-administrator"),
        (Checker, "policy-checker"),
        (Checker, "application-checker"),
    ];
}

/// <summary>A host and the local settings the setup writes for it.</summary>
internal sealed record LocalHost(string Name, string UserSecretsId, IReadOnlyDictionary<string, string> Logins, bool Audit, string? HrHashKey, string? LedgerKey);

/// <summary>
/// Which login each host uses for each schema (least privilege, ADR-0017): every module's own login, except the HR worker's narrow
/// Identity login (DL-113) and the read-only Lifecycle login for the API and the provisioning worker (DL-116), which only read plans.
/// </summary>
internal static class LocalHosts
{
    public const string KeyId = "local-1";

    public static readonly IReadOnlyList<LocalHost> All =
    [
        new("IAM.Api", "iam-platform-api-local", Own(
            "identity", "organization", "catalog", "policy", "configuration", "audit", "workflow", "account", "request", "notification", "provisioning")
            .With("lifecycle", IamDatabaseSetup.LifecycleReaderLogin), Audit: true, HrHashKey: null, LedgerKey: null),
        new("IAM.Workers.Workflow", "iam-platform-workflow-worker-local", Own("audit", "catalog", "identity", "organization", "request", "workflow"), Audit: true, HrHashKey: null, LedgerKey: null),
        new("IAM.Workers.Notification", "iam-platform-notification-worker-local", Own("notification"), Audit: false, HrHashKey: null, LedgerKey: null),
        new("IAM.Workers.Request", "iam-platform-request-worker-local", Own("request"), Audit: false, HrHashKey: null, LedgerKey: null),
        new("IAM.Workers.Provisioning", "iam-platform-provisioning-worker-local", Own("account", "audit", "catalog", "identity", "policy", "provisioning", "request", "workflow")
            .With("lifecycle", IamDatabaseSetup.LifecycleReaderLogin), Audit: true, HrHashKey: null, LedgerKey: "Provisioning:Ledger"),
        new("IAM.Workers.Lifecycle", "iam-platform-lifecycle-worker-local", Own("audit", "catalog", "lifecycle", "policy")
            .With("identity", IamDatabaseSetup.IdentityHrLogin), Audit: true, HrHashKey: "Lifecycle:HrHash", LedgerKey: null),
    ];

    public static LocalHost Named(string name) => All.Single(h => h.Name == name);

    private static Dictionary<string, string> Own(params string[] schemas) =>
        schemas.ToDictionary(s => s, IamDatabaseSetup.Login, StringComparer.Ordinal);

    private static Dictionary<string, string> With(this Dictionary<string, string> logins, string schema, string login)
    {
        logins[schema] = login;
        return logins;
    }
}
