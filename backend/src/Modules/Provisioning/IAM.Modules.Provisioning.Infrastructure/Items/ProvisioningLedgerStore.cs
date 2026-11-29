using IAM.BuildingBlocks.Persistence;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IAM.Modules.Provisioning.Infrastructure.Items;

/// <summary>The durable operation ledger in the provisioning schema (DL-093). A second record of the same operation is ignored.</summary>
public sealed class ProvisioningLedgerStore(ProvisioningDbContext db, IIamDatabaseProvider provider) : IProvisioningLedger
{
    public Task<OperationLedgerRecord?> FindAsync(Guid operationId, CancellationToken cancellationToken) =>
        db.Ledger.AsNoTracking().SingleOrDefaultAsync(r => r.OperationId == operationId, cancellationToken);

    public async Task RecordAsync(OperationLedgerRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        db.Ledger.Add(record);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (provider.IsUniqueViolation(ex))
        {
            // Another run recorded it first: the first record stands, as in the SDK's own ledger. But only if it says the same
            // (DL-109): a different record written in between (a forged row, or a takeover's own outcome) is never passed over
            // in silence; this call's outcome is then unknown to its caller, and the stored record is what a retry is answered by.
            db.ChangeTracker.Clear();
            var stored = await FindAsync(record.OperationId, cancellationToken).ConfigureAwait(false);
            if (stored is null
                || !string.Equals(stored.Fingerprint, record.Fingerprint, StringComparison.Ordinal)
                || !string.Equals(stored.Status, record.Status, StringComparison.Ordinal)
                || !string.Equals(stored.Code, record.Code, StringComparison.Ordinal))
            {
                throw new LedgerConflictException();
            }
        }
    }
}

/// <summary>A second record of an operation that differs from the first (DL-109): the outcome of the call that wrote it is unknown.</summary>
public sealed class LedgerConflictException : Exception
{
    public LedgerConflictException()
        : base("The operation ledger already holds a different record of this operation.")
    {
    }

    public LedgerConflictException(string message)
        : base(message)
    {
    }

    public LedgerConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
