using System.Globalization;
using System.Text.Json;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// The files the seed writes for the workers (DL-126): the people as a mock HR file, which the Lifecycle worker reads and records through
/// Identity like any HR feed (DL-111), and the workers' settings that name the seed's source and the mock AD binding.
/// </summary>
internal static class SeedFiles
{
    public const string HrFileName = "hr-joiners.json";
    public const string LifecycleSettingsName = "lifecycle-worker.seed.json";
    public const string ProvisioningSettingsName = "provisioning-worker.seed.json";

    private static readonly JsonWriterOptions Indented = new() { Indented = true };

    /// <summary>
    /// Writes the 100 joiners unless the file is there. An HR event id is never sent again with other content (it would be refused as
    /// <c>ContentChanged</c>), so a second run keeps the first file and its dates. Returns whether it wrote the file.
    /// </summary>
    public static bool WriteHrFile(string directory, TimeProvider clock)
    {
        var path = Path.Combine(directory, HrFileName);
        if (File.Exists(path))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var start = DateOnly.FromDateTime(now.UtcDateTime).AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var effective = now.AddMinutes(-5).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        Write(path, w =>
        {
            w.WriteStartArray("events");
            for (var number = 1; number <= SeedPlan.PersonCount; number++)
            {
                var person = SeedPlan.Person(number);
                w.WriteStartObject();
                w.WriteString("eventId", person.EventId);
                w.WriteString("kind", "Joiner");
                w.WriteString("employeeId", person.EmployeeId);
                w.WriteString("startDate", start);
                w.WriteString("effectiveAtUtc", effective);
                w.WriteStartObject("attributes");
                w.WriteString(SeedPlan.CompanyKey, person.Company);
                w.WriteString(SeedPlan.DepartmentKey, person.Department);
                w.WriteString(SeedPlan.SubgroupKey, person.Subgroup);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });
        return true;
    }

    /// <summary>Settings for the Lifecycle worker: read the seed's HR file as the seed's source.</summary>
    public static void WriteLifecycleSettings(string directory) => Write(Path.Combine(directory, LifecycleSettingsName), w =>
    {
        w.WriteStartObject("Lifecycle");
        w.WriteStartObject("MockHr");
        w.WriteString("Source", SeedPlan.HrSource);
        w.WriteString("Path", Path.Combine(directory, HrFileName));
        w.WriteEndObject();
        w.WriteEndObject();
    });

    /// <summary>Settings for the Provisioning worker: the seed's directory application runs on the mock AD connector (never production-ready, rule 10).</summary>
    public static void WriteProvisioningSettings(string directory, Guid directoryApplication) => Write(Path.Combine(directory, ProvisioningSettingsName), w =>
    {
        w.WriteStartObject("Provisioning");
        w.WriteStartArray("Connectors");
        w.WriteStartObject();
        w.WriteString("ApplicationId", directoryApplication.ToString("D"));
        w.WriteString("ConnectorKey", "mock-ad");
        w.WriteString("AccountContainer", "OU=Users,DC=corp,DC=test");
        w.WriteString("GroupContainer", "OU=Groups,DC=corp,DC=test");
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteEndObject();
    });

    private static void Write(string path, Action<Utf8JsonWriter> body)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new Utf8JsonWriter(stream, Indented);
        writer.WriteStartObject();
        body(writer);
        writer.WriteEndObject();
    }
}
