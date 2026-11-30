using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using IAM.BuildingBlocks.Abstractions.SecondPerson;
using IAM.Modules.Policy.Domain.Changes;
using IAM.Modules.Policy.Domain.Rules;

namespace IAM.Modules.Policy.Domain.Birthright;

/// <summary>Who owns a birthright policy: a person or a workgroup, as for entitlements (DEC-002: no assumed backup owner).</summary>
public enum BirthrightOwnerKind
{
    Person = 1,
    Workgroup = 2,
}

/// <summary>The HR events a birthright policy can apply to. Stage 10 covers joiners only (DL-111b).</summary>
public enum BirthrightLifecycleEvent
{
    Joiner = 1,
}

/// <summary>
/// One default grant: an entitlement, pinned to the active catalog version and content hash the author saw. If the entitlement
/// changes, the policy can't be proposed or approved until the draft names the new version (DL-112).
/// </summary>
public sealed record BirthrightGrant(Guid EntitlementId, int EntitlementVersion, string EntitlementContentHash);

/// <summary>
/// A birthright policy version's content (spec J "Policy configuration fields", DL-112): its name and owner, the event it
/// applies to, when it is effective, who is eligible (a typed condition over person attributes, untrusted until compiled) and
/// the default grants. Never executed: the condition is the rules engine's typed tree (CLAUDE.md rule 8).
/// </summary>
public sealed record BirthrightDocument(
    string Name,
    BirthrightOwnerKind OwnerKind,
    string OwnerId,
    BirthrightLifecycleEvent LifecycleEvent,
    DateTimeOffset? EffectiveFromUtc,
    DateTimeOffset? EffectiveToUtc,
    string ConditionJson,
    IReadOnlyList<BirthrightGrant> Grants)
{
    /// <summary>The condition's literals may be sensitive; a logged record must not show them.</summary>
    public override string ToString() => $"{nameof(BirthrightDocument)} with {Grants.Count} grants";
}

/// <summary>A compiled birthright policy version: the rules engine's compiled condition (one rule) and the grants.</summary>
public sealed class CompiledBirthright
{
    internal CompiledBirthright(CompiledPolicy policy, IReadOnlyList<BirthrightGrant> grants)
    {
        Policy = policy;
        Grants = grants;
    }

    public CompiledPolicy Policy { get; }

    public IReadOnlyList<BirthrightGrant> Grants { get; }
}

/// <summary>Parsing, validation, the canonical form, the hash and compilation of birthright policy documents (DL-112).</summary>
public static partial class BirthrightDocuments
{
    public const int MaxDocumentBytes = 256 * 1024;
    public const int MaxGrants = 50;
    public const int MaxNameLength = 200;

    /// <summary>Part of the hashed text, so the layout can change later without ambiguity.</summary>
    public const string ContentHashLayout = "iam.policy.birthright.v1";

    /// <summary>The id of the single rule the condition compiles to: fixed, so the compiled hash describes content only.</summary>
    public static readonly Guid ConditionRuleId = Guid.Parse("0193e000-0000-7000-8000-000000000001");

    private static readonly JsonDocumentOptions Strict = new() { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 32 };
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly string[] DocumentProperties = ["name", "owner", "lifecycleEvent", "effectiveFromUtc", "effectiveToUtc", "condition", "grants"];
    private static readonly string[] OwnerProperties = ["kind", "id"];
    private static readonly string[] GrantProperties = ["entitlementId", "entitlementVersion", "entitlementContentHash"];

    /// <summary>Reads a birthright document strictly: unknown, missing or repeated properties, wrong types and oversize input are refused.</summary>
    public static BirthrightDocument Parse(string? json)
    {
        if (json is null || json.Length > MaxDocumentBytes)
        {
            throw new PolicyDocumentRejectedException("document", "is too large");
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            throw new PolicyDocumentRejectedException("document", "is not valid text");
        }

        if (bytes.Length > MaxDocumentBytes)
        {
            throw new PolicyDocumentRejectedException("document", "is too large");
        }

        try
        {
            using var document = JsonDocument.Parse(bytes, Strict);
            var root = Object(document.RootElement, DocumentProperties, "document");
            var owner = Object(root["owner"], OwnerProperties, "owner");
            var condition = root["condition"];
            if (condition.ValueKind != JsonValueKind.Object)
            {
                throw new PolicyDocumentRejectedException("condition", "must be an object");
            }

            if (root["grants"].ValueKind != JsonValueKind.Array)
            {
                throw new PolicyDocumentRejectedException("grants", "must be an array");
            }

            List<JsonElement> grants = [.. root["grants"].EnumerateArray()];
            if (grants.Count is 0 or > MaxGrants)
            {
                throw new PolicyDocumentRejectedException("grants", $"must be 1-{MaxGrants} grants");
            }

            var parsed = new BirthrightDocument(
                Text(root["name"], "name"),
                Name<BirthrightOwnerKind>(owner["kind"], "owner.kind"),
                Text(owner["id"], "owner.id"),
                Name<BirthrightLifecycleEvent>(root["lifecycleEvent"], "lifecycleEvent"),
                Time(root["effectiveFromUtc"], "effectiveFromUtc"),
                Time(root["effectiveToUtc"], "effectiveToUtc"),
                condition.GetRawText(),
                [.. grants.Select((g, i) => ParseGrant(g, $"grants[{i}]"))]);
            Validate(parsed);
            return parsed;
        }
        catch (JsonException)
        {
            // Not kept as an inner exception: its message can quote the input.
            throw new PolicyDocumentRejectedException("document", "is not valid JSON");
        }
    }

