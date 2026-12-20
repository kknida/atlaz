using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public interface IMyInvoiceBackupService
{
    Task<MyInvoiceBackupResult> RunBackupAsync(
        MyInvoiceConfig config,
        Action<string>? statusCallback = null,
        CancellationToken ct = default);
}
