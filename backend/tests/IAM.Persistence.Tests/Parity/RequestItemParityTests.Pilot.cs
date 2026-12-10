using System.Diagnostics;
using IAM.BuildingBlocks.Persistence;
using IAM.Connectors.ActiveDirectory.Mock;
using IAM.Connectors.Sdk;
using IAM.Modules.Account.Contracts;
using IAM.Modules.Account.Infrastructure.Accounts;
using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Application;
using IAM.Modules.Audit.Contracts;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Infrastructure.Entitlements;
using IAM.Modules.Identity.Application.Attributes;
using IAM.Modules.Identity.Application.People;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Domain.People;
using IAM.Modules.Identity.Infrastructure.Attributes;
using IAM.Modules.Identity.Infrastructure.People;
using IAM.Modules.Identity.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Contracts;
using IAM.Modules.Lifecycle.Infrastructure.Plans;
using IAM.Modules.Policy.Contracts;
using IAM.Modules.Policy.Infrastructure.Birthright;
using IAM.Modules.Policy.Infrastructure.Sod;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using IAM.Modules.Request.Application.Items;
using IAM.Modules.Request.Contracts;
using IAM.Modules.Request.Domain.Items;
using IAM.Modules.Request.Infrastructure.Items;
using IAM.Modules.Workflow.Contracts;
using IAM.Modules.Workflow.Infrastructure.Approvals;
using IAM.Workers.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// Stage 10 slice 5 (DL-116), the P0-018 pilot end to end: an HR joiner with a current HR value; a second person links them to a sign-in
/// id; their birthright grant is taken and run on the mock AD connector under that sign-in id; a request that breaks an SoD rule with it
/// is refused and audited; a request routed by their HR value is approved by the entitlement owner and run on the mock AD connector; and
/// the audit trace of the person shows every step with ids and codes only. Real Identity, Catalog, Account, Policy (SoD), Request,
/// Workflow, Provisioning and Audit; the joiner plan item and its classification are given (Lifecycle and the policy evaluator have
/// their own tests). The mock connector is never production-ready (rule 10).
/// </summary>
public sealed partial class RequestItemParityTests
{
    private const string LinkMaker = "pilot-link-maker";
    private const string LinkEvidence = "Checked the HR start date and the manager with the joiner";
    private const string LinkChecker = "pilot-link-checker";
    private const string AttributeAuthor = "pilot-attr-author";
    private const string AttributeChecker = "pilot-attr-checker";
    private const string SodAuthor = "pilot-sod-author";
    private const string SodChecker = "pilot-sod-checker";
    private const string Auditor = "pilot-auditor";
    private const string Department = "0Q10Z";
    private const string EmployeeId = "E7Q01";

    [Fact]
    public async Task AJoinerIsLinkedGetsBirthrightAccessIsRefusedAConflictAndGetsRoutedAccessAllTraceable()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var signIn = $"joiner-{tag}";
        var source = $"pilot_{tag}";
        var correlation = Guid.NewGuid().ToString("N");

        // 1. HR: the joiner, with a current department value from a published attribute.
        var (attribute, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", EmployeeId, key, Department, correlation);

        // 2. A second person links them to their sign-in id; the request side now reads their current HR value.
        await LinkAsync(person, signIn);
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            var values = await new LinkedPersonAttributeSource(new PersonLinks(identity), Registry(identity)).FindAsync(signIn, Ct);
            values.ShouldHaveSingleItem().ShouldSatisfyAllConditions(v => v.AttributeId.ShouldBe(attribute), v => v.Value.ShouldBe(Department), v => v.Current.ShouldBeTrue());
        }

        // 3. Birthright: the plan item is taken and run; the new Primary account is the sign-in id's.
        // The mock is filled from settings, as the worker fills it (DL-129), not by hand.
        var mock = new MockActiveDirectoryConnector(ConnectorSettings.Default, new InMemoryOperationLedger(), "DC=corp,DC=test");
        var mockSettings = new Dictionary<string, string?>
        {
            [$"{MockDirectorySettings.Section}:BaseDn"] = "DC=corp,DC=test",
            [$"{MockDirectorySettings.Section}:Containers:0"] = "OU=Users,DC=corp,DC=test",
            [$"{MockDirectorySettings.Section}:Containers:1"] = "OU=Groups,DC=corp,DC=test",
            [$"{MockDirectorySettings.Section}:Groups:0"] = await TechnicalNameAsync(world.Standard),
            [$"{MockDirectorySettings.Section}:Groups:1"] = await TechnicalNameAsync(world.Privileged),
        };
        MockDirectorySettings.From(new ConfigurationBuilder().AddInMemoryCollection(mockSettings).Build(), []).Fill(mock);

