using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Organization.Contracts;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Infrastructure.Birthright;
using IAM.Modules.Policy.Infrastructure.Persistence;
using IAM.Modules.Policy.Infrastructure.Sod;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 10 slice 2 (DL-112) behaviour that must be identical on SQL Server and PostgreSQL: birthright policies and SoD rules
/// are checked against the catalog and each other, published and retired only by a second person who neither proposed nor
/// wrote them, read back fail-closed by the directories, and the database refuses the same forgeries and changes by SQL.
/// </summary>
[Collection(ParityDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class BirthrightAndSodParityTests(ParityDatabase db)
{
    private const string Author = "birthright-author";
    private const string Checker = "birthright-checker";
    private static readonly Guid Company = Guid.Parse("0193e100-0000-7000-8000-000000000001");

    private static readonly FakePermissions DefaultPermissions = new(
        (Author, AccessActions.BirthrightManage), (Author, AccessActions.BirthrightRead), (Author, AccessActions.SodManage), (Author, AccessActions.SodRead),
        (Checker, AccessActions.BirthrightApprove), (Checker, AccessActions.BirthrightRead), (Checker, AccessActions.SodApprove), (Checker, AccessActions.SodRead));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => db.Provider == DatabaseProvider.SqlServer;

    [Fact]
    public async Task ABirthrightPolicyIsCheckedPublishedByASecondPersonReadBackAndRetired()
    {
        db.PolicySecondRunPending.ShouldBeEmpty();
        var world = new World();
        var email = world.Entitlement();
        var key = Key("joiner");

        // Refused before anything is saved: privileged, high risk, a stale version, an unknown owner or attribute, no permission.
        foreach (var (document, refusal) in new[]
        {
            (Policy(world, world.Entitlement(privileged: true)), PolicyChangeRefusal.EntitlementPrivileged),
            (Policy(world, world.Entitlement(risk: "High")), PolicyChangeRefusal.EntitlementHighRisk),
            (Policy(world, world.Entitlement(risk: "Critical")), PolicyChangeRefusal.EntitlementHighRisk),
            (Policy(world, email, version: 2), PolicyChangeRefusal.EntitlementChanged),
            (Policy(world, Guid.CreateVersion7()), PolicyChangeRefusal.EntitlementUnavailable),
            (Policy(world, email, owner: "nobody_here"), PolicyChangeRefusal.UnknownOwner),
            (Policy(world, email, attribute: Guid.CreateVersion7()), PolicyChangeRefusal.UnknownAttribute),
        })
        {
            await using var scope = Birthright(Author, world);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.CreateAsync(key, document, Ct))).Refusal.ShouldBe(refusal);
        }

        await using (var scope = Birthright(Checker, world))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.CreateAsync(key, Policy(world, email), Ct))).Refusal.ShouldBe(PolicyChangeRefusal.NotAllowed);
        }

        BirthrightPolicyView created;
        BirthrightChangeRequestView proposed;
        await using (var scope = Birthright(Author, world))
        {
            created = await scope.Service.CreateAsync(key, Policy(world, email), Ct);
            created.Draft.ShouldNotBeNull().VersionNumber.ShouldBe(1);
            created.Draft.EditedBy.ShouldBe(Author);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.CreateAsync(key, Policy(world, email), Ct))).Refusal.ShouldBe(PolicyChangeRefusal.KeyTaken);
            proposed = await scope.Service.ProposeAsync(created.Id, "Standard joiner access", Ct);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ProposeAsync(created.Id, "Again", Ct))).Refusal.ShouldBe(PolicyChangeRefusal.AlreadyPending);
        }

        // The author can't approve even with the permission; a stale hash is refused; an entitlement changed since the proposal is refused.
        var both = new FakePermissions((Author, AccessActions.BirthrightApprove), (Author, AccessActions.BirthrightManage), (Checker, AccessActions.BirthrightApprove), (Author, AccessActions.BirthrightRead));
        await using (var scope = Birthright(Author, world, both))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ApproveAsync(proposed.Id, proposed.ContentHash, null, Ct))).Refusal.ShouldBe(PolicyChangeRefusal.MakerCannotDecide);
        }

        await using (var scope = Birthright(Checker, world))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ApproveAsync(proposed.Id, new string('0', 64), null, Ct))).Refusal.ShouldBe(PolicyChangeRefusal.DraftChanged);
            world.MakePrivileged(email);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ApproveAsync(proposed.Id, proposed.ContentHash, null, Ct))).Refusal.ShouldBe(PolicyChangeRefusal.EntitlementPrivileged);
            world.MakePrivileged(email, false);
            (await scope.Service.ApproveAsync(proposed.Id, proposed.ContentHash, "Checked", Ct)).State.ShouldBe("Approved");
            var view = (await scope.Service.FindAsync(created.Id, Ct)).ShouldNotBeNull();
            view.Active.ShouldNotBeNull().VersionNumber.ShouldBe(1);
            view.Draft.ShouldBeNull();
        }

        // Read back for the joiner impact plan: the grants with the version evidence; held when the attribute changed.
        var now = DateTimeOffset.UtcNow;
        await using (var context = Context(Author))
        {
            var effective = (await Directory(context, world).ListEffectiveAsync("Joiner", now, Ct)).Single(p => p.Key == key);
            effective.Hold.ShouldBeNull();
            effective.VersionNumber.ShouldBe(1);
            effective.ContentHash.ShouldBe(proposed.ContentHash);
            effective.Grants.ShouldHaveSingleItem().EntitlementId.ShouldBe(email);
            (await Directory(context, world).ListEffectiveAsync("Leaver", now, Ct)).ShouldNotContain(p => p.Key == key);

            world.AttributeVersion = 2;
            var held = (await Directory(context, world).ListEffectiveAsync("Joiner", now, Ct)).Single(p => p.Key == key);
            held.Hold.ShouldBe(EffectiveBirthrightPolicy.HoldAttributesChanged);
            held.Grants.ShouldBeEmpty("nothing may be granted under a held policy");
            world.AttributeVersion = 1;
        }

        // Retiring takes its own second-person approval; then nobody is eligible under it.
        BirthrightChangeRequestView retire;
        await using (var scope = Birthright(Author, world))
        {
            retire = await scope.Service.ProposeRetirementAsync(created.Id, "Replaced", Ct);
            retire.Kind.ShouldBe("Retire");
        }

        await using (var scope = Birthright(Checker, world))
        {
            (await scope.Service.ApproveAsync(retire.Id, retire.ContentHash, null, Ct)).State.ShouldBe("Approved");
            var view = (await scope.Service.FindAsync(created.Id, Ct)).ShouldNotBeNull();
            view.Active.ShouldBeNull();
            view.Retired.ShouldNotBeNull().VersionNumber.ShouldBe(1);
        }

        await using (var context = Context(Author))
        {
            (await Directory(context, world).ListEffectiveAsync("Joiner", now, Ct)).ShouldNotContain(p => p.Key == key);
        }

        (await AuditCountAsync(PolicyChangeAuditActions.BirthrightApproved, created.Id)).ShouldBe(2);
        (await AuditCountAsync(PolicyChangeAuditActions.BirthrightRefused, created.Id)).ShouldBeGreaterThanOrEqualTo(4);
    }

    [Fact]
    public async Task SodRulesAreApprovedByASecondPersonFoundAsConflictsAndBlockConflictingPolicies()
    {
        var world = new World();
        var (pay, approve, other) = (world.Entitlement(), world.Entitlement(), world.Entitlement());
        var ruleKey = Key("sod");

        SodChangeRequestView proposed;
        await using (var scope = Sod(Author, world))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ProposeCreateAsync(Key("sod"), "x", pay, Guid.CreateVersion7(), "r", Ct))).Refusal.ShouldBe(PolicyChangeRefusal.EntitlementUnavailable);
            proposed = await scope.Service.ProposeCreateAsync(ruleKey, "Create and approve payments", approve, pay, "Finance control", Ct);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ProposeCreateAsync(Key("sod"), "Same pair", pay, approve, "r", Ct))).Refusal.ShouldBe(PolicyChangeRefusal.AlreadyPending);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ApproveAsync(proposed.Id, proposed.ContentHash, null, Ct))).Refusal.ShouldBe(PolicyChangeRefusal.MakerCannotDecide);
        }

        await using (var scope = Sod(Checker, world))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ApproveAsync(proposed.Id, new string('0', 64), null, Ct))).Refusal.ShouldBe(PolicyChangeRefusal.DraftChanged);
            (await scope.Service.ApproveAsync(proposed.Id, proposed.ContentHash, null, Ct)).AffectedPolicyKeys.ShouldBeEmpty();
            (await scope.Service.FindAsync(proposed.RuleId, Ct)).ShouldNotBeNull().State.ShouldBe("Active");
        }

        await using (var scope = Sod(Author, world))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ProposeCreateAsync(Key("sod"), "Same pair", pay, approve, "r", Ct))).Refusal.ShouldBe(PolicyChangeRefusal.PairTaken);
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.ProposeCreateAsync(ruleKey, "Same key", pay, other, "r", Ct))).Refusal.ShouldBe(PolicyChangeRefusal.KeyTaken);
        }

        await using (var context = Context(Author))
        {
            var conflict = (await new SodRuleDirectory(Checks(context, world)).FindConflictsAsync([other, pay, approve], Ct)).ShouldHaveSingleItem();
            conflict.RuleId.ShouldBe(proposed.RuleId);
            conflict.ContentHash.ShouldBe(proposed.ContentHash);
            (await new SodRuleDirectory(Checks(context, world)).FindConflictsAsync([pay, other], Ct)).ShouldBeEmpty();
        }

        // A policy whose own grants conflict can't be created; a new rule names the active policies it now blocks.
        var policyKey = Key("joiner");
        await using (var scope = Birthright(Author, world))
        {
            (await Should.ThrowAsync<PolicyChangeRefusedException>(() => scope.Service.CreateAsync(policyKey, Policy(world, pay, approve), Ct))).Refusal.ShouldBe(PolicyChangeRefusal.GrantsConflict);
            var created = await scope.Service.CreateAsync(policyKey, Policy(world, pay, other), Ct);
            var request = await scope.Service.ProposeAsync(created.Id, "Default access", Ct);
            await using var checker = Birthright(Checker, world);
            await checker.Service.ApproveAsync(request.Id, request.ContentHash, null, Ct);
        }

        SodChangeRequestView second;
        await using (var scope = Sod(Author, world))
        {
            second = await scope.Service.ProposeCreateAsync(Key("sod"), "Pay and other", pay, other, "Audit finding", Ct);
        }

        await using (var scope = Sod(Checker, world))
        {
            (await scope.Service.ApproveAsync(second.Id, second.ContentHash, null, Ct)).AffectedPolicyKeys.ShouldBe([policyKey]);
        }

        // Retiring a rule takes its own approval; then the pair no longer conflicts.
        SodChangeRequestView retire;
        await using (var scope = Sod(Author, world))
        {
            retire = await scope.Service.ProposeRetirementAsync(proposed.RuleId, "Process changed", Ct);
        }

        await using (var scope = Sod(Checker, world))
        {
            await scope.Service.ApproveAsync(retire.Id, retire.ContentHash, null, Ct);
            (await scope.Service.FindAsync(proposed.RuleId, Ct)).ShouldNotBeNull().State.ShouldBe("Retired");
        }

        await using (var context = Context(Author))
        {
            (await new SodRuleDirectory(Checks(context, world)).FindConflictsAsync([pay, approve], Ct)).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task TheDatabaseRefusesForgedPublicationsAndChangesToPublishedPoliciesAndRules()
    {
        var world = new World();
        var (a, b) = (world.Entitlement(), world.Entitlement());
        BirthrightPolicyView published;
        BirthrightPolicyView drafted;
        BirthrightPolicyView lonely;
        SodChangeRequestView ruleRequest;
        SodChangeRequestView pending;
        await using (var scope = Birthright(Author, world))
        {
            var created = await scope.Service.CreateAsync(Key("joiner"), Policy(world, a), Ct);
            var request = await scope.Service.ProposeAsync(created.Id, "r", Ct);
            await using var checker = Birthright(Checker, world);
            await checker.Service.ApproveAsync(request.Id, request.ContentHash, null, Ct);
            published = (await checker.Service.FindAsync(created.Id, Ct))!;
        }

        await using (var scope = Birthright(Author, world))
        {
            drafted = await scope.Service.SetDraftAsync(published.Id, published.ConcurrencyVersion, Policy(world, a, b), Ct);
            lonely = await scope.Service.CreateAsync(Key("lonely"), Policy(world, a), Ct);
        }

        await using (var scope = Sod(Author, world))
        {
            ruleRequest = await scope.Service.ProposeCreateAsync(Key("sod"), "Pair", a, b, "r", Ct);
            await using var checker = Sod(Checker, world);
            await checker.Service.ApproveAsync(ruleRequest.Id, ruleRequest.ContentHash, null, Ct);
            pending = await scope.Service.ProposeCreateAsync(Key("sod"), "Pending", a, world.Entitlement(), "r", Ct);
        }

        // A publish request forged as approved by the draft's own writer can't publish a never-published policy; a request
        // of the wrong kind can't retire the active version of another.
        var draft = lonely.Draft!;
        var active = published.Active!;
        var forged = await ForgeAsync(lonely.Id, "Publish", draft);
        var forgedRetire = await ForgeAsync(published.Id, "Publish", active);

        // Even with an approved retire request naming it, retiring a rule can't also rename it.
        var ruleRetire = Guid.CreateVersion7();
        await db.ExecuteAsync(
            db.PolicyAppConnectionString,
            $"INSERT INTO {Table("SodChangeRequest")} ({Cols("Id", "Kind", "RuleId", "Key", "Name", "FirstEntitlementId", "SecondEntitlementId", "ContentHash", "Maker", "Reason", "ProposedAtUtc", "State", "Checker", "DecidedAtUtc", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version")}) "
            + $"VALUES ('{ruleRetire}', 'Retire', '{ruleRequest.RuleId}', '{ruleRequest.Key}', '{ruleRequest.Name}', '{ruleRequest.FirstEntitlementId}', '{ruleRequest.SecondEntitlementId}', '{ruleRequest.ContentHash}', 'm', 'r', {Now}, 'Approved', 'c', {Now}, {Now}, 't', {Now}, 't', 1)",
            Ct);
        foreach (var login in Logins)
        {
            foreach (var sql in new[]
            {
                $"UPDATE {Table("BirthrightPolicyVersion")} SET {Col("State")} = 'Active', {Col("ActivatedByRequestId")} = '{forged}' WHERE {Col("Id")} = '{draft.VersionId}'",
                $"UPDATE {Table("BirthrightPolicyVersion")} SET {Col("Document")} = '{{}}' WHERE {Col("Id")} = '{active.VersionId}'",
                $"UPDATE {Table("BirthrightPolicyVersion")} SET {Col("CompiledHash")} = '{new string('1', 64)}' WHERE {Col("Id")} = '{active.VersionId}'",
                $"UPDATE {Table("BirthrightPolicyVersion")} SET {Col("State")} = 'Retired', {Col("RetiredByRequestId")} = '{forgedRetire}' WHERE {Col("Id")} = '{active.VersionId}'",
                $"DELETE FROM {Table("BirthrightPolicyVersion")} WHERE {Col("Id")} = '{active.VersionId}'",
                $"UPDATE {Table("BirthrightChangeRequest")} SET {Col("Checker")} = 'x' WHERE {Col("Id")} = '{forged}'",
                $"DELETE FROM {Table("BirthrightChangeRequest")} WHERE {Col("Id")} = '{forged}'",
                $"UPDATE {Table("BirthrightPolicy")} SET {Col("Key")} = 'other_key' WHERE {Col("Id")} = '{published.Id}'",
                $"DELETE FROM {Table("BirthrightPolicy")} WHERE {Col("Id")} = '{published.Id}'",
                $"UPDATE {Table("SodRule")} SET {Col("Name")} = 'Renamed' WHERE {Col("Id")} = '{ruleRequest.RuleId}'",
                $"UPDATE {Table("SodRule")} SET {Col("State")} = 'Retired', {Col("RetiredByRequestId")} = '{ruleRequest.Id}' WHERE {Col("Id")} = '{ruleRequest.RuleId}'",
                $"DELETE FROM {Table("SodRule")} WHERE {Col("Id")} = '{ruleRequest.RuleId}'",
                $"UPDATE {Table("SodRule")} SET {Col("State")} = 'Retired', {Col("RetiredByRequestId")} = '{ruleRetire}', {Col("Name")} = 'Renamed' WHERE {Col("Id")} = '{ruleRequest.RuleId}'",
                $"UPDATE {Table("SodChangeRequest")} SET {Col("Key")} = 'other_key' WHERE {Col("Id")} = '{ruleRequest.Id}'",
                $"DELETE FROM {Table("SodChangeRequest")} WHERE {Col("Id")} = '{ruleRequest.Id}'",

                // A rule written for a request that is still pending.
                $"INSERT INTO {Table("SodRule")} ({Cols("Id", "Key", "Name", "FirstEntitlementId", "SecondEntitlementId", "ContentHash", "State", "ActivatedByRequestId", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version")}) "
                    + $"VALUES ('{pending.RuleId}', '{pending.Key}', '{pending.Name}', '{pending.FirstEntitlementId}', '{pending.SecondEntitlementId}', '{pending.ContentHash}', 'Active', '{pending.Id}', {Now}, 't', {Now}, 't', 1)",
            })
            {
                // A delete may meet a foreign key before the trigger (SQL Server checks constraints first); either refuses it.
                var message = (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message;
                message.ShouldMatch(sql.StartsWith("DELETE", StringComparison.Ordinal) ? "(?i)(DL-112|REFERENCE constraint|foreign key)" : "DL-112", sql);
            }
        }

        // Shape checks: an unordered pair, a pair of one entitlement, an upper-case key.
        var (low, high) = string.CompareOrdinal(a.ToString("D"), b.ToString("D")) < 0 ? (a, b) : (b, a);
        foreach (var (one, two, key) in new[] { (high, low, Key("x")), (a, a, Key("x")), (low, high, "Upper_Key") })
        {
            var sql = $"INSERT INTO {Table("SodChangeRequest")} ({Cols("Id", "Kind", "RuleId", "Key", "Name", "FirstEntitlementId", "SecondEntitlementId", "ContentHash", "Maker", "Reason", "ProposedAtUtc", "State", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version")}) "
                + $"VALUES ('{Guid.CreateVersion7()}', 'Publish', '{Guid.CreateVersion7()}', '{key}', 'n', '{one}', '{two}', '{new string('a', 64)}', 'm', 'r', {Now}, 'Proposed', {Now}, 't', {Now}, 't', 1)";
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.PolicyAppConnectionString, sql, Ct), sql)).Message.ShouldMatch("(CK_SodChangeRequest_State|ck_sod_change_request_state)", sql);
        }

        if (!IsSqlServer)
        {
            foreach (var table in new[] { "birthright_policy", "birthright_policy_version", "birthright_change_request", "sod_rule", "sod_change_request" })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.MigratorConnectionString, $"TRUNCATE policy.{table} CASCADE", Ct), table)).Message.ShouldContain("DL-112");
            }
        }
    }

    /// <summary>Inserts a change request forged as approved by the version's own writer.</summary>
    private async Task<Guid> ForgeAsync(Guid policyId, string kind, BirthrightVersionView version)
    {
        var id = Guid.CreateVersion7();
        await db.ExecuteAsync(
            db.PolicyAppConnectionString,
            $"INSERT INTO {Table("BirthrightChangeRequest")} ({Cols("Id", "PolicyId", "Kind", "VersionId", "VersionNumber", "ContentHash", "CompiledHash", "Maker", "Reason", "ProposedAtUtc", "State", "Checker", "DecidedAtUtc", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version")}) "
            + $"VALUES ('{id}', '{policyId}', '{kind}', '{version.VersionId}', {version.VersionNumber}, '{version.ContentHash}', '{version.CompiledHash}', 'maker', 'r', {Now}, 'Approved', '{Author}', {Now}, {Now}, 't', {Now}, 't', 1)",
            Ct);
        return id;
    }

    private static string Key(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private static string Policy(World world, params Guid[] grants) => Policy(world, grants[0], grants: grants);

    private static string Policy(World world, Guid entitlement, int version = 1, string owner = "iam_ops", Guid? attribute = null, Guid[]? grants = null)
    {
        var grantJson = string.Join(',', (grants ?? [entitlement]).Select(g => Grant(g, g == entitlement ? version : 1, world.Hash)));
        var condition = $$$"""{"schemaVersion":1,"root":{"type":"condition","subject":"Beneficiary","attributeId":"{{{attribute ?? Company:D}}}","operator":"Equals","values":["0100"]}}""";
        return $$$"""{"name":"Standard joiner","owner":{"kind":"Workgroup","id":"{{{owner}}}"},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"effectiveToUtc":null,"condition":{{{condition}}},"grants":[{{{grantJson}}}]}""";
    }

    private static string Grant(Guid id, int version, string hash) =>
        $$"""{"entitlementId":"{{id:D}}","entitlementVersion":{{version}},"entitlementContentHash":"{{hash}}"}""";

    private string Now => IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";

    private string[] Logins => [db.PolicyAppConnectionString, db.MigratorConnectionString];

    private string Table(string name) => IsSqlServer ? $"[policy].[{name}]" : $"policy.{IamModelConventions.ToSnakeCase(name)}";

    private string Col(string name) => IsSqlServer ? $"[{name}]" : IamModelConventions.ToSnakeCase(name);

    private string Cols(params string[] names) => string.Join(", ", names.Select(Col));

    private async Task<long> AuditCountAsync(string action, Guid target)
    {
        var sql = IsSqlServer
            ? $"SELECT COUNT(*) FROM [audit].[AuditEvent] WHERE [Action] = '{action}' AND [TargetId] = '{target}'"
            : $"SELECT COUNT(*) FROM audit.audit_event WHERE action = '{action}' AND target_id = '{target}'";
        return Convert.ToInt64(await db.ScalarAsync(db.AuditAppConnectionString, sql, Ct), CultureInfo.InvariantCulture);
    }

    private PolicyDbContext Context(string actor) =>
        TestSupport.CreatePolicy(db.Provider, db.PolicyAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));

    private static BirthrightChecks Checks(PolicyDbContext context, World world) => new(world, world, context);

    private static BirthrightPolicyDirectory Directory(PolicyDbContext context, World world) => new(context, new BirthrightCompiler(world));

    private AuditWriter Writer(string actor) => new(
        TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(PolicyChangeAuditActions.All.Select(a => new AuditActionRegistration(a))));

    private Scope<BirthrightPolicyService> Birthright(string actor, World world, FakePermissions? permissions = null)
    {
        var context = Context(actor);
        return new(context, new BirthrightPolicyService(
            context, Writer(actor), TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions ?? DefaultPermissions,
            new BirthrightCompiler(world), Checks(context, world)));
    }

    private Scope<SodRuleService> Sod(string actor, World world)
    {
        var context = Context(actor);
        return new(context, new SodRuleService(context, Writer(actor), TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), DefaultPermissions, world));
    }

    /// <summary>The catalog, entitlements and workgroups the checks read: one published person attribute and the workgroup <c>iam_ops</c>.</summary>
    private sealed class World : IAttributeCatalog, IEntitlementDirectory, IWorkgroupDirectory
    {
        private readonly Dictionary<Guid, RequestableEntitlement> _entitlements = [];

        public string Hash { get; } = new('e', 64);

        public int AttributeVersion { get; set; } = 1;

        public Guid Entitlement(bool privileged = false, string risk = "Low")
        {
            var id = Guid.CreateVersion7();
            _entitlements[id] = new RequestableEntitlement(id, "e" + id.ToString("N")[..8], Guid.CreateVersion7(), "app", Guid.CreateVersion7(), 1, Hash, "Group", "cn", privileged, risk, ["Primary"], "Permanent", null, null, null);
            return id;
        }

        public void MakePrivileged(Guid id, bool privileged = true) => _entitlements[id] = _entitlements[id] with { Privileged = privileged };

        public Task<PublishedAttributeDefinition?> FindPublishedByKeyAsync(string key, CancellationToken cancellationToken) => Task.FromResult<PublishedAttributeDefinition?>(null);

        public Task<PublishedAttributeDefinition?> FindPublishedByIdAsync(Guid attributeDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(attributeDefinitionId == Company
                ? new PublishedAttributeDefinition(Company, Guid.Parse($"0193e100-0000-7000-8000-00000000010{AttributeVersion}"), AttributeVersion, "company_code", "Company", "Code", "Beneficiary", "mock_hr", "Internal", "None", 1440, 8, ["Equals", "In"], new string((char)('a' + AttributeVersion), 64))
                : null);

        public Task<RequestableEntitlement?> FindRequestableAsync(Guid entitlementId, CancellationToken cancellationToken) =>
            Task.FromResult(_entitlements.GetValueOrDefault(entitlementId));

        public Task<EntitlementOwnership?> FindOwnershipAsync(Guid entitlementId, CancellationToken cancellationToken) => Task.FromResult<EntitlementOwnership?>(null);

        public Task<Guid?> FindRoleTypeIdAsync(string code, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) => Task.FromResult(key == "iam_ops");

        public Task<WorkgroupMembership?> FindActiveAsync(string key, CancellationToken cancellationToken) => Task.FromResult<WorkgroupMembership?>(null);
    }

    private sealed class FakePermissions(params (string Person, string Action)[] grants) : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) =>
            Task.FromResult(grants.Contains((subject, action)));
    }

    private sealed class Scope<TService>(PolicyDbContext context, TService service) : IAsyncDisposable
    {
        public TService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }
}
