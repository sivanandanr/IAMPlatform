using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Modules.Account.Contracts;
using IAM.Modules.Account.Infrastructure.Accounts;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Contracts;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Contracts;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using IAM.Modules.Request.Contracts;
using IAM.Modules.Workflow.Contracts;
using IAM.Workers.Provisioning;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 10 slice 4 (DL-115) behaviour that must be identical on SQL Server and PostgreSQL: a due BIRTHRIGHT_AUTO joiner plan item is
/// taken once as a birthright provisioning item, checked again against the plan, the person and the policy, provisioned through the
/// mock AD connector into a new Primary account owned by the HR person, and blocked or stopped when anything changed; the database
/// keeps the basis and its evidence. The plan, person, evaluator, entitlement and naming are fakes; provisioning and accounts are real.
/// </summary>
[Collection(ParityDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class BirthrightProvisioningParityTests(ParityDatabase db)
{
    private const string Actor = "system:provisioning";
    private const string AccountContainer = "OU=Users,DC=corp,DC=test";
    private const string GroupContainer = "OU=Groups,DC=corp,DC=test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => db.Provider == DatabaseProvider.SqlServer;

    [Fact]
    public async Task ADueGrantIsTakenOnceAndProvisionedIntoTheHrPersonsNewPrimaryAccount()
    {
        var world = new World();
        var grant = world.Grant();
        (await IntakeAsync(world)).ShouldBe(1);
        (await IntakeAsync(world)).ShouldBe(0, "a plan item is taken once");

        var (item, operations) = await ItemAsync(grant.PlanItemId);
        item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Planned),
            i => i.Basis.ShouldBe(ProvisioningBasis.Birthright),
            i => i.ApprovalActions.ShouldBeNull(),
            i => i.Beneficiary.ShouldBe("person:" + grant.PersonId.ToString("D")),
            i => i.NewAccountType.ShouldBe("Primary"),
            i => i.AccountName.ShouldBe(world.AccountName),
            i => i.CorrelationId.ShouldBe(grant.CorrelationId));
        operations.Select(o => o.Action).ShouldBe([ProvisioningPlanner.AccountCreate, ProvisioningPlanner.EntitlementAdd, ProvisioningPlanner.AccountEnable]);
        var basis = await BasisAsync(grant.PlanItemId);
        basis.ShouldSatisfyAllConditions(b => b.PolicyVersionId.ShouldBe(grant.PolicyVersionId), b => b.PolicyContentHash.ShouldBe(grant.PolicyContentHash), b => b.HrEventId.ShouldBe(grant.HrEventId));

        (await RunAsync(world, grant.PlanItemId)).ShouldBeTrue();
        (await ItemAsync(grant.PlanItemId)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Succeeded), i => i.RecordedAccountId.ShouldNotBeNull());
        await using (var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString))
        {
            var recorded = await new AccountDirectory(accounts).ForOwnerAsync(world.Application, BirthrightDecider.Owner(grant.PersonId), Ct);
            recorded.ShouldHaveSingleItem().ShouldSatisfyAllConditions(a => a.Name.ShouldBe(world.AccountName), a => a.Type.ShouldBe("Primary"), a => a.Verified.ShouldBeTrue());
        }

        (await new ConnectorTarget(world.Mock).ExistsAsync(ProvisioningPlanner.AccountObject, ProvisioningPlanner.NewAccountTarget(world.AccountName, world.Binding), Ct))
            .ShouldBe(true, "the account is in the target; the runner verified the group membership before it succeeded");

        // The person's second birthright grant in the application goes to the account the first created.
        var second = world.Grant(person: grant.PersonId, entitlement: world.SecondEntitlement());
        (await IntakeAsync(world)).ShouldBe(1);
        var (secondItem, secondOperations) = await ItemAsync(second.PlanItemId);
        secondItem.ShouldSatisfyAllConditions(i => i.AccountId.ShouldNotBeNull(), i => i.NewAccountType.ShouldBeNull());
        secondOperations.ShouldHaveSingleItem().Action.ShouldBe(ProvisioningPlanner.EntitlementAdd);
        (await AuditCountAsync(grant.PlanItemId, ProvisioningAuditActions.Planned)).ShouldBe(1);
    }

    [Fact]
    public async Task AGrantIsBlockedWhenThePersonPolicyEntitlementOrNameNoLongerHolds()
    {
        var world = new World();
        var later = world.Grant(provisionFrom: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5));
        var anonymised = world.Grant();
        world.Anonymise(anonymised.PersonId);
        var stale = world.Grant();
        world.Classify(stale, BirthrightClassifications.Blocked, BirthrightReasons.MissingOrStaleData);
        var republished = world.Grant();
        world.Classify(republished, BirthrightClassifications.BirthrightAuto, null, otherVersion: true);
        var changed = world.Grant(entitlement: world.SecondEntitlement());
        world.ChangeEntitlement(changed.EntitlementId);
        var unnamed = world.Grant();
        world.Unnamed(unnamed.PersonId);
        var manual = world.Grant(entitlement: world.Entitlement(world.Unbound));
        var conflicting = world.Grant(entitlement: world.SecondEntitlement());
        world.Conflict(conflicting.EntitlementId);
        var mismatched = world.Grant(entitlement: world.SecondEntitlement());
        world.GrantsOnlyAnother(mismatched, world.First);
        var forged = world.Grant();
        world.Link(forged.PersonId, "forged-" + Guid.NewGuid().ToString("N")[..8]);
        world.Distrust(forged.PersonId);
        var unreadable = world.Grant();
        world.Link(unreadable.PersonId, "unread-" + Guid.NewGuid().ToString("N")[..8]);
        world.Unreadable(unreadable.PersonId);

        (await IntakeAsync(world)).ShouldBe(10, "everything but the grant not yet due");
        (await CountAsync($"SELECT COUNT(*) FROM {P("ProvisioningItem")} WHERE {Col("Id")} = '{later.PlanItemId}'")).ShouldBe(0);
        (await TakeAsync(world, later.PlanItemId)).ShouldBeFalse("taken directly, a grant not yet due is still left alone");
        (await CountAsync($"SELECT COUNT(*) FROM {P("ProvisioningItem")} WHERE {Col("Id")} = '{later.PlanItemId}'")).ShouldBe(0);
        foreach (var (grant, reason) in new[]
        {
            (anonymised, BlockReason.PersonAnonymised), (stale, BlockReason.NoLongerAutomatic), (republished, BlockReason.PolicyChanged),
            (changed, BlockReason.EntitlementChanged), (unnamed, BlockReason.AccountNameUnavailable), (manual, BlockReason.ManualWork),
            (conflicting, BlockReason.SodConflict), (mismatched, BlockReason.PolicyChanged), (forged, BlockReason.LinkUnverified), (unreadable, BlockReason.LinkUnverified),
        })
        {
            var blocked = (await ItemAsync(grant.PlanItemId)).Item;
            $"{blocked.State}/{blocked.Problem}/{blocked.Basis}".ShouldBe($"{ProvisioningState.Blocked}/{reason}/{ProvisioningBasis.Birthright}");
            (await BasisAsync(grant.PlanItemId)).ShouldNotBeNull("a blocked item keeps its evidence too");
        }

        // DL-120 h: why the link was not trusted is kept; an approved link whose sign-in id can't be read is never taken for no link.
        (await ItemAsync(forged.PlanItemId)).Item.IntegrityProblem.ShouldBe("AuditMissing");
        (await ItemAsync(unreadable.PlanItemId)).Item.IntegrityProblem.ShouldBe("SignInUnreadable");
    }

    [Fact]
    public async Task ABirthrightItemTakenForASignInIdWhoseLinkWasEndedIsStoppedBeforeTheRun()
    {
        var world = new World();
        var grant = world.Grant();
        world.Link(grant.PersonId, "linked-" + Guid.NewGuid().ToString("N")[..8]);
        (await IntakeAsync(world)).ShouldBe(1);
        (await ItemAsync(grant.PlanItemId)).Item.Beneficiary.ShouldStartWith("linked-");

        // The link is ended before the run (DL-118): the item is stopped for a person, never moved to the HR person's own owner.
        world.EndLink(grant.PersonId);
        (await RunAsync(world, grant.PlanItemId)).ShouldBeTrue();
        (await ItemAsync(grant.PlanItemId)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(nameof(BlockReason.LinkEnded)));
        (await new ConnectorTarget(world.Mock).ExistsAsync(ProvisioningPlanner.AccountObject, ProvisioningPlanner.NewAccountTarget(world.AccountName, world.Binding), Ct))
            .ShouldBe(false, "nothing reached the target");
    }

    [Fact]
    public async Task AfterALinkEndsThePersonGetsNoSecondPrimaryUntilTwoPeopleClearTheOldOneThenAnAccountOfTheirOwn()
    {
        var world = new World();
        var grant = world.Grant();
        var signIn = "linked-" + Guid.NewGuid().ToString("N")[..8];
        world.Link(grant.PersonId, signIn);
        (await IntakeAsync(world)).ShouldBe(1);
        (await RunAsync(world, grant.PlanItemId)).ShouldBeTrue();
        Guid made;
        await using (var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString))
        {
            made = (await new AccountDirectory(accounts).ForOwnerAsync(world.Application, signIn, Ct)).ShouldHaveSingleItem().Id;
        }

        // The link is ended (DL-118). The account the sign-in id got while it was in force waits for a review (DL-119), so the HR
        // person's next grant makes no second Primary account beside it.
        world.EndLink(grant.PersonId);
        var next = world.Grant(person: grant.PersonId, entitlement: world.SecondEntitlement());
        (await IntakeAsync(world)).ShouldBe(1);
        (await ItemAsync(next.PlanItemId)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.AccountNeedsReview)), i => i.Basis.ShouldBe(ProvisioningBasis.Birthright));

        // One account admin proposes and another approves: the account is cleared for the sign-in id's real owner.
        var linkId = (await world.EndedLinksAsync(signIn, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, Ct)).ShouldHaveSingleItem().LinkId;
        Guid reviewId;
        await using (var accounts = ReviewContext("acct-admin"))
        {
            reviewId = (await Reviews(accounts, world, "acct-admin").ProposeAsync(made, linkId, "The sign-in id is not this person's", Ct)).Id;
        }

        await using (var accounts = ReviewContext("acct-checker"))
        {
            (await Reviews(accounts, world, "acct-checker").ApproveAsync(reviewId, null, Ct)).State.ShouldBe("Approved");
        }

        // The person's next grant gets an account of their own, owned by the HR person.
        world.NextName = world.AccountName + "b";
        var own = world.Grant(person: grant.PersonId, entitlement: world.SecondEntitlement());
        (await IntakeAsync(world)).ShouldBe(1);
        (await ItemAsync(own.PlanItemId)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Planned), i => i.Beneficiary.ShouldBe(BirthrightDecider.Owner(grant.PersonId)), i => i.NewAccountType.ShouldBe("Primary"));
    }

    [Fact]
    public async Task TheRunnerStopsABirthrightItemThatNowBreaksAnSoDRuleBeforeTouchingTheTarget()
    {
        var world = new World();
        var grant = world.Grant();
        (await IntakeAsync(world)).ShouldBe(1);
        (await ItemAsync(grant.PlanItemId)).Item.State.ShouldBe(ProvisioningState.Planned);

        // Access held elsewhere and a rule published after intake: checked again before the run, the item stops (DL-116).
        world.Conflict(grant.EntitlementId);
        (await RunAsync(world, grant.PlanItemId)).ShouldBeTrue();
        (await ItemAsync(grant.PlanItemId)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(nameof(BlockReason.SodConflict)));
        (await new ConnectorTarget(world.Mock).ExistsAsync(ProvisioningPlanner.AccountObject, ProvisioningPlanner.NewAccountTarget(world.AccountName, world.Binding), Ct))
            .ShouldBe(false, "nothing reached the target");
    }

    [Fact]
    public async Task TheRunnerStopsABirthrightItemThatIsNoLongerAutomaticBeforeTouchingTheTarget()
    {
        var world = new World();
        var grant = world.Grant();
        (await IntakeAsync(world)).ShouldBe(1);

        // An SoD rule approved after the plan: classified again before the run, it needs an exception now.
        world.Classify(grant, BirthrightClassifications.ExceptionApproval, BirthrightReasons.SodConflict);
        (await RunAsync(world, grant.PlanItemId)).ShouldBeTrue();
        (await ItemAsync(grant.PlanItemId)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(nameof(BlockReason.NoLongerAutomatic)));
        (await new ConnectorTarget(world.Mock).ExistsAsync(ProvisioningPlanner.AccountObject, ProvisioningPlanner.NewAccountTarget(world.AccountName, world.Binding), Ct))
            .ShouldBe(false, "nothing reached the target");
    }

    [Fact]
    public async Task TheDatabaseKeepsABirthrightItemsBasisAndEvidence()
    {
        var world = new World();
        var grant = world.Grant();
        (await IntakeAsync(world)).ShouldBe(1);
        foreach (var login in new[] { db.ProvisioningAppConnectionString, db.MigratorConnectionString })
        {
            foreach (var sql in new[]
            {
                $"UPDATE {P("ProvisioningItem")} SET {Col("Basis")} = 'Approval', {Col("ApprovalActions")} = 1 WHERE {Col("Id")} = '{grant.PlanItemId}'",
                $"UPDATE {P("BirthrightBasis")} SET {Col("PolicyVersionNumber")} = 9 WHERE {Col("ItemId")} = '{grant.PlanItemId}'",
                $"DELETE FROM {P("BirthrightBasis")} WHERE {Col("ItemId")} = '{grant.PlanItemId}'",
            })
            {
                // Switching the basis also changes the approval count, which the item's facts trigger (DL-093) may refuse first.
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(login, sql, Ct), sql)).Message.ShouldMatch("(DL-115|DL-093)", sql);
            }
        }

        // A birthright item with an approval count, or an approval item without one, is refused by the shape check.
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        foreach (var (basis, actions) in new[] { ("Birthright", "1"), ("Approval", "NULL") })
        {
            var sql = $"INSERT INTO {P("ProvisioningItem")} ({Cols("Id", "Basis", "ApprovalActions", "State", "Problem", "ReceivedAtUtc", "Attempts", "UndoAttempts", "Postponements", "CreatedAtUtc", "CreatedBy", "ModifiedAtUtc", "ModifiedBy", "Version")}) "
                + $"VALUES ('{Guid.CreateVersion7()}', '{basis}', {actions}, 'Blocked', 'PlanChanged', {now}, 0, 0, 0, {now}, 't', {now}, 't', 1)";
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.ProvisioningAppConnectionString, sql, Ct), sql)).Message.ShouldMatch("(CK_ProvisioningItem_Shape|ck_provisioning_item_shape)", sql);
        }
    }

    private Modules.Account.Infrastructure.Persistence.AccountDbContext ReviewContext(string actor) =>
        TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));

    /// <summary>Account reviews (DL-119): <c>acct-admin</c> proposes, <c>acct-checker</c> approves.</summary>
    private AccountReviewService Reviews(Modules.Account.Infrastructure.Persistence.AccountDbContext accounts, World world, string actor) =>
        new(accounts, new AccountReviewGate(accounts, world, ProvisioningTimes.AsRecorded, TestAudit.Trail(db)),
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(AccountReviewAuditActions.All.Select(a => new AuditActionRegistration(a)))),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), new AccountAdmins(), world);

    private sealed class AccountAdmins : IAM.BuildingBlocks.Security.IPermissionEvaluator
    {
        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) =>
            Task.FromResult((subject, action) is ("acct-admin", "account.accounts.manage") or ("acct-checker", "account.accounts.approve"));
    }

    private async Task<int> IntakeAsync(World world)
    {
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(Actor)));
        await using var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString);
        var intake = new BirthrightIntake(context, world, Decider(world, accounts), Writer(), TimeProvider.System, BirthrightIntakeSettings.Create(null, null, null), TestSupport.ProviderFor(db.Provider));
        return await intake.RunOnceAsync(Ct);
    }

    private async Task<bool> TakeAsync(World world, Guid planItemId)
    {
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(Actor)));
        await using var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString);
        var intake = new BirthrightIntake(context, world, Decider(world, accounts), Writer(), TimeProvider.System, BirthrightIntakeSettings.Create(null, null, null), TestSupport.ProviderFor(db.Provider));
        return await intake.TakeAsync(planItemId, DateTimeOffset.UtcNow, Ct);
    }

    private async Task<bool> RunAsync(World world, Guid itemId)
    {
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(Actor)));
        await using var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(Actor)));
        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        var runner = new ProvisioningRunner(
            context, Writer(), TestAudit.Trail(audit), TimeProvider.System, new Targets(new ConnectorTarget(world.Mock)), Recorder(world, accounts), new AccountDirectory(accounts),
            new ConnectorBindings([world.Binding]), new ProvisioningDecider(new NoApprovals(), new NoRequests(), world, new AccountDirectory(accounts), Recorder(world, accounts), new ConnectorBindings([world.Binding]), new NoConflicts(), world, new AccountReviewGate(accounts, world, ProvisioningTimes.AsRecorded, TestAudit.Trail(db)), world, Birthright(world, accounts)),
            new ProvisioningRunnerSettings(batchSize: 10, leaseSeconds: 60, maxAttempts: 3, retryDelaySeconds: 30),
            TestSupport.ProviderFor(db.Provider), Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisioningRunner>.Instance);
        return await runner.RunItemAsync(itemId, Ct);
    }

    private BirthrightDecider Decider(World world, Modules.Account.Infrastructure.Persistence.AccountDbContext accounts) => Birthright(world, accounts);

    private BirthrightDecider Birthright(World world, Modules.Account.Infrastructure.Persistence.AccountDbContext accounts) =>
        new(world, world, world, world, new AccountDirectory(accounts), Recorder(world, accounts), world, new ConnectorBindings([world.Binding]), world, world, new AccountReviewGate(accounts, world, ProvisioningTimes.AsRecorded, TestAudit.Trail(db)), world);

    private AccountProvisioningService Recorder(World world, Modules.Account.Infrastructure.Persistence.AccountDbContext accounts) =>
        new(accounts, new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(Actor), new AuditActionCatalog([new AuditActionRegistration(AccountProvisioningService.Created)])),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new AccountReviewGate(accounts, world, ProvisioningTimes.AsRecorded, TestAudit.Trail(db)));

    private AuditWriter Writer() =>
        new(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(Actor), new AuditActionCatalog(ProvisioningAuditActions.All.Select(a => new AuditActionRegistration(a))));

    private async Task<(ProvisioningItem Item, List<ProvisioningOperation> Operations)> ItemAsync(Guid itemId)
    {
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString);
        var item = (await context.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == itemId, Ct)).ShouldNotBeNull();
        return (item, await context.Operations.AsNoTracking().Where(o => o.ItemId == itemId).OrderBy(o => o.Step).ToListAsync(Ct));
    }

    private async Task<BirthrightBasisRow> BasisAsync(Guid itemId)
    {
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString);
        return (await context.BirthrightBases.AsNoTracking().SingleOrDefaultAsync(b => b.ItemId == itemId, Ct)).ShouldNotBeNull();
    }

    private string P(string table) => IsSqlServer ? $"[provisioning].[{table}]" : $"provisioning.{IamModelConventions.ToSnakeCase(table)}";

    private string Col(string name) => IsSqlServer ? $"[{name}]" : IamModelConventions.ToSnakeCase(name);

    private string Cols(params string[] names) => string.Join(", ", names.Select(Col));

    private async Task<long> CountAsync(string sql) => Convert.ToInt64(await db.ScalarAsync(db.MigratorConnectionString, sql, Ct), CultureInfo.InvariantCulture);

    private async Task<long> AuditCountAsync(Guid target, string action)
    {
        var sql = IsSqlServer
            ? $"SELECT COUNT(*) FROM [audit].[AuditEvent] WHERE [Action] = '{action}' AND [TargetId] = '{target}'"
            : $"SELECT COUNT(*) FROM audit.audit_event WHERE action = '{action}' AND target_id = '{target}'";
        return Convert.ToInt64(await db.ScalarAsync(db.AuditAppConnectionString, sql, Ct), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The plan, the people, the classification, the catalog and the naming a birthright item is checked against: one application bound
    /// to the mock AD connector (and one not bound), its entitlements, and a mock directory with the containers and groups.
    /// </summary>
    private sealed class World : IJoinerPlanItems, IPersonDirectory, IBirthrightEvaluator, IEntitlementDirectory, IAccountNaming, IPersonLinks, IAccessConflicts, IPersonLinkIntegrity
    {
        private readonly HashSet<Guid> _untrusted = [];
        private readonly HashSet<Guid> _unreadable = [];
        private readonly Dictionary<Guid, string> _links = [];
        private readonly Dictionary<string, DateTimeOffset> _ended = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Guid> _linkIds = new(StringComparer.Ordinal);
        private readonly List<(Guid Person, string SignIn, DateTimeOffset From)> _history = [];
        private readonly HashSet<Guid> _conflicting = [];
        private readonly Dictionary<Guid, JoinerPlanGrant> _grants = [];
        private readonly Dictionary<Guid, PersonRecord> _people = [];
        private readonly Dictionary<Guid, RequestableEntitlement> _entitlements = [];
        private readonly Dictionary<(Guid Policy, Guid Entitlement), BirthrightGrantDecision> _classified = [];
        private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
        private readonly ObjectRef _groups;

        public World()
        {
            Binding = ConnectorBinding.Create(Application, "mock-ad", AccountContainer, GroupContainer);
            Mock = new MockActiveDirectoryConnector(ConnectorSettings.Default, new InMemoryOperationLedger(), "DC=corp,DC=test");
            Mock.AddContainer("Users");
            _groups = Mock.AddContainer("Groups");
            First = Entitlement(Application);
        }

        public Guid Application { get; } = Guid.CreateVersion7();

        public Guid Unbound { get; } = Guid.CreateVersion7();

        public ConnectorBinding Binding { get; }

        public MockActiveDirectoryConnector Mock { get; }

        public Guid First { get; }

        public string AccountName => $"jdoe.{_tag}";

        /// <summary>The name the naming rule gives from now on, when set.</summary>
        public string? NextName { get; set; }

        public Guid Entitlement(Guid application)
        {
            var id = Guid.CreateVersion7();
            var group = $"grp-{_tag}{(_entitlements.Count == 0 ? string.Empty : _entitlements.Count.ToString(CultureInfo.InvariantCulture))}";
            if (application == Application)
            {
                Mock.AddGroup(group, _groups);
            }

            _entitlements[id] = new RequestableEntitlement(id, "e" + id.ToString("N")[..8], application, "app", Guid.CreateVersion7(), 1, new string('e', 64), "SecurityGroup",
                $"CN={group},{GroupContainer}", false, "Low", ["Primary"], "NoExpiry", null, null, null);
            return id;
        }

        public Guid SecondEntitlement() => Entitlement(Application);

        public JoinerPlanGrant Grant(Guid? person = null, Guid? entitlement = null, DateOnly? provisionFrom = null)
        {
            var personId = person ?? Guid.CreateVersion7();
            if (!_people.ContainsKey(personId))
            {
                _people[personId] = new PersonRecord(personId, "mock_hr", "00123", DateOnly.FromDateTime(DateTime.UtcNow), "e-1",
                    [new IAM.Modules.Identity.Contracts.PersonAttributeValue(Guid.CreateVersion7(), "given_name", "Jo", DateTimeOffset.UtcNow) { Current = true }]);
            }

            var target = entitlement ?? First;
            var grant = new JoinerPlanGrant(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), personId, "mock_hr", Guid.NewGuid().ToString("N"),
                Guid.CreateVersion7(), "standard", Guid.CreateVersion7(), 1, new string('a', 64), new string('b', 64), target, 1, new string('e', 64),
                BirthrightClassifications.BirthrightAuto, provisionFrom ?? DateOnly.FromDateTime(DateTime.UtcNow));
            _grants[grant.PlanItemId] = grant;
            Classify(grant, BirthrightClassifications.BirthrightAuto, null);
            return grant;
        }

        public void Classify(JoinerPlanGrant grant, string classification, string? reason, bool otherVersion = false) =>
            _classified[(grant.PolicyId, grant.EntitlementId)] = new BirthrightGrantDecision(
                grant.PolicyId, grant.PolicyKey, otherVersion ? Guid.CreateVersion7() : grant.PolicyVersionId, grant.PolicyVersionNumber, grant.PolicyContentHash, grant.PolicyCompiledHash,
                grant.EntitlementId, grant.EntitlementVersion, grant.EntitlementContentHash, classification, reason,
                reason == BirthrightReasons.SodConflict ? Guid.CreateVersion7() : null, reason == BirthrightReasons.SodConflict ? new string('c', 64) : null, "{}");

        public void Anonymise(Guid person) => _people[person] = _people[person] with { Anonymised = true };

        /// <summary>The policy now grants another entitlement, not this grant's: a decision for that one must never stand in for it.</summary>
        public void GrantsOnlyAnother(JoinerPlanGrant grant, Guid other)
        {
            var decision = _classified[(grant.PolicyId, grant.EntitlementId)];
            _classified.Remove((grant.PolicyId, grant.EntitlementId));
            _classified[(grant.PolicyId, other)] = decision with { EntitlementId = other };
        }

        /// <summary>The entitlement breaks an active SoD rule with what the person holds (DL-116).</summary>
        public void Conflict(Guid entitlement) => _conflicting.Add(entitlement);

        public Task<AccessConflictCheck> CheckAsync(string beneficiary, Guid entitlementId, IReadOnlyCollection<Guid> alsoPending, Guid? excludingItemId, CancellationToken cancellationToken) =>
            Task.FromResult(new AccessConflictCheck(_conflicting.Contains(entitlementId) ? [Guid.CreateVersion7()] : [], false));

        public void ChangeEntitlement(Guid id) => _entitlements[id] = _entitlements[id] with { VersionNumber = 2 };

        /// <summary>The person has no current given name: the naming rule has nothing to name the account from.</summary>
        public void Unnamed(Guid person) => _people[person] = _people[person] with
        {
            Values = [.. _people[person].Values.Select(v => v with { Current = false })],
        };

        public Task<JoinerPlanGrant?> FindAsync(Guid planItemId, CancellationToken cancellationToken) => Task.FromResult(_grants.GetValueOrDefault(planItemId));

        public Task<IReadOnlyList<JoinerPlanGrant>> ListDueAsync(DateOnly firstDate, DateOnly lastDate, int skip, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JoinerPlanGrant>>([.. _grants.Values.Where(g => g.ProvisionFrom >= firstDate && g.ProvisionFrom <= lastDate).OrderBy(g => g.ProvisionFrom).ThenBy(g => g.PlanItemId).Skip(skip).Take(limit)]);

        public Task<IReadOnlyList<JoinerPlanGrant>> ListForPersonAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JoinerPlanGrant>>([.. _grants.Values.Where(g => g.PersonId == personId).OrderBy(g => g.PlanItemId)]);

        /// <summary>Links the person to a sign-in id, as an approved link would (DL-116).</summary>
        public void Link(Guid person, string signInId)
        {
            _links[person] = signInId;
            _linkIds[signInId] = Guid.CreateVersion7();
            _history.Add((person, signInId, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(_links.Where(l => l.Value == signInId).Select(l => (Guid?)l.Key).SingleOrDefault());

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult(_unreadable.Contains(personId) ? null : _links.GetValueOrDefault(personId));

        /// <summary>The person's link no longer agrees with its audit records (DL-120), as a link forged in the identity tables would.</summary>
        public void Distrust(Guid person) => _untrusted.Add(_linkIds[_links[person]]);

        /// <summary>The person's approved link in force names a sign-in id that can't be read back (DL-120 h).</summary>
        public void Unreadable(Guid person) => _unreadable.Add(person);

        public Task<string?> ProblemAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(_untrusted.Contains(linkId) ? "AuditMissing" : null);

        /// <summary>Ends the person's link, as an approved end request would (DL-118).</summary>
        public void EndLink(Guid person)
        {
            _ended[_links[person]] = DateTimeOffset.UtcNow;
            _links.Remove(person);
        }

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PersonLinkWindow>>([.. _history.Where(h => h.Person == personId)
                .Select(h => new PersonLinkWindow(h.SignIn, h.From, _ended.TryGetValue(h.SignIn, out var to) ? to : null))]);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(_links.ContainsValue(signInId) && _linkIds.TryGetValue(signInId, out var id) ? id : null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) =>
            Task.FromResult(!_linkIds.Any(l => l.Value == linkId && _links.ContainsValue(l.Key)));

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(_ended.TryGetValue(signInId, out var at) ? at : null);


        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(_links.TryGetValue(personId, out var signIn) && _linkIds.TryGetValue(signIn, out var id) ? id : null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EndedPersonLink>>([.. _history.Where(h => h.SignIn == signInId && _ended.ContainsKey(signInId))
                .Select(h => new EndedPersonLink(_linkIds[signInId], h.From, _ended[signInId])).Where(l => l.FromUtc <= toUtc && l.ToUtc > fromUtc)]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([.. _history.Where(h => h.Person == personId && _ended.ContainsKey(h.SignIn)).Select(h => h.SignIn).Distinct()]);

        Task<PersonRecord?> IPersonDirectory.FindAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult(_people.GetValueOrDefault(personId));

        public Task<IReadOnlyList<Guid>> ListAnonymisedAsync(string source, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<PersonRecord>> ListAsync(int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonRecord>>([.. _people.Values]);

        /// <summary>The person's classification: their grants' (as the Policy module would return for them).</summary>
        public Task<IReadOnlyList<BirthrightGrantDecision>> EvaluateJoinerAsync(IReadOnlyList<JoinerFact> facts, DateTimeOffset asOfUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BirthrightGrantDecision>>([.. _classified.Values]);

        public Task<RequestableEntitlement?> FindRequestableAsync(Guid entitlementId, CancellationToken cancellationToken) => Task.FromResult(_entitlements.GetValueOrDefault(entitlementId));

        public Task<EntitlementOwnership?> FindOwnershipAsync(Guid entitlementId, CancellationToken cancellationToken) => Task.FromResult<EntitlementOwnership?>(null);

        public Task<Guid?> FindRoleTypeIdAsync(string code, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        /// <summary>A naming rule that needs the given name: without a current one, nothing is named.</summary>
        public Task<ProposedAccountName> ProposeAsync(Guid applicationId, string accountType, IReadOnlyDictionary<string, string?> attributes, CancellationToken cancellationToken) =>
            Task.FromResult(attributes.TryGetValue("given_name", out var given) && given is not null
                ? new ProposedAccountName(NextName ?? AccountName, null, 1, new string('d', 64))
                : new ProposedAccountName(null, "MissingAttribute", null, null));
    }

    private sealed class Targets(IProvisioningTarget target) : IProvisioningTargets
    {
        public IProvisioningTarget? Find(string connectorKey) => connectorKey == "mock-ad" ? target : null;
    }

    private sealed class NoApprovals : IApprovalIntegrity
    {
        public Task<ApprovalIntegrityReport> CheckAsync(Guid instanceId, CancellationToken cancellationToken) => throw new InvalidOperationException("A birthright item is never checked as an approval.");
    }

    /// <summary>No SoD conflicts for approved items: these tests run birthright items only, whose SoD check is the world's (DL-116).</summary>
    private sealed class NoConflicts : IAccessConflicts
    {
        public Task<AccessConflictCheck> CheckAsync(string beneficiary, Guid entitlementId, IReadOnlyCollection<Guid> alsoPending, Guid? excludingItemId, CancellationToken cancellationToken) =>
            Task.FromResult(new AccessConflictCheck([], false));
    }

    private sealed class NoRequests : IRequestItemSource
    {
        public Task<ProvisionableItem?> FindAsync(Guid itemId, ApprovedAccountName? approvedName, CancellationToken cancellationToken) => Task.FromResult<ProvisionableItem?>(null);

        public Task<AccountNameSnapshot?> CurrentAccountNameAsync(Guid itemId, CancellationToken cancellationToken) => Task.FromResult<AccountNameSnapshot?>(null);

        public Task<RequestItemSubmitted?> FindSubmittedAsync(Guid itemId, CancellationToken cancellationToken) => Task.FromResult<RequestItemSubmitted?>(null);
    }
}
