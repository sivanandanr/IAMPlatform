using System.Globalization;
using System.Text.Json;
using IAM.Modules.Lifecycle.Application.HrEvents;
using IAM.Modules.Lifecycle.Domain.HrEvents;

namespace IAM.Modules.Lifecycle.Infrastructure.HrEvents;

/// <summary>
/// The mock HR source settings (DL-111): <c>Lifecycle:MockHr:Source</c> (the catalog source system its attributes must name, a
/// lower-case code) and <c>Lifecycle:MockHr:Path</c> (an absolute path to a <c>.json</c> file). Checked at start: the worker doesn't
/// run without them.
/// </summary>
public sealed record MockHrSettings(string Source, string Path)
{
    public const string Section = "Lifecycle:MockHr";

    public static MockHrSettings Create(string? source, string? path)
    {
        if (!HrEventRules.IsSource(source))
        {
            throw new InvalidOperationException($"{Section}:Source must be a lower-case code (letters, digits, '_'), as in the attribute catalog (DL-111).");
        }

        if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path)
            || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || path.Contains("..", StringComparison.Ordinal)
            || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || !string.Equals(System.IO.Path.GetFullPath(path), path, StringComparison.Ordinal))
        {
            // A network (UNC) or device path would reach another machine or a device: the mock reads a local file only.
            throw new InvalidOperationException($"{Section}:Path must be a local absolute path, in full form, to a .json file (DL-111).");
        }

        return new MockHrSettings(source!, path);
    }
}

/// <summary>
/// The mock HR source (DL-111): reads joiners from a reviewed file of synthetic people. <b>Not production-ready</b> (CLAUDE.md rule
/// 10): whoever can write the file is the HR authority, so it must hold synthetic data only and be writable only by the operator. No
/// network: a network (UNC) or device path is refused. The file is read whole, within fixed limits; anything off at file level
/// (missing, a link or a linked folder above it, too large, not the format) makes the whole read fail and nothing is recorded. A
/// record with no usable event id is skipped and counted; an id sent more than once refuses every copy (<c>DuplicateEventId</c>); any
/// other fault in a record refuses that event with a code. A null attribute value means the source cleared the field. Format:
/// <code>{ "events": [ { "eventId", "kind": "Joiner", "employeeId", "startDate": "yyyy-MM-dd", "effectiveAtUtc": "yyyy-MM-ddTHH:mm:ss[.ffffff]Z", "attributes": { "key": "value" } } ] }</code>
/// </summary>
public sealed class MockHrSource(MockHrSettings settings) : IHrSource
{
    public const int MaxBytes = 1024 * 1024;
    public const int MaxEvents = 1000;
    public const int MaxDepth = 4;

    /// <summary>The most attributes a record may carry before it is refused here; Identity's own limit is lower.</summary>
    public const int MaxAttributes = 100;

