using System.Globalization;
using IAM.BuildingBlocks.Messaging;
using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Domain.HrEvents;
using IAM.Modules.Lifecycle.Domain.Plans;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Infrastructure.Plans;
using IAM.Modules.Organization.Contracts;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Infrastructure.Birthright;
using IAM.Modules.Policy.Infrastructure.Persistence;
using IAM.Modules.Policy.Infrastructure.Sod;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 10 slice 3 (DL-114) behaviour that must be identical on SQL Server and PostgreSQL: a recorded joiner's grants are classified
/// from the published birthright policies (eligible, not eligible, missing data, entitlement changed, SoD conflict, held policy), the plan
/// is saved once with the inbox row and its audit record, never with a value, the draft preview counts the same classifications, and
/// the database refuses changing plans. Each test uses its own attribute ids, so other tests' policies never match its people.
/// </summary>
[Collection(ParityDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class JoinerPlanParityTests(ParityDatabase db)
{
    private const string Author = "plan-author";
    private const string Checker = "plan-checker";
    private const string Source = "mock_hr";
    private static readonly DateOnly Start = new(2026, 12, 14);

    private static readonly FakePermissions Permissions = new(
        (Author, AccessActions.BirthrightManage), (Author, AccessActions.BirthrightRead), (Author, AccessActions.SodManage), (Author, AccessActions.SodRead),
        (Checker, AccessActions.BirthrightApprove), (Checker, AccessActions.BirthrightRead), (Checker, AccessActions.SodApprove), (Checker, AccessActions.SodRead));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => db.Provider == DatabaseProvider.SqlServer;

    [Fact]
    public async Task EachGrantIsClassifiedAndThePlanIsSavedOnceWithoutAValue()
    {
        var world = new World();
        var (email, vpn, crm, finance, payments, tablet) = (world.Entitlement(), world.Entitlement(), world.Entitlement(), world.Entitlement(), world.Entitlement(), world.Entitlement());
        var standard = await PublishAsync(world, world.Company, "0100", email, vpn);
        var other = await PublishAsync(world, world.Company, "0200", crm);
        var finance1 = await PublishAsync(world, world.Department, "FIN", finance);
        var pay = await PublishAsync(world, world.Company, "0100", payments);
        var device = await PublishAsync(world, world.Company, "0100", tablet);
        await ApproveSodAsync(world, email, payments);
        world.MakePrivileged(vpn);
        world.Retire(tablet);

        var person = world.Person(("0100", true), department: null);
        var (hrEventId, envelope) = await JoinerAsync(person);
        await using (var scope = Planner(world))
        {
            (await scope.Planner.HandleAsync(envelope, Ct)).ShouldBe(MessageOutcome.Processed);
            (await scope.Planner.HandleAsync(envelope, Ct)).ShouldBe(MessageOutcome.Duplicate, "a message is planned once");
        }

        var plan = await PlanAsync(hrEventId);
        plan.ShouldSatisfyAllConditions(p => p.Outcome.ShouldBe(JoinerPlanRules.Planned), p => p.LeadTimeDays.ShouldBe(3), p => p.CorrelationId.ShouldBe(envelope.CorrelationId));
        var mine = plan.Items.Where(i => new[] { standard, other, finance1, pay, device }.Contains(i.PolicyId)).ToList();
        Item(mine, email).ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.ExceptionApproval), i => i.Reason.ShouldBe(JoinerPlanRules.SodConflict), i => i.SodRuleId.ShouldNotBeNull());
        Item(mine, payments).Classification.ShouldBe(JoinerPlanRules.ExceptionApproval, "both sides of the conflict");
        Item(mine, vpn).ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.Blocked), i => i.Reason.ShouldBe("EntitlementPrivileged"));
        Item(mine, crm).ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.NotEligible), i => i.Reason.ShouldBe("ConditionNotMet"));
        Item(mine, finance).ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.Blocked), i => i.Reason.ShouldBe("MissingOrStaleData"));
        Item(mine, tablet).ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.Blocked), i => i.Reason.ShouldBe("EntitlementUnavailable"));
        mine.ShouldAllBe(i => i.ProvisionFrom == null, "nothing here is automatic");
        // Parsed, not searched: the evidence holds random ids and hashes that may contain "0100" by chance.
        mine.ShouldAllBe(i => !CarriesValue(i.Evidence, "0100", "FIN"), "evidence never carries a value");
        (await AuditCountAsync(JoinerPlanAuditActions.Created, plan.Id)).ShouldBe(1);
        (await CountAsync($"SELECT COUNT(*) FROM {Lifecycle("InboxMessage")} WHERE {Col("MessageId")} = '{envelope.MessageId}'")).ShouldBe(1);

        // Retiring the conflicting rule's other side's policy isn't needed: without the SoD rule's partner, email is automatic from the start date less 3 days.
        world.MakePrivileged(vpn, false);
        var alone = world.Person(("0100", true), department: ("FIN", true));
        var (secondEvent, second) = await JoinerAsync(alone);
        await using (var scope = Planner(world, excluded: [pay]))
        {
            await scope.Planner.HandleAsync(second, Ct);
        }

        var secondPlan = (await PlanAsync(secondEvent)).Items.Where(i => i.PolicyId == standard || i.PolicyId == finance1).ToList();
        Item(secondPlan, vpn).ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.BirthrightAuto), i => i.Reason.ShouldBeNull(), i => i.ProvisionFrom.ShouldBe(Start.AddDays(-3)));
        Item(secondPlan, finance).Classification.ShouldBe(JoinerPlanRules.BirthrightAuto);

        // DL-128: the real reader provisioning uses (read-only login), not a test double: the due grants and one by id.
        await using var reader = TestSupport.CreateLifecycle(db.Provider, db.LifecycleReaderConnectionString);
        var plans = new JoinerPlanItems(reader);
        var auto = Item(secondPlan, vpn);
        var due = await plans.ListDueAsync(Start.AddDays(-3), Start.AddDays(-3), 0, IJoinerPlanItems.MaxPage, Ct);
        due.Select(g => g.PlanItemId).ShouldContain(auto.Id);
        due.ShouldAllBe(g => g.Classification == JoinerPlanRules.BirthrightAuto && g.ProvisionFrom == Start.AddDays(-3));
        (await plans.ListDueAsync(Start.AddDays(-2), Start.AddDays(30), 0, IJoinerPlanItems.MaxPage, Ct)).Select(g => g.PlanItemId).ShouldNotContain(auto.Id);
        var found = (await plans.FindAsync(auto.Id, Ct)).ShouldNotBeNull();
        found.ShouldSatisfyAllConditions(g => g.PersonId.ShouldBe(alone.PersonId), g => g.EntitlementId.ShouldBe(vpn), g => g.HrEventId.ShouldBe(secondEvent));
        (await plans.FindAsync(Item(mine, email).Id, Ct)).ShouldBeNull("an exception approval is never a birthright grant");
        (await plans.ListForPersonAsync(alone.PersonId, Ct)).Select(g => g.PlanItemId).ShouldContain(auto.Id);
    }

    [Fact]
    public async Task StaleValuesHeldPoliciesAndAnonymisedPeopleAreNeverAutomatic()
    {
        var world = new World();
        var email = world.Entitlement();
        var standard = await PublishAsync(world, world.Company, "0100", email);

        // A value Identity marks stale counts as missing.
        var (staleEvent, stale) = await JoinerAsync(world.Person(("0100", false), department: null));
        await using (var scope = Planner(world))
        {
            await scope.Planner.HandleAsync(stale, Ct);
        }

        Item((await PlanAsync(staleEvent)).Items.Where(i => i.PolicyId == standard).ToList(), email).Reason.ShouldBe("MissingOrStaleData");

        // The attribute changed since the policy was approved: the policy is held as a whole.
        world.CompanyVersion = 2;
        var (heldEvent, held) = await JoinerAsync(world.Person(("0100", true), department: null));
        await using (var scope = Planner(world))
        {
            await scope.Planner.HandleAsync(held, Ct);
        }

        (await PlanAsync(heldEvent)).Items.Single(i => i.PolicyId == standard)
            .ShouldSatisfyAllConditions(i => i.Classification.ShouldBe(JoinerPlanRules.Blocked), i => i.Reason.ShouldBe(JoinerPlanRules.PolicyHeld), i => i.EntitlementId.ShouldBeNull());
        world.CompanyVersion = 1;

        // An anonymised person gets a plan with nothing in it.
        var gone = world.Person(("0100", true), department: null) with { Anonymised = true };
        world.People[^1] = gone;
        var (goneEvent, goneEnvelope) = await JoinerAsync(gone);
        await using (var scope = Planner(world))
        {
            await scope.Planner.HandleAsync(goneEnvelope, Ct);
        }

        (await PlanAsync(goneEvent)).ShouldSatisfyAllConditions(p => p.Outcome.ShouldBe(JoinerPlanRules.PersonAnonymised), p => p.Items.ShouldBeEmpty());

        // A person who doesn't exist, or another source's, is a message that can never be processed.
        await using (var scope = Planner(world))
        {
            var (_, unknown) = await JoinerAsync(world.Person(("0100", true), department: null), register: false);
            await Should.ThrowAsync<InvalidMessageException>(() => scope.Planner.HandleAsync(unknown, Ct));
        }
    }

    [Fact]
    public async Task TheDraftPreviewCountsWhatAPlanWouldDoAndTheDatabaseKeepsPlans()
    {
        var world = new World();
        var email = world.Entitlement();
        var policy = await PublishAsync(world, world.Company, "0100", email);
        await using (var scope = Birthright(Author, world))
        {
            var view = (await scope.Service.FindAsync(policy, Ct))!;
            await scope.Service.SetDraftAsync(policy, view.ConcurrencyVersion, Document(world, world.Company, "0200", email), Ct);
        }

        world.People.Clear();
        world.Person(("0100", true), department: null);
        world.Person(("0200", true), department: null);
        world.Person(("0200", false), department: null);
        world.Person(("0200", true), department: null);
        await using (var context = PolicyContext(Author))
        {
            var preview = await new BirthrightPreviewService(context, new BirthrightCompiler(world), new BirthrightEvaluator(context, new BirthrightCompiler(world), world), world, Permissions,
                new FixedActor(Author), Writer(Author, db.Provider, BirthrightPreviewService.PreviewedAction), TimeProvider.System).PreviewAsync(policy, Ct);
            preview.People.ShouldBe(4);
            preview.Counts.Single(c => c.Classification == BirthrightClassifications.BirthrightAuto).Count.ShouldBe(2);
            preview.Counts.Single(c => c.Reason == BirthrightReasons.ConditionNotMet).Count.ShouldBe(1);
            preview.Counts.Single(c => c.Reason == BirthrightReasons.MissingOrStaleData).Count.ShouldBe(1);

            await Should.ThrowAsync<IAM.Modules.Policy.Domain.Changes.PolicyChangeRefusedException>(() => new BirthrightPreviewService(context, new BirthrightCompiler(world), new BirthrightEvaluator(context, new BirthrightCompiler(world), world), world,
                new FakePermissions(), new FixedActor(Author), Writer(Author, db.Provider, BirthrightPreviewService.PreviewedAction), TimeProvider.System).PreviewAsync(policy, Ct));
        }

        // Plans, items and the inbox never change.
        var (hrEventId, envelope) = await JoinerAsync(world.Person(("0100", true), department: null));
        await using (var scope = Planner(world))
        {
            await scope.Planner.HandleAsync(envelope, Ct);
        }

        var plan = await PlanAsync(hrEventId);
        foreach (var login in new[] { db.LifecycleAppConnectionString, db.MigratorConnectionString })
        {
            foreach (var sql in new[]
            {
                $"UPDATE {Lifecycle("JoinerPlan")} SET {Col("LeadTimeDays")} = 30 WHERE {Col("Id")} = '{plan.Id}'",
                $"DELETE FROM {Lifecycle("JoinerPlanItem")} WHERE {Col("PlanId")} = '{plan.Id}'",
                $"UPDATE {Lifecycle("JoinerPlanItem")} SET {Col("PolicyKey")} = 'changed' WHERE {Col("PlanId")} = '{plan.Id}'",
                $"DELETE FROM {Lifecycle("InboxMessage")} WHERE {Col("MessageId")} = '{envelope.MessageId}'",
            })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldMatch("(?i)(DL-114|REFERENCE constraint|foreign key)", sql);
            }
        }

        // An automatic item without its provision date, or with a reason, is refused by the shape check.
        var item = plan.Items[0];
        var insert = $"INSERT INTO {Lifecycle("JoinerPlanItem")} ({Cols("Id", "PlanId", "PolicyId", "PolicyKey", "PolicyVersionId", "PolicyVersionNumber", "PolicyContentHash", "PolicyCompiledHash", "EntitlementId", "EntitlementVersion", "EntitlementContentHash", "Classification", "Reason", "Evidence")}) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{plan.Id}', '{item.PolicyId}', 'k', '{item.PolicyVersionId}', 1, '{item.PolicyContentHash}', '{item.PolicyCompiledHash}', '{Guid.CreateVersion7()}', 1, '{new string('a', 64)}', 'BIRTHRIGHT_AUTO', 'MissingOrStaleData', '{{}}')";
        var refused = await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleAppConnectionString, insert, Ct));
        refused.Message.ShouldMatch("(CK_JoinerPlanItem_Shape|ck_joiner_plan_item_shape)", refused.Message);
    }

    private static JoinerPlanItem Item(IEnumerable<JoinerPlanItem> items, Guid entitlement) => items.Single(i => i.EntitlementId == entitlement);

    /// <summary>Whether evidence JSON has a <c>value</c> property, or any string that is exactly one of the given values.</summary>
    private static bool CarriesValue(string evidence, params string[] values)
    {
        using var document = System.Text.Json.JsonDocument.Parse(evidence);
        return Walk(document.RootElement);

        bool Walk(System.Text.Json.JsonElement element) => element.ValueKind switch
        {
            System.Text.Json.JsonValueKind.Object => element.EnumerateObject().Any(p => p.NameEquals("value") || Walk(p.Value)),
            System.Text.Json.JsonValueKind.Array => element.EnumerateArray().Any(Walk),
            System.Text.Json.JsonValueKind.String => values.Contains(element.GetString(), StringComparer.Ordinal),
            _ => false,
        };
    }

    private static string Document(World world, Guid attribute, string value, params Guid[] grants) =>
        $$$"""{"name":"Joiner access","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"effectiveToUtc":null,"condition":{"schemaVersion":1,"root":{"type":"condition","subject":"Beneficiary","attributeId":"{{{attribute:D}}}","operator":"Equals","values":["{{{value}}}"]}},"grants":[{{{string.Join(',', grants.Select(g => $$"""{"entitlementId":"{{g:D}}","entitlementVersion":1,"entitlementContentHash":"{{world.Hash}}"}"""))}}}]}""";

    private async Task<Guid> PublishAsync(World world, Guid attribute, string value, params Guid[] grants)
    {
        Guid id;
        BirthrightChangeRequestViewRef request;
        await using (var scope = Birthright(Author, world))
        {
            id = (await scope.Service.CreateAsync($"plan_{Guid.NewGuid():N}", Document(world, attribute, value, grants), Ct)).Id;
            var proposed = await scope.Service.ProposeAsync(id, "Joiner access", Ct);
            request = new(proposed.Id, proposed.ContentHash);
        }

        await using (var scope = Birthright(Checker, world))
        {
            await scope.Service.ApproveAsync(request.Id, request.Hash, null, Ct);
        }

        return id;
    }

    private async Task ApproveSodAsync(World world, Guid first, Guid second)
    {
        IAM.Modules.Policy.Application.Changes.SodChangeRequestView proposed;
        await using (var context = PolicyContext(Author))
        {
            proposed = await Sod(context, Author, world).ProposeCreateAsync($"sod_{Guid.NewGuid():N}", "Pair", first, second, "Control", Ct);
        }

        await using (var context = PolicyContext(Checker))
        {
            await Sod(context, Checker, world).ApproveAsync(proposed.Id, proposed.ContentHash, null, Ct);
        }
    }

    /// <summary>A Recorded HR event for the person (the plan's foreign key) and its <c>joiner.recorded</c> envelope.</summary>
    private async Task<(Guid HrEventId, MessageEnvelope Envelope)> JoinerAsync(PersonRecord person, bool register = true)
    {
        var now = UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow);
        var correlation = Guid.NewGuid().ToString("N");
        var hrEvent = HrEvent.Receive(Guid.CreateVersion7(), Source, $"p-{Guid.NewGuid():N}", "Joiner", "00123", now, new string('a', 64), "k1", correlation, now);
        await using (var context = TestSupport.CreateLifecycle(db.Provider, db.LifecycleAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:hr-sync"))))
        {
            // Received first, then decided: the database refuses an event inserted already decided.
            context.HrEvents.Add(hrEvent);
            await context.SaveChangesAsync(Ct);
            hrEvent.Decide(HrEventState.Recorded, person.PersonId, null, now);
            await context.SaveChangesAsync(Ct);
        }

        var personId = register ? person.PersonId : Guid.CreateVersion7();
        var envelope = MessageEnvelopes.Create(new JoinerRecorded(hrEvent.Id, personId, Source, hrEvent.SourceEventId), LifecycleEvents.Source, correlation, null, $"lifecycle.joiner.recorded:{hrEvent.Id:D}", now);
        return (hrEvent.Id, envelope);
    }

    private async Task<JoinerPlan> PlanAsync(Guid hrEventId)
    {
        await using var context = TestSupport.CreateLifecycle(db.Provider, db.LifecycleAppConnectionString);
        return await context.JoinerPlans.AsNoTracking().Include(p => p.Items).SingleAsync(p => p.HrEventId == hrEventId, Ct);
    }

    private PlannerScope Planner(World world, Guid[]? excluded = null)
    {
        var lifecycle = TestSupport.CreateLifecycle(db.Provider, db.LifecycleAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:hr-sync")));
        var policy = PolicyContext("system:hr-sync");
        IBirthrightEvaluator evaluator = new BirthrightEvaluator(policy, new BirthrightCompiler(world), world);
        if (excluded is { Length: > 0 })
        {
            evaluator = new Excluding(evaluator, excluded);
        }

        var planner = new JoinerPlanner(lifecycle, world, evaluator, Writer("system:hr-sync", db.Provider, [.. JoinerPlanAuditActions.All]), TestSupport.ProviderFor(db.Provider), TimeProvider.System, JoinerPlanSettings.Create(3));
        return new PlannerScope(lifecycle, policy, planner);
    }

    private BirthrightScope Birthright(string actor, World world)
    {
        var context = PolicyContext(actor);
        return new BirthrightScope(context, new BirthrightPolicyService(
            context, Writer(actor, db.Provider, [.. PolicyChangeAuditActions.All]), TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), Permissions,
            new BirthrightCompiler(world), new BirthrightChecks(world, world, context)));
    }

    private SodRuleService Sod(PolicyDbContext context, string actor, World world) =>
        new(context, Writer(actor, db.Provider, [.. PolicyChangeAuditActions.All]), TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), Permissions, world);

    private PolicyDbContext PolicyContext(string actor) =>
        TestSupport.CreatePolicy(db.Provider, db.PolicyAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));

    private static AuditWriter Writer(string actor, DatabaseProvider provider, params string[] actions) =>
        new(TestAudit.Keyring, TestSupport.ProviderFor(provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(actions.Select(a => new AuditActionRegistration(a))));

    private string Lifecycle(string table) => IsSqlServer ? $"[lifecycle].[{table}]" : $"lifecycle.{IamModelConventions.ToSnakeCase(table)}";

    private string Col(string name) => IsSqlServer ? $"[{name}]" : IamModelConventions.ToSnakeCase(name);

    private string Cols(params string[] names) => string.Join(", ", names.Select(Col));

    private async Task<long> CountAsync(string sql) => Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, sql, Ct), CultureInfo.InvariantCulture);

    private async Task<long> AuditCountAsync(string action, Guid target)
    {
        var sql = IsSqlServer
            ? $"SELECT COUNT(*) FROM [audit].[AuditEvent] WHERE [Action] = '{action}' AND [TargetId] = '{target}'"
            : $"SELECT COUNT(*) FROM audit.audit_event WHERE action = '{action}' AND target_id = '{target}'";
        return Convert.ToInt64(await db.ScalarAsync(db.AuditAppConnectionString, sql, Ct), CultureInfo.InvariantCulture);
    }

    private sealed record BirthrightChangeRequestViewRef(Guid Id, string Hash);

    /// <summary>
    /// The catalog, entitlements, workgroups and people the plan reads: two published person attributes (company, department) with ids of
    /// this test's own, the workgroup <c>iam_ops</c>, and the people handed to the planner.
    /// </summary>
    private sealed class World : IAttributeCatalog, IEntitlementDirectory, IWorkgroupDirectory, IPersonDirectory
    {
        private readonly Dictionary<Guid, RequestableEntitlement> _entitlements = [];

        public Guid Company { get; } = Guid.CreateVersion7();

        public Guid Department { get; } = Guid.CreateVersion7();

        public int CompanyVersion { get; set; } = 1;

        public string Hash { get; } = new('e', 64);

        public List<PersonRecord> People { get; } = [];

        public Guid Entitlement()
        {
            var id = Guid.CreateVersion7();
            _entitlements[id] = new RequestableEntitlement(id, "e" + id.ToString("N")[..8], Guid.CreateVersion7(), "app", Guid.CreateVersion7(), 1, Hash, "Group", "cn", false, "Low", ["Primary"], "Permanent", null, null, null);
            return id;
        }

        public void MakePrivileged(Guid id, bool privileged = true) => _entitlements[id] = _entitlements[id] with { Privileged = privileged };

        public void Retire(Guid id) => _entitlements.Remove(id);

        public PersonRecord Person((string Value, bool Current) company, (string Value, bool Current)? department)
        {
            var now = DateTimeOffset.UtcNow;
            List<IAM.Modules.Identity.Contracts.PersonAttributeValue> values = [new(Company, "company", company.Value, now) { Current = company.Current }];
            if (department is { } d)
            {
                values.Add(new(Department, "department", d.Value, now) { Current = d.Current });
            }

            var person = new PersonRecord(Guid.CreateVersion7(), Source, "00123", Start, "e-1", values);
            People.Add(person);
            return person;
        }

        public Task<PublishedAttributeDefinition?> FindPublishedByKeyAsync(string key, CancellationToken cancellationToken) => Task.FromResult<PublishedAttributeDefinition?>(null);

        public Task<PublishedAttributeDefinition?> FindPublishedByIdAsync(Guid attributeDefinitionId, CancellationToken cancellationToken)
        {
            var version = attributeDefinitionId == Company ? CompanyVersion : 1;
            return Task.FromResult(attributeDefinitionId == Company || attributeDefinitionId == Department
                ? new PublishedAttributeDefinition(attributeDefinitionId, new Guid(attributeDefinitionId.ToByteArray().Take(15).Append((byte)version).ToArray()), version, "attr", "Attr", "Code", "Beneficiary", Source, "Internal", "None", 1440, 8, ["Equals", "In"], new string((char)('a' + version), 64))
                : null);
        }

        public Task<RequestableEntitlement?> FindRequestableAsync(Guid entitlementId, CancellationToken cancellationToken) => Task.FromResult(_entitlements.GetValueOrDefault(entitlementId));

        public Task<EntitlementOwnership?> FindOwnershipAsync(Guid entitlementId, CancellationToken cancellationToken) => Task.FromResult<EntitlementOwnership?>(null);

        public Task<Guid?> FindRoleTypeIdAsync(string code, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) => Task.FromResult(key == "iam_ops");

        public Task<WorkgroupMembership?> FindActiveAsync(string key, CancellationToken cancellationToken) => Task.FromResult<WorkgroupMembership?>(null);

        public Task<PersonRecord?> FindAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult(People.SingleOrDefault(p => p.PersonId == personId));

        public Task<IReadOnlyList<Guid>> ListAnonymisedAsync(string source, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<PersonRecord>> ListAsync(int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonRecord>>([.. People.Where(p => !p.Anonymised).Take(limit)]);
    }

    /// <summary>Leaves out the named policies' decisions, as if they weren't published: one test's second joiner without the SoD partner.</summary>
    private sealed class Excluding(IBirthrightEvaluator inner, Guid[] policies) : IBirthrightEvaluator
    {
        public async Task<IReadOnlyList<BirthrightGrantDecision>> EvaluateJoinerAsync(IReadOnlyList<JoinerFact> facts, DateTimeOffset asOfUtc, CancellationToken cancellationToken) =>
            [.. (await inner.EvaluateJoinerAsync(facts, asOfUtc, cancellationToken)).Where(d => !policies.Contains(d.PolicyId))];
    }

    private sealed class FakePermissions(params (string Person, string Action)[] grants) : IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) => Task.FromResult(grants.Contains((subject, action)));
    }

    private sealed class PlannerScope(LifecycleDbContext lifecycle, PolicyDbContext policy, JoinerPlanner planner) : IAsyncDisposable
    {
        public JoinerPlanner Planner { get; } = planner;

        public async ValueTask DisposeAsync()
        {
            await lifecycle.DisposeAsync();
            await policy.DisposeAsync();
        }
    }

    private sealed class BirthrightScope(PolicyDbContext context, BirthrightPolicyService service) : IAsyncDisposable
    {
        public BirthrightPolicyService Service { get; } = service;

        public ValueTask DisposeAsync() => context.DisposeAsync();
    }
}
