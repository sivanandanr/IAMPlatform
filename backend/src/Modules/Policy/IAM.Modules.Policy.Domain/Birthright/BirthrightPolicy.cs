using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Policy.Domain.Changes;

namespace IAM.Modules.Policy.Domain.Birthright;

/// <summary>Where a birthright policy version stands. Only an approved request makes a draft active or an active version retired.</summary>
public enum BirthrightVersionState
{
    Draft = 1,
    Active = 2,
    Superseded = 3,
    Retired = 4,
}

/// <summary>
/// A birthright policy (DL-112, IAM-FR-001A): a stable key and numbered versions, at most one draft and one active. A draft
/// becomes active, and an active version is retired, only through a request a second person approves (rule 4, DEC-003).
/// Published versions never change (database triggers refuse it).
/// </summary>
public sealed class BirthrightPolicy
{
    private readonly List<BirthrightPolicyVersion> _versions = [];

    private BirthrightPolicy()
    {
        Key = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>Lower-case letters, digits and <c>_</c>, 2-64 characters; never changes.</summary>
    public string Key { get; private set; }

    public IReadOnlyList<BirthrightPolicyVersion> Versions => _versions;

    public BirthrightPolicyVersion? CurrentDraft => _versions.SingleOrDefault(v => v.State == BirthrightVersionState.Draft);

    public BirthrightPolicyVersion? CurrentActive => _versions.SingleOrDefault(v => v.State == BirthrightVersionState.Active);

    public static bool IsKey(string? key) => key is not null && BirthrightDocuments.KeyPattern().IsMatch(key);

    public static BirthrightPolicy Create(string key, BirthrightDocument document, string compiledHash, string editor)
    {
        if (!IsKey(key))
        {
            throw new PolicyDocumentRejectedException("key", "must be 2-64 lower-case letters, digits or _, starting with a letter");
        }

        var policy = new BirthrightPolicy { Id = Guid.CreateVersion7(), Key = key };
        policy._versions.Add(BirthrightPolicyVersion.CreateDraft(policy, 1, document, compiledHash, editor));
        return policy;
    }

    /// <summary>
    /// Replaces the draft, or starts the next version after the highest one (active, superseded or retired). Returns false if
    /// nothing changed.
    /// </summary>
    public bool SetDraft(BirthrightDocument document, string compiledHash, int highestVersionNumber, string editor)
    {
        if (CurrentDraft is { } draft)
        {
            return draft.Apply(Key, document, compiledHash, editor);
        }

        if (_versions.Count == 0 || highestVersionNumber < _versions.Max(v => v.VersionNumber))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        _versions.Add(BirthrightPolicyVersion.CreateDraft(this, highestVersionNumber + 1, document, compiledHash, editor));
        return true;
    }

    internal BirthrightPolicyVersion RequireActivatable(int versionNumber, string contentHash)
    {
        var draft = CurrentDraft ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NoDraft);
        return draft.VersionNumber == versionNumber && string.Equals(draft.ContentHash, contentHash, StringComparison.Ordinal)
            ? draft
            : throw new PolicyChangeRefusedException(PolicyChangeRefusal.DraftChanged);
    }

    internal BirthrightPolicyVersion RequireRetirable(int versionNumber, string contentHash)
    {
        var active = CurrentActive ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
        return active.VersionNumber == versionNumber && string.Equals(active.ContentHash, contentHash, StringComparison.Ordinal)
            ? active
            : throw new PolicyChangeRefusedException(PolicyChangeRefusal.DraftChanged);
    }

    internal void Activate(int versionNumber, string contentHash, Guid requestId)
    {
        var draft = RequireActivatable(versionNumber, contentHash);
        CurrentActive?.MarkSuperseded();
        draft.MarkActive(requestId);
    }

    internal void Retire(int versionNumber, string contentHash, Guid requestId) => RequireRetirable(versionNumber, contentHash).MarkRetired(requestId);
}

/// <summary>
/// One numbered version of a birthright policy: the stored document, its content hash, and the compiled hash (which also
/// covers the attribute versions the condition used). Active, superseded and retired versions never change.
/// </summary>
public sealed class BirthrightPolicyVersion
{
    /// <summary>The most people one draft may have been written by (the list fits its column).</summary>
    public const int MaxEditors = 20;