    public const int MaxValueLength = 1600;

    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal) { "eventId", "kind", "employeeId", "startDate", "effectiveAtUtc", "attributes" };

    private static readonly string[] TimestampFormats = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'"];

    public string Source => settings.Source;

    public async Task<HrSourceBatch> ReadAsync(CancellationToken cancellationToken)
    {
        var bytes = await ReadFileAsync(settings.Path, cancellationToken).ConfigureAwait(false);
        return Parse(settings.Source, bytes);
    }

    /// <summary>Parses the file's bytes. Public for tests: the format rules don't need a file.</summary>
    public static HrSourceBatch Parse(string source, ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new HrSourceUnavailableException("MockHrTooLarge");
        }

        // A UTF-8 byte-order mark, as many Windows tools write one, is not content.
        if (bytes.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            bytes = bytes[3..];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = MaxDepth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (JsonException ex)
        {
            throw new HrSourceUnavailableException("MockHrFormat", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array
                || root.EnumerateObject().Count() != 1)
            {
                throw new HrSourceUnavailableException("MockHrFormat");
            }

            if (events.GetArrayLength() > MaxEvents)
            {
                throw new HrSourceUnavailableException("MockHrTooManyEvents");
            }

            var records = new List<(string EventId, JsonElement Record)>();
            var skipped = 0;
            foreach (var record in events.EnumerateArray())
            {
                if (EventId(record) is { } eventId)
                {
                    records.Add((eventId, record));
                }
                else
                {
                    skipped++;
                }
            }

            // The same id more than once refuses every copy: which one wins is never left to file order.
            var repeated = records.GroupBy(r => r.EventId, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            var parsed = records.Where(r => !repeated.Contains(r.EventId)).Select(r => Event(r.EventId, r.Record)).ToList();
            parsed.AddRange(repeated.Order(StringComparer.Ordinal).Select(id => Refused(id, string.Empty, null, null, null, HrEventRules.DuplicateEventId)));
            return new HrSourceBatch(source, parsed, skipped);
        }
    }

    /// <summary>The record's event id, or null when it has no usable one (it is then skipped and counted).</summary>
    private static string? EventId(JsonElement record)
    {
        try
        {
            return record.ValueKind == JsonValueKind.Object && record.TryGetProperty("eventId", out var id) && id.ValueKind == JsonValueKind.String
                && id.GetString() is { } eventId && HrEventRules.IsEventId(eventId)
                ? eventId
                : null;
        }
        catch (InvalidOperationException)
        {
            // Text the JSON reader can't turn into a string (a lone surrogate, for one): no usable id.
            return null;
        }
    }

    private static HrSourceEvent Event(string eventId, JsonElement record)
    {
        try
        {
            return Read(eventId, record);
        }
        catch (InvalidOperationException)
        {
            // Text the JSON reader can't turn into a string (a lone surrogate, for one) refuses this record only.
            return Refused(eventId, string.Empty, null, null, null, HrEventRules.MalformedEvent);
        }
    }

    private static HrSourceEvent Refused(string eventId, string kind, string? employeeId, DateOnly? start, DateTimeOffset? effective, string error) =>
        new(eventId, HrEventRules.StoredKind(kind), HrEventRules.IsEmployeeId(employeeId) ? employeeId : null, start, effective, new Dictionary<string, string?>(), error);

    private static HrSourceEvent Read(string eventId, JsonElement record)
    {
        string? error = null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in record.EnumerateObject())
        {
            if (!Fields.Contains(property.Name) || !names.Add(property.Name))
            {
                error = HrEventRules.MalformedEvent;
            }
        }

        var kind = Text(record, "kind", ref error);
        if (kind is null)
        {
            error = HrEventRules.MalformedEvent;
            kind = string.Empty;
        }

        var employeeId = Text(record, "employeeId", ref error);
        DateOnly? start = null;
        if (Text(record, "startDate", ref error) is { } startText)
        {
            if (DateOnly.TryParseExact(startText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                start = date;
            }
            else
            {
                error = HrEventRules.MalformedEvent;
            }
        }

        DateTimeOffset? effective = null;
        if (Text(record, "effectiveAtUtc", ref error) is { } effectiveText)
        {
            if (DateTimeOffset.TryParseExact(effectiveText, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
            {
                effective = at;
            }
            else
            {
                error = HrEventRules.MalformedEvent;
            }
        }

        var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (record.TryGetProperty("attributes", out var bag))
        {
            if (bag.ValueKind != JsonValueKind.Object)
            {
                error = HrEventRules.MalformedEvent;
            }
            else
            {
                foreach (var attribute in bag.EnumerateObject())
                {
                    if (attributes.Count >= MaxAttributes || attribute.Name.Length > 64
                        || attribute.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
                        || (attribute.Value.ValueKind == JsonValueKind.String && attribute.Value.GetString()!.Length > MaxValueLength)
                        || !attributes.TryAdd(attribute.Name, attribute.Value.ValueKind == JsonValueKind.Null ? null : attribute.Value.GetString()))
                    {
                        error = HrEventRules.MalformedEvent;
                        break;
                    }
                }
            }
        }

        // A refused record keeps no attribute value, even in memory: only its shape error matters.
        return error is null
            ? new HrSourceEvent(eventId, kind, employeeId, start, effective, attributes, null)
            : Refused(eventId, kind, employeeId, start, effective, error);
    }

    private static string? Text(JsonElement record, string name, ref string? error)
    {
        if (!record.TryGetProperty(name, out var element))
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { Length: <= 128 } value)
        {
            error = HrEventRules.MalformedEvent;
            return null;
        }

        return value;
    }

    private static async Task<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new HrSourceUnavailableException("MockHrMissing");
        }

        // A link, or a folder above the file that is one, could point the worker at any file it can read: refused.
        if (file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new HrSourceUnavailableException("MockHrLink");
        }

        for (var folder = file.Directory; folder is not null; folder = folder.Parent)
        {
            if (folder.LinkTarget is not null || (folder.Parent is not null && folder.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                throw new HrSourceUnavailableException("MockHrLink");
            }
        }

        if (file.Length > MaxBytes)
        {
            throw new HrSourceUnavailableException("MockHrTooLarge");
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[MaxBytes + 1];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxBytes)
            {
                throw new HrSourceUnavailableException("MockHrTooLarge");
            }
        }

        return buffer[..total];
    }
}
