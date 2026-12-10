namespace IAM.Tools.LocalSeed;

/// <summary>
/// The local seed dataset (Blueprint §12, P0-014, DL-126): fixed codes, keys and rule ids, so every run asks for the same data. All of it
/// is synthetic. Codes are strings and keep their leading zeros (CLAUDE.md rule 2).
/// </summary>
internal static class SeedPlan
{
    /// <summary>The mock HR source the attributes name and the Lifecycle worker reads (<c>Lifecycle:MockHr:Source</c>).</summary>
    public const string HrSource = "local_seed";

    public const string CompanyKey = "company_code";
    public const string DepartmentKey = "department_code";
    public const string SubgroupKey = "ee_subgroup_code";

    public const int PersonCount = 100;

    /// <summary>A year, the longest the catalog allows (AttributeRules.MaxFreshnessMinutes): local data shouldn't go stale between runs.</summary>
    public const int FreshnessMinutes = 525_600;

    public static readonly string[] Companies = ["0010", "0020", "0030", "0040", "0050"];

    public static readonly string[] Departments = ["010", "020", "030", "040", "050", "060", "070", "080", "090", "100"];

    public static readonly string[] Subgroups = ["01", "02", "05", "07", "10"];

    /// <summary>The department whose joiners get birthright access and whose requests the pilot rule routes (PILOT_END_TO_END).</summary>
    public const string PilotDepartment = "010";

    /// <summary>The company of the pilot department's people, routed by a lower-priority rule that overlaps the pilot rule.</summary>
    public const string OverlapCompany = "0010";

    public static readonly SeedAttribute[] Attributes =
    [
        new(CompanyKey, "Company code"),
        new(DepartmentKey, "Department code"),
        new(SubgroupKey, "Employee subgroup code"),
    ];

    /// <summary>The escalation workgroup every seed entitlement names (CLAUDE.md rule 5: escalation goes to a workgroup, no assumed backup owner).</summary>
    public const string EscalationWorkgroup = "iam_ops";

    /// <summary>The application the mock AD connector is bound to (<c>Provisioning:Connectors</c>).</summary>
    public const string DirectoryApplication = "seed_directory";

    public static readonly SeedApplication[] Applications =
    [
        new(DirectoryApplication, "Corporate directory (seed)",
        [
            Standard("dir_readers", "Directory readers"),
            Standard("dir_vpn", "VPN users"),
            Standard("dir_print", "Printing"),
            Standard("dir_wifi", "Office Wi-Fi"),
            Privileged("dir_admins", "Directory administrators"),
        ]),
        new("seed_finance", "Finance ledger (seed)",
        [
            Standard("fin_viewer", "Ledger viewer"),
            Standard("fin_ap_clerk", "Accounts payable clerk"),
            Standard("fin_ap_approver", "Payment approver"),
            Standard("fin_reports", "Finance reports"),
            Privileged("fin_admin", "Ledger administrator"),
        ]),
        new("seed_hr_portal", "HR portal (seed)",
        [
            Standard("hr_self_service", "Employee self service"),
            Standard("hr_recruiter", "Recruiter"),
            Standard("hr_payroll", "Payroll clerk"),
            Standard("hr_reports", "HR reports"),
            Privileged("hr_admin", "HR portal administrator"),
        ]),
        new("seed_crm", "Customer CRM (seed)",
        [
            Standard("crm_user", "CRM user"),
            Standard("crm_sales_manager", "Sales manager"),
            Standard("crm_export", "Customer export"),
            Standard("crm_service_agent", "Service agent"),
            Privileged("crm_admin", "CRM administrator"),
        ]),
    ];

    /// <summary>The mock directory's base DN (DL-129): the worker's mock and every seed name below use it, so they can't disagree.</summary>
    public const string DirectoryBaseDn = "DC=corp,DC=test";

    /// <summary>Where the directory application's new accounts are made.</summary>
    public const string AccountContainer = "OU=Users," + DirectoryBaseDn;

    /// <summary>Where every seed entitlement's group sits.</summary>
    public const string GroupContainer = "OU=Groups," + DirectoryBaseDn;

    /// <summary>The connector the directory application is bound to: the in-memory mock, never production-ready (rule 10).</summary>
    public const string DirectoryConnector = "mock-ad";

    /// <summary>A seed entitlement's technical name: its group in <see cref="GroupContainer"/>.</summary>
    public static string GroupName(string entitlementKey) => $"CN={entitlementKey},{GroupContainer}";