    private BirthrightPolicyVersion()
    {
        Document = string.Empty;
        ContentHash = string.Empty;
        CompiledHash = string.Empty;
        EditedBy = string.Empty;
        Editors = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid PolicyId { get; private set; }

    public int VersionNumber { get; private set; }

    public BirthrightVersionState State { get; private set; }

    /// <summary>The canonical stored document (<see cref="BirthrightDocuments.ToStored"/>).</summary>
    public string Document { get; private set; }

    public string ContentHash { get; private set; }

    /// <summary>The rules engine's hash of the compiled condition, including the attribute versions it used.</summary>
    public string CompiledHash { get; private set; }

    /// <summary>Who last wrote this content.</summary>
    public string EditedBy { get; private set; }

    /// <summary>Everyone who wrote this draft's content, one per line (as DL-098 for the matrix); none can be the second person.</summary>
    public string Editors { get; private set; }

    public Guid? ActivatedByRequestId { get; private set; }

    public Guid? RetiredByRequestId { get; private set; }

    public bool WasWrittenBy(string person) =>
        string.Equals(EditedBy, person, StringComparison.Ordinal) || Editors.Split('\n').Contains(person, StringComparer.Ordinal);

    /// <summary>The stored document, read back; a stored text that doesn't round-trip is damage.</summary>
    public BirthrightDocument ToDocument()
    {
        try
        {
            var document = BirthrightDocuments.Parse(Document);
            return string.Equals(BirthrightDocuments.ToStored(document), Document, StringComparison.Ordinal)
                ? document
                : throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }
        catch (PolicyDocumentRejectedException ex)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord, ex);
        }
    }

    internal static BirthrightPolicyVersion CreateDraft(BirthrightPolicy policy, int versionNumber, BirthrightDocument document, string compiledHash, string editor)
    {
        var version = new BirthrightPolicyVersion { Id = Guid.CreateVersion7(), PolicyId = policy.Id, VersionNumber = versionNumber, State = BirthrightVersionState.Draft };
        version.Apply(policy.Key, document, compiledHash, editor);
        return version;
    }

    internal bool Apply(string policyKey, BirthrightDocument document, string compiledHash, string editor)
    {
        if (State != BirthrightVersionState.Draft)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NoDraft);
        }

        if (!SecondPersonText.IsPerson(editor) || !PolicyChanges.IsHash(compiledHash))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotAllowed);
        }

        var stored = BirthrightDocuments.ToStored(document);
        var hash = BirthrightDocuments.ComputeContentHash(policyKey, VersionNumber, stored);
        var contentChanged = hash != ContentHash;
        if (!contentChanged && compiledHash == CompiledHash)
        {
            return false;
        }

        // Only a change of content makes someone its writer: saving the same content again only recompiles it.
        if (contentChanged)
        {
            List<string> editors = Editors.Length > 0 ? [.. Editors.Split('\n')] : [];
            if (!editors.Contains(editor, StringComparer.Ordinal))
            {
                if (editors.Count >= MaxEditors)
                {
                    throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotAllowed);
                }

                editors.Add(editor);
            }

            Editors = string.Join('\n', editors);
            EditedBy = editor;
        }

        Document = stored;
        ContentHash = hash;
        CompiledHash = compiledHash;
        return true;
    }

    internal void MarkActive(Guid requestId)
    {
        State = BirthrightVersionState.Active;
        ActivatedByRequestId = requestId;
    }

    internal void MarkSuperseded()
    {
        if (State != BirthrightVersionState.Active)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        State = BirthrightVersionState.Superseded;
    }

    internal void MarkRetired(Guid requestId)
    {
        if (State != BirthrightVersionState.Active)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
        }

        State = BirthrightVersionState.Retired;
        RetiredByRequestId = requestId;
    }
}

/// <summary>
/// A request to publish one exact draft, or retire one exact active version, of a birthright policy (rule 4, DEC-003). It
/// names the version, content hash and compiled hash, and is decided by a second person who neither made the request nor
/// wrote the version.
/// </summary>
public sealed class BirthrightChangeRequest
{
    private readonly SecondPersonDecision _decision;

    private BirthrightChangeRequest(Guid id, Guid policyId, PolicyChangeKind kind, Guid versionId, int versionNumber, string contentHash, string compiledHash, SecondPersonDecision decision)
    {
        Id = id;
        PolicyId = policyId;
        Kind = kind;
        VersionId = versionId;
        VersionNumber = versionNumber;
        ContentHash = contentHash;
        CompiledHash = compiledHash;
        _decision = decision;
    }

    public Guid Id { get; }

    public Guid PolicyId { get; }

    public PolicyChangeKind Kind { get; }

