using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public class SapExecutionResult
{
    public bool Success { get; set; }
    public string ExportedFilePath { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public TimeSpan Duration { get; set; }
}

public interface ISapAutomationService
{
    /// <summary>
    /// Menjalankan siklus otomasi SAP GUI: Login -> Buka ZFM001 -> Download Report CSV -> Logout
    /// </summary>
    Task<SapExecutionResult> ExecuteZfm001DownloadAsync(
        string systemId,
        string client,
        string username,
        string password,
        string fmArea,
        string budgetCategory,
        string version,
        string fiscalYear,
        string fromPeriod,
        string toPeriod,
        string fundsCenterFrom,
        string fundsCenterTo,
        string commitmentItem,
        string outputDirectory,
        Action<string>? statusCallback = null,
        CancellationToken ct = default);

    /// <summary>
    /// Memeriksa apakah SAP GUI terpasang di komputer saat ini
    /// </summary>
    bool IsSapGuiInstalled();

    /// <summary>
    /// Melakukan diagnosis langkah-per-langkah kesiapan SAP GUI Scripting
    /// </summary>
    List<(string Langkah, bool Sukses, string Pesan)> Diagnose();

    /// <summary>
    /// Menjalankan otomasi posting langsung (F-02 / FB70) transaksi MyInvoice ke SAP GUI dan mengembalikan Nomor Dokumen SAP.
    /// </summary>
    Task<SapPostingResult> PostJournalF02Async(
        MyInvoiceSapQueueItem item,
        SapConnectionConfig sapConfig,
        string docType = "DD",
        string customerPostingKey = "04",
        string customerReconAccount = "1108011002",
        Action<string>? statusCallback = null,
        CancellationToken ct = default);
}

