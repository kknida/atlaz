using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Atlaz.Core.Models;

public enum BotStatus
{
    Idle,
    Running,
    Success,
    Warning,
    Error
}

public class ExecutionHistoryItem
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Step { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public int RecordCount { get; set; }
    public BotStatus Status { get; set; }
    public string Message { get; set; } = string.Empty;
}

public enum ScheduleIntervalType
{
    Hourly, // Setiap Jam / Hari tertentu
    EveryNMinutes // Setiap Berapa Menit (Uji Coba / Cepat)
}

public partial class ScheduleConfig : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHourly))]
    [NotifyPropertyChangedFor(nameof(IsEveryNMinutes))]
    private ScheduleIntervalType _intervalType = ScheduleIntervalType.Hourly;

    [ObservableProperty]
    private int _intervalMinutes = 5; // Default 5 menit untuk pengujian cepat

    [ObservableProperty]
    private string _scheduledTimeString = "08:00";

    [ObservableProperty]
    private bool _runOnMonday = true;

    [ObservableProperty]
    private bool _runOnTuesday = true;

    [ObservableProperty]
    private bool _runOnWednesday = true;

    [ObservableProperty]
    private bool _runOnThursday = true;

    [ObservableProperty]
    private bool _runOnFriday = true;

    [ObservableProperty]
    private bool _runOnSaturday = false;

    [ObservableProperty]
    private bool _runOnSunday = false;

    public bool IsHourly => IntervalType == ScheduleIntervalType.Hourly;
    public bool IsEveryNMinutes => IntervalType == ScheduleIntervalType.EveryNMinutes;
}

public partial class SapConnectionConfig : ObservableObject
{
    [ObservableProperty]
    private string _systemId = "INTERNET PROD - AEP";

    [ObservableProperty]
    private string _client = "100";

    [ObservableProperty]
    private string _username = "BOT_USER";

    [ObservableProperty]
    private string _encryptedPassword = string.Empty;

    [ObservableProperty]
    private string _transactionCode = "ZFM001";

    [ObservableProperty]
    private string _fmArea = "1000";

    [ObservableProperty]
    private string _budgetCategory = "9F";

    [ObservableProperty]
    private string _version = "0";

    [ObservableProperty]
    private string _fiscalYear = "2026";

    [ObservableProperty]
    private string _fromPeriod = "1";

    [ObservableProperty]
    private string _toPeriod = "12";

    [ObservableProperty]
    private string _fundsCenterFrom = "A022020000";

    [ObservableProperty]
    private string _fundsCenterTo = "A022020005";

    [ObservableProperty]
    private string _commitmentItem = string.Empty;
}

public partial class WebDarsanaConfig : ObservableObject
{
    /// <summary>
    /// Pilihan protokol: "SFTP" (Default: Kebal Imunify360 WAF), "API_GZIP", atau "API_MULTIPART".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSftp))]
    [NotifyPropertyChangedFor(nameof(IsApi))]
    private string _transferProtocol = "SFTP";

    [ObservableProperty]
    private string _host = "darsana.airnavsub.id";

    [ObservableProperty]
    private int _port = 22;

    [ObservableProperty]
    private string _username = "";

    [ObservableProperty]
    private string _encryptedPasswordOrToken = string.Empty;

    [ObservableProperty]
    private string _remoteStagingPath = "storage/app/sap/incoming";

    [ObservableProperty]
    private string _dashboardUrl = "https://darsana.airnavsub.id";

    [ObservableProperty]
    private string _apiToken = string.Empty;

    public bool IsSftp => TransferProtocol == "SFTP";
    public bool IsApi => TransferProtocol != "SFTP";
}

public partial class Stream2Config : ObservableObject
{
    [ObservableProperty]
    private string _url = "https://stream2.airnavindonesia.co.id/";

    [ObservableProperty]
    private string _username = "WARR4";

    [ObservableProperty]
    private string _encryptedPassword = "123";

    [ObservableProperty]
    private int _targetDaysAgo = 1; // H-1 (Hari Sebelumnya)

    [ObservableProperty]
    private string _branchCode = "WARR";

    [ObservableProperty]
    private bool _downloadTerminalCharge = true;