    /// <summary>The groups the mock directory must hold: one per entitlement of the bound application.</summary>
    public static IReadOnlyList<string> DirectoryGroups =>
        [.. Applications.Single(a => a.Key == DirectoryApplication).Entitlements.Select(e => GroupName(e.Key))];

    /// <summary>
    /// The Provisioning worker's settings for the seed (DL-129): the binding of the directory application to the mock, and what
    /// the mock holds. Written both to the worker's user secrets and to the seed folder's settings file, from this one list.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ProvisioningSettings(Guid directoryApplication) =>
    [
        new("Provisioning:Connectors:0:ApplicationId", directoryApplication.ToString("D")),
        new("Provisioning:Connectors:0:ConnectorKey", DirectoryConnector),
        new("Provisioning:Connectors:0:AccountContainer", AccountContainer),
        new("Provisioning:Connectors:0:GroupContainer", GroupContainer),
        new($"Provisioning:Targets:{DirectoryConnector}:BaseDn", DirectoryBaseDn),
        new($"Provisioning:Targets:{DirectoryConnector}:Containers:0", AccountContainer),
        new($"Provisioning:Targets:{DirectoryConnector}:Containers:1", GroupContainer),
        .. DirectoryGroups.Select((g, i) => new KeyValuePair<string, string>($"Provisioning:Targets:{DirectoryConnector}:Groups:{i}", g)),
    ];

    /// <summary>The account type the seed's naming rule is for: the directory application's new person accounts.</summary>
    public const string NamedAccountType = "Primary";

    /// <summary>
    /// The seed's naming rule (DL-129), as literal and attribute parts: <c>seed.&lt;company&gt;.&lt;department&gt;.&lt;subgroup&gt;</c>.
    /// The seed's attributes can't make a unique name (50 names for 100 people), so two people can get the same name; the
    /// directory then refuses the second create (<c>AlreadyExists</c>), and nobody gets another person's account.
    /// </summary>
    public static readonly (string? Literal, string? Attribute)[] NamingParts =
    [
        ("seed.", null), (null, CompanyKey), (".", null), (null, DepartmentKey), (".", null), (null, SubgroupKey),
    ];

    /// <summary>The longest name the seed's naming rule may make.</summary>
    public const int NamingMaxLength = 32;

    /// <summary>The birthright grant: joiners in the pilot department get the directory readers group, with no per-person approval.</summary>
    public const string BirthrightKey = "seed_joiner_directory";

    public static readonly SeedEntitlementRef BirthrightGrant = new(DirectoryApplication, "dir_readers");

    public static readonly SeedSodRule[] SodRules =
    [
        // The pilot's conflict: the birthright readers group and payment approval are never held together.
        new("seed_sod_readers_payments", "Directory readers and payment approval", BirthrightGrant, new("seed_finance", "fin_ap_approver")),
        new("seed_sod_payables", "Payables clerk and payment approver", new("seed_finance", "fin_ap_clerk"), new("seed_finance", "fin_ap_approver")),
    ];

    // Matrix rule ids are fixed, so the document is the same on every run.
    public static readonly Guid DepartmentRuleId = Guid.Parse("0193f1c0-5eed-7000-8000-000000000301");
    public static readonly Guid PrivilegedRuleId = Guid.Parse("0193f1c0-5eed-7000-8000-000000000201");
    public static readonly Guid CompanyRuleId = Guid.Parse("0193f1c0-5eed-7000-8000-000000000101");

    /// <summary>The joiner's values: companies cycle every 5 people, departments every 10, subgroups every 25.</summary>
    public static SeedPerson Person(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, PersonCount);
        var index = number - 1;
        return new SeedPerson(
            $"seed-joiner-{number:D3}",
            $"{number:D6}",
            Companies[index % Companies.Length],
            Departments[index % Departments.Length],
            Subgroups[index / Companies.Length % Subgroups.Length]);
    }

    private static SeedEntitlement Standard(string key, string name) => new(key, name, false);

    private static SeedEntitlement Privileged(string key, string name) => new(key, name, true);
}

internal sealed record SeedAttribute(string Key, string DisplayName);

internal sealed record SeedApplication(string Key, string DisplayName, SeedEntitlement[] Entitlements);

internal sealed record SeedEntitlement(string Key, string DisplayName, bool Privileged);

internal sealed record SeedEntitlementRef(string ApplicationKey, string Key);

internal sealed record SeedSodRule(string Key, string Name, SeedEntitlementRef First, SeedEntitlementRef Second);

internal sealed record SeedPerson(string EventId, string EmployeeId, string Company, string Department, string Subgroup);