    public Guid VersionId { get; }

    public int VersionNumber { get; }

    public string ContentHash { get; }

    public string CompiledHash { get; }

    public string Maker => _decision.Maker;

    public string Reason => _decision.Reason;

    public DateTimeOffset ProposedAtUtc => _decision.ProposedAtUtc;

    public SecondPersonState State => _decision.State;

    public string? Checker => _decision.Checker;

    public string? DecisionReason => _decision.DecisionReason;

    public DateTimeOffset? DecidedAtUtc => _decision.DecidedAtUtc;

    /// <summary>Proposes the current draft. The caller has compiled it against today's catalog and checked its grants.</summary>
    public static BirthrightChangeRequest ProposePublish(Guid id, BirthrightPolicy policy, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var draft = policy.CurrentDraft ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NoDraft);
        return Propose(id, policy, PolicyChangeKind.Publish, draft, maker, reason, now);
    }

    /// <summary>Proposes retiring the active version: nobody is eligible under the policy once it is approved.</summary>
    public static BirthrightChangeRequest ProposeRetire(Guid id, BirthrightPolicy policy, string maker, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var active = policy.CurrentActive ?? throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotActive);
        return Propose(id, policy, PolicyChangeKind.Retire, active, maker, reason, now);
    }

    public static BirthrightChangeRequest Restore(
        Guid id, Guid policyId, PolicyChangeKind kind, Guid versionId, int versionNumber, string contentHash, string compiledHash,
        string maker, string reason, DateTimeOffset proposedAtUtc, SecondPersonState state, string? checker, string? decisionReason, DateTimeOffset? decidedAtUtc)
    {
        if (id == Guid.Empty || policyId == Guid.Empty || versionId == Guid.Empty || !Enum.IsDefined(kind) || versionNumber < 1
            || !PolicyChanges.IsHash(contentHash) || !PolicyChanges.IsHash(compiledHash))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        return new BirthrightChangeRequest(id, policyId, kind, versionId, versionNumber, contentHash, compiledHash,
            PolicyChanges.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc));
    }

    public void RequireDecider(string checker) => PolicyChanges.Shared(() => _decision.RequireDecider(checker));

    /// <summary>
    /// Approves the request and publishes or retires the named version. <paramref name="compiledHashNow"/> is the version
    /// compiled again against today's catalog (checked for a publish only: retiring never needs the condition to compile).
    /// The caller has checked the grants against today's catalog and SoD rules.
    /// </summary>
    public void Approve(string checker, string? reason, BirthrightPolicy policy, string? compiledHashNow, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        RequireDecider(checker);
        if (policy.Id != PolicyId)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        var version = Kind == PolicyChangeKind.Publish ? policy.RequireActivatable(VersionNumber, ContentHash) : policy.RequireRetirable(VersionNumber, ContentHash);
        if (version.Id != VersionId)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.DraftChanged);
        }

        if (version.WasWrittenBy(checker))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.MakerCannotDecide);
        }

        if (Kind == PolicyChangeKind.Publish
            && (!string.Equals(version.CompiledHash, CompiledHash, StringComparison.Ordinal) || !string.Equals(compiledHashNow, CompiledHash, StringComparison.Ordinal)))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.AttributesChanged);
        }

        PolicyChanges.Shared(() => SecondPersonDecision.RequireOptionalReason(reason));
        PolicyChanges.Shared(() => _decision.Approve(checker, reason, now));
        if (Kind == PolicyChangeKind.Publish)
        {
            policy.Activate(VersionNumber, ContentHash, Id);
        }
        else
        {
            policy.Retire(VersionNumber, ContentHash, Id);
        }
    }

    public void Reject(string checker, string? reason, DateTimeOffset now)
    {
        RequireDecider(checker);
        PolicyChanges.Shared(() => _decision.Reject(checker, reason, now));
    }

    public void Withdraw(string actor, string? reason, DateTimeOffset now) => PolicyChanges.Shared(() => _decision.Withdraw(actor, reason, now));

    private static BirthrightChangeRequest Propose(Guid id, BirthrightPolicy policy, PolicyChangeKind kind, BirthrightPolicyVersion version, string maker, string? reason, DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord);
        }

        var decision = PolicyChanges.Shared(() => SecondPersonDecision.Propose(maker, reason, now));
        return new BirthrightChangeRequest(id, policy.Id, kind, version.Id, version.VersionNumber, version.ContentHash, version.CompiledHash, decision);
    }
}
