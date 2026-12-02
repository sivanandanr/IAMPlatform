using System.Diagnostics;
using System.Globalization;
using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Administration.Infrastructure.Persistence;
using IAM.Modules.Audit.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IAM.Modules.Administration.Infrastructure.Access;

/// <summary>
/// Audits each audit-trace read (DL-117) with the Administration module's login, as permission denials are (owner decision): the
/// reader is the event's actor, the target says how the trace was asked for, and the payload holds the person or correlation id, the
/// cursor, the page size and how much came back. A failure to write is thrown, so the caller refuses the read.
/// </summary>
public sealed class AuditTraceReadRecorder(AdministrationDbContext db, IAuditWriter audit, TimeProvider clock) : IAuditTraceReadRecorder
{
    public async Task RecordAsync(AuditTraceRead read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        if ((read.PersonId is null) == (read.CorrelationId is null))
        {
            throw new ArgumentException("A trace read is by person or by correlation id.", nameof(read));
        }

        static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var record = new AuditEventRecord
        {
            Action = IAuditTraceReadRecorder.Action,
            TargetType = IAuditTraceReadRecorder.TargetType,
            TargetId = read.PersonId is null ? "correlation" : "person",
            Outcome = AuditOutcome.Succeeded,
            OccurredAtUtc = UtcMicrosecondConverter.TruncateToMicroseconds(clock.GetUtcNow()),
            CorrelationId = Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString(),
            Payload =
            [
                read.PersonId is { } person
                    ? new AuditPayloadField("personId", person.ToString("D"), AuditFieldClass.Plain)
                    : new AuditPayloadField("traceCorrelationId", read.CorrelationId!, AuditFieldClass.Plain),
                new AuditPayloadField("afterSeq", read.After is { } after ? Number(after) : "none", AuditFieldClass.Plain),
                new AuditPayloadField("pageSize", Number(read.PageSize), AuditFieldClass.Plain),
                new AuditPayloadField("returnedCount", Number(read.Returned), AuditFieldClass.Plain),
                new AuditPayloadField("correlationCount", Number(read.CorrelationCount), AuditFieldClass.Plain),
                new AuditPayloadField("rootsTruncated", read.RootsTruncated ? "true" : "false", AuditFieldClass.Plain),
            ],
        };
        await audit.AppendAsync(tx.GetDbTransaction(), record, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
