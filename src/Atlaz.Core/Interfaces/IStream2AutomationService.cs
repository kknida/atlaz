namespace Atlaz.Core.Interfaces;

public class Stream2DownloadResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<string> DownloadedFiles { get; set; } = new();
    public int TotalDownloaded => DownloadedFiles.Count;
}

public class VerbillReportItem
{
    public string Timestamp { get; set; } = string.Empty;
    public string Cabang { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsApproved => Status.Contains("approved", StringComparison.OrdinalIgnoreCase);
    public string UniqueKey => $"{Timestamp}|{Cabang}|{Detail}";
}

public class VerbillCheckResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<VerbillReportItem> AllRows { get; set; } = new();
    public List<VerbillReportItem> ApprovedRows { get; set; } = new();
    public VerbillReportItem? LatestApproved => ApprovedRows.FirstOrDefault();
}

public interface IStream2AutomationService
{
    /// <summary>
    /// Login ke portal Stream2 dan mengunduh laporan H-1 (Terminal Charge, Enroute Charge, Data Movement)
    /// </summary>
    Task<Stream2DownloadResult> DownloadReportsAsync(
        string baseUrl,
        string username,
        string password,
        DateTime targetDate,
        string outputDirectory,
        string branchCode = "WARR",
        bool downloadTerminal = true,
        bool downloadEnroute = true,
        bool downloadMovement = true,
        Action<string>? statusCallback = null,
        CancellationToken ct = default);

    /// <summary>
    /// Login langsung ke portal Stream2 (/index.php/verbillreport) dan cek apakah ada laporan baru berstatus Approved.
    /// </summary>
    Task<VerbillCheckResult> CheckVerbillReportAsync(
        string baseUrl,
        string username,
        string password,
        Action<string>? statusCallback = null,
        CancellationToken ct = default);
}