    [ObservableProperty]
    private bool _downloadEnrouteCharge = true;

    [ObservableProperty]
    private bool _downloadMovement = true;
}

public partial class TelegramConfig : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled = false;

    [ObservableProperty]
    private string _botToken = string.Empty;

    [ObservableProperty]
    private string _chatId = string.Empty;

    [ObservableProperty]
    private bool _notifyOnUploadSuccess = true;

    [ObservableProperty]
    private bool _notifyOnAppClosedOrNetworkDown = true;

    [ObservableProperty]
    private bool _autoReopenSap = true;

    [ObservableProperty]
    private bool _autoReopenAtlazWatchdog = true;

    [ObservableProperty]
    private int _monitorIntervalMinutes = 2;

    [ObservableProperty]
    private string _sapExecutablePath = @"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplogon.exe";

    [ObservableProperty]
    private bool _enableRemoteCommands = true;

    [ObservableProperty]
    private string _wakeOnLanMacAddress = "60-02-92-61-B8-E5";

    [ObservableProperty]
    private int _preLaunchSapMinutesBefore = 60;

    [ObservableProperty]
    private bool _autoCloseSapAfterSync = true;
}

public partial class AdminAuthConfig : ObservableObject
{
    [ObservableProperty]
    private string _username = "admin";

    [ObservableProperty]
    private string _password = "darbot123";
}

public class WakeOnLanDevice
{
    public string Name { get; set; } = string.Empty;
    public string MacAddress { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

public partial class MyInvoiceConfig : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled = false;

    [ObservableProperty]
    private string _baseUrl = "https://myinvoice2.airnavsub.id";

    [ObservableProperty]
    private string _apiToken = string.Empty;

    [ObservableProperty]
    private string _docType = "DD";

    [ObservableProperty]
    private string _customerPostingKey = "04";

    [ObservableProperty]
    private string _customerReconAccount = "1108011002";

    [ObservableProperty]
    private int _autoPollMinutes = 5;

    [ObservableProperty]
    private int _sapIdleCloseMinutes = 5;

    [ObservableProperty]
    private bool _backupEnabled = true;

    [ObservableProperty]
    private string _backupFolder = @"C:\Backup_Darbot\MyInvoice";

    [ObservableProperty]
    private string _backupDailyTime = "23:00";

    [ObservableProperty]
    private int _backupRetentionDays = 30;

    [ObservableProperty]
    private bool _backupIncludeFiles = true;

    [ObservableProperty]
    private bool _stream10DayCheckEnabled = true;

    [ObservableProperty]
    private string _stream10DayDays = "2,12,22";

    [ObservableProperty]
    private string _stream10DayCheckTime = "09:00";

    [ObservableProperty]
    private string _lastSeenApprovedVerbillKey = string.Empty;
}

public class MyInvoiceBackupResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string BackupRootFolder { get; set; } = string.Empty;
    public string? DatabaseFileName { get; set; }
    public long DatabaseSizeBytes { get; set; }
    public int OldDatabasesDeleted { get; set; }
    public int FilesTotalOnServer { get; set; }
    public int FilesDownloaded { get; set; }
    public int FilesSkipped { get; set; }
    public int FilesFailed { get; set; }
    public long FilesDownloadedBytes { get; set; }
}

public class MyInvoiceStreamSyncResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public int InsertedCount { get; set; }
    public int SkippedCount { get; set; }
    public List<MyInvoiceStreamBreakdownItem> Breakdown { get; set; } = new();
}

public class MyInvoiceStreamBreakdownItem
{
    [JsonPropertyName("location")]
    public string Location { get; set; } = string.Empty;

    [JsonPropertyName("airline")]
    public string Airline { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; }
}

public class TelegramIncomingDocument
{
    public string FileId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
}

public class MyInvoiceAttachLetterResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string Airline { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public int UpdatedCount { get; set; }
}

