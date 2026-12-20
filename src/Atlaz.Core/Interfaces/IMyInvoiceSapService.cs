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

    /// <summary>
    /// Memicu tarik data dari Web Stream di MyInvoice (Advance/Extend) melalui API.
    /// </summary>
    Task<MyInvoiceStreamSyncResult> SyncStreamAsync(
        MyInvoiceConfig config,
        string? startDate = null,
        string? endDate = null,
        CancellationToken ct = default);

    /// <summary>
    /// Unggah 1 file surat permohonan dan tempelkan massal ke seluruh flight yang cocok (Lokasi + Operator + Periode).
    /// </summary>
    Task<MyInvoiceAttachLetterResult> AttachLetterBulkAsync(
        MyInvoiceConfig config,
        byte[] fileBytes,
        string fileName,
        string location,
        string? airline = null,
        string? startDate = null,
        string? endDate = null,
        CancellationToken ct = default);
}
