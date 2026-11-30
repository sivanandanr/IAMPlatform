using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Policy.Domain.Birthright;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Domain.Rules;
using IAM.Modules.Policy.Domain.Sod;
using Shouldly;
using static IAM.Policy.Tests.Fixtures;

namespace IAM.Policy.Tests;

/// <summary>Birthright policies and SoD rules without a database (DL-112, IAM-FR-001A, IAM-FR-018, CLAUDE.md rules 1, 3, 4 and 8).</summary>
public sealed class BirthrightAndSodTests
{
    private const string Author = "author";
    private const string Checker = "checker";
    private static readonly Guid Email = Id(201);
    private static readonly Guid Vpn = Id(202);
    private static readonly string HashA = new('a', 64);
    private static readonly string HashC = new('c', 64);

    internal static string Grant(Guid id, int version = 1, string? hash = null) =>
        $$"""{"entitlementId":"{{id:D}}","entitlementVersion":{{version}},"entitlementContentHash":"{{hash ?? new string('a', 64)}}"}""";

    internal static string Policy(string? condition = null, string grants = "", string owner = """{"kind":"Workgroup","id":"iam_ops"}""", string from = "null", string to = "null", string name = "Standard joiner") =>
        $$"""{"name":"{{name}}","owner":{{owner}},"lifecycleEvent":"Joiner","effectiveFromUtc":{{from}},"effectiveToUtc":{{to}},"condition":{{condition ?? Doc(Cond(Company, "Equals", "0100"))}},"grants":[{{(grants.Length == 0 ? Grant(Email) : grants)}}]}""";

    [Fact]
    public void ADocumentReadsStrictlyAndItsStoredFormRoundTrips()
    {
        var document = BirthrightDocuments.Parse(Policy(grants: Grant(Email) + "," + Grant(Vpn, 3, HashC)));
        document.Grants.Select(g => (g.EntitlementId, g.EntitlementVersion)).ShouldBe([(Email, 1), (Vpn, 3)]);
        var stored = BirthrightDocuments.ToStored(document);
        BirthrightDocuments.ToStored(BirthrightDocuments.Parse(stored)).ShouldBe(stored);
        BirthrightDocuments.ComputeContentHash("standard", 1, stored).ShouldNotBe(BirthrightDocuments.ComputeContentHash("other", 1, stored), "the key is part of the hash");
        BirthrightDocuments.ComputeContentHash("standard", 1, stored).ShouldNotBe(BirthrightDocuments.ComputeContentHash("standard", 2, stored));
    }