public class MyInvoiceSapQueueItem
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("module")]
    public string Module { get; set; } = "advance_extend";

    [JsonPropertyName("reference_no")]
    public string ReferenceNo { get; set; } = string.Empty;

    [JsonPropertyName("document_date")]
    public string DocumentDate { get; set; } = string.Empty;

    [JsonPropertyName("posting_date")]
    public string PostingDate { get; set; } = string.Empty;

    [JsonPropertyName("company_code")]
    public string CompanyCode { get; set; } = "1000";

    [JsonPropertyName("tcode")]
    public string Tcode { get; set; } = "F-02";

    [JsonPropertyName("customer_code")]
    public string CustomerCode { get; set; } = string.Empty;

    [JsonPropertyName("customer_name")]
    public string CustomerName { get; set; } = string.Empty;

    [JsonPropertyName("currency")]
    public string Currency { get; set; } = "IDR";

    [JsonPropertyName("amount")]
    public decimal Amount { get; set; }

    [JsonPropertyName("tax_code")]
    public string TaxCode { get; set; } = "A1";

    [JsonPropertyName("gl_account")]
    public string GlAccount { get; set; } = "6201030002";

    [JsonPropertyName("cost_center")]
    public string CostCenter { get; set; } = "A022020001";

    [JsonPropertyName("profit_center")]
    public string ProfitCenter { get; set; } = "A022";

    [JsonPropertyName("header_text")]
    public string HeaderText { get; set; } = string.Empty;

    [JsonPropertyName("line_text")]
    public string LineText { get; set; } = string.Empty;

    [JsonPropertyName("dpp")]
    public decimal Dpp { get; set; }

    [JsonPropertyName("ppn")]
    public decimal Ppn { get; set; }

    [JsonPropertyName("pph23")]
    public decimal Pph23 { get; set; }

    [JsonPropertyName("gl_pph23")]
    public string GlPph23 { get; set; } = "1105010002";

    [JsonPropertyName("tax_code_pph")]
    public string TaxCodePph { get; set; } = "A0";

    [JsonPropertyName("payment_terms")]
    public string PaymentTerms { get; set; } = "ZC07";
}

