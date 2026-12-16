using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public interface IMyInvoiceSapService
{
    /// <summary>
    /// Mengambil daftar antrean transaksi (sap_status = 'queued') dari MyInvoice.
    /// </summary>
    Task<(bool Success, string Message, List<MyInvoiceSapQueueItem> Items)> FetchQueueAsync(
        MyInvoiceConfig config,
        CancellationToken ct = default);

    /// <summary>
    /// Melaporkan ke MyInvoice bahwa transaksi berhasil di-post ke SAP beserta nomor dokumennya.
    /// </summary>
    Task<(bool Success, string Message)> ReportSuccessAsync(
        MyInvoiceConfig config,
        int invoiceId,
        string sapDocumentNumber,
        string message,
        CancellationToken ct = default);

    /// <summary>
    /// Melaporkan ke MyInvoice bahwa transaksi gagal di-post ke SAP beserta pesan errornya.
    /// </summary>
    Task<(bool Success, string Message)> ReportFailedAsync(
        MyInvoiceConfig config,
        int invoiceId,
        string errorMessage,
        CancellationToken ct = default);
}