    [Theory]
    [InlineData("""{"name":"x","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"effectiveToUtc":null,"condition":{},"grants":[],"status":"Active"}""")]
    [InlineData("""{"name":"x","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"condition":{},"grants":[]}""")]
    [InlineData("""{"name":"x","name":"y","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"effectiveToUtc":null,"condition":{},"grants":[]}""")]
    [InlineData("""{"name":"x","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Leaver","effectiveFromUtc":null,"effectiveToUtc":null,"condition":{},"grants":[]}""")]
    [InlineData("""{"name":"x","owner":{"kind":"Workgroup","id":"iam_ops","approved":true},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"effectiveToUtc":null,"condition":{},"grants":[]}""")]
    [InlineData("""{"name":"x","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Joiner","effectiveFromUtc":"2026-12-01","effectiveToUtc":null,"condition":{},"grants":[]}""")]
    [InlineData("""{"name":"x","owner":{"kind":"Workgroup","id":"iam_ops"},"lifecycleEvent":"Joiner","effectiveFromUtc":null,"effectiveToUtc":null,"condition":"x","grants":[]}""")]
    [InlineData("not json")]
    public void UnknownMissingRepeatedOrMistypedFieldsAreRefused(string json) =>
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.Parse(json));

    [Fact]
    public void GrantsOwnerNameAndPeriodAreChecked()
    {
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.Parse(Policy(grants: Grant(Email) + "," + Grant(Email)))).Field.ShouldBe("grants[1]");
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.Parse(Policy(grants: string.Join(',', Enumerable.Range(300, 51).Select(i => Grant(Id(i))))))).Field.ShouldBe("grants");
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.ToStored(BirthrightDocuments.Parse(Policy(grants: Grant(Email, 0)))));
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.ToStored(BirthrightDocuments.Parse(Policy(grants: Grant(Email, 1, "ABC")))));
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.ToStored(BirthrightDocuments.Parse(Policy(owner: """{"kind":"Workgroup","id":"IAM Ops"}""")))).Field.ShouldBe("owner");
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.ToStored(BirthrightDocuments.Parse(Policy(name: " padded")))).Field.ShouldBe("name");
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.ToStored(BirthrightDocuments.Parse(Policy(from: "\"2026-12-01T00:00:00Z\"", to: "\"2026-12-01T00:00:00Z\"")))).Field.ShouldBe("effectiveToUtc");
        BirthrightDocuments.ToStored(BirthrightDocuments.Parse(Policy(owner: """{"kind":"Person","id":"someone@example.test"}"""))).ShouldContain("Person");
    }

    [Fact]
    public void TheConditionIsTypedStatesWhoIsEligibleAndIsAboutThePerson()
    {
        var compiled = BirthrightDocuments.Compile(Guid.Empty, BirthrightDocuments.Parse(Policy()), Catalog);
        compiled.Policy.Attributes.ShouldHaveSingleItem().AttributeId.ShouldBe(Company.AttributeId);

        // No "any value": a policy names who is eligible (spec K.4 wildcards are refused here).
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.Compile(Guid.Empty, BirthrightDocuments.Parse(Policy(Doc(Any(Company)))), Catalog)).Field.ShouldBe("condition");

        // An attribute about the entitlement, not the person, is refused.
        Should.Throw<PolicyChangeRefusedException>(() => BirthrightDocuments.Compile(Guid.Empty, BirthrightDocuments.Parse(Policy(Doc(Cond(RuleSubject.Entitlement, Entitlement, "Equals", "x")))), Catalog))
            .Refusal.ShouldBe(PolicyChangeRefusal.NotPersonAttribute);

        // Not in the catalog, or free text: refused by the rules engine.
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.Compile(Guid.Empty, BirthrightDocuments.Parse(Policy(Doc(Cond(Company, "Equals", "0100")))), new Dictionary<Guid, AttributeSpec>()));
        Should.Throw<PolicyDocumentRejectedException>(() => BirthrightDocuments.Compile(Guid.Empty, BirthrightDocuments.Parse(Policy(Doc(Cond(Title, "Equals", "Engineer")))), Catalog));

        // The effective period is part of the compiled rule.
        var dated = BirthrightDocuments.Compile(Guid.Empty, BirthrightDocuments.Parse(Policy(from: "\"2026-12-01T00:00:00Z\"")), Catalog);
        dated.Policy.ContentHash.ShouldNotBe(compiled.Policy.ContentHash);
    }

    [Fact]
    public void ASecondPersonWhoNeitherProposedNorWroteItPublishesTheExactDraft()
    {
        var (policy, hash) = Draft();
        var request = BirthrightChangeRequest.ProposePublish(Guid.CreateVersion7(), policy, Author, "Ready", Now);

        Should.Throw<PolicyChangeRefusedException>(() => request.Approve(Author, null, policy, hash, Now)).Refusal.ShouldBe(PolicyChangeRefusal.MakerCannotDecide);

        // Someone else edited the draft and then tried to approve it.
        var (edited, editedHash) = Draft();
        edited.SetDraft(BirthrightDocuments.Parse(Policy(grants: Grant(Vpn))), editedHash, 1, Checker).ShouldBeTrue();
        var editedRequest = BirthrightChangeRequest.ProposePublish(Guid.CreateVersion7(), edited, Author, "Ready", Now);
        Should.Throw<PolicyChangeRefusedException>(() => editedRequest.Approve(Checker, null, edited, editedHash, Now)).Refusal.ShouldBe(PolicyChangeRefusal.MakerCannotDecide);

        // The catalog changed since the proposal.
        Should.Throw<PolicyChangeRefusedException>(() => request.Approve(Checker, null, policy, new string('9', 64), Now)).Refusal.ShouldBe(PolicyChangeRefusal.AttributesChanged);

        request.Approve(Checker, "Checked", policy, hash, Now);
        request.State.ShouldBe(SecondPersonState.Approved);
        policy.CurrentActive.ShouldNotBeNull().ActivatedByRequestId.ShouldBe(request.Id);
        policy.CurrentDraft.ShouldBeNull();
        Should.Throw<PolicyChangeRefusedException>(() => request.Approve(Checker, null, policy, hash, Now)).Refusal.ShouldBe(PolicyChangeRefusal.NotProposed);
    }

    [Fact]
    public void AChangedDraftCantBeApprovedUnderAnOlderRequest()
    {
        var (policy, hash) = Draft();
        var request = BirthrightChangeRequest.ProposePublish(Guid.CreateVersion7(), policy, Author, "Ready", Now);
        policy.SetDraft(BirthrightDocuments.Parse(Policy(grants: Grant(Vpn))), hash, 1, Author).ShouldBeTrue();
        Should.Throw<PolicyChangeRefusedException>(() => request.Approve(Checker, null, policy, hash, Now)).Refusal.ShouldBe(PolicyChangeRefusal.DraftChanged);
    }

    [Fact]
    public void ANewVersionSupersedesTheOldAndRetiringNeedsItsOwnApproval()
    {
        var (policy, hash) = Draft();
        BirthrightChangeRequest.ProposePublish(Guid.CreateVersion7(), policy, Author, "v1", Now).Approve(Checker, null, policy, hash, Now);
        var first = policy.CurrentActive!;

        policy.SetDraft(BirthrightDocuments.Parse(Policy(grants: Grant(Vpn))), hash, 1, Author).ShouldBeTrue();
        policy.CurrentDraft!.VersionNumber.ShouldBe(2);
        BirthrightChangeRequest.ProposePublish(Guid.CreateVersion7(), policy, Author, "v2", Now).Approve(Checker, null, policy, hash, Now);
        first.State.ShouldBe(BirthrightVersionState.Superseded);
        policy.CurrentActive!.VersionNumber.ShouldBe(2);

        var retire = BirthrightChangeRequest.ProposeRetire(Guid.CreateVersion7(), policy, Author, "No longer used", Now);
        retire.Kind.ShouldBe(PolicyChangeKind.Retire);
        Should.Throw<PolicyChangeRefusedException>(() => retire.Approve(Author, null, policy, null, Now)).Refusal.ShouldBe(PolicyChangeRefusal.MakerCannotDecide);
        retire.Approve(Checker, null, policy, null, Now);
        policy.CurrentActive.ShouldBeNull();
        policy.Versions.Single(v => v.VersionNumber == 2).State.ShouldBe(BirthrightVersionState.Retired);
        Should.Throw<PolicyChangeRefusedException>(() => BirthrightChangeRequest.ProposeRetire(Guid.CreateVersion7(), policy, Author, "Again", Now)).Refusal.ShouldBe(PolicyChangeRefusal.NotActive);

        // A retired policy can start again only with a new version, published by a second person.
        policy.SetDraft(BirthrightDocuments.Parse(Policy()), hash, 2, Author).ShouldBeTrue();
        policy.CurrentDraft!.VersionNumber.ShouldBe(3);
    }

    [Fact]
    public void SavingTheSameContentDoesntMakeSomeoneItsWriter()
    {
        var (policy, hash) = Draft();
        policy.SetDraft(BirthrightDocuments.Parse(Policy()), hash, 1, Checker).ShouldBeFalse();
        policy.CurrentDraft!.WasWrittenBy(Checker).ShouldBeFalse();
    }

    [Fact]
    public void ADamagedStoredRequestIsRefused()
    {
        Should.Throw<PolicyChangeRefusedException>(() => BirthrightChangeRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), PolicyChangeKind.Publish, Guid.CreateVersion7(), 1, HashA, HashA, Author, "r", Now, SecondPersonState.Approved, Author, null, Now))
            .Refusal.ShouldBe(PolicyChangeRefusal.InvalidRecord);
        Should.Throw<PolicyChangeRefusedException>(() => BirthrightChangeRequest.Restore(
            Guid.CreateVersion7(), Guid.CreateVersion7(), (PolicyChangeKind)9, Guid.CreateVersion7(), 1, HashA, HashA, Author, "r", Now, SecondPersonState.Proposed, null, null, null))
            .Refusal.ShouldBe(PolicyChangeRefusal.InvalidRecord);
    }

    [Fact]
    public void AnSodRuleIsAnOrderedPairOfTwoEntitlements()
    {
        var forward = SodRuleContent.Create("payments_split", "Create and approve payments", Email, Vpn);
        var backward = SodRuleContent.Create("payments_split", "Create and approve payments", Vpn, Email);
        backward.ShouldBe(forward);
        SodRuleContent.IsOrdered(forward.FirstEntitlementId, forward.SecondEntitlementId).ShouldBeTrue();
        forward.ComputeContentHash().ShouldBe(backward.ComputeContentHash());
        forward.Covers(Vpn, Email).ShouldBeTrue();

        Should.Throw<PolicyDocumentRejectedException>(() => SodRuleContent.Create("same", "x", Email, Email)).Field.ShouldBe("entitlements");
        Should.Throw<PolicyDocumentRejectedException>(() => SodRuleContent.Create("Bad Key", "x", Email, Vpn)).Field.ShouldBe("key");
        Should.Throw<PolicyDocumentRejectedException>(() => SodRuleContent.Create("ok_key", "‮hidden", Email, Vpn)).Field.ShouldBe("name");

        // Ordering by lower-case text, which is what both databases check.
        var low = Guid.Parse("0a000000-0000-0000-0000-000000000000");
        var high = Guid.Parse("a0000000-0000-0000-0000-000000000000");
        SodRuleContent.Create("k1", "x", high, low).FirstEntitlementId.ShouldBe(low);
    }

    [Fact]
    public void AnSodRuleIsWrittenOnlyWhenASecondPersonApprovesAndRetiredTheSameWay()
    {
        var content = SodRuleContent.Create("payments_split", "Create and approve payments", Email, Vpn);
        var create = SodChangeRequest.ProposeCreate(Guid.CreateVersion7(), Guid.CreateVersion7(), content, Author, "Finance control", Now);
        Should.Throw<PolicyChangeRefusedException>(() => create.ApproveCreate(Author, null, Now)).Refusal.ShouldBe(PolicyChangeRefusal.MakerCannotDecide);
        var rule = create.ApproveCreate(Checker, null, Now);
        rule.State.ShouldBe(SodRuleState.Active);
        rule.Id.ShouldBe(create.RuleId);
        rule.ActivatedByRequestId.ShouldBe(create.Id);
        rule.ContentHash.ShouldBe(content.ComputeContentHash());

        var retire = SodChangeRequest.ProposeRetire(Guid.CreateVersion7(), rule, Author, "Process changed", Now);
        Should.Throw<PolicyChangeRefusedException>(() => retire.ApproveCreate(Checker, null, Now)).Refusal.ShouldBe(PolicyChangeRefusal.InvalidRecord);
        retire.ApproveRetire(Checker, null, rule, Now);
        rule.State.ShouldBe(SodRuleState.Retired);
        rule.RetiredByRequestId.ShouldBe(retire.Id);
        Should.Throw<PolicyChangeRefusedException>(() => SodChangeRequest.ProposeRetire(Guid.CreateVersion7(), rule, Author, "Again", Now)).Refusal.ShouldBe(PolicyChangeRefusal.NotActive);
    }

    [Fact]
    public void AStoredSodRequestWhoseContentDoesntMatchItsHashIsRefused()
    {
        var content = SodRuleContent.Create("payments_split", "Create and approve payments", Email, Vpn);
        var restored = SodChangeRequest.Restore(Guid.CreateVersion7(), PolicyChangeKind.Publish, Guid.CreateVersion7(), content.Key, content.Name,
            content.FirstEntitlementId, content.SecondEntitlementId, content.ComputeContentHash(), Author, "r", Now, SecondPersonState.Proposed, null, null, null);
        restored.Content.ShouldBe(content);

        Should.Throw<PolicyChangeRefusedException>(() => SodChangeRequest.Restore(Guid.CreateVersion7(), PolicyChangeKind.Publish, Guid.CreateVersion7(), content.Key, "Renamed",
            content.FirstEntitlementId, content.SecondEntitlementId, content.ComputeContentHash(), Author, "r", Now, SecondPersonState.Proposed, null, null, null))
            .Refusal.ShouldBe(PolicyChangeRefusal.InvalidRecord);
        Should.Throw<PolicyChangeRefusedException>(() => SodChangeRequest.Restore(Guid.CreateVersion7(), PolicyChangeKind.Publish, Guid.CreateVersion7(), content.Key, content.Name,
            content.SecondEntitlementId, content.FirstEntitlementId, content.ComputeContentHash(), Author, "r", Now, SecondPersonState.Proposed, null, null, null))
            .Refusal.ShouldBe(PolicyChangeRefusal.InvalidRecord, "a pair stored out of order is damage");
    }

    private static (BirthrightPolicy Policy, string CompiledHash) Draft()
    {
        var document = BirthrightDocuments.Parse(Policy());
        var hash = BirthrightDocuments.Compile(Guid.Empty, document, Catalog).Policy.ContentHash;
        return (BirthrightPolicy.Create("standard_joiner", document, hash, Author), hash);
    }
}
