using IAM.BuildingBlocks.Abstractions.SecondPerson;

namespace IAM.Modules.Policy.Domain.Changes;

/// <summary>
/// Why a birthright policy or SoD rule change was refused (DL-112). Codes only, never content: they are returned to the
/// caller and audited.
/// </summary>
public enum PolicyChangeRefusal
{
    NotAllowed = 1,
    MakerCannotDecide = 2,
    NotProposed = 3,
    NotMaker = 4,
    InvalidReason = 5,
    InvalidRecord = 6,
    AlreadyPending = 7,
    NoDraft = 8,
    DraftChanged = 9,
    MakerNoLongerAllowed = 10,

    /// <summary>A catalog attribute the condition uses changed or was retired since the draft was compiled.</summary>
    AttributesChanged = 11,

    /// <summary>The condition names an attribute that isn't published.</summary>
    UnknownAttribute = 12,

    /// <summary>The condition names an attribute that isn't about the person (only Beneficiary attributes are allowed).</summary>
    NotPersonAttribute = 13,

    /// <summary>An entitlement doesn't exist, has no active version, or its application isn't active.</summary>
    EntitlementUnavailable = 14,

    /// <summary>An entitlement's active version is not the one the draft names.</summary>
    EntitlementChanged = 15,

    /// <summary>A privileged entitlement can never be birthright (IAM-FR-001E, FR-BR-103).</summary>
    EntitlementPrivileged = 16,

    /// <summary>A High or Critical risk entitlement can never be birthright (DL-112).</summary>
    EntitlementHighRisk = 17,

    /// <summary>Two of the policy's grants conflict under an active SoD rule.</summary>
    GrantsConflict = 18,

    /// <summary>The policy or rule has nothing active to retire.</summary>
    NotActive = 19,

    /// <summary>The owner workgroup doesn't exist.</summary>
    UnknownOwner = 20,

    /// <summary>The key is already used by another policy or rule.</summary>
    KeyTaken = 21,

    /// <summary>An active SoD rule already covers this pair of entitlements.</summary>
    PairTaken = 22,
}

/// <summary>A birthright policy or SoD rule change was refused by a rule (see <see cref="PolicyChangeRefusal"/>).</summary>
public sealed class PolicyChangeRefusedException : Exception
{
    public PolicyChangeRefusedException()
    {
    }

    public PolicyChangeRefusedException(string message)
        : base(message)
    {
    }

    public PolicyChangeRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PolicyChangeRefusedException(PolicyChangeRefusal refusal, Exception? innerException = null)
        : base($"Policy change refused: {refusal}.", innerException)
    {
        Refusal = refusal;
    }

    public PolicyChangeRefusal? Refusal { get; }
}

/// <summary>A birthright policy or SoD rule input was refused. The message names the field and rule, never a value.</summary>
public sealed class PolicyDocumentRejectedException : Exception
{
    public PolicyDocumentRejectedException()
    {
    }

    public PolicyDocumentRejectedException(string message)
        : base(message)
    {
    }

    public PolicyDocumentRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PolicyDocumentRejectedException(string field, string rule, Exception? innerException = null)
        : base($"{field} {rule}", innerException)
    {
        Field = field;
    }

    public string? Field { get; }
}

/// <summary>What a change request does: publish a draft (or create a rule), or retire what is active.</summary>
public enum PolicyChangeKind
{
    Publish = 1,
    Retire = 2,
}

/// <summary>Shared helpers for the birthright and SoD change requests.</summary>
public static class PolicyChanges
{
    /// <summary>Lower-case hex SHA-256.</summary>
    public static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static SecondPersonState ParseState(string? state) => state switch
    {
        nameof(SecondPersonState.Proposed) => SecondPersonState.Proposed,
        nameof(SecondPersonState.Approved) => SecondPersonState.Approved,
        nameof(SecondPersonState.Rejected) => SecondPersonState.Rejected,
        nameof(SecondPersonState.Withdrawn) => SecondPersonState.Withdrawn,
        _ => 0,
    };

    /// <summary>Runs a shared second-person rule and maps its refusal to this module's codes.</summary>
    public static T Shared<T>(Func<T> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        try
        {
            return rule();
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new PolicyChangeRefusedException(ex.Refusal switch
            {
                SecondPersonRefusal.NotProposed => PolicyChangeRefusal.NotProposed,
                SecondPersonRefusal.MakerCannotDecide => PolicyChangeRefusal.MakerCannotDecide,
                SecondPersonRefusal.NotMaker => PolicyChangeRefusal.NotMaker,
                SecondPersonRefusal.InvalidReason => PolicyChangeRefusal.InvalidReason,
                SecondPersonRefusal.InvalidPerson => PolicyChangeRefusal.NotAllowed,
                _ => PolicyChangeRefusal.InvalidRecord,
            }, ex);
        }
    }

    public static void Shared(Action rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Shared(() =>
        {
            rule();
            return true;
        });
    }

    /// <summary>Rebuilds a stored decision; a damaged record is refused as <see cref="PolicyChangeRefusal.InvalidRecord"/>.</summary>
    public static SecondPersonDecision Restore(string maker, string reason, DateTimeOffset proposedAtUtc, SecondPersonState state, string? checker, string? decisionReason, DateTimeOffset? decidedAtUtc)
    {
        try
        {
            return SecondPersonDecision.Restore(maker, reason, proposedAtUtc, state, checker, decisionReason, decidedAtUtc);
        }
        catch (SecondPersonRefusedException ex)
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.InvalidRecord, ex);
        }
    }
}