    /// <summary>Checks everything that doesn't need the catalog. The condition is checked by <see cref="Compile"/>, the grants by the catalog.</summary>
    public static void Validate(BirthrightDocument? document)
    {
        if (document is null)
        {
            throw new PolicyDocumentRejectedException("document", "is required");
        }

        if (!SecondPersonText.IsText(document.Name, MaxNameLength) || document.Name.Trim().Length != document.Name.Length)
        {
            throw new PolicyDocumentRejectedException("name", $"must be 1-{MaxNameLength} visible characters with no surrounding spaces");
        }

        var ownerOk = document.OwnerKind switch
        {
            BirthrightOwnerKind.Person => SecondPersonText.IsPerson(document.OwnerId),
            BirthrightOwnerKind.Workgroup => document.OwnerId is not null && KeyPattern().IsMatch(document.OwnerId),
            _ => false,
        };
        if (!ownerOk)
        {
            throw new PolicyDocumentRejectedException("owner", "must be a person id or a workgroup key");
        }

        if (!Enum.IsDefined(document.LifecycleEvent))
        {
            throw new PolicyDocumentRejectedException("lifecycleEvent", $"must be one of {string.Join(", ", Enum.GetNames<BirthrightLifecycleEvent>())}");
        }

        if (document.EffectiveFromUtc is { } from && document.EffectiveToUtc is { } to && to <= from)
        {
            throw new PolicyDocumentRejectedException("effectiveToUtc", "must be after effectiveFromUtc");
        }

        if (document.ConditionJson is null)
        {
            throw new PolicyDocumentRejectedException("condition", "is required");
        }

        if (document.Grants is null || document.Grants.Count is 0 or > MaxGrants)
        {
            throw new PolicyDocumentRejectedException("grants", $"must be 1-{MaxGrants} grants");
        }

        var ids = new HashSet<Guid>();
        for (var i = 0; i < document.Grants.Count; i++)
        {
            var grant = document.Grants[i];
            if (grant is null || grant.EntitlementId == Guid.Empty || grant.EntitlementVersion < 1 || !PolicyChanges.IsHash(grant.EntitlementContentHash))
            {
                throw new PolicyDocumentRejectedException($"grants[{i}]", "must name an entitlement id, its version number and its content hash");
            }

            if (!ids.Add(grant.EntitlementId))
            {
                throw new PolicyDocumentRejectedException($"grants[{i}]", "names an entitlement already granted");
            }
        }
    }

    /// <summary>
    /// The canonical stored form: compact JSON with a fixed property order, grants in the order given, the condition as given
    /// (compacted). Reading it back and writing it again gives the same text, so the hash covers exactly what is stored.
    /// </summary>
    public static string ToStored(BirthrightDocument document)
    {
        Validate(document);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.Default, Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", document.Name);
            writer.WriteStartObject("owner");
            writer.WriteString("kind", document.OwnerKind.ToString());
            writer.WriteString("id", document.OwnerId);
            writer.WriteEndObject();
            writer.WriteString("lifecycleEvent", document.LifecycleEvent.ToString());
            WriteTime(writer, "effectiveFromUtc", document.EffectiveFromUtc);
            WriteTime(writer, "effectiveToUtc", document.EffectiveToUtc);
            writer.WritePropertyName("condition");
            using (var condition = JsonDocument.Parse(document.ConditionJson, Strict))
            {
                condition.RootElement.WriteTo(writer);
            }

            writer.WriteStartArray("grants");
            foreach (var grant in document.Grants)
            {
                writer.WriteStartObject();
                writer.WriteString("entitlementId", grant.EntitlementId.ToString("D"));
                writer.WriteNumber("entitlementVersion", grant.EntitlementVersion);
                writer.WriteString("entitlementContentHash", grant.EntitlementContentHash);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Lower-case hex SHA-256 over the UTF-8 compact JSON array <c>[layout, policyKey, versionNumber, storedDocument]</c>.</summary>
    public static string ComputeContentHash(string policyKey, int versionNumber, string storedDocument)
    {
        ArgumentNullException.ThrowIfNull(policyKey);
        ArgumentNullException.ThrowIfNull(storedDocument);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.Default, Indented = false }))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(ContentHashLayout);
            writer.WriteStringValue(policyKey);
            writer.WriteNumberValue(versionNumber);
            writer.WriteStringValue(storedDocument);
            writer.WriteEndArray();
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    /// <summary>
    /// Compiles the eligibility condition against the catalog with the rules engine, as one rule with the policy's effective
    /// period. Wildcards ("any value") are refused, so a policy always states who is eligible; every attribute it names must be
    /// about the person (Beneficiary), never the request, entitlement or application.
    /// </summary>
    public static CompiledBirthright Compile(Guid versionId, BirthrightDocument document, IReadOnlyDictionary<Guid, AttributeSpec> catalog)
    {
        Validate(document);
        CompiledPolicy policy;
        try
        {
            policy = PolicyCompiler.Compile(
                new PolicyVersionDefinition(versionId, [new RuleDefinition(ConditionRuleId, 0, document.EffectiveFromUtc, document.EffectiveToUtc, AllowsWildcard: false, document.ConditionJson)]),
                catalog);
        }
        catch (RuleRejectedException ex)
        {
            throw new PolicyDocumentRejectedException("condition", $"is refused by the rules engine ({ex.Rejection})", ex);
        }

        if (policy.Attributes.Any(a => a.Scope != RuleSubject.Beneficiary))
        {
            throw new PolicyChangeRefusedException(PolicyChangeRefusal.NotPersonAttribute);
        }

        return new CompiledBirthright(policy, document.Grants);
    }

