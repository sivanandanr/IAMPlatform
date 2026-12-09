using System.Text;
using System.Text.Json;
using IAM.Modules.Policy.Contracts;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// The seed's policy documents (DL-126), in the typed formats the Policy module validates (DL-090, DL-112): conditions are typed trees over
/// registered attribute ids, never expressions (CLAUDE.md rule 8).
/// </summary>
internal static class SeedDocuments
{
    /// <summary>Joiners whose department is <paramref name="department"/> get <paramref name="grant"/>; the owner is a person.</summary>
    public static string Birthright(string owner, Guid departmentAttribute, string department, PublishedEntitlement grant) => Write(w =>
    {
        w.WriteString("name", "Seed joiners: directory readers");
        w.WriteStartObject("owner");
        w.WriteString("kind", "Person");
        w.WriteString("id", owner);
        w.WriteEndObject();
        w.WriteString("lifecycleEvent", "Joiner");
        w.WriteNull("effectiveFromUtc");
        w.WriteNull("effectiveToUtc");
        w.WritePropertyName("condition");
        Condition(w, "Beneficiary", departmentAttribute, department);
        w.WriteStartArray("grants");
        w.WriteStartObject();
        w.WriteString("entitlementId", grant.Id.ToString("D"));
        w.WriteNumber("entitlementVersion", grant.Version);
        w.WriteString("entitlementContentHash", grant.ContentHash);
        w.WriteEndObject();
        w.WriteEndArray();
    });

    /// <summary>
    /// Three rules that overlap on purpose (the blueprint's "conflicting approval policies"): a person in the pilot department is also in the
    /// overlap company, and may ask for privileged access, so all three can match one request. Their priorities differ, so the highest
    /// wins; rules at the same priority that might both match are refused at proposal (DL-090e). A request no rule matches is held, never
    /// granted (CLAUDE.md rule 3): there is no catch-all rule.
    /// </summary>
    public static string Matrix(Guid departmentAttribute, Guid companyAttribute) => Write(w =>
    {
        w.WriteStartArray("rules");
        Rule(w, SeedPlan.DepartmentRuleId, 300, c => Condition(c, "Beneficiary", departmentAttribute, SeedPlan.PilotDepartment), ("EntitlementOwner", 1));
        Rule(w, SeedPlan.PrivilegedRuleId, 200, c => Condition(c, "Entitlement", BuiltInFactIds.EntitlementPrivileged, "true"), ("EntitlementOwner", 1), ("ApplicationOwner", 2));
        Rule(w, SeedPlan.CompanyRuleId, 100, c => Condition(c, "Beneficiary", companyAttribute, SeedPlan.OverlapCompany), ("ApplicationOwner", 1));
        w.WriteEndArray();
    });

    private static void Rule(Utf8JsonWriter w, Guid id, int priority, Action<Utf8JsonWriter> condition, params (string Source, int Sequence)[] stages)
    {
        w.WriteStartObject();
        w.WriteString("ruleId", id.ToString("D"));
        w.WriteNumber("priority", priority);
        w.WriteNull("effectiveFromUtc");
        w.WriteNull("effectiveToUtc");
        w.WriteBoolean("allowsWildcard", false);
        w.WritePropertyName("condition");
        condition(w);
        w.WriteStartArray("route");
        foreach (var (source, sequence) in stages)
        {
            w.WriteStartObject();
            w.WriteNumber("sequence", sequence);
            w.WriteString("kind", "Decision");
            w.WriteString("source", source);
            w.WriteNull("roleTypeCode");
            w.WriteNull("workgroupKey");
            w.WriteString("quorum", "AnyOne");
            w.WriteNull("minimumApprovals");
            w.WriteBoolean("mandatory", false);
            w.WriteBoolean("independent", false);
            w.WriteNumber("deadlineHours", 72);
            w.WriteString("onTimeout", "Escalate");
            w.WriteStartArray("fields");
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Condition(Utf8JsonWriter w, string subject, Guid attribute, string value)
    {
        w.WriteStartObject();
        w.WriteNumber("schemaVersion", 1);
        w.WriteStartObject("root");
        w.WriteString("type", "condition");
        w.WriteString("subject", subject);
        w.WriteString("attributeId", attribute.ToString("D"));
        w.WriteString("operator", "Equals");
        w.WriteStartArray("values");
        w.WriteStringValue(value);
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
