namespace IAM.Modules.Administration.Domain.Access;

/// <summary>
/// One action the platform can authorize (spec 12.3, ADR-0008). Ids are stable and defined in code; which roles hold them
/// is data (DL-059c). <see cref="Everyone"/> actions belong to anyone signed in and are never given by a role.
/// </summary>
public sealed record ActionDefinition(string Id, string Description, bool Everyone);

/// <summary>The one master list of actions (spec 12.3). Endpoints name one of these; nothing else gives access.</summary>
public static class ActionCatalog
{
    public const string SelfRead = "identity.self.read";
    public const string OwnPermissionsRead = "administration.permissions.read-own";
    public const string RolesRead = "administration.roles.read";
    public const string ChangesRead = "administration.changes.read";
    public const string ChangesPropose = "administration.changes.propose";
    public const string ChangesApprove = "administration.changes.approve";
    public const string ApprovalsEscalate = "workflow.approvals.escalate";
    public const string InstancesCancel = "workflow.instances.cancel";
    public const string InstancesView = "workflow.instances.view";
    public const string InstancesRead = "workflow.instances.read";
    public const string ApprovalsAct = "workflow.approvals.act";
    public const string AttributesRead = "identity.attributes.read";
    public const string AttributesManage = "identity.attributes.manage";
    public const string AttributesApprove = "identity.attributes.approve";
    public const string PeopleAnonymise = "identity.people.anonymise";
    public const string PeopleApproveAnonymisation = "identity.people.approve-anonymisation";
    public const string PeopleLink = "identity.people.link";
    public const string PeopleApproveLink = "identity.people.approve-link";
    public const string ApplicationsRead = "catalog.applications.read";
    public const string ApplicationsManage = "catalog.applications.manage";
    public const string ApplicationsApprove = "catalog.applications.approve";
    public const string WorkgroupsRead = "organization.workgroups.read";
    public const string WorkgroupsManage = "organization.workgroups.manage";
    public const string WorkgroupsApprove = "organization.workgroups.approve";
    public const string EntitlementsRead = "catalog.entitlements.read";
    public const string EntitlementsManage = "catalog.entitlements.manage";
    public const string EntitlementsApprove = "catalog.entitlements.approve";
    public const string EntitlementOwnershipAccept = "catalog.entitlements.accept-ownership";
    public const string AccountsRead = "account.accounts.read";
    public const string AccountsManage = "account.accounts.manage";
    public const string AccountsApprove = "account.accounts.approve";
    public const string MatrixRead = "policy.matrix.read";
    public const string MatrixManage = "policy.matrix.manage";
    public const string MatrixApprove = "policy.matrix.approve";
    public const string BirthrightRead = "policy.birthright.read";
    public const string BirthrightManage = "policy.birthright.manage";
    public const string BirthrightApprove = "policy.birthright.approve";
    public const string SodRead = "policy.sod.read";
    public const string SodManage = "policy.sod.manage";
    public const string SodApprove = "policy.sod.approve";
    public const string RequestItemsSubmit = "request.items.submit";
    public const string RequestItemsForOthers = "request.items.request-for-others";
    public const string RequestItemsRead = "request.items.read";
    public const string RequestItemsNameAccount = "request.items.name-account";
    public const string ProvisioningItemsRead = "provisioning.items.read";
    public const string AuditTraceRead = "audit.trace.read";

