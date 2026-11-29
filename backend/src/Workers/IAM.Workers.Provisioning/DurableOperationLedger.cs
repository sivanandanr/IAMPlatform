using IAM.Connectors.Sdk;
using IAM.Modules.Provisioning.Application.Items;
using IAM.Modules.Provisioning.Domain.Items;
using IAM.Modules.Provisioning.Infrastructure.Items;
using Microsoft.Extensions.DependencyInjection;

namespace IAM.Workers.Provisioning;

/// <summary>
/// The connector SDK's operation ledger, kept in the provisioning schema (DL-093, R-039), so a connector that restarts still
/// knows which operation ids it finished and a repeat changes nothing twice. Each row is signed with a key the database never
/// sees (DL-110). Each call uses its own scope: the SDK may call it for several operations at once.
/// </summary>
public sealed class DurableOperationLedger(IServiceScopeFactory scopes, TimeProvider clock, LedgerKeyring keyring) : IOperationLedger
{
    /// <summary>The status a stored record the SDK doesn't trust is handed over as: no member of <see cref="OperationStatus"/>.</summary>
    public const OperationStatus UnknownStatus = 0;

    public async Task<LedgerEntry?> FindAsync(Guid operationId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var record = await scope.ServiceProvider.GetRequiredService<IProvisioningLedger>().FindAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        // A stored status the SDK doesn't know is handed over as a status no member has, never guessed and never "not there"
        // (which would run the operation again): the SDK's replay check refuses it as damage, as it refuses a stored failure
        // (DL-105, DL-107). So is a row without this worker's signature over exactly what it says (DL-110): written by a login,
        // the migrator or a DBA, never by this ledger, or signed with a key that has been retired. Only the SDK judges a record
        // (DL-109).
        var signed = keyring.Verify(record.KeyId, record.Mac, record.OperationId, record.Fingerprint, record.Status, record.Code);
        var status = signed && Enum.TryParse<OperationStatus>(record.Status, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == record.Status
            ? parsed
            : UnknownStatus;
        return new LedgerEntry(record.OperationId, record.Fingerprint, new OperationResult(record.OperationId, status, record.Code));
    }

    public async Task RecordAsync(LedgerEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Result.OperationId != entry.OperationId)
        {
            throw new ArgumentException("A ledger entry's result must be for its own operation.", nameof(entry));
        }

        // A failure is never remembered (DL-105): the first record wins, so one would poison the operation id (DL-106). The
        // database refuses it too.
        if (entry.Result.Status == OperationStatus.Failed)
        {
            throw new ArgumentException("A failed operation is never recorded.", nameof(entry));
        }

        var status = entry.Result.Status.ToString();
        var mac = keyring.Sign(entry.OperationId, entry.Fingerprint, status, entry.Result.Code);
        var record = OperationLedgerRecord.Create(entry.OperationId, entry.Fingerprint, status, entry.Result.Code, keyring.ActiveKeyId, mac, clock.GetUtcNow());
        using var scope = scopes.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProvisioningLedger>();
        await store.RecordAsync(record, cancellationToken).ConfigureAwait(false);

        // The store lets an earlier record that says the same stand (DL-109). Only one this worker could have signed may stand
        // (DL-110): an unsigned copy a login slipped in first would leave this outcome unsigned and turn its replay into damage
        // later, so the tampering is reported now. A signature is checked, never compared: a takeover may sign with another key.
        var stored = await store.FindAsync(entry.OperationId, cancellationToken).ConfigureAwait(false);
        if (stored is null || !keyring.Verify(stored.KeyId, stored.Mac, stored.OperationId, stored.Fingerprint, stored.Status, stored.Code))
        {
            throw new LedgerConflictException();
        }
    }
}