public class SapPostingResult
{
    public bool Success { get; set; }
    public string DocumentNumber { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Representasi 1 baris tabel budget_realisasi di database Web Darsana.
/// </summary>
public class BudgetRealisasiRecord
{
    [JsonPropertyName("report_date")]
    public string ReportDate { get; set; } = string.Empty;

    [JsonPropertyName("branch_code")]
    public string? BranchCode { get; set; }

    [JsonPropertyName("item_code")]
    public string? ItemCode { get; set; }

    [JsonPropertyName("level")]
    public string Level { get; set; } = "item"; // "item", "cabang", atau "total"

    [JsonPropertyName("branch_name")]
    public string? BranchName { get; set; }

    [JsonPropertyName("item_name")]
    public string? ItemName { get; set; }

    [JsonPropertyName("rkap")]
    public long Rkap { get; set; }

    [JsonPropertyName("release_budget")]
    public long ReleaseBudget { get; set; }

    [JsonPropertyName("commitment")]
    public long Commitment { get; set; }

    [JsonPropertyName("total_consume")]
    public long TotalConsume { get; set; }

    [JsonPropertyName("available_budget")]
    public long AvailableBudget { get; set; }
}

public class CsvValidationResult
{
    public bool IsValid { get; set; }
    public string Message { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ReportDate { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string Sha256Checksum { get; set; } = string.Empty;
    public string DetectedDelimiter { get; set; } = ",";
    public int RowsImported { get; set; }
    public int BranchesCount { get; set; }
    public int ItemsCount { get; set; }
    public int SkippedCount { get; set; }
    public List<BudgetRealisasiRecord> Records { get; set; } = new();
}

public class TransferResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public int RowsImportedOnServer { get; set; }
    public string ArchivedFilePath { get; set; } = string.Empty;
    public string ProtocolUsed { get; set; } = string.Empty;
}

public partial class AiAgentConfig : ObservableObject
{
    /// <summary>
    /// "Server" (Lengkap: SAP, Darsana, MyInvoice, Backup, AI Agent) atau "Personal" (PC Pribadi Ringan: AI Agent &amp; Kontrol PC).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsServerMode))]
    [NotifyPropertyChangedFor(nameof(IsPersonalMode))]
    [NotifyPropertyChangedFor(nameof(DeviceModeDisplay))]
    private string _deviceMode = "Server";

    [ObservableProperty]
    private bool _aiAgentEnabled = true;

    [ObservableProperty]
    private string _geminiApiKey = string.Empty;

    [ObservableProperty]
    private string _geminiModel = "gemini-3.5-flash-lite";

    /// <summary>
    /// "Auto", "Chrome", atau "Edge"
    /// </summary>
    [ObservableProperty]
    private string _preferredBrowser = "Auto";

    [ObservableProperty]
    private bool _allowWebcamCapture = false;

    [ObservableProperty]
    private bool _runAtWindowsStartup = false;

    [ObservableProperty]
    private bool _pcPowerScheduleEnabled = false;

    /// <summary>
    /// "Restart" atau "Shutdown"
    /// </summary>
    [ObservableProperty]
    private string _pcPowerAction = "Restart";

    [ObservableProperty]
    private int _pcPowerIntervalDays = 7;

    [ObservableProperty]
    private string _pcPowerTime = "03:00";

    [ObservableProperty]
    private DateTime _lastPcPowerActionDate = DateTime.MinValue;

    public string DeviceModeDisplay => IsPersonalMode ? "Personal Mode" : "Server Mode";

    [ObservableProperty]
    private string _localDbHost = "127.0.0.1";

    [ObservableProperty]
    private string _localDbPort = "3306";

    [ObservableProperty]
    private string _localDbUser = "root";

    [ObservableProperty]
    private string _localDbPassword = string.Empty;

    [ObservableProperty]
    private string _localDbDefaultName = string.Empty;

    [ObservableProperty]
    private string _mysqlExePath = @"C:\xampp\mysql\bin\mysql.exe";

    public bool IsServerMode => !string.Equals(DeviceMode, "Personal", StringComparison.OrdinalIgnoreCase);
    public bool IsPersonalMode => string.Equals(DeviceMode, "Personal", StringComparison.OrdinalIgnoreCase);
}

public class WebAppProfile
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class AiActionPlan
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = "unknown"; // youtube_play, web_capture, desktop_screenshot, browser_close, system_health, list_tasks, cancel_task, unknown

    [JsonPropertyName("schedule_at")]
    public string ScheduleAt { get; set; } = "now"; // "now" atau "yyyy-MM-dd HH:mm"

    [JsonPropertyName("profile_name")]
    public string? ProfileName { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("query")]
    public string? Query { get; set; }

    [JsonPropertyName("fullscreen")]
    public bool FullScreen { get; set; } = false;

    [JsonPropertyName("volume")]
    public int? VolumePercent { get; set; }

    [JsonPropertyName("visible")]
    public bool Visible { get; set; } = true;

    [JsonPropertyName("send_screenshot")]
    public bool SendScreenshot { get; set; } = false;

    [JsonPropertyName("steps")]
    public List<BrowserStep>? Steps { get; set; }

    [JsonPropertyName("powershell")]
    public string? PowerShellScript { get; set; }

    [JsonPropertyName("database")]
    public string? DatabaseName { get; set; }

    [JsonPropertyName("sql")]
    public string? SqlQuery { get; set; }

    [JsonPropertyName("task_id")]
    public string? TaskId { get; set; }

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("reply")]
    public string? Reply { get; set; }
}

public class ScheduledAiTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
    public DateTime ScheduledAt { get; set; }
    public string OriginalPrompt { get; set; } = string.Empty;
    public AiActionPlan Plan { get; set; } = new();
    public bool Executed { get; set; } = false;
}

public class BrowserActionResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public byte[]? ScreenshotPng { get; set; }
    public string? PageTitle { get; set; }
    public string? FinalUrl { get; set; }
}

public class BrowserStep
{
    [JsonPropertyName("op")]
    public string Op { get; set; } = string.Empty; // goto, wait, click, type, login, eval, screenshot

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("selector")]
    public string? Selector { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("press_enter")]
    public bool PressEnter { get; set; } = false;

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("js")]
    public string? Js { get; set; }

    [JsonPropertyName("ms")]
    public int Ms { get; set; } = 2000;
}