    /// <summary>The attribute ids the condition names, read without trusting it.</summary>
    public static IReadOnlySet<Guid> AttributeIds(BirthrightDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var ids = new HashSet<Guid>();
        try
        {
            using var condition = JsonDocument.Parse(document.ConditionJson, Strict);
            Collect(condition.RootElement, ids);
        }
        catch (JsonException)
        {
            throw new PolicyDocumentRejectedException("condition", "is not valid JSON");
        }

        return ids;
    }

    private static void Collect(JsonElement element, HashSet<Guid> ids)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("attributeId") && property.Value.ValueKind == JsonValueKind.String && Guid.TryParseExact(property.Value.GetString(), "D", out var id))
                    {
                        ids.Add(id);
                    }
                    else
                    {
                        Collect(property.Value, ids);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, ids);
                }

                break;
        }
    }

    private static BirthrightGrant ParseGrant(JsonElement element, string where)
    {
        var p = Object(element, GrantProperties, where);
        var id = p["entitlementId"].ValueKind == JsonValueKind.String && Guid.TryParseExact(p["entitlementId"].GetString(), "D", out var parsed)
            ? parsed
            : throw new PolicyDocumentRejectedException(where, "entitlementId must be a GUID");
        var version = p["entitlementVersion"].ValueKind == JsonValueKind.Number && p["entitlementVersion"].TryGetInt32(out var v)
            ? v
            : throw new PolicyDocumentRejectedException(where, "entitlementVersion must be a whole number");
        return new BirthrightGrant(id, version, Text(p["entitlementContentHash"], where));
    }

    /// <summary>All allowed properties must be present exactly once; nothing else may be.</summary>
    private static Dictionary<string, JsonElement> Object(JsonElement element, string[] allowed, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new PolicyDocumentRejectedException(where, "must be an object");
        }

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !properties.TryAdd(property.Name, property.Value))
            {
                throw new PolicyDocumentRejectedException(where, "has an unknown or repeated property");
            }
        }

        return properties.Count != allowed.Length ? throw new PolicyDocumentRejectedException(where, "is missing a property") : properties;
    }

    private static string Text(JsonElement element, string where) =>
        element.ValueKind == JsonValueKind.String ? element.GetString()! : throw new PolicyDocumentRejectedException(where, "must be text");

    private static DateTimeOffset? Time(JsonElement element, string where)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return element.ValueKind == JsonValueKind.String && DateTimeOffset.TryParseExact(element.GetString(), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : throw new PolicyDocumentRejectedException(where, "must be null or a time as yyyy-MM-ddTHH:mm:ssZ");
    }

    private static TEnum Name<TEnum>(JsonElement element, string where)
        where TEnum : struct, Enum =>
        element.ValueKind == JsonValueKind.String && Enum.GetNames<TEnum>().Contains(element.GetString(), StringComparer.Ordinal)
            ? Enum.Parse<TEnum>(element.GetString()!)
            : throw new PolicyDocumentRejectedException(where, $"must be one of {string.Join(", ", Enum.GetNames<TEnum>())}");

    private static void WriteTime(Utf8JsonWriter writer, string name, DateTimeOffset? value)
    {
        if (value is { } time)
        {
            writer.WriteString(name, time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{1,63}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    internal static partial Regex KeyPattern();
}