    public static IReadOnlyList<ActionDefinition> All { get; } = Array.AsReadOnly(
    [
        new ActionDefinition(SelfRead, "See who you are signed in as", Everyone: true),
        new ActionDefinition(OwnPermissionsRead, "See your own permissions", Everyone: true),
        new ActionDefinition(RolesRead, "See roles and what they allow", Everyone: false),
        new ActionDefinition(ChangesRead, "See proposed and decided access changes", Everyone: false),
        new ActionDefinition(ChangesPropose, "Propose an access change", Everyone: false),
        new ActionDefinition(ChangesApprove, "Approve or reject someone else's access change", Everyone: false),
        new ActionDefinition(ApprovalsEscalate, "Choose new approvers for a held approval stage (DL-057a, DL-070)", Everyone: false),
        new ActionDefinition(InstancesCancel, "Cancel someone else's approval request (DL-072e)", Everyone: false),
        new ActionDefinition(InstancesView, "See approval requests you take part in, and your own approval tasks (DL-073)", Everyone: true),
        new ActionDefinition(ApprovalsAct, "Act on approval requests where you are eligible: decide, complete, return, withdraw your own (DL-073)", Everyone: true),
        new ActionDefinition(InstancesRead, "See any approval request in full, with its history and evidence (DL-072d)", Everyone: false),
        new ActionDefinition(AttributesRead, "See the attribute catalog, drafts and publish requests", Everyone: false),
        new ActionDefinition(AttributesManage, "Register attributes, edit drafts and propose publishing", Everyone: false),
        new ActionDefinition(AttributesApprove, "Approve or reject someone else's attribute publish request", Everyone: false),
        new ActionDefinition(PeopleAnonymise, "Propose anonymising a person recorded from HR, and withdraw your own proposal (DL-113)", Everyone: false),
        new ActionDefinition(PeopleApproveAnonymisation, "See and approve or reject someone else's proposal to anonymise a person (DL-113)", Everyone: false),
        new ActionDefinition(PeopleLink, "Propose linking a person recorded from HR to a sign-in id, and withdraw your own proposal (DL-116)", Everyone: false),
        new ActionDefinition(PeopleApproveLink, "See and approve or reject someone else's proposal to link a person to a sign-in id (DL-116)", Everyone: false),
        new ActionDefinition(ApplicationsRead, "See applications, their owners and roles, change requests and role types", Everyone: false),
        new ActionDefinition(ApplicationsManage, "Register and rename applications, edit draft settings, propose activation and role types", Everyone: false),
        new ActionDefinition(ApplicationsApprove, "Approve or reject someone else's application change or role type", Everyone: false),
        new ActionDefinition(WorkgroupsRead, "See workgroups, their members and change requests", Everyone: false),
        new ActionDefinition(WorkgroupsManage, "Register and rename workgroups, edit draft member lists and propose them", Everyone: false),
        new ActionDefinition(WorkgroupsApprove, "Approve or reject someone else's workgroup member change", Everyone: false),
        new ActionDefinition(EntitlementsRead, "See entitlements, their owners, versions and change requests (DL-087)", Everyone: false),
        new ActionDefinition(EntitlementsManage, "Register and rename entitlements, edit drafts and propose them (DL-087)", Everyone: false),
        new ActionDefinition(EntitlementsApprove, "Approve or reject someone else's entitlement change (DL-087)", Everyone: false),
        new ActionDefinition(EntitlementOwnershipAccept, "Accept ownership of an entitlement you are named owner of (DL-087)", Everyone: true),
        new ActionDefinition(AccountsRead, "See accounts, link requests and naming rules (DL-089)", Everyone: false),
        new ActionDefinition(AccountsManage, "Propose linking existing accounts and edit and propose naming rules (DL-089)", Everyone: false),
        new ActionDefinition(AccountsApprove, "Approve or reject someone else's account link or naming rule (DL-089)", Everyone: false),
        new ActionDefinition(MatrixRead, "See the approval matrix, its drafts, change requests and built-in facts (DL-090)", Everyone: false),
        new ActionDefinition(MatrixManage, "Edit the approval matrix draft and propose it (DL-090)", Everyone: false),
        new ActionDefinition(MatrixApprove, "Approve or reject someone else's approval matrix change (DL-090)", Everyone: false),
        new ActionDefinition(BirthrightRead, "See birthright policies, their versions and change requests (DL-112)", Everyone: false),
        new ActionDefinition(BirthrightManage, "Create birthright policies, edit drafts and propose publishing or retiring them (DL-112)", Everyone: false),
        new ActionDefinition(BirthrightApprove, "Approve or reject someone else's birthright policy change (DL-112)", Everyone: false),
        new ActionDefinition(SodRead, "See SoD rules and their change requests (DL-112)", Everyone: false),
        new ActionDefinition(SodManage, "Propose creating or retiring SoD rules (DL-112)", Everyone: false),
        new ActionDefinition(SodApprove, "Approve or reject someone else's SoD rule change (DL-112)", Everyone: false),
        new ActionDefinition(RequestItemsSubmit, "Request access for yourself, and see your own requests (DL-091)", Everyone: true),
        new ActionDefinition(RequestItemsForOthers, "Request access for someone else (DL-091)", Everyone: false),
        new ActionDefinition(RequestItemsRead, "See every request item (DL-091)", Everyone: false),
        new ActionDefinition(RequestItemsNameAccount, "Give a new account's name on an approval task where you are eligible (DL-092)", Everyone: true),
        new ActionDefinition(ProvisioningItemsRead, "See provisioning items, including blocked and failed ones (DL-094)", Everyone: false),
        new ActionDefinition(AuditTraceRead, "See the audit trace of one person or one correlation id: actions, outcomes, ids and hashes, never values (DL-116)", Everyone: false),
    ]);

