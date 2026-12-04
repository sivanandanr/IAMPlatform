using IAM.Modules.Administration.Contracts;
using IAM.Modules.Audit.Application;
using IAM.Modules.Audit.Infrastructure;
using Shouldly;

namespace IAM.Persistence.Tests.Audit;

/// <summary>What an audit trace shows of a payload (DL-116): ids, versions, hashes and codes only.</summary>
public sealed class AuditTraceFieldTests
{
    [Fact]
    public void OnlyIdsVersionsHashesAndCodesOfTheRightShapeAreShown()
    {
        var id = Guid.NewGuid().ToString();
        var shown = AuditTraceFields.Select(new Dictionary<string, string?>
        {
            ["personId"] = id,
            ["accountId"] = "none",
            ["policyContentHash"] = new string('a', 64),
            ["accountNameHash"] = "none",
            ["proposedNameHash"] = new string('b', 64),
            ["policyVersionNumber"] = "3",
            ["entitlementVersion"] = "12",
            ["basis"] = "Birthright",
            ["refusal"] = "SodConflict",
            ["sodRules"] = $"{id},{id}",
            ["signInId"] = "jdoe",
            ["beneficiary"] = "jdoe",
            ["maker"] = "jdoe",
            ["employeeId"] = "00123",
            ["givenName"] = "Jo",
            ["reason"] = "Because",
            ["state"] = "has spaces in it",
            ["contentHash"] = "ABC",
            ["operations"] = "3",
            ["nothing"] = null,
        });
        shown.Keys.Order(StringComparer.Ordinal).ShouldBe(
            ["accountId", "basis", "entitlementVersion", "operations", "personId", "policyContentHash", "policyVersionNumber", "refusal", "sodRules"]);
        shown["personId"].ShouldBe(id);
    }

    [Fact]
    public void AFieldThatNamesAPersonIsNeverShownEvenWhenItLooksLikeAnId()
    {
        // Sign-in ids from the identity provider are often UUIDs (DL-117).
        var uuid = Guid.NewGuid().ToString();
        foreach (var name in new[] { "signInId", "SignInId", "employeeId", "beneficiaryId", "requesterId", "makerId", "checkerId", "ownerId", "subjectId", "actorId", "approverId" })
        {
            AuditTraceFields.Shows(name, uuid).ShouldBeFalse(name);
        }

        AuditTraceFields.Shows("personId", uuid).ShouldBeTrue("an HR person's id is the trace's own key");

        // An account name's hash is an unsalted SHA-256: a guess like "jsmith" can be tested against it, so it is never shown.
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("jsmith"u8));
        foreach (var name in new[] { "accountNameHash", "nameHash", "proposedNameHash", "previousNameHash", "newAccountNameHash" })
        {
            AuditTraceFields.Shows(name, hash).ShouldBeFalse(name);
        }

        AuditTraceFields.Shows("policyContentHash", hash).ShouldBeTrue("a content hash names no person");
    }

    [Fact]
    public void ACorrelationIdIs32LowerCaseHexDigitsAndTheReadActionIsTheCatalogs()
    {
        AuditTraceFields.IsCorrelationId(Guid.NewGuid().ToString("N")).ShouldBeTrue();
        AuditTraceFields.IsCorrelationId(Guid.NewGuid().ToString("N").ToUpperInvariant()).ShouldBeFalse();
        AuditTraceFields.IsCorrelationId(Guid.NewGuid().ToString()).ShouldBeFalse();
        AuditTraceFields.IsCorrelationId("x OR 1=1 --x OR 1=1 --x OR 1=1 -").ShouldBeFalse();
        AuditTraceFields.IsCorrelationId(null).ShouldBeFalse();
        AuditTraceService.ReadAction.ShouldBe(AccessActions.AuditTraceRead);
    }
}