        var plans = new PilotPlans();
        var grant = await plans.GrantAsync(db.Provider, db.CatalogAppConnectionString, person, source, world.Standard, correlation);
        (await TakeBirthrightAsync(world, plans, grant.PlanItemId)).ShouldBeTrue();
        (await RunBirthrightAsync(world, plans, grant.PlanItemId, new ConnectorTarget(mock))).ShouldBeTrue();
        var (birthright, _) = await PlannedAsync(grant.PlanItemId);
        birthright.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Succeeded), i => i.Basis.ShouldBe(ProvisioningBasis.Birthright),
            i => i.Beneficiary.ShouldBe(signIn, "linked before it was taken"), i => i.CorrelationId.ShouldBe(correlation));
        await using (var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString))
        {
            var account = (await new AccountDirectory(accounts).ForOwnerAsync(world.Application, signIn, Ct)).ShouldHaveSingleItem();
            account.ShouldSatisfyAllConditions(a => a.Type.ShouldBe("Primary"), a => a.Name.ShouldBe(PilotNaming.Name(tag)), a => a.Verified.ShouldBeTrue());
        }

        // 4. SoD: the readers group (held by birthright) and the reports access must not be held together; a request for it is refused.
        var rule = await SodRuleAsync(world.Standard, world.ServiceAllowed);
        var route = Route(Stage("EntitlementOwner"), Stage("EntitlementOwner", sequence: 2, kind: "Action", fields: ["AccountName"]));
        var matrix = new HrMatrix(attribute, Department, route);
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        await using (var scope = Service(signIn, matrix, new LinkedPersonAttributeSource(new PersonLinks(identity), Registry(identity))))
        {
            var refused = await Should.ThrowAsync<Exception>(() => scope.Service.SubmitAsync(new SubmitItem(signIn, world.ServiceAllowed, null, "Service", $"svc-{tag}", null), Ct));
            refused.ShouldBeOfType<RequestRefusedException>(refused.ToString()).Refusal.ShouldBe(RequestRefusal.SodConflict);
        }

        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            (await audit.Events.AsNoTracking().CountAsync(e => e.Action == RequestAuditActions.Refused && e.Outcome == "Denied" && e.PayloadCanonical.Contains(rule.ToString()), Ct))
                .ShouldBe(1, "the refusal names the rule, never the access held");
        }

        // 5. Requested access: routed only because the joiner's current HR value reaches the matrix; approved, named and run.
        RequestItemView item;
        await using (var scope = Service(signIn, new HrMatrix(attribute, "9999", route)))
        {
            (await Should.ThrowAsync<RequestRefusedException>(() => scope.Service.SubmitAsync(new SubmitItem(signIn, world.Privileged, null, "Secondary", null, null), Ct)))
                .Refusal.ShouldBe(RequestRefusal.NoRoute, "no HR value, no route (rule 3)");
        }

        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        await using (var scope = Service(signIn, matrix, new LinkedPersonAttributeSource(new PersonLinks(identity), Registry(identity))))
        {
            using var web = new Activity("pilot.submit").Start();
            item = await scope.Service.SubmitAsync(new SubmitItem(signIn, world.Privileged, null, "Secondary", null, null), Ct);
        }

        // Relayed and taken by the workflow consumer over the broker, so the approval carries the request's correlation id.
        await RelayAsync<IAM.Modules.Request.Infrastructure.Persistence.RequestDbContext>(
            () => TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString, Interceptor("system:request-relay")), broker.Request, RequestEvents.Source);
        var submitted = await TakeAsync("iam.workflow.request_items", RequestItemSubmitted.MessageType, item.Id);
        await using (var services = WorkflowConsumerServices())
        {
            (await Consumer<RequestItemApprovals>(services, broker.Workflow).DispatchAsync(submitted.Exchange, submitted.RoutingKey, submitted.BasicProperties, submitted.Body, Ct))
                .ShouldBe(IAM.BuildingBlocks.Messaging.RabbitMq.DeliveryDisposition.Ack);
        }

        var (workflow, context) = Workflow(world.EntitlementOwner);
        await using (context)
        {
            var instance = (await workflow.FindAsync(item.Id, Ct)).ShouldNotBeNull();
            await workflow.DecideAsync(item.Id, instance.Version, Guid.CreateVersion7(), instance.Stages.Single(s => s.Kind == "Decision").StageId, true, null, Ct);
        }

        var name = $"adm.{tag}";
        await NameAndCompleteAsync(world, item.Id, new FixedMatrix(route), name);
        (await HandleAsync(world, await WorkflowEnvelopeAsync(item.Id, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await RunAsync(item.Id, new ConnectorTarget(mock))).ShouldBeTrue();
        var (requested, _) = await PlannedAsync(item.Id);
        requested.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Succeeded), i => i.Basis.ShouldBe(ProvisioningBasis.Approval), i => i.Beneficiary.ShouldBe(signIn));
        (await mock.ReadAsync(new ObjectRef(ObjectTypes.Account, $"CN={name},{AccountContainer}"), Ct)).ShouldNotBeNull().Enabled.ShouldBe(true);

        // 6. The person's trace: HR, the link, birthright, the request, its approval and provisioning, in order, with ids and codes only.
        AuditTracePage trace;
        await using (var traces = Traces(Auditor))
        {
            trace = await traces.Service.ForPersonAsync(person, null, IAuditTraces.MaxPageSize, Ct);
        }

        var actions = trace.Entries.Select(e => e.Action).ToList();
        string[] expected =
        [
            PersonAuditActions.JoinerRecorded, PersonLinkAuditActions.Proposed, PersonLinkAuditActions.Approved,
            ProvisioningAuditActions.Planned, ProvisioningAuditActions.Succeeded,
            RequestAuditActions.Submitted, "workflow.approval.started", "workflow.approval.completed", ProvisioningAuditActions.Planned, ProvisioningAuditActions.Succeeded,
        ];
        actions.Where(expected.Contains).ShouldBe(expected);
        trace.Entries.ShouldAllBe(e => e.Intact);
        // Only a birthright item names its basis in the audit (DL-115); an approved item's record is as it was before.
        trace.Entries.Where(e => e.Action == ProvisioningAuditActions.Planned).Select(e => e.Fields.GetValueOrDefault("basis")).ShouldBe(["Birthright", null]);
        foreach (var secret in new[] { EmployeeId, Department, signIn, name, PilotNaming.Name(tag) })
        {
            trace.Entries.SelectMany(e => e.Fields.Values).ShouldNotContain(v => v.Contains(secret, StringComparison.Ordinal), secret);
        }

        // Without the permission there is no trace.
        await using (var traces = Traces("someone-else"))
        {
            await Should.ThrowAsync<AuditTraceAccessDeniedException>(() => traces.Service.ForPersonAsync(person, null, 10, Ct));
        }
    }

    [Fact]
    public async Task EveryTraceReadIsAuditedWithIdsAndCountsAndAReadWithoutItsRecordIsRefused()
    {
        var correlation = Guid.NewGuid().ToString("N");
        await using (var traces = Traces(Auditor))
        {
            (await traces.Service.ForCorrelationAsync(correlation, null, 10, Ct)).Entries.ShouldBeEmpty();
        }

        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            var reads = await audit.Events.AsNoTracking()
                .Where(e => e.Action == IAuditTraceReadRecorder.Action && e.ActorId == Auditor && e.PayloadCanonical.Contains(correlation))
                .ToListAsync(Ct);
            var read = reads.ShouldHaveSingleItem("one read, one record");
            read.ShouldSatisfyAllConditions(r => r.TargetType.ShouldBe(IAuditTraceReadRecorder.TargetType), r => r.TargetId.ShouldBe("correlation"));
            // Ids and counts only: the stored payload names exactly these fields.
            foreach (var field in new[] { "afterSeq", "correlationCount", "pageSize", "returnedCount", "rootsTruncated", "traceCorrelationId" })
            {
                read.PayloadCanonical.ShouldContain($"\"{field}\"", Case.Sensitive, field);
            }

            read.PayloadCanonical.ShouldNotContain("personId");
        }

        // When the read can't be recorded, it is refused: no trace leaves without its record.
        await using (var traces = Traces(Auditor, new FailingRecorder()))
        {
            await Should.ThrowAsync<InvalidOperationException>(() => traces.Service.ForCorrelationAsync(correlation, null, 10, Ct));
            await Should.ThrowAsync<InvalidOperationException>(() => traces.Service.ForPersonAsync(Guid.CreateVersion7(), null, 10, Ct));
        }
    }

    [Fact]
    public async Task APersonsTraceFollowsTheirNewestRootsWhenThereAreTooMany()
    {
        // 55 audit events about one person, each under its own correlation id, oldest first.
        var person = Guid.CreateVersion7();
        var correlations = Enumerable.Range(0, IAuditTraces.MaxRoots + 5).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        const string action = "test.trace.root";
        await using (var administration = TestSupport.CreateAdministration(db.Provider, db.AdministrationAppConnectionString))
        {
            var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor("system:test"), new AuditActionCatalog([new AuditActionRegistration(action)]));
            foreach (var correlation in correlations)
            {
                await using var tx = await administration.Database.BeginTransactionAsync(Ct);
                await writer.AppendAsync(Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(tx), new AuditEventRecord
                {
                    Action = action,
                    TargetType = AuditTraceService.PersonTarget,
                    TargetId = person.ToString(),
                    Outcome = AuditOutcome.Succeeded,
                    OccurredAtUtc = UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow),
                    CorrelationId = correlation,
                    Payload = [],
                }, Ct);
                await tx.CommitAsync(Ct);
            }
        }

        AuditTracePage trace;
        await using (var traces = Traces(Auditor))
        {
            trace = await traces.Service.ForPersonAsync(person, null, IAuditTraces.MaxPageSize, Ct);
        }

        trace.ShouldSatisfyAllConditions(t => t.RootsTruncated.ShouldBeTrue(), t => t.CorrelationCount.ShouldBe(IAuditTraces.MaxRoots));
        trace.Entries.Where(e => e.Action == action).Select(e => e.CorrelationId).Order(StringComparer.Ordinal)
            .ShouldBe(correlations.Skip(5).Order(StringComparer.Ordinal), "the newest 50 roots, never the oldest");
    }

    [Fact]
    public async Task APersonsTraceRanksEverySourcesRootsTogetherByTheirNewestEvent()
    {
        // 30 roots about the person (older), then 30 roots a module gives (newer), and one module root with no audit event at all.
        var person = Guid.CreateVersion7();
        var personRoots = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        var moduleRoots = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        var silent = Guid.NewGuid().ToString("N");
        const string action = "test.trace.mixed";
        await using (var administration = TestSupport.CreateAdministration(db.Provider, db.AdministrationAppConnectionString))
        {
            var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor("system:test"), new AuditActionCatalog([new AuditActionRegistration(action)]));
            foreach (var (correlation, aboutPerson) in personRoots.Select(c => (c, true)).Concat(moduleRoots.Select(c => (c, false))))
            {
                await using var tx = await administration.Database.BeginTransactionAsync(Ct);
                await writer.AppendAsync(Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(tx), new AuditEventRecord
                {
                    Action = action,
                    TargetType = aboutPerson ? AuditTraceService.PersonTarget : "test.module",
                    TargetId = aboutPerson ? person.ToString() : "x",
                    Outcome = AuditOutcome.Succeeded,
                    OccurredAtUtc = UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow),
                    CorrelationId = correlation,
                    Payload = [],
                }, Ct);
                await tx.CommitAsync(Ct);
            }
        }

        AuditTracePage trace;
        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            var service = new AuditTraceService(audit, [new FixedRoots([silent, .. moduleRoots])], new FixedActor(Auditor), new Grants((Auditor, AccessActions.AuditTraceRead)), new NoRecorder(), TestAudit.Keyring);
            trace = await service.ForPersonAsync(person, null, IAuditTraces.MaxPageSize, Ct);
        }

        // The newest 50 of 61 across both sources: all 30 module roots and the 20 newest person roots; the silent root ranks last.
        trace.ShouldSatisfyAllConditions(t => t.RootsTruncated.ShouldBeTrue(), t => t.CorrelationCount.ShouldBe(IAuditTraces.MaxRoots));
        trace.Entries.Select(e => e.CorrelationId).Distinct().Order(StringComparer.Ordinal)
            .ShouldBe(moduleRoots.Concat(personRoots.Skip(10)).Order(StringComparer.Ordinal), "ranked together by their newest event");
    }

    [Fact]
    public async Task ProvisioningRootsAreOnePerCorrelationIdNewestFirstAndACutListMarksThePage()
    {
        // 60 items under one busy correlation id (a birthright plan's), newest; 52 older ids with one item each, two of them at the same
        // moment where the list is cut, so the tie-break decides which is kept.
        var person = Guid.CreateVersion7();
        var start = UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow.AddDays(-1));
        var busy = Guid.NewGuid().ToString("N");
        var older = Enumerable.Range(0, 52).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        DateTimeOffset At(int i) => start.AddSeconds(i is 1 ? 2 : i);
        await using (var provisioning = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:provisioning"))))
        {
            ProvisioningItem Item(string correlation, DateTimeOffset at)
            {
                var item = ProvisioningItem.Block(Guid.CreateVersion7(), null, BlockReason.ManualWork, null,
                    new ItemDetails(IAM.Modules.Provisioning.Infrastructure.Items.BirthrightDecider.Owner(person), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, null),
                    at, ProvisioningBasis.Birthright);
                item.Correlate(correlation);
                return item;
            }

            provisioning.Items.AddRange(Enumerable.Range(0, 60).Select(_ => Item(busy, start.AddSeconds(100))));
            provisioning.Items.AddRange(older.Select((c, i) => Item(c, At(i))));
            await provisioning.SaveChangesAsync(Ct);
        }

        IReadOnlyList<string> roots;
        await using (var provisioning = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString))
        {
            roots = await new ProvisioningTraceRoots(provisioning, new NoLink()).CorrelationIdsAsync(person, IAuditTraces.MaxRoots + 1, Ct);
        }

        // One entry for the busy id, then the newest 50 others: ids 51 down to 3, and of 1 and 2 (same moment) the smaller id.
        var tie = new[] { older[1], older[2] }.Min(StringComparer.Ordinal)!;
        roots.ShouldBe([busy, .. Enumerable.Range(3, 49).Reverse().Select(i => older[i]), tie], "one per correlation id, newest first, ties by the id");

        // More than 50 roots: the person's trace says it was cut.
        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        await using (var provisioning = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString))
        {
            var service = new AuditTraceService(audit, [new ProvisioningTraceRoots(provisioning, new NoLink())], new FixedActor(Auditor), new Grants((Auditor, AccessActions.AuditTraceRead)), new NoRecorder(), TestAudit.Keyring);
            (await service.ForPersonAsync(person, null, 10, Ct)).RootsTruncated.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task RequestRootsAreOnePerCorrelationIdNewestFirst()
    {
        // Five items submitted under one correlation id (newest), three older ids: a list of four holds all four ids.
        var person = Guid.CreateVersion7();
        var signIn = $"roots-{Guid.NewGuid():N}"[..20];
        var start = UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow.AddDays(-1));
        var busy = Guid.NewGuid().ToString("N");
        var older = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        var hash = new string('a', 64);
        RequestItem Item(string correlation, DateTimeOffset at) => RequestItem.Freeze(
            Guid.CreateVersion7(), signIn, signIn, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), hash, Guid.CreateVersion7(), null, null,
            Guid.CreateVersion7(), hash, Guid.CreateVersion7(), "matrix-author", "{}", "[]", at, correlation);
        await using (var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(signIn))))
        {
            request.Items.AddRange(Enumerable.Range(0, 5).Select(_ => Item(busy, start.AddSeconds(100))));
            request.Items.AddRange(older.Select((c, i) => Item(c, start.AddSeconds(i))));
            await request.SaveChangesAsync(Ct);
        }

        await using (var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString))
        {
            (await new RequestTraceRoots(request, new Linked(person, signIn)).CorrelationIdsAsync(person, 4, Ct))
                .ShouldBe([busy, older[2], older[1], older[0]], "one per correlation id, newest first");
        }
    }

    [Fact]
    public void LifecycleRootsMergeEventsAndPlansOnePerIdNewestFirst()
    {
        var t = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
        (string, DateTimeOffset)[] events = [("e1", t.AddMinutes(1)), ("shared", t.AddMinutes(2)), ("e3", t.AddMinutes(3))];
        (string, DateTimeOffset)[] plans = [("p9", t.AddMinutes(9)), ("shared", t.AddMinutes(8)), ("p0", t)];

        // The shared id appears once, at its later time; a newer plan is kept ahead of older HR events; the newest take overall.
        LifecycleTraceRoots.Merge(events, plans, 3).ShouldBe(["p9", "shared", "e3"]);
        LifecycleTraceRoots.Merge(events, plans, 4).ShouldBe(["p9", "shared", "e3", "e1"], "the shared id never takes a second place");
        LifecycleTraceRoots.Merge(events, [], 5).ShouldBe(["e3", "shared", "e1"]);
        LifecycleTraceRoots.Merge([("b", t), ("a", t)], [], 2).ShouldBe(["a", "b"], "ties by the id");
    }

    [Fact]
    public async Task ALinkIsEndedByTwoOtherPeopleThenLinksNothingAndEitherSideCanBeLinkedAgain()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (attribute, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00125", key, Department, Guid.NewGuid().ToString("N"));
        var signIn = $"ended-{tag}";
        await LinkAsync(person, signIn);
        var link = await ActiveLinkAsync(signIn);

        // Not by the person themself, not twice at once, not decided by the proposer or the person.
        await using (var scope = Links(signIn, (signIn, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeEndAsync(link, "Not me", Ct))).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        }

        Guid rejected, end;
        await using (var scope = Links(LinkMaker))
        {
            rejected = (await scope.Service.ProposeEndAsync(link, "Wrong person?", Ct)).Id;
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeEndAsync(link, "Again", Ct))).Refusal.ShouldBe(PersonLinkRefusal.AlreadyPending);
        }

        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.RejectEndAsync(rejected, "It is the right person", Ct)).State.ShouldBe("Rejected");
        }

        (await ActiveLinkAsync(signIn)).ShouldBe(link, "a rejected end leaves the link in force");
        await using (var scope = Links(LinkMaker))
        {
            end = (await scope.Service.ProposeEndAsync(link, "HR says this sign-in id is someone else's", Ct)).Id;
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveEndAsync(end, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.MakerCannotDecide);
        }

        await using (var scope = Links(signIn, (signIn, AccessActions.PeopleApproveLink), (LinkMaker, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveEndAsync(end, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        }

        // Without the permission, or once the proposer has lost theirs, nothing is decided; only the proposer withdraws.
        await using (var scope = Links("nobody"))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeEndAsync(link, "x", Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotAllowed);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveEndAsync(end, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotAllowed);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.RejectEndAsync(end, "x", Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotAllowed);
        }

        await using (var scope = Links(LinkChecker, (LinkChecker, AccessActions.PeopleApproveLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveEndAsync(end, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.MakerNoLongerAllowed);
        }

        await using (var scope = Links(LinkChecker, (LinkChecker, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.WithdrawEndAsync(end, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotMaker);
        }

        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.ApproveEndAsync(end, "Confirmed with HR", Ct)).State.ShouldBe("Approved");
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveEndAsync(end, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotProposed, "a replay decides nothing");
        }

        // From now on the link links nothing: no HR values, no person either way; its history stays.
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            var links = new PersonLinks(identity);
            (await links.FindPersonAsync(signIn, Ct)).ShouldBeNull();
            (await links.FindSignInAsync(person, Ct)).ShouldBeNull();
            (await links.LinkHistoryAsync(person, Ct)).ShouldHaveSingleItem().ShouldSatisfyAllConditions(w => w.SignInId.ShouldBe(signIn), w => w.ToUtc.ShouldNotBeNull());
            (await links.LastEndedAsync(signIn, Ct)).ShouldNotBeNull();
            (await new LinkedPersonAttributeSource(links, Registry(identity)).FindAsync(signIn, Ct)).ShouldBeEmpty();
        }

        await using (var scope = Links(LinkMaker))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeEndAsync(link, "Again", Ct))).Refusal.ShouldBe(PersonLinkRefusal.LinkNotActive);
        }

        (await AuditCountAsync(person.ToString(), PersonLinkAuditActions.Ended, "Succeeded")).ShouldBe(1);

        // The database refuses any other change: an ended link stays ended, a link isn't ended without its end, decided ends never change.
        var linkTable = IdentityTable("PersonLinkRequest");
        var endTable = IdentityTable("PersonLinkEndRequest");
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        foreach (var sql in new[]
        {
            $"UPDATE {linkTable} SET {Col("EndRequestId")} = NULL, {Col("EndedAtUtc")} = NULL WHERE {Col("Id")} = '{link}'",
            $"UPDATE {linkTable} SET {Col("EndedAtUtc")} = {now} WHERE {Col("Id")} = '{link}'",
            $"UPDATE {endTable} SET {Col("State")} = 'Rejected', {Col("DecisionReason")} = 'x' WHERE {Col("Id")} = '{end}'",
            $"DELETE FROM {endTable} WHERE {Col("Id")} = '{rejected}'",
        })
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldMatch(
                "(?i)(DL-116|DL-118|CK_PersonLinkRequest|ck_person_link_request|UX_|ux_|duplicate key|unique)", sql);
        }

        // Either side may be linked anew by a new two-person link.
        await LinkAsync(person, signIn);
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            (await new PersonLinks(identity).FindPersonAsync(signIn, Ct)).ShouldBe(person);
        }

        _ = attribute;
    }

    [Fact]
    public async Task AnApprovedItemIsBlockedWhenTheBeneficiarysLinkWasEndedAfterItWasSubmitted()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00126", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(person, world.Beneficiary);

        // Submitted and approved while linked; then the link is ended as a mistake before the item is planned.
        var reports = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.ServiceAllowed, null, "Service", $"svc-{tag}", null));
        await EndLinkAsync(await ActiveLinkAsync(world.Beneficiary));
        (await HandleAsync(world, await WorkflowEnvelopeAsync(reports, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(reports)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.LinkEnded)));
    }

    [Fact]
    public async Task TheLinksThatGaveHrValuesAreRecordedAndEndingTheRequestersLinkBlocksTheItem()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var beneficiaryPerson = await RecordJoinerAsync(source, "e-1", "00131", key, Department, Guid.NewGuid().ToString("N"));
        var requesterPerson = await RecordJoinerAsync(source, "e-2", "00132", key, Department, Guid.NewGuid().ToString("N"));
        var requester = $"req-{tag}";
        await LinkAsync(beneficiaryPerson, world.Beneficiary);
        await LinkAsync(requesterPerson, requester);
        var beneficiaryLink = await ActiveLinkAsync(world.Beneficiary);
        var requesterLink = await ActiveLinkAsync(requester);

        var item = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null), requester: requester);
        await using (var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString))
        {
            (await request.Items.AsNoTracking().SingleAsync(i => i.Id == item, Ct)).ShouldSatisfyAllConditions(
                i => i.BeneficiaryLinkId.ShouldBe(beneficiaryLink), i => i.RequesterLinkId.ShouldBe(requesterLink), i => i.LinksRecorded.ShouldBeTrue());
        }

        // The requester's link is ended: the item was routed by their HR data, so it is blocked before provisioning.
        await EndLinkAsync(requesterLink);
        (await HandleAsync(world, await WorkflowEnvelopeAsync(item, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(item)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.LinkEnded)));
    }

    [Fact]
    public async Task AnItemSubmittedAfterALinkWasEndedIsNotBlockedButOneAlreadyPlannedIsStoppedBeforeItRuns()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", "00133", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(person, world.Beneficiary);

        // Planned while the link is in force; then the link is ended: the runner checks it again before the run and stops it.
        var planned = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.ServiceAllowed, null, "Service", $"svc-{tag}", null));
        (await HandleAsync(world, await WorkflowEnvelopeAsync(planned, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(planned)).Item.State.ShouldBe(ProvisioningState.Planned);
        await EndLinkAsync(await ActiveLinkAsync(world.Beneficiary));
        (await RunAsync(planned, new ScriptedTarget(StepStatus.Done))).ShouldBeTrue();
        (await PlannedAsync(planned)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Failed), i => i.Problem.ShouldBe(nameof(BlockReason.LinkEnded)));

        // Submitted after the end, with no link in force: nothing routed it by the wrong person's data, so it is planned as usual.
        var later = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null));
        (await HandleAsync(world, await WorkflowEnvelopeAsync(later, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(later)).Item.State.ShouldBe(ProvisioningState.Planned);
    }

    [Fact]
    public async Task APersonsTraceFollowsASignInIdOnlyWhileTheirLinkWasInForce()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var first = await RecordJoinerAsync(source, "e-1", "00134", key, Department, Guid.NewGuid().ToString("N"));
        var second = await RecordJoinerAsync(source, "e-2", "00135", key, Department, Guid.NewGuid().ToString("N"));
        var signIn = $"reused-{tag}";
        var hash = new string('a', 64);
        async Task<string> RequestAsync()
        {
            var correlation = Guid.NewGuid().ToString("N");
            await using var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(signIn)));
            request.Items.Add(RequestItem.Freeze(Guid.CreateVersion7(), signIn, signIn, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), hash, Guid.CreateVersion7(), null, null,
                Guid.CreateVersion7(), hash, Guid.CreateVersion7(), "matrix-author", "{}", "[]", UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow), correlation));
            await request.SaveChangesAsync(Ct);
            return correlation;
        }

        // Linked in error to the first person, then ended, then linked correctly to the second person.
        var before = await RequestAsync();
        await LinkAsync(first, signIn);
        var whileFirst = await RequestAsync();
        await EndLinkAsync(await ActiveLinkAsync(signIn));
        await LinkAsync(second, signIn);
        var whileSecond = await RequestAsync();

        await using var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString);
        await using var requests = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString);
        var roots = new RequestTraceRoots(requests, new PersonLinks(identity));
        (await roots.CorrelationIdsAsync(first, 51, Ct)).ShouldBe([whileFirst], "only what was made while the first person's link was in force");
        (await roots.CorrelationIdsAsync(second, 51, Ct)).ShouldBe([whileSecond], "never the first person's, nor what came before either link");
        _ = before;
    }

    [Fact]
    public async Task TheDatabaseEndsALinkOnlyByItsOwnApprovedEndAtItsDecisionTime()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var first = await RecordJoinerAsync(source, "e-1", "00136", key, Department, Guid.NewGuid().ToString("N"));
        var second = await RecordJoinerAsync(source, "e-2", "00137", key, Department, Guid.NewGuid().ToString("N"));
        await LinkAsync(first, $"forge-a-{tag}");
        await LinkAsync(second, $"forge-b-{tag}");
        var link = await ActiveLinkAsync($"forge-a-{tag}");
        var other = await ActiveLinkAsync($"forge-b-{tag}");
        Guid proposed;
        await using (var scope = Links(LinkMaker))
        {
            proposed = (await scope.Service.ProposeEndAsync(link, "Checking the guards", Ct)).Id;
        }

        await EndLinkAsync(other);
        var third = await RecordJoinerAsync(source, "e-3", "00138", key, Department, Guid.NewGuid().ToString("N"));
        Guid waiting;
        await using (var scope = Links(LinkMaker))
        {
            waiting = (await scope.Service.ProposeAsync(third, $"forge-c-{tag}", "New joiner", LinkEvidence, Ct)).Id;
        }

        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            var otherEnd = await identity.PersonLinkRequests.AsNoTracking().Where(r => r.Id == other).Select(r => r.EndRequestId).SingleAsync(Ct);
            var linkTable = IdentityTable("PersonLinkRequest");
            var endTable = IdentityTable("PersonLinkEndRequest");
            var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
            var old = IsSqlServer ? "DATEADD(DAY, -30, SYSDATETIMEOFFSET())" : "now() - interval '30 days'";
            foreach (var (sql, guard) in new[]
            {
                // Pointed at an end request that is only proposed, or that belongs to another link, or at the wrong time.
                ($"UPDATE {linkTable} SET {Col("EndRequestId")} = '{proposed}', {Col("EndedAtUtc")} = {now} WHERE {Col("Id")} = '{link}'", "own approved end request"),
                ($"UPDATE {linkTable} SET {Col("EndRequestId")} = '{otherEnd}', {Col("EndedAtUtc")} = {now} WHERE {Col("Id")} = '{link}'", "own approved end request"),
                // An end request inserted already approved, or decided with a backdated time.
                ($"INSERT INTO {endTable} ({Col("Id")}, {Col("LinkId")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("ProposedAtUtc")}, {Col("State")}, {Col("Checker")}, {Col("DecidedAtUtc")}, "
                    + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) VALUES ('{Guid.CreateVersion7()}', '{link}', '{first}', 'forge-a-{tag}', 'a', 'r', {now}, 'Approved', 'b', {now}, {now}, 'x', {now}, 'x', 1)",
                    "start as Proposed"),
                ($"UPDATE {endTable} SET {Col("State")} = 'Approved', {Col("Checker")} = 'b', {Col("DecidedAtUtc")} = {old} WHERE {Col("Id")} = '{proposed}'", "within five minutes"),
                // A waiting link approved and ended in one step, and a link inserted already ended: never.
                ($"UPDATE {linkTable} SET {Col("State")} = 'Approved', {Col("Checker")} = 'b', {Col("DecidedAtUtc")} = {now}, {Col("EndRequestId")} = '{otherEnd}', {Col("EndedAtUtc")} = {now} WHERE {Col("Id")} = '{waiting}'",
                    "ended only after it was approved"),
                ($"INSERT INTO {linkTable} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("EvidenceNote")}, {Col("ProposedAtUtc")}, {Col("State")}, {Col("Checker")}, {Col("DecidedAtUtc")}, {Col("EndRequestId")}, {Col("EndedAtUtc")}, "
                    + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) VALUES ('{Guid.CreateVersion7()}', '{third}', 'forge-d-{tag}', 'a', 'r', 'n', {old}, 'Approved', 'b', {old}, '{otherEnd}', {now}, {now}, 'x', {now}, 'x', 1)",
                    "start as Proposed and not ended"),
            })
            {
                (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldContain(guard, Case.Sensitive, sql);
            }

            (await identity.PersonLinkRequests.AsNoTracking().Where(r => r.Id == link).Select(r => r.EndedAtUtc).SingleAsync(Ct)).ShouldBeNull("the link is still in force");
        }
    }

    [Fact]
    public async Task ASubmissionWhoseLinkChangedWhileItWasRoutedIsRefusedAndNothingIsSaved()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var requester = $"req-{tag}";
        var route = new FixedMatrix(Route(Stage("EntitlementOwner")));

        // The beneficiary's link, then the requester's, read as one link before naming and routing and as another after.
        foreach (var (actor, changing, forOthers) in new[] { (world.Beneficiary, world.Beneficiary, false), (requester, requester, true) })
        {
            await using (var scope = Service(actor, route, forOthers: forOthers, links: new ChangingLinks(changing)))
            {
                (await Should.ThrowAsync<RequestRefusedException>(() => scope.Service.SubmitAsync(new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null), Ct)))
                    .Refusal.ShouldBe(RequestRefusal.LinkChanged, actor);
            }

            await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
            {
                (await audit.Events.AsNoTracking().CountAsync(e => e.Action == RequestAuditActions.Refused && e.ActorId == actor && e.PayloadCanonical.Contains("LinkChanged"), Ct))
                    .ShouldBe(1, $"the refusal is audited: {actor}");
            }
        }

        await using var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString);
        (await request.Items.AsNoTracking().AnyAsync(i => i.Beneficiary == world.Beneficiary, Ct)).ShouldBeFalse("nothing is submitted");
    }

    [Fact]
    public async Task ALinkIsMadeByTwoOtherPeopleNeverChangesAndIsGuardedByTheDatabase()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var (_, key) = await PublishAttributeAsync(source);
        var first = await RecordJoinerAsync(source, "e-1", "00123", key, Department, Guid.NewGuid().ToString("N"));
        var second = await RecordJoinerAsync(source, "e-2", "00124", key, Department, Guid.NewGuid().ToString("N"));
        var signIn = $"linked-{tag}";

        // Proposals: not by the person themself, not without the permission.
        await using (var scope = Links(signIn, (signIn, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(first, signIn, "Me", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        }

        await using (var scope = Links("nobody"))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(first, signIn, "x", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.NotAllowed);
        }

        Guid request;
        await using (var scope = Links(LinkMaker))
        {
            request = (await scope.Service.ProposeAsync(first, signIn, "New joiner", LinkEvidence, Ct)).Id;
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(second, signIn, "x", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.AlreadyPending);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveAsync(request, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.MakerCannotDecide);
        }

        await using (var scope = Links(signIn, (signIn, AccessActions.PeopleApproveLink), (LinkMaker, AccessActions.PeopleLink)))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ApproveAsync(request, null, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SelfLink);
        }

        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.ApproveAsync(request, "Matches HR", Ct)).State.ShouldBe("Approved");
        }

        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            var links = new PersonLinks(identity);
            (await links.FindPersonAsync(signIn, Ct)).ShouldBe(first);
            (await links.FindSignInAsync(first, Ct)).ShouldBe(signIn);
            (await links.FindPersonAsync(signIn.ToUpperInvariant(), Ct)).ShouldBeNull("sign-in ids match exactly");
            (await links.FindSignInAsync(second, Ct)).ShouldBeNull();
        }

        // A link never changes: neither side can be linked again.
        await using (var scope = Links(LinkMaker))
        {
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(first, $"other-{tag}", "x", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.PersonAlreadyLinked);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(second, signIn, "x", LinkEvidence, Ct))).Refusal.ShouldBe(PersonLinkRefusal.SignInAlreadyLinked);
            (await Should.ThrowAsync<PersonLinkRefusedException>(() => scope.Service.ProposeAsync(second, IAM.Modules.Provisioning.Infrastructure.Items.BirthrightDecider.Owner(first), "x", LinkEvidence, Ct))).Refusal
                .ShouldBe(PersonLinkRefusal.InvalidSignInId, "an HR person's own owner id is never a sign-in id");
        }

        (await AuditCountAsync(first.ToString(), PersonLinkAuditActions.Refused, "Denied")).ShouldBeGreaterThanOrEqualTo(4);

        // The database refuses what the service would.
        var now = IsSqlServer ? "SYSDATETIMEOFFSET()" : "now()";
        string Insert(Guid person, string state, string sign, string maker, string? checker) =>
            $"INSERT INTO {IdentityTable("PersonLinkRequest")} ({Col("Id")}, {Col("PersonId")}, {Col("SignInId")}, {Col("Maker")}, {Col("Reason")}, {Col("EvidenceNote")}, {Col("ProposedAtUtc")}, {Col("State")}, {Col("Checker")}, {Col("DecidedAtUtc")}, "
            + $"{Col("CreatedAtUtc")}, {Col("CreatedBy")}, {Col("ModifiedAtUtc")}, {Col("ModifiedBy")}, {Col("Version")}) VALUES ('{Guid.CreateVersion7()}', '{person}', '{sign}', '{maker}', 'r', 'n', {now}, '{state}', "
            + $"{(checker is null ? "NULL" : $"'{checker}'")}, {(checker is null ? "NULL" : now)}, {now}, 'x', {now}, 'x', 1)";
        foreach (var sql in new[]
        {
            $"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("SignInId")} = 'mallory' WHERE {Col("Id")} = '{request}'",
            $"UPDATE {IdentityTable("PersonLinkRequest")} SET {Col("State")} = 'Rejected', {Col("DecisionReason")} = 'x' WHERE {Col("Id")} = '{request}'",
            $"DELETE FROM {IdentityTable("PersonLinkRequest")} WHERE {Col("Id")} = '{request}'",
            Insert(first, "Approved", $"again-{tag}", "a", "b"),
            Insert(second, "Approved", signIn, "a", "b"),
            Insert(second, "Proposed", "same", "same", null),
            Insert(second, "Approved", $"self-{tag}", "a", $"self-{tag}"),
            Insert(second, "Approved", $"one-{tag}", "a", "a"),
            Insert(second, "Approved", $"PERSON:{first}", "a", "b"),
            Insert(second, "Proposed", "system:provisioning", "a", null),
        })
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.IdentityAppConnectionString, sql, Ct), sql)).Message.ShouldMatch(
                "(?i)(DL-116|CK_PersonLinkRequest|ck_person_link_request|UX_PersonLinkRequest|ux_person_link_request|duplicate key|unique)", sql);
        }

        // Anonymised, the person's link is never answered again.
        await AnonymiseAsync(first);
        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            (await new PersonLinks(identity).FindPersonAsync(signIn, Ct)).ShouldBeNull();
            (await new LinkedPersonAttributeSource(new PersonLinks(identity), Registry(identity)).FindAsync(signIn, Ct)).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task AnApprovedItemIsBlockedWhenAConflictAppearedBeforeItIsProvisioned()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];

        // Both approved with no rule: the reports access is planned (held from then on), the readers access not yet.
        var reports = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.ServiceAllowed, null, "Service", $"svc-{tag}", null));
        var readers = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.Standard, world.Primary, null, null, null));
        (await HandleAsync(world, await WorkflowEnvelopeAsync(reports, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(reports)).Item.State.ShouldBe(ProvisioningState.Planned);

        // A rule is approved in between: the readers access is checked again before it is planned, and blocked for a person.
        await SodRuleAsync(world.Standard, world.ServiceAllowed);
        (await HandleAsync(world, await WorkflowEnvelopeAsync(readers, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(readers)).Item.ShouldSatisfyAllConditions(i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Problem.ShouldBe(nameof(BlockReason.SodConflict)));
    }

    [Fact]
    public async Task ABirthrightItemIsBlockedByAccessTheSignInIdGotBeforeTheLink()
    {
        var world = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"pilot_{tag}";
        var correlation = Guid.NewGuid().ToString("N");

        // Requested and approved while the sign-in id was linked to nobody: the reports access is planned, so held from then on.
        var reports = await ApprovedAsync(world, new SubmitItem(world.Beneficiary, world.ServiceAllowed, null, "Service", $"svc-{tag}", null));
        (await HandleAsync(world, await WorkflowEnvelopeAsync(reports, ApprovalAuthorized.MessageType))).ShouldBe(IAM.BuildingBlocks.Messaging.MessageOutcome.Processed);
        (await PlannedAsync(reports)).Item.State.ShouldBe(ProvisioningState.Planned);

        // Then the HR joiner is linked to that sign-in id, a rule makes readers and reports a conflict, and the readers birthright is due.
        var (_, key) = await PublishAttributeAsync(source);
        var person = await RecordJoinerAsync(source, "e-1", EmployeeId, key, Department, correlation);
        await LinkAsync(person, world.Beneficiary);
        await SodRuleAsync(world.Standard, world.ServiceAllowed);
        var plans = new PilotPlans();
        var grant = await plans.GrantAsync(db.Provider, db.CatalogAppConnectionString, person, source, world.Standard, correlation);

        // Nobody requests for an HR person's own owner id: it is never a sign-in id (DL-116).
        await using (var scope = Service(world.Beneficiary, new FixedMatrix(null)))
        {
            await Should.ThrowAsync<RequestRejectedException>(() => scope.Service.SubmitAsync(new SubmitItem(IAM.Modules.Provisioning.Infrastructure.Items.BirthrightDecider.Owner(person), world.Standard, null, null, null, null), Ct));
        }

        // Birthright needs no approval only after SoD (CLAUDE.md rule 1): the item is blocked for a person, never planned.
        (await TakeBirthrightAsync(world, plans, grant.PlanItemId)).ShouldBeTrue();
        (await PlannedAsync(grant.PlanItemId)).Item.ShouldSatisfyAllConditions(
            i => i.State.ShouldBe(ProvisioningState.Blocked), i => i.Basis.ShouldBe(ProvisioningBasis.Birthright), i => i.Problem.ShouldBe(nameof(BlockReason.SodConflict)));
    }

    [Fact]
    public async Task TheApisLifecycleLoginReadsPlansAndEventsAndWritesNothing()
    {
        await using (var lifecycle = TestSupport.CreateLifecycle(db.Provider, db.LifecycleReaderConnectionString))
        {
            (await new JoinerPlanItems(lifecycle).ListForPersonAsync(Guid.CreateVersion7(), Ct)).ShouldBeEmpty();
            (await new LifecycleTraceRoots(lifecycle).CorrelationIdsAsync(Guid.CreateVersion7(), 10, Ct)).ShouldBeEmpty();
        }

        string Table(string name) => IsSqlServer ? $"[lifecycle].[{name}]" : $"lifecycle.{IamModelConventions.ToSnakeCase(name)}";
        foreach (var sql in new[]
        {
            $"DELETE FROM {Table("JoinerPlanItem")} WHERE 1 = 0",
            $"UPDATE {Table("JoinerPlan")} SET {Col("CorrelationId")} = {Col("CorrelationId")} WHERE 1 = 0",
            $"DELETE FROM {Table("HrEvent")} WHERE 1 = 0",
            $"SELECT COUNT(*) FROM {Table("AnonymisedEmployee")}",
        })
        {
            (await Should.ThrowAsync<Exception>(() => db.ExecuteAsync(db.LifecycleReaderConnectionString, sql, Ct), sql)).Message.ShouldMatch("(?i)(permission|denied)", sql);
        }

        // The script never turns a writing login into the API's reader (it would keep its write rights), and refuses before it changes
        // anything: the module login still signs in with its own password afterwards.
        (await Should.ThrowAsync<Exception>(() => db.GrantLifecycleReaderToModuleLoginAsync(Ct))).Message.ShouldContain("dedicated reader login");
        (await db.ScalarAsync(db.LifecycleAppConnectionString, "SELECT 1", Ct)).ShouldNotBeNull("the module login keeps its password");

        // Nor any other login that can do more than read (DL-116i, DL-116k); each keeps its password.
        string[][] cases = IsSqlServer
            ? [
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "CREATE USER [{L}_u] FOR LOGIN [{L}]", "ALTER ROLE [db_datawriter] ADD MEMBER [{L}_u]"],
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "CREATE USER [{L}_u] FOR LOGIN [{L}]"],
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "CREATE USER [{L}] FOR LOGIN [{L}]", "ALTER ROLE [db_datawriter] ADD MEMBER [{L}]"],
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "CREATE USER [{L}] FOR LOGIN [{L}]", "GRANT INSERT ON [lifecycle].[HrEvent] TO [{L}]"],
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "CREATE USER [{L}] FOR LOGIN [{L}]", "CREATE ROLE [{L}_r] AUTHORIZATION [{L}]"],
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "EXEC master.sys.sp_executesql N'GRANT VIEW SERVER STATE TO [{L}]'"],
                ["CREATE LOGIN [{L}] WITH PASSWORD = '{P}'", "CREATE USER [{L}] FOR LOGIN [{L}]", "GRANT CONNECT TO [{L}] WITH GRANT OPTION"],
            ]
            : [
                ["CREATE ROLE {L} LOGIN PASSWORD '{P}'", "GRANT CONNECT ON DATABASE \"{D}\" TO {L}", "GRANT USAGE ON SCHEMA lifecycle TO {L}", "GRANT INSERT ON lifecycle.hr_event TO {L}"],
                ["CREATE ROLE {L} LOGIN CREATEROLE PASSWORD '{P}'", "GRANT CONNECT ON DATABASE \"{D}\" TO {L}"],
                ["CREATE ROLE {L} LOGIN PASSWORD '{P}'", "GRANT CONNECT ON DATABASE \"{D}\" TO {L}", "GRANT pg_write_all_data TO {L}"],
                ["CREATE ROLE {L} LOGIN PASSWORD '{P}'", "GRANT CONNECT ON DATABASE \"{D}\" TO {L}", "GRANT UPDATE (id) ON lifecycle.hr_event TO {L}"],
                ["CREATE ROLE {L} LOGIN PASSWORD '{P}'", "GRANT CONNECT ON DATABASE \"{D}\" TO {L}", "GRANT SELECT ON lifecycle.hr_event TO {L} WITH GRANT OPTION"],
                ["CREATE ROLE {L} LOGIN PASSWORD '{P}'", "GRANT CONNECT ON DATABASE \"{D}\" TO {L}", "ALTER DEFAULT PRIVILEGES IN SCHEMA lifecycle GRANT INSERT ON TABLES TO {L}"],
            ];
        foreach (var statements in cases)
        {
            var (login, connection) = await db.CreateTestLoginAsync(statements, Ct);
            try
            {
                var because = string.Join("; ", statements);
                (await Should.ThrowAsync<Exception>(() => db.GrantLifecycleReaderToAsync(login, Ct), because)).Message.ShouldContain("dedicated reader login", Case.Sensitive, because);
                // Signing in proves the password; on SQL Server through master, since some of these logins have no user in this database.
                var signIn = IsSqlServer ? new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection) { InitialCatalog = "master" }.ConnectionString : connection;
                (await db.ScalarAsync(signIn, "SELECT 1", Ct)).ShouldNotBeNull($"the refused login keeps its password: {because}");
            }
            finally
            {
                await db.DropTestLoginAsync(login, Ct);
            }
        }

        if (IsSqlServer)
        {
            // A database principal that only shares the name (here a user without a login) never receives the grants, and no login is made.
            var (named, _) = await db.CreateTestLoginAsync(["CREATE USER [{L}] WITHOUT LOGIN"], Ct);
            try
            {
                (await Should.ThrowAsync<Exception>(() => db.GrantLifecycleReaderToAsync(named, Ct))).Message.ShouldContain("dedicated reader login");
                (await db.ScalarAsync(db.AdminConnectionString, $"SELECT COUNT(*) FROM sys.server_principals WHERE name = N'{named}'", Ct)).ShouldBe(0, "read as administrator: a login sees only itself");
            }
            finally
            {
                await db.DropTestLoginAsync(named, Ct);
            }
        }

        // Passwords of 16 to 128 characters only, trailing spaces counted; a refused run leaves the reader's own password alone.
        foreach (var password in new[] { new string('a', 15), new string('a', 129), new string('a', 128) + " " })
        {
            (await Should.ThrowAsync<Exception>(() => db.GrantLifecycleReaderToAsync(ParityDatabase.LifecycleReaderLogin, Ct, password), $"length {password.Length}"))
                .Message.ShouldContain("16 to 128 characters", Case.Sensitive, $"length {password.Length}");
        }

        if (!IsSqlServer)
        {
            // PostgreSQL only: a reserved pg_ name, and a password PostgreSQL would store as a hash nobody can sign in with.
            (await Should.ThrowAsync<Exception>(() => db.GrantLifecycleReaderToAsync("pg_lifecycle_reader", Ct))).Message.ShouldContain("Invalid Lifecycle reader login name");
            (await Should.ThrowAsync<Exception>(() => db.GrantLifecycleReaderToAsync(ParityDatabase.LifecycleReaderLogin, Ct, "md5" + new string('0', 32))))
                .Message.ShouldContain("must not look like a password hash");
        }

        (await db.ScalarAsync(db.LifecycleReaderConnectionString, "SELECT 1", Ct)).ShouldNotBeNull("the reader keeps its password");
    }

    [Fact]
    public async Task AMalformedHrOwnerIdIsTooMuchToJudge()
    {
        var conflicts = Conflicts();
        foreach (var owner in new[] { "person:not-a-guid", "person:" + Guid.CreateVersion7().ToString("N") })
        {
            var check = await conflicts.CheckAsync(owner, Guid.CreateVersion7(), [], null, Ct);
            check.ShouldSatisfyAllConditions(c => c.TooMuchToJudge.ShouldBeTrue(owner), c => c.Conflicts.ShouldBeTrue("fails closed"));
        }
    }

    // ---- Pilot helpers -----------------------------------------------------------------------------------------------------

    private string IdentityTable(string name) => IsSqlServer ? $"[identity].[{name}]" : $"identity.{IamModelConventions.ToSnakeCase(name)}";

    private PersonRegistry Registry(IdentityDbContext identity) =>
        new(identity, new AttributeCatalogReader(identity), new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor("system:hr"),
            new AuditActionCatalog(PersonAuditActions.All.Select(a => new AuditActionRegistration(a)))), TimeProvider.System);

    /// <summary>Publishes a Code attribute about the person from the source, with a second person (DL-064).</summary>
    private async Task<(Guid Id, string Key)> PublishAttributeAsync(string source, string sensitivity = "Internal")
    {
        var key = $"department_{Guid.NewGuid().ToString("N")[..8]}";
        var permissions = new Grants((AttributeAuthor, AttributeAuditActions.ManageAction), (AttributeChecker, AttributeAuditActions.ApproveAction));
        AttributeCatalogAdministrationService Catalog(IdentityDbContext context, string actor) => new(
            context,
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(AttributeAuditActions.All.Select(a => new AuditActionRegistration(a)))),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions);

        Guid id;
        AttributePublishRequestView proposed;
        await using (var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(AttributeAuthor))))
        {
            var author = Catalog(context, AttributeAuthor);
            await author.RegisterAsync(new RegisterAttributeRequest(key, new AttributeDraftRequest("department", "Code", "Beneficiary", source, sensitivity, "None", 1440, 8, ["Equals"])), Ct);
            id = await context.AttributeDefinitions.Where(d => d.Key == key).Select(d => d.Id).SingleAsync(Ct);
            proposed = await author.ProposePublishAsync(id, "Publish", Ct);
        }

        await using (var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(AttributeChecker))))
        {
            await Catalog(context, AttributeChecker).ApprovePublishAsync(proposed.Id, proposed.ContentHash, null, Ct);
        }

        return (id, key);
    }

    /// <summary>Records a joiner through Identity's registry, as the HR worker does (DL-111).</summary>
    private async Task<Guid> RecordJoinerAsync(string source, string eventId, string employeeId, string key, string value, string correlation)
    {
        await using var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:hr")));
        var outcome = await Registry(identity).RecordJoinerAsync(new HrJoiner(
            source, eventId, employeeId, DateOnly.FromDateTime(DateTime.UtcNow), DateTimeOffset.UtcNow.AddMinutes(-5), new Dictionary<string, string?> { [key] = value },
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(eventId + source))), correlation), Ct);
        outcome.Status.ShouldBe(JoinerOutcomes.Recorded, outcome.Code);
        return outcome.PersonId!.Value;
    }

    private async Task LinkAsync(Guid person, string signIn)
    {
        Guid request;
        await using (var scope = Links(LinkMaker))
        {
            request = (await scope.Service.ProposeAsync(person, signIn, "New joiner", LinkEvidence, Ct)).Id;
        }

        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.ApproveAsync(request, null, Ct)).State.ShouldBe("Approved");
        }
    }

    private async Task<Guid> ActiveLinkAsync(string signIn)
    {
        await using var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString);
        return await identity.PersonLinkRequests.AsNoTracking()
            .Where(r => r.SignInId == signIn && r.State == "Approved" && r.EndedAtUtc == null).Select(r => r.Id).SingleAsync(Ct);
    }

    private async Task EndLinkAsync(Guid link)
    {
        Guid end;
        await using (var scope = Links(LinkMaker))
        {
            end = (await scope.Service.ProposeEndAsync(link, "Linked in error", Ct)).Id;
        }

        await using (var scope = Links(LinkChecker))
        {
            (await scope.Service.ApproveEndAsync(end, null, Ct)).State.ShouldBe("Approved");
        }
    }

    private Scoped<PersonLinkService> Links(string actor, params (string Person, string Action)[] grants) => Links(actor, PersonLinkEvidenceSettings.None, grants);

    private Scoped<PersonLinkService> Links(string actor, PersonLinkEvidenceSettings evidence, params (string Person, string Action)[] grants)
    {
        var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(PersonLinkAuditActions.All.Select(a => new AuditActionRegistration(a))));
        var permissions = grants.Length > 0 ? new Grants(grants) : new Grants((LinkMaker, AccessActions.PeopleLink), (LinkChecker, AccessActions.PeopleApproveLink));
        return new(new PersonLinkService(context, writer, TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions,
            new PersonRegistry(context, new AttributeCatalogReader(context), writer, TimeProvider.System), evidence, new AttributeCatalogReader(context)), [context]);
    }

    private async Task AnonymiseAsync(Guid person)
    {
        PersonAnonymisationService Service(IdentityDbContext context, string actor) => new(
            context,
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(PersonAnonymisationAuditActions.All.Select(a => new AuditActionRegistration(a)))),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor),
            new Grants(("pilot-anon-a", AccessActions.PeopleAnonymise), ("pilot-anon-b", AccessActions.PeopleApproveAnonymisation)), TestAudit.Trail(db));
        Guid request;
        await using (var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("pilot-anon-a"))))
        {
            request = (await Service(context, "pilot-anon-a").ProposeAsync(person, "Data subject request", Ct)).Id;
        }

        await using (var context = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("pilot-anon-b"))))
        {
            await Service(context, "pilot-anon-b").ApproveAsync(request, true, null, Ct);
        }
    }

    /// <summary>An active SoD rule between two entitlements, made by one person and approved by another (DL-112). Returns the rule id.</summary>
    private async Task<Guid> SodRuleAsync(Guid first, Guid second)
    {
        var permissions = new Grants((SodAuthor, AccessActions.SodManage), (SodAuthor, AccessActions.SodRead), (SodChecker, AccessActions.SodApprove), (SodChecker, AccessActions.SodRead));
        SodRuleService Service(Modules.Policy.Infrastructure.Persistence.PolicyDbContext context, Modules.Catalog.Infrastructure.Persistence.CatalogDbContext catalog, string actor) => new(
            context,
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(PolicyChangeAuditActions.All.Select(a => new AuditActionRegistration(a)))),
            TimeProvider.System, TestSupport.ProviderFor(db.Provider), new FixedActor(actor), permissions, new EntitlementDirectory(catalog));

        Modules.Policy.Application.Changes.SodChangeRequestView proposed;
        await using (var context = TestSupport.CreatePolicy(db.Provider, db.PolicyAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(SodAuthor))))
        await using (var catalog = TestSupport.CreateCatalog(db.Provider, db.CatalogAppConnectionString))
        {
            proposed = await Service(context, catalog, SodAuthor).ProposeCreateAsync($"sod_{Guid.NewGuid():N}", "Readers and reports", first, second, "Pilot control", Ct);
        }

        await using (var context = TestSupport.CreatePolicy(db.Provider, db.PolicyAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(SodChecker))))
        await using (var catalog = TestSupport.CreateCatalog(db.Provider, db.CatalogAppConnectionString))
        {
            await Service(context, catalog, SodChecker).ApproveAsync(proposed.Id, proposed.ContentHash, null, Ct);
        }

        return proposed.RuleId;
    }

    private async Task<string> TechnicalNameAsync(Guid entitlement)
    {
        await using var catalog = TestSupport.CreateCatalog(db.Provider, db.CatalogAppConnectionString);
        return (await new EntitlementDirectory(catalog).FindRequestableAsync(entitlement, Ct)).ShouldNotBeNull().TechnicalName;
    }

    /// <summary>The birthright decider with each module's own login: the given plan and classification, everything else real.</summary>
    private (BirthrightDecider Decider, IAsyncDisposable[] Contexts) BirthrightDecider(World world, PilotPlans plans, string tag)
    {
        var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString);
        var catalog = TestSupport.CreateCatalog(db.Provider, db.CatalogAppConnectionString);
        var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor("system:provisioning")));
        var decider = new BirthrightDecider(plans, Registry(identity), plans, new EntitlementDirectory(catalog), new AccountDirectory(accounts), AccountRecorder(accounts),
            new PilotNaming(tag), new ConnectorBindings(Bound(world)), new PersonLinks(identity), Conflicts(), new AccountReviewGate(accounts, new PersonLinks(identity), ProvisioningTimes.AsRecorded, TestAudit.Trail(db)), LinkIntegrity());
        return (decider, [identity, catalog, accounts]);
    }

    private async Task<bool> TakeBirthrightAsync(World world, PilotPlans plans, Guid planItemId)
    {
        const string actor = "system:provisioning";
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        var (decider, contexts) = BirthrightDecider(world, plans, plans.Tag);
        try
        {
            var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(ProvisioningAuditActions.All.Select(a => new AuditActionRegistration(a))));
            return await new BirthrightIntake(context, plans, decider, writer, TimeProvider.System, BirthrightIntakeSettings.Create(null, null, null), TestSupport.ProviderFor(db.Provider))
                .TakeAsync(planItemId, UtcMicrosecondConverter.TruncateToMicroseconds(DateTimeOffset.UtcNow), Ct);
        }
        finally
        {
            foreach (var c in contexts)
            {
                await c.DisposeAsync();
            }
        }
    }

    private async Task<bool> RunBirthrightAsync(World world, PilotPlans plans, Guid itemId, IProvisioningTarget target)
    {
        const string actor = "system:provisioning";
        await using var context = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        await using var accounts = TestSupport.CreateAccount(db.Provider, db.AccountAppConnectionString, new AuditingSaveChangesInterceptor(TimeProvider.System, new FixedActor(actor)));
        await using var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        await using var workflow = TestSupport.CreateWorkflow(db.Provider, db.WorkflowAppConnectionString);
        await using var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString);
        await using var catalog = TestSupport.CreateCatalog(db.Provider, db.CatalogAppConnectionString);
        var (birthright, contexts) = BirthrightDecider(world, plans, plans.Tag);
        try
        {
            var decider = new ProvisioningDecider(new ApprovalIntegrityCheck(workflow, TestAudit.Trail(audit), new SamePersonRule(PersonLinkReader())), new RequestItemSource(request), new EntitlementDirectory(catalog),
                new AccountDirectory(accounts), AccountRecorder(accounts), new ConnectorBindings(Bound(world)), Conflicts(), PersonLinkReader(), ReviewGate(accounts), LinkIntegrity(), birthright);
            var writer = new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog(ProvisioningAuditActions.All.Select(a => new AuditActionRegistration(a))));
            var runner = new ProvisioningRunner(
                context, writer, TestAudit.Trail(audit), TimeProvider.System, new Targets(target), AccountRecorder(accounts), new AccountDirectory(accounts),
                new ConnectorBindings(Bound(world)), decider, new ProvisioningRunnerSettings(batchSize: 10, leaseSeconds: 60, maxAttempts: 3, retryDelaySeconds: 30),
                TestSupport.ProviderFor(db.Provider), Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisioningRunner>.Instance);
            return await runner.RunItemAsync(itemId, Ct);
        }
        finally
        {
            foreach (var c in contexts)
            {
                await c.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// The audit traces read with the audit reader login, following each module's records of the person; each read is recorded through
    /// the Administration login (DL-117) unless the test gives its own recorder.
    /// </summary>
    private Scoped<AuditTraceService> Traces(string actor, IAuditTraceReadRecorder? recorder = null)
    {
        var administration = TestSupport.CreateAdministration(db.Provider, db.AdministrationAppConnectionString);
        recorder ??= new IAM.Modules.Administration.Infrastructure.Access.AuditTraceReadRecorder(administration,
            new AuditWriter(TestAudit.Keyring, TestSupport.ProviderFor(db.Provider), TimeProvider.System, new FixedActor(actor), new AuditActionCatalog([new AuditActionRegistration(IAuditTraceReadRecorder.Action)])),
            TimeProvider.System);
        var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString);
        var lifecycle = TestSupport.CreateLifecycle(db.Provider, db.LifecycleReaderConnectionString);
        var request = TestSupport.CreateRequest(db.Provider, db.RequestAppConnectionString);
        var provisioning = TestSupport.CreateProvisioning(db.Provider, db.ProvisioningAppConnectionString);
        var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString);
        var links = new PersonLinks(identity);
        IPersonTraceRoots[] roots = [new LifecycleTraceRoots(lifecycle), new RequestTraceRoots(request, links), new ProvisioningTraceRoots(provisioning, links)];
        return new(new AuditTraceService(audit, roots, new FixedActor(actor), new Grants((Auditor, AccessActions.AuditTraceRead)), recorder, TestAudit.Keyring), [audit, lifecycle, request, provisioning, identity, administration]);
    }

    private sealed class NoLink : IPersonLinks
    {
        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonLinkWindow>>([]);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);


        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EndedPersonLink>>([]);
    }

    private sealed class Linked(Guid person, string signIn) : IPersonLinks
    {
        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(signInId == signIn ? person : null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(personId == person ? signIn : null);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PersonLinkWindow>>(personId == person ? [new(signIn, DateTimeOffset.MinValue, null)] : []);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);


        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EndedPersonLink>>([]);
    }

    /// <summary>A sign-in id whose link id reads one way the first time and another the next, as if it changed mid-submission.</summary>
    private sealed class ChangingLinks(string signIn) : IPersonLinks
    {
        private readonly Guid _first = Guid.CreateVersion7();
        private readonly Guid _second = Guid.CreateVersion7();
        private int _reads;

        public Task<Guid?> FindPersonAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<string?> FindSignInAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<PersonLinkWindow>> LinkHistoryAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PersonLinkWindow>>([]);

        public Task<Guid?> FindLinkIdAsync(string signInId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(signInId == signIn ? (Interlocked.Increment(ref _reads) == 1 ? _first : _second) : null);

        public Task<bool> HasEndedAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<DateTimeOffset?> LastEndedAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<DateTimeOffset?>(null);


        public Task<Guid?> LinkPersonAsync(Guid linkId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<Guid?> FindLinkOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> PeopleOfSignInAsync(string signInId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<string>> SignInIdsOfPersonAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> EndedSignInIdsAsync(Guid personId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<EndedPersonLink>> EndedLinksAsync(string signInId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EndedPersonLink>>([]);
    }

    private sealed class FixedRoots(IReadOnlyList<string> ids) : IPersonTraceRoots
    {
        public Task<IReadOnlyList<string>> CorrelationIdsAsync(Guid personId, int max, CancellationToken cancellationToken) => Task.FromResult(ids);
    }

    private sealed class NoRecorder : IAuditTraceReadRecorder
    {
        public Task RecordAsync(AuditTraceRead read, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FailingRecorder : IAuditTraceReadRecorder
    {
        public Task RecordAsync(AuditTraceRead read, CancellationToken cancellationToken) => throw new InvalidOperationException("The audit store is not available.");
    }

    private sealed class Scoped<T>(T service, IAsyncDisposable[] contexts) : IAsyncDisposable
    {
        public T Service { get; } = service;

        public async ValueTask DisposeAsync()
        {
            foreach (var c in contexts)
            {
                await c.DisposeAsync();
            }
        }
    }

    /// <summary>Routes only when the beneficiary's HR value for the attribute is the expected one (the matrix engine has its own tests).</summary>
    private sealed class HrMatrix(Guid attribute, string value, IReadOnlyList<MatrixRouteStage> route) : IApprovalMatrix
    {
        public Task<MatrixSelection> SelectAsync(IReadOnlyList<MatrixFact> facts, DateTimeOffset asOfUtc, CancellationToken cancellationToken) =>
            new FixedMatrix(facts.Any(f => f.Subject == "Beneficiary" && f.AttributeId == attribute && f.Value == value) ? route : null).SelectAsync(facts, asOfUtc, cancellationToken);
    }

    /// <summary>A naming rule that names the joiner's account from their tag.</summary>
    private sealed class PilotNaming(string tag) : IAccountNaming
    {
        public static string Name(string tag) => $"jd.{tag}";

        public Task<ProposedAccountName> ProposeAsync(Guid applicationId, string accountType, IReadOnlyDictionary<string, string?> attributes, CancellationToken cancellationToken) =>
            Task.FromResult(new ProposedAccountName(Name(tag), null, 1, new string('d', 64)));
    }

    /// <summary>The joiner plan item (Lifecycle, DL-114) and its classification now (Policy, DL-114): given, as in the slice 10.4 tests.</summary>
    private sealed class PilotPlans : IJoinerPlanItems, IBirthrightEvaluator
    {
        private readonly List<JoinerPlanGrant> _grants = [];

        public string Tag { get; private set; } = string.Empty;

        public async Task<JoinerPlanGrant> GrantAsync(DatabaseProvider provider, string catalogConnection, Guid person, string source, Guid entitlement, string correlation)
        {
            Tag = source["pilot_".Length..];
            await using var catalog = TestSupport.CreateCatalog(provider, catalogConnection);
            var current = (await new EntitlementDirectory(catalog).FindRequestableAsync(entitlement, Ct)).ShouldNotBeNull();
            var grant = new JoinerPlanGrant(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), person, source, correlation,
                Guid.CreateVersion7(), "pilot", Guid.CreateVersion7(), 1, new string('a', 64), new string('b', 64), entitlement, current.VersionNumber, current.ContentHash,
                BirthrightClassifications.BirthrightAuto, DateOnly.FromDateTime(DateTime.UtcNow));
            _grants.Add(grant);
            return grant;
        }

        public Task<JoinerPlanGrant?> FindAsync(Guid planItemId, CancellationToken cancellationToken) => Task.FromResult(_grants.SingleOrDefault(g => g.PlanItemId == planItemId));

        public Task<IReadOnlyList<JoinerPlanGrant>> ListDueAsync(DateOnly firstDate, DateOnly lastDate, int skip, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JoinerPlanGrant>>([.. _grants.Skip(skip).Take(limit)]);

        public Task<IReadOnlyList<JoinerPlanGrant>> ListForPersonAsync(Guid personId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JoinerPlanGrant>>([.. _grants.Where(g => g.PersonId == personId)]);

        public Task<IReadOnlyList<BirthrightGrantDecision>> EvaluateJoinerAsync(IReadOnlyList<JoinerFact> facts, DateTimeOffset asOfUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BirthrightGrantDecision>>([.. _grants.Select(g => new BirthrightGrantDecision(
                g.PolicyId, g.PolicyKey, g.PolicyVersionId, g.PolicyVersionNumber, g.PolicyContentHash, g.PolicyCompiledHash, g.EntitlementId, g.EntitlementVersion, g.EntitlementContentHash,
                BirthrightClassifications.BirthrightAuto, null, null, null, "{}"))]);
    }
}