    private static readonly Dictionary<string, ActionDefinition> ById = All.ToDictionary(a => a.Id, StringComparer.Ordinal);

    public static bool IsKnown(string? id) => id is not null && ById.ContainsKey(id);

    public static bool IsEveryone(string id) => ById.TryGetValue(id, out var action) && action.Everyone;

    public static IReadOnlyList<string> EveryoneActions { get; } = Array.AsReadOnly(All.Where(a => a.Everyone).Select(a => a.Id).ToArray());

    /// <summary>
    /// Duties one person must never hold together (DL-057d, DL-060a, DL-061b, DL-064): proposing a change and approving it,
    /// proposing a change and escalating its approval, managing attributes and approving their publication, and managing
    /// applications and approving their changes (DL-066d), managing workgroups and approving their members (DL-068), and managing birthright policies or SoD rules and approving their changes (DL-112).
    /// Code, not data, so no change request can relax it.
    /// </summary>
    public static IReadOnlyList<(string First, string Second)> ConflictingActions { get; } =
    [
        (ChangesPropose, ChangesApprove),
        (ChangesPropose, ApprovalsEscalate),
        (AttributesManage, AttributesApprove),
        (ApplicationsManage, ApplicationsApprove),
        (WorkgroupsManage, WorkgroupsApprove),
        (EntitlementsManage, EntitlementsApprove),
        (AccountsManage, AccountsApprove),
        (MatrixManage, MatrixApprove),
        (BirthrightManage, BirthrightApprove),
        (SodManage, SodApprove),
        (PeopleAnonymise, PeopleApproveAnonymisation),
        (PeopleLink, PeopleApproveLink),
    ];
}

/// <summary>Why an access action was refused. Stable codes for the later API response. A refusal changes nothing.</summary>
public enum AccessRefusal
{
    InvalidSubject = 1,
    InvalidRoleCode = 2,
    InvalidRoleName = 3,
    UnknownRole = 4,
    RoleNotAssignable = 5,
    UnknownAction = 6,
    ActionNotGrantable = 7,
    DuplicateAction = 8,
    TooManyActions = 9,
    AlreadyAssigned = 10,
    NotAssigned = 11,
    IncompatibleRoles = 12,
    PairConflictsWithAssignments = 13,
    PairAlreadyExists = 14,
    UnknownPair = 15,
    SameRoleTwice = 16,
    WouldLockOut = 17,
    NotAllowed = 18,
    SelfGrant = 19,
    MakerCannotDecide = 20,
    NotProposed = 21,
    NotMaker = 22,
    InvalidReason = 23,
    AlreadyBootstrapped = 24,
    SameBootstrapPerson = 25,
    InvalidChange = 26,
    ReservedRole = 27,
    TooManyRoles = 28,
    TooManyAssignments = 29,

    /// <summary>A role, or one person's roles together, would hold two conflicting duties (<see cref="ActionCatalog.ConflictingActions"/>).</summary>
    SeparatedDuties = 30,

    /// <summary>The person who proposed can no longer propose, so their proposal can't be approved.</summary>
    MakerNoLongerAllowed = 31,
}

/// <summary>An access action was refused. The message gives the code only, never a person, role name or reason text.</summary>
public sealed class AccessRefusedException : Exception
{
    public AccessRefusedException()
    {
    }

    public AccessRefusedException(string message)
        : base(message)
    {
    }

    public AccessRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AccessRefusedException(AccessRefusal refusal)
        : base($"Access action refused: {refusal}.")
    {
        Refusal = refusal;
    }

    public AccessRefusedException(AccessRefusal refusal, Exception innerException)
        : base($"Access action refused: {refusal}.", innerException)
    {
        Refusal = refusal;
    }

    public AccessRefusal? Refusal { get; }
}

/// <summary>Provisional limits (DL-008-style sign-off needed): they only bound the work one model or change can cause.</summary>
public static class AccessLimits
{
    /// <summary>The same bound as every stored actor (ADR-0017), so anyone who can be assigned a role can also act and be audited.</summary>
    public const int MaxSubjectLength = 200;
    public const int MaxRoleCodeLength = 64;
    public const int MaxRoleNameLength = 200;
    public const int MaxReasonLength = 1_000;
    public const int MaxRoles = 200;
    public const int MaxAssignments = 10_000;
}
