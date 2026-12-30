using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;
using Atlaz.Infrastructure.Ai;
using Atlaz.Infrastructure.Browser;
using Atlaz.Infrastructure.MyInvoice;
using Atlaz.Infrastructure.Notification;
using Atlaz.Infrastructure.Sap;
using Atlaz.Infrastructure.Stream2;
using Atlaz.Infrastructure.Transfer;
using Atlaz.Infrastructure.Validation;
using Atlaz.Infrastructure.Watchdog;

namespace Atlaz.UI.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly ISapAutomationService _sapAutomationService;
    private readonly ICsvValidationService _csvValidationService;
    private readonly ITransferService _darsanaApiService;
    private readonly ITransferService _sftpTransferService;
    private readonly ITransferService _ftpTransferService;
    private readonly IStream2AutomationService _stream2AutomationService;
    private readonly ITelegramNotificationService _telegramService;
    private readonly IWatchdogService _watchdogService;
    private readonly IMyInvoiceSapService _myInvoiceSapService;
    private readonly IMyInvoiceBackupService _myInvoiceBackupService;
    private readonly IAiAgentService _aiAgentService;
    private readonly IBrowserAutomationService _browserAutomationService;
    private readonly string _configFilePath;
    private readonly string _aiTasksFilePath;

    [ObservableProperty]
    private string _currentView = "Dashboard"; // Dashboard, Scheduler, Settings, History

    [ObservableProperty]
    private BotStatus _currentStatus = BotStatus.Idle;

    [ObservableProperty]
    private string _statusMessage = "Sistem siap dijalankan (Idle)";

    [ObservableProperty]
    private string _lastRunTime = "Belum pernah dieksekusi";

    [ObservableProperty]
    private string _nextScheduleTime = "Hari ini, 08:00 WIB";

    [ObservableProperty]
    private int _currentPhase = 4; // Seluruh 4 Tahap Aktif

    [ObservableProperty]
    private string _phaseStatusText = "Pipeline 4-Tahap Siap (SAP GUI -> Validasi CSV -> Upload SFTP cPanel / API)";

    [ObservableProperty]
    private double _progressValue = 0.0;

    [ObservableProperty]
    private bool _isRunning = false;

    // Configs
    [ObservableProperty]
    private ScheduleConfig _schedule = new();

    [ObservableProperty]
    private SapConnectionConfig _sapConfig = new();

    [ObservableProperty]
    private WebDarsanaConfig _darsanaConfig = new();

    [ObservableProperty]
    private Stream2Config _stream2Config = new();

    [ObservableProperty]
    private TelegramConfig _telegramConfig = new();

    [ObservableProperty]
    private MyInvoiceConfig _myInvoiceConfig = new();

    [ObservableProperty]
    private AiAgentConfig _aiConfig = new();

    [ObservableProperty]
    private ObservableCollection<WebAppProfile> _webProfiles = new();

    [ObservableProperty]
    private ObservableCollection<ScheduledAiTask> _scheduledAiTasks = new();

    [ObservableProperty]
    private string _newProfileName = string.Empty;

    [ObservableProperty]
    private string _newProfileUrl = string.Empty;

    [ObservableProperty]
    private string _newProfileUsername = string.Empty;

    [ObservableProperty]
    private string _newProfilePassword = string.Empty;

    [ObservableProperty]
    private string _aiProfileStatusText = string.Empty;

    [ObservableProperty]
    private string _myInvoiceTestStatusText = string.Empty;

    [ObservableProperty]
    private AdminAuthConfig _adminAuth = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotAdminLoggedIn))]
    private bool _isAdminLoggedIn = false;

    public bool IsNotAdminLoggedIn => !IsAdminLoggedIn;

    [ObservableProperty]
    private string _loginUsername = string.Empty;

    [ObservableProperty]
    private string _loginPassword = string.Empty;

    [ObservableProperty]
    private string _loginErrorMessage = string.Empty;

    [ObservableProperty]
    private string _watchdogStatusText = "Watchdog Eksternal: Belum aktif";

    [ObservableProperty]
    private string _telegramTestStatusText = string.Empty;

    // Daftar Komputer Wake-on-LAN
    public ObservableCollection<WakeOnLanDevice> WolDevices { get; } = new();

    [ObservableProperty]
    private string _newWolName = string.Empty;

    [ObservableProperty]
    private string _newWolMac = string.Empty;

    [ObservableProperty]
    private string _newWolNote = string.Empty;

    [ObservableProperty]
    private string _wolStatusMessage = string.Empty;

    /// <summary>
    /// Kontrol penampil tombol-tombol uji coba (Tahap 1-3, Tahap 4, dan Stream2).
    /// Dapat disembunyikan (false) saat aplikasi sudah masuk tahap produksi stabil.
    /// </summary>
    [ObservableProperty]
    private bool _isTestControlsVisible = true;

    // History
    public ObservableCollection<ExecutionHistoryItem> ExecutionHistory { get; } = new();

    private readonly System.Windows.Threading.DispatcherTimer _schedulerTimer;
    private readonly System.Windows.Threading.DispatcherTimer _healthMonitorTimer;
    private readonly System.Windows.Threading.DispatcherTimer _telegramCommandTimer;
    private bool _isPollingTelegram = false;
    private bool _awaitingNewSapPassword = false;
    private List<string> _pendingFileConfirmations = new();
    private bool _pendingFileSendScreenshot = false;
    private string? _pendingSqlDbName = null;
    private string? _pendingSqlUpdateQuery = null;
    private WakeOnLanDevice? _pendingShutdownDevice = null;
    private DateTime _lastTriggerDate = DateTime.MinValue;
    private DateTime _lastPreLaunchSapDate = DateTime.MinValue;
    private DateTime _lastHeartbeatSent = DateTime.MinValue;
    private DateTime _heartbeatBackoffUntil = DateTime.MinValue;
    private DateTime _lastMyInvoicePoll = DateTime.MinValue;
    private DateTime _myInvoiceBackoffUntil = DateTime.MinValue;
    private DateTime _lastMyInvoiceErrorAlertTime = DateTime.MinValue;
    private DateTime _lastSapPostingActivity = DateTime.MinValue;
    private DateTime _lastMyInvoiceBackupDate = DateTime.MinValue;
    private DateTime _lastStream10DayCheckDate = DateTime.MinValue;
    private DateTime _lastUptimeAlertDate = DateTime.MinValue;
    private bool _isRunningBackup = false;
    private bool _isRunningMyInvoiceStreamSync = false;
    private DateTime? _networkDownSince = null;

    public MainViewModel()
    {
        _sapAutomationService = new SapGuiAutomationService();
        _csvValidationService = new CsvFileValidationService();
        _darsanaApiService = new DarsanaTransferService();
        _sftpTransferService = new SftpTransferService();
        _ftpTransferService = new FtpTransferService();
        _stream2AutomationService = new Stream2AutomationService();
        _telegramService = new TelegramNotificationService();
        _watchdogService = new WatchdogService();
        _myInvoiceSapService = new MyInvoiceSapService();
        _myInvoiceBackupService = new MyInvoiceBackupService();
        _aiAgentService = new AiAgentService();
        _browserAutomationService = new BrowserAutomationService();

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz");
        Directory.CreateDirectory(appData);
        _configFilePath = Path.Combine(appData, "config.json");
        _aiTasksFilePath = Path.Combine(appData, "ai_tasks.json");

        LoadSavedSettings();
        LoadScheduledAiTasks();

        // Cek instalasi SAP GUI lokal
        var sapInstalled = _sapAutomationService.IsSapGuiInstalled();
        StatusMessage = sapInstalled 
            ? "SAP GUI terdeteksi. Pipeline 4-Tahap (SAP -> Validasi CSV -> Upload Web Darsana) siap dijalankan." 
            : "SAP GUI tidak terpasang di PC ini. Silakan jalankan di PC Server SAP.";

        LoadMockHistory();

        // Inisialisasi background scheduler timer (cek setiap 10 detik)
        _schedulerTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _schedulerTimer.Tick += OnSchedulerTick;
        _schedulerTimer.Start();
        UpdateNextScheduleTimeDisplay();

        // Inisialisasi health monitor timer (cek jaringan, Heartbeat 3 mnt, & Auto-Poll aman tiap 60 detik)
        _healthMonitorTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _healthMonitorTimer.Tick += OnHealthMonitorTick;
        _healthMonitorTimer.Start();

        // Inisialisasi polling perintah Telegram jarak jauh (cek setiap 5 detik)
        _telegramCommandTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _telegramCommandTimer.Tick += OnTelegramCommandPollTick;
        _telegramCommandTimer.Start();

        RefreshWatchdogStatus();

        // Kirim heartbeat awal & daftarkan tombol menu Telegram saat Darbot menyala
        _ = SendHeartbeatIfDueAsync(force: true);
        if (TelegramConfig.IsEnabled)
        {
            _ = _telegramService.RegisterBotCommandsAsync(TelegramConfig);
        }
    }

    [RelayCommand]
    private void SwitchView(string viewName)
    {
        if (!IsAdminLoggedIn && (viewName == "Scheduler" || viewName == "Settings" || viewName == "WakeOnLan"))
        {
            LoginErrorMessage = "Silakan login Admin untuk mengakses pengaturan.";
            CurrentView = "Login";
            return;
        }
        CurrentView = viewName;
    }

    [RelayCommand]
    private void AddWolDevice()
    {
        var name = NewWolName?.Trim() ?? string.Empty;
        var mac = NewWolMac?.Trim().ToUpperInvariant() ?? string.Empty;
        var note = NewWolNote?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(mac))
        {
            WolStatusMessage = "⚠️ Nama Komputer dan MAC Address wajib diisi!";
            return;
        }

        if (WolDevices.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            WolStatusMessage = $"⚠️ Nama komputer '{name}' sudah ada di daftar.";
            return;
        }

        WolDevices.Add(new WakeOnLanDevice
        {
            Name = name,
            MacAddress = mac,
            Note = note
        });

        NewWolName = string.Empty;
        NewWolMac = string.Empty;
        NewWolNote = string.Empty;
        SaveSettings();
        WolStatusMessage = $"✅ Komputer '{name}' ({mac}) berhasil ditambahkan & disimpan.";
    }

    [RelayCommand]
    private void RemoveWolDevice(WakeOnLanDevice? device)
    {
        if (device == null) return;
        WolDevices.Remove(device);
        SaveSettings();
        WolStatusMessage = $"🗑️ Komputer '{device.Name}' dihapus dari daftar.";
    }

    [RelayCommand]
    private void TestWakeWolDevice(WakeOnLanDevice? device)
    {
        if (device == null) return;
        var res = _telegramService.SendWakeOnLan(device.MacAddress);
        WolStatusMessage = res.Success
            ? $"⚡ Berhasil kirim Magic Packet ke '{device.Name}' ({device.MacAddress})!"
            : $"❌ Gagal: {res.Message}";
    }

    [RelayCommand]
    private void PerformAdminLogin()
    {
        var inputUser = LoginUsername?.Trim() ?? string.Empty;
        var inputPass = LoginPassword?.Trim() ?? string.Empty;

        if (string.Equals(inputUser, AdminAuth.Username?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            inputPass == (AdminAuth.Password ?? string.Empty))
        {
            IsAdminLoggedIn = true;
            LoginPassword = string.Empty;
            LoginErrorMessage = string.Empty;
            CurrentView = "Dashboard";
            StatusMessage = $"Login Admin berhasil ({AdminAuth.Username}). Seluruh kontrol & konfigurasi dibuka.";
        }
        else
        {
            LoginErrorMessage = "❌ Username atau Password Admin salah!";
        }
    }

    [RelayCommand]
    private void PerformAdminLogout()
    {
        IsAdminLoggedIn = false;
        LoginPassword = string.Empty;
        LoginErrorMessage = string.Empty;
        CurrentView = "Dashboard";
        StatusMessage = "Logout Admin berhasil. Darbot kembali ke Mode Monitoring terkunci (jadwal tetap aktif).";
    }

    [RelayCommand]
    private async Task ShutdownWolDevice(WakeOnLanDevice? device)
    {
        if (device == null) return;
        var confirm = System.Windows.MessageBox.Show(
            $"Apakah Anda yakin ingin mematikan (Shutdown) komputer '{device.Name}' ({device.MacAddress})?",
            "Darbot - Konfirmasi Matikan PC",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);

        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        WolStatusMessage = $"⏻ Mengirim perintah matikan ke '{device.Name}'...";
        var (ok, msg) = await ShutdownTargetPcAsync(device.Name, device.MacAddress);
        WolStatusMessage = ok ? $"⏻ {msg}" : $"❌ {msg}";

        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = $"Shutdown PC ({device.Name})",
            FileName = device.MacAddress,
            RecordCount = ok ? 1 : 0,
            Status = ok ? BotStatus.Success : BotStatus.Error,
            Message = msg
        });
    }

    [RelayCommand]
    private void SetScheduleIntervalType(string typeStr)
    {
        if (Enum.TryParse<ScheduleIntervalType>(typeStr, out var parsedType))
        {
            Schedule.IntervalType = parsedType;
            UpdateNextScheduleTimeDisplay();
        }
    }

    [RelayCommand]
    private void SetTransferProtocol(string protocol)
    {
        if (!string.IsNullOrWhiteSpace(protocol))
        {
            DarsanaConfig.TransferProtocol = protocol;
        }
    }

    [RelayCommand]
    public void DiagnoseSap()
    {
        var results = _sapAutomationService.Diagnose();
        var allOk = results.All(r => r.Sukses);

        var report = string.Join("\n", results.Select(r => $"{r.Pesan}"));
        StatusMessage = allOk 
            ? "Hasil Diagnosis: SAP GUI & Scripting Engine siap digunakan!" 
            : $"Diagnosis SAP:\n{report}";

        foreach (var item in results)
        {
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = "Diagnostik SAP",
                FileName = "-",
                RecordCount = 0,
                Status = item.Sukses ? BotStatus.Success : BotStatus.Warning,
                Message = $"{item.Langkah}: {item.Pesan}"
            });
        }
    }

    private ITransferService GetActiveTransferService()
    {
        if (DarsanaConfig.IsSftp)
        {
            // Port 21 = FTP standar cPanel (FluentFTP), Port 22 = SFTP SSH (SSH.NET)
            return DarsanaConfig.Port == 21 ? _ftpTransferService : _sftpTransferService;
        }
        return _darsanaApiService;
    }

    [RelayCommand]
    public async Task TestDarsanaConnectionAsync()
    {
        var service = GetActiveTransferService();
        var protocolName = DarsanaConfig.IsSftp ? (DarsanaConfig.Port == 21 ? "FTP (Port 21)" : "SFTP (Port 22)") : "API";

        StatusMessage = $"Menguji koneksi {protocolName} ke server cPanel...";
        var (success, msg) = await service.TestConnectionAsync(DarsanaConfig);
        CurrentStatus = success ? BotStatus.Success : BotStatus.Warning;
        StatusMessage = msg;

        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = $"Tes Koneksi {protocolName}",
            FileName = "-",
            RecordCount = 0,
            Status = success ? BotStatus.Success : BotStatus.Error,
            Message = msg
        });
    }

    /// <summary>
    /// TOMBOL 1: Uji coba Tahap 1 s/d 3 saja (Download dari SAP & Validasi CSV Lokal).
    /// Berhenti di lokal, tanpa melakukan upload ke hosting sama sekali.
    /// </summary>
    [RelayCommand]
    public async Task RunPhase1To3Async()
    {
        if (IsRunning) return;

        IsRunning = true;
        CurrentStatus = BotStatus.Running;
        StatusMessage = "Menjalankan Uji Coba Tahap 1 s.d 3 (SAP -> CSV Lokal)...";

        // Tahap 1
        CurrentPhase = 1;
        ProgressValue = 25;
        PhaseStatusText = "Tahap 1: Memeriksa parameter konfigurasi SAP...";
        await Task.Delay(300);

        // Tahap 2
        CurrentPhase = 2;
        ProgressValue = 55;
        PhaseStatusText = "Tahap 2: Menghubungi SAP GUI -> Login -> ZFM001 -> Download CSV...";

        var outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz", "exports");

        var sapResult = await _sapAutomationService.ExecuteZfm001DownloadAsync(
            systemId: SapConfig.SystemId,
            client: SapConfig.Client,
            username: SapConfig.Username,
            password: SapConfig.EncryptedPassword,
            fmArea: SapConfig.FmArea,
            budgetCategory: SapConfig.BudgetCategory,
            version: SapConfig.Version,
            fiscalYear: SapConfig.FiscalYear,
            fromPeriod: SapConfig.FromPeriod,
            toPeriod: SapConfig.ToPeriod,
            fundsCenterFrom: SapConfig.FundsCenterFrom,
            fundsCenterTo: SapConfig.FundsCenterTo,
            commitmentItem: SapConfig.CommitmentItem,
            outputDirectory: outputDir,
            statusCallback: (msg) => { PhaseStatusText = $"Tahap 2: {msg}"; });

        if (!sapResult.Success)
        {
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Tahap 2 Gagal: {sapResult.Message}";
            PhaseStatusText = "Otomasi SAP dihentikan karena kendala.";
            IsRunning = false;

            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = "Tahap 2: SAP Automation",
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Error,
                Message = sapResult.Message
            });
            return;
        }

        // Tahap 3
        CurrentPhase = 3;
        ProgressValue = 100;
        PhaseStatusText = "Tahap 3: Memvalidasi CSV & menghitung SHA-256...";

        var validationResult = await _csvValidationService.ValidateAndParseZfm001CsvAsync(
            sapResult.ExportedFilePath,
            statusCallback: (msg) => { PhaseStatusText = $"Tahap 3: {msg}"; });

        if (!validationResult.IsValid)
        {
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Tahap 3 Gagal: {validationResult.Message}";
            PhaseStatusText = "File CSV tidak lolos validasi.";
        }
        else
        {
            CurrentStatus = BotStatus.Success;
            LastRunTime = DateTime.Now.ToString("dd MMM yyyy, HH:mm:ss");
            StatusMessage = $"Uji Tahap 1-3 SUKSES! File CSV lokal siap: {validationResult.FileName} ({validationResult.RowsImported} baris).";
            PhaseStatusText = $"Selesai Tahap 1-3. File tersimpan: {validationResult.FileName} (Siap diuji upload pada Tombol 2).";
        }

        IsRunning = false;
        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = "Uji Tahap 1-3 (SAP -> CSV)",
            FileName = validationResult.FileName,
            RecordCount = validationResult.RowsImported,
            Status = validationResult.IsValid ? BotStatus.Success : BotStatus.Error,
            Message = validationResult.Message
        });
    }

    /// <summary>
    /// TOMBOL 2: Uji coba Tahap 4 Saja (Upload CSV Terakhir ke Hosting via FTP/SFTP).
    /// Mengambil file CSV yang sudah ada di lokal tanpa login ke SAP sama sekali!
    /// </summary>
    [RelayCommand]
    public async Task RunPhase4OnlyAsync()
    {
        if (IsRunning) return;

        var outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz", "exports");
        if (!Directory.Exists(outputDir))
        {
            StatusMessage = "Folder export lokal belum ada. Silakan jalankan Tahap 1 s.d 3 terlebih dahulu.";
            return;
        }

        // Cari file CSV terbaru yang ada di folder exports
        var latestCsv = Directory.GetFiles(outputDir, "*.csv")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTime)
            .FirstOrDefault();

        if (latestCsv == null)
        {
            StatusMessage = "Tidak ada file CSV yang ditemukan di folder exports. Jalankan Tahap 1 s.d 3 terlebih dahulu untuk mengunduh dari SAP.";
            return;
        }

        IsRunning = true;
        CurrentStatus = BotStatus.Running;
        StatusMessage = $"Menjalankan Uji Tahap 4 Saja menggunakan file lokal: {latestCsv.Name} (Tanpa login SAP)...";

        // Tahap 3: Validasi file lokal CSV terlebih dahulu
        CurrentPhase = 3;
        ProgressValue = 30;
        PhaseStatusText = $"Membaca & memvalidasi file lokal: {latestCsv.Name}...";

        var validationResult = await _csvValidationService.ValidateAndParseZfm001CsvAsync(
            latestCsv.FullName,
            statusCallback: (msg) => { PhaseStatusText = msg; });

        if (!validationResult.IsValid)
        {
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Validasi gagal: {validationResult.Message}";
            IsRunning = false;
            return;
        }

        // Tahap 4: Upload ke hosting (CSV SAP + 3 File XLSX Stream2)
        CurrentPhase = 4;
        ProgressValue = 60;
        var service = GetActiveTransferService();
        var protocolName = DarsanaConfig.IsSftp ? (DarsanaConfig.Port == 21 ? "FTP (Port 21)" : "SFTP (Port 22)") : "API";

        PhaseStatusText = $"Mengunggah CSV SAP ({validationResult.FileName}) via {protocolName}...";

        var transferResult = await service.UploadToWebDarsanaAsync(
            validationResult,
            DarsanaConfig,
            statusCallback: (msg) => { PhaseStatusText = msg; });

        var uploadedFilesList = new List<string>();
        var uploadErrors = new List<string>();

        if (transferResult.Success)
        {
            uploadedFilesList.Add(validationResult.FileName);
        }
        else
        {
            uploadErrors.Add($"CSV SAP: {transferResult.Message}");
        }

        // Cari 3 file Excel Stream2 terbaru dari folder exports/stream2
        var stream2Dir = Path.Combine(outputDir, "stream2");
        var stream2Files = new List<FileInfo>();

        if (Directory.Exists(stream2Dir))
        {
            // Cari dari subdirektori tanggal (yyyyMMdd) terbaru
            var latestDateDir = Directory.GetDirectories(stream2Dir)
                .Select(d => new DirectoryInfo(d))
                .OrderByDescending(d => d.Name)
                .FirstOrDefault();

            if (latestDateDir != null && Directory.Exists(latestDateDir.FullName))
            {
                stream2Files = Directory.GetFiles(latestDateDir.FullName, "*.xlsx")
                    .Concat(Directory.GetFiles(latestDateDir.FullName, "*.xls"))
                    .Select(f => new FileInfo(f))
                    .ToList();
            }

            // Fallback juga cari langsung di root folder stream2 jika ada
            if (stream2Files.Count == 0)
            {
                stream2Files = Directory.GetFiles(stream2Dir, "*.xlsx", SearchOption.AllDirectories)
                    .Concat(Directory.GetFiles(stream2Dir, "*.xls", SearchOption.AllDirectories))
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(3)
                    .ToList();
            }
        }

        if (stream2Files.Count > 0)
        {
            ProgressValue = 75;
            PhaseStatusText = $"Mengunggah {stream2Files.Count} file Excel Stream2 ke hosting...";

            foreach (var sFile in stream2Files)
            {
                PhaseStatusText = $"Mengunggah {sFile.Name} via {protocolName}...";
                var upRes = await service.UploadFileAsync(sFile.FullName, DarsanaConfig, (msg) => PhaseStatusText = msg);
                if (upRes.Success)
                {
                    uploadedFilesList.Add(sFile.Name);
                }
                else
                {
                    uploadErrors.Add($"{sFile.Name}: {upRes.Message}");
                }
            }
        }
        else
        {
            uploadErrors.Add("File Excel Stream2 belum ada di folder exports/stream2 (Jalankan Tombol 3 terlebih dahulu untuk unduh)");
        }

        ProgressValue = 100;
        IsRunning = false;
        LastRunTime = DateTime.Now.ToString("dd MMM yyyy, HH:mm:ss");

        if (uploadErrors.Count == 0)
        {
            CurrentStatus = BotStatus.Success;
            StatusMessage = $"Uji Upload SUKSES! {uploadedFilesList.Count} file (1 CSV SAP + {stream2Files.Count} Excel Stream2) berhasil diunggah ke hosting.";
            PhaseStatusText = $"Upload Selesai: {string.Join(", ", uploadedFilesList)}";
        }
        else if (uploadedFilesList.Count > 0)
        {
            CurrentStatus = BotStatus.Warning;
            StatusMessage = $"Upload Sebagian Berhasil ({uploadedFilesList.Count} file): {string.Join(", ", uploadedFilesList)}. Catatan: {string.Join("; ", uploadErrors)}";
            PhaseStatusText = $"Upload sebagian sukses ({uploadedFilesList.Count} file terunggah).";
        }
        else
        {
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Gagal unggah ke server hosting: {string.Join("; ", uploadErrors)}";
            PhaseStatusText = "Gagal unggah ke server hosting.";
        }

        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = $"Uji Upload Hosting (CSV + Stream2)",
            FileName = string.Join(", ", uploadedFilesList.Count > 0 ? uploadedFilesList : new List<string> { validationResult.FileName }),
            RecordCount = validationResult.RowsImported,
            Status = CurrentStatus,
            Message = StatusMessage
        });
    }

    /// <summary>
    /// TOMBOL 3: Ekstraksi Nyata Web Portal STREAM2 AirNav (Terminal Charge, Enroute Charge, Movement) periode H-1.
    /// Tombol ini dapat disembunyikan (IsTestControlsVisible = false) setelah masa uji coba selesai.
    /// </summary>
    [RelayCommand]
    public async Task RunStream2DownloadAsync()
    {
        if (IsRunning) return;

        IsRunning = true;
        CurrentStatus = BotStatus.Running;

        var targetDate = DateTime.Today.AddDays(-Stream2Config.TargetDaysAgo);
        StatusMessage = $"Menghubungi Stream2 (H-1: {targetDate:dd MMM yyyy}) dari {Stream2Config.Url}...";
        ProgressValue = 15;
        PhaseStatusText = $"Stream2: Membuka portal & login sebagai {Stream2Config.Username}...";

        var outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz", "exports", "stream2", targetDate.ToString("yyyyMMdd"));

        var streamResult = await _stream2AutomationService.DownloadReportsAsync(
            baseUrl: Stream2Config.Url,
            username: Stream2Config.Username,
            password: Stream2Config.EncryptedPassword,
            targetDate: targetDate,
            outputDirectory: outputDir,
            branchCode: Stream2Config.BranchCode,
            downloadTerminal: Stream2Config.DownloadTerminalCharge,
            downloadEnroute: Stream2Config.DownloadEnrouteCharge,
            downloadMovement: Stream2Config.DownloadMovement,
            statusCallback: (msg) =>
            {
                PhaseStatusText = msg;
                if (ProgressValue < 70) ProgressValue += 10;
            });

        if (streamResult.Success)
        {
            var uploadedCount = 0;
            var uploadErrors = new List<string>();

            if (streamResult.DownloadedFiles.Count > 0)
            {
                PhaseStatusText = $"Mengunggah {streamResult.DownloadedFiles.Count} file Stream2 ke server hosting...";
                var transferService = GetActiveTransferService();

                foreach (var file in streamResult.DownloadedFiles)
                {
                    var fName = Path.GetFileName(file);
                    PhaseStatusText = $"Mengunggah {fName} ke server hosting...";
                    var uploadResult = await transferService.UploadFileAsync(file, DarsanaConfig, (msg) => PhaseStatusText = msg);
                    if (uploadResult.Success)
                    {
                        uploadedCount++;
                    }
                    else
                    {
                        uploadErrors.Add($"{fName}: {uploadResult.Message}");
                    }
                }
            }

            ProgressValue = 100;
            IsRunning = false;
            LastRunTime = DateTime.Now.ToString("dd MMM yyyy, HH:mm:ss");

            if (uploadErrors.Count == 0)
            {
                CurrentStatus = BotStatus.Success;
                StatusMessage = $"Unduh & Unggah Stream2 SUKSES! {streamResult.TotalDownloaded} file berhasil diunduh dan diunggah ke hosting.";
                PhaseStatusText = $"Selesai ({uploadedCount}/{streamResult.TotalDownloaded} terunggah): {string.Join(", ", streamResult.DownloadedFiles.Select(Path.GetFileName))}";
            }
            else
            {
                CurrentStatus = BotStatus.Warning;
                StatusMessage = $"Unduh Stream2 Sukses, tetapi unggah ke hosting memiliki kendala: {string.Join("; ", uploadErrors)}";
                PhaseStatusText = $"Unduh selesai, upload {uploadedCount}/{streamResult.TotalDownloaded} file sukses.";
            }
        }
        else
        {
            ProgressValue = 100;
            IsRunning = false;
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Stream2 Gagal: {streamResult.Message}";
            PhaseStatusText = "Gagal mengunduh laporan dari portal Stream2. Pastikan PC terhubung ke intranet AirNav.";
        }

        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = "Stream2 (Unduh & Unggah Hosting)",
            FileName = streamResult.DownloadedFiles.Count > 0 ? string.Join(", ", streamResult.DownloadedFiles.Select(Path.GetFileName)) : "-",
            RecordCount = streamResult.TotalDownloaded,
            Status = streamResult.Success ? (CurrentStatus == BotStatus.Warning ? BotStatus.Warning : BotStatus.Success) : BotStatus.Error,
            Message = streamResult.Success ? StatusMessage : streamResult.Message
        });
    }

    [RelayCommand]
    public Task RunManualSyncAsync()
    {
        return RunSelectiveSyncAsync(
            runSap: true,
            runTerminal: Stream2Config.DownloadTerminalCharge,
            runEnroute: Stream2Config.DownloadEnrouteCharge,
            runMovement: Stream2Config.DownloadMovement,
            syncLabel: "Semua Data (SAP + Stream2)");
    }

    [RelayCommand]
    public Task RunSelectiveSyncByModeAsync(string mode)
    {
        var m = (mode ?? "all").Trim().ToLowerInvariant();
        return m switch
        {
            "sap" => RunSelectiveSyncAsync(true, false, false, false, "SAP Saja"),
            "terminal" => RunSelectiveSyncAsync(false, true, false, false, "Terminal Charge Saja"),
            "enroute" => RunSelectiveSyncAsync(false, false, true, false, "Enroute Charge Saja"),
            "movement" => RunSelectiveSyncAsync(false, false, false, true, "Movement Saja"),
            _ => RunSelectiveSyncAsync(
                true,
                Stream2Config.DownloadTerminalCharge,
                Stream2Config.DownloadEnrouteCharge,
                Stream2Config.DownloadMovement,
                "Semua Data (SAP + Stream2)")
        };
    }

    public async Task RunSelectiveSyncAsync(
        bool runSap,
        bool runTerminal,
        bool runEnroute,
        bool runMovement,
        string syncLabel)
    {
        if (IsRunning) return;

        IsRunning = true;
        CurrentStatus = BotStatus.Running;
        StatusMessage = $"Menjalankan sinkronisasi: {syncLabel}...";

        // =========================================================================
        // TAHAP 1: Verifikasi Parameter Konfigurasi
        // =========================================================================
        CurrentPhase = 1;
        ProgressValue = 15;
        PhaseStatusText = $"Tahap 1: Mempersiapkan sinkronisasi {syncLabel}...";
        await Task.Delay(250);

        // =========================================================================
        // TAHAP 2 s.d 4: Eksekusi Otomasi SAP GUI & Upload ke Hosting (Jika dipilih)
        // =========================================================================
        var outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz", "exports");
        ITransferService transferService = GetActiveTransferService();
        var protocolName = DarsanaConfig.IsSftp ? (DarsanaConfig.Port == 21 ? "FTP (Port 21)" : "SFTP (Port 22)") : "API";

        bool sapSuccess = false;
        string sapFileName = "-";
        int sapRows = 0;
        string? sapError = null;

        if (runSap)
        {
            CurrentPhase = 2;
            ProgressValue = 35;
            PhaseStatusText = "Tahap 2: Menghubungi SAP GUI -> Login -> ZFM001 -> Download CSV...";
            try
            {
                var sapResult = await _sapAutomationService.ExecuteZfm001DownloadAsync(
                    systemId: SapConfig.SystemId,
                    client: SapConfig.Client,
                    username: SapConfig.Username,
                    password: SapConfig.EncryptedPassword,
                    fmArea: SapConfig.FmArea,
                    budgetCategory: SapConfig.BudgetCategory,
                    version: SapConfig.Version,
                    fiscalYear: SapConfig.FiscalYear,
                    fromPeriod: SapConfig.FromPeriod,
                    toPeriod: SapConfig.ToPeriod,
                    fundsCenterFrom: SapConfig.FundsCenterFrom,
                    fundsCenterTo: SapConfig.FundsCenterTo,
                    commitmentItem: SapConfig.CommitmentItem,
                    outputDirectory: outputDir,
                    statusCallback: (msg) => { PhaseStatusText = $"SAP: {msg}"; });

                if (!sapResult.Success)
                {
                    sapError = $"Download SAP gagal: {sapResult.Message}";
                    if (TelegramConfig.IsEnabled)
                    {
                        var errPng = CaptureDesktopScreenshotPng();
                        if (errPng != null && errPng.Length > 0)
                        {
                            _ = _telegramService.SendPhotoAsync(
                                TelegramConfig,
                                errPng,
                                $"sap_error_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                                $"⚠️ <b>[FOTO LAYAR SAAT SAP ERROR]</b>\nPC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>\nError: <code>{System.Net.WebUtility.HtmlEncode(sapResult.Message)}</code>");
                        }
                    }
                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = DateTime.Now,
                        Step = "SAP Automation (Download)",
                        FileName = "-",
                        RecordCount = 0,
                        Status = BotStatus.Error,
                        Message = sapResult.Message
                    });
                }
                else
                {
                    CurrentPhase = 3;
                    ProgressValue = 50;
                    PhaseStatusText = "Tahap 3: Memvalidasi struktur kolom CSV ZFM001...";

                    var validationResult = await _csvValidationService.ValidateAndParseZfm001CsvAsync(
                        sapResult.ExportedFilePath,
                        statusCallback: (msg) => { PhaseStatusText = $"Validasi CSV: {msg}"; });

                    sapFileName = validationResult.FileName;
                    sapRows = validationResult.RowsImported;

                    if (!validationResult.IsValid)
                    {
                        sapError = $"Validasi CSV SAP tidak sesuai: {validationResult.Message}";
                        ExecutionHistory.Insert(0, new ExecutionHistoryItem
                        {
                            Timestamp = DateTime.Now,
                            Step = "Validasi CSV SAP",
                            FileName = validationResult.FileName,
                            RecordCount = 0,
                            Status = BotStatus.Error,
                            Message = validationResult.Message
                        });
                    }
                    else
                    {
                        CurrentPhase = 4;
                        ProgressValue = 65;
                        PhaseStatusText = $"Tahap 4: Mengunggah CSV SAP via {protocolName}...";

                        var transferResult = await transferService.UploadToWebDarsanaAsync(
                            validationResult,
                            DarsanaConfig,
                            statusCallback: (msg) => { PhaseStatusText = $"Upload SAP: {msg}"; });

                        if (!transferResult.Success)
                        {
                            sapError = $"Upload CSV SAP gagal: {transferResult.Message}";
                            ExecutionHistory.Insert(0, new ExecutionHistoryItem
                            {
                                Timestamp = DateTime.Now,
                                Step = "Upload CSV SAP",
                                FileName = validationResult.FileName,
                                RecordCount = validationResult.RowsImported,
                                Status = BotStatus.Error,
                                Message = transferResult.Message
                            });
                        }
                        else
                        {
                            sapSuccess = true;
                            ExecutionHistory.Insert(0, new ExecutionHistoryItem
                            {
                                Timestamp = DateTime.Now,
                                Step = "Upload CSV SAP Sukses",
                                FileName = validationResult.FileName,
                                RecordCount = transferResult.RowsImportedOnServer,
                                Status = BotStatus.Success,
                                Message = $"Berhasil mengunggah CSV SAP ({transferResult.RowsImportedOnServer} baris) ke server."
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sapError = $"Error SAP: {ex.Message}";
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "SAP Error",
                    FileName = "-",
                    RecordCount = 0,
                    Status = BotStatus.Error,
                    Message = ex.Message
                });
            }
        }

        // =========================================================================
        // TAHAP 5 (STREAM2): Unduh Laporan Stream2 yang Dipilih & Upload ke Hosting
        // =========================================================================
        bool runAnyStream2 = runTerminal || runEnroute || runMovement;
        var stream2UploadedFiles = new List<string>();
        var stream2Errors = new List<string>();

        if (runAnyStream2)
        {
            CurrentPhase = 5;
            ProgressValue = 80;
            PhaseStatusText = $"Tahap 5: Menghubungi Web Stream2 ({syncLabel})...";

            try
            {
                var targetDate = DateTime.Today.AddDays(-Stream2Config.TargetDaysAgo);
                var stream2OutDir = Path.Combine(outputDir, "stream2", targetDate.ToString("yyyyMMdd"));

                var streamResult = await _stream2AutomationService.DownloadReportsAsync(
                    baseUrl: Stream2Config.Url,
                    username: Stream2Config.Username,
                    password: Stream2Config.EncryptedPassword,
                    targetDate: targetDate,
                    outputDirectory: stream2OutDir,
                    branchCode: Stream2Config.BranchCode,
                    downloadTerminal: runTerminal,
                    downloadEnroute: runEnroute,
                    downloadMovement: runMovement,
                    statusCallback: (msg) => { PhaseStatusText = $"Stream2: {msg}"; });

                if (streamResult.DownloadedFiles.Count > 0)
                {
                    PhaseStatusText = $"Mengunggah {streamResult.DownloadedFiles.Count} file Stream2 ke server hosting...";
                    foreach (var sFile in streamResult.DownloadedFiles)
                    {
                        var fName = Path.GetFileName(sFile);
                        PhaseStatusText = $"Mengunggah {fName} ke server hosting...";
                        var upRes = await transferService.UploadFileAsync(sFile, DarsanaConfig, (msg) => PhaseStatusText = msg);
                        if (upRes.Success)
                        {
                            stream2UploadedFiles.Add(fName);
                        }
                        else
                        {
                            stream2Errors.Add($"{fName}: {upRes.Message}");
                        }
                    }

                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = DateTime.Now,
                        Step = $"Stream2 ({syncLabel})",
                        FileName = string.Join(", ", stream2UploadedFiles.Count > 0 ? stream2UploadedFiles : streamResult.DownloadedFiles.Select(Path.GetFileName)),
                        RecordCount = stream2UploadedFiles.Count,
                        Status = stream2Errors.Count == 0 ? BotStatus.Success : BotStatus.Warning,
                        Message = stream2Errors.Count == 0
                            ? $"Berhasil mengunduh & mengunggah {stream2UploadedFiles.Count} file Stream2 ke hosting."
                            : $"Sebagian file Stream2 gagal diunggah: {string.Join("; ", stream2Errors)}"
                    });
                }
                else
                {
                    stream2Errors.Add($"Stream2 tidak menghasilkan file: {streamResult.Message}");
                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = DateTime.Now,
                        Step = $"Stream2 Gagal ({syncLabel})",
                        FileName = "-",
                        RecordCount = 0,
                        Status = BotStatus.Warning,
                        Message = streamResult.Message
                    });
                }
            }
            catch (Exception ex)
            {
                stream2Errors.Add($"Error Stream2: {ex.Message}");
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "Stream2 Exception",
                    FileName = "-",
                    RecordCount = 0,
                    Status = BotStatus.Error,
                    Message = ex.Message
                });
            }
        }

        // =========================================================================
        // REKAP HASIL AKHIR & STATUS LOG
        // =========================================================================
        ProgressValue = 100;
        IsRunning = false;
        LastRunTime = DateTime.Now.ToString("dd MMM yyyy, HH:mm:ss");

        var summaryParts = new List<string>();
        if (runSap)
        {
            if (sapSuccess) summaryParts.Add($"SAP SUKSES ({sapRows} baris)");
            else if (sapError != null) summaryParts.Add($"SAP GAGAL ({sapError})");
        }

        if (runAnyStream2)
        {
            if (stream2UploadedFiles.Count > 0)
                summaryParts.Add($"Stream2 SUKSES ({stream2UploadedFiles.Count} file: {string.Join(", ", stream2UploadedFiles)})");
            if (stream2Errors.Count > 0)
                summaryParts.Add($"Stream2 CATATAN: {string.Join("; ", stream2Errors)}");
        }

        bool allRequestedSucceeded = (!runSap || sapSuccess) && (!runAnyStream2 || (stream2UploadedFiles.Count > 0 && stream2Errors.Count == 0));
        bool anySucceeded = sapSuccess || stream2UploadedFiles.Count > 0;

        if (allRequestedSucceeded && anySucceeded)
        {
            CurrentStatus = BotStatus.Success;
            StatusMessage = $"Sinkronisasi [{syncLabel}] SUKSES! {string.Join(" | ", summaryParts)}";
            PhaseStatusText = $"Sukses: {string.Join(" | ", summaryParts)}";
        }
        else if (anySucceeded)
        {
            CurrentStatus = BotStatus.Warning;
            StatusMessage = $"Sinkronisasi [{syncLabel}] Sebagian Berhasil: {string.Join(" | ", summaryParts)}";
            PhaseStatusText = $"Selesai (Parsial): {string.Join(" | ", summaryParts)}";
        }
        else
        {
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Sinkronisasi [{syncLabel}] Gagal: {string.Join(" | ", summaryParts)}";
            PhaseStatusText = "Tidak ada data yang berhasil diunggah.";
        }

        var allUploadedNames = new List<string>();
        if (sapSuccess && sapFileName != "-") allUploadedNames.Add(sapFileName);
        allUploadedNames.AddRange(stream2UploadedFiles);

        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = $"Ringkasan: {syncLabel}",
            FileName = allUploadedNames.Count > 0 ? string.Join(", ", allUploadedNames) : "-",
            RecordCount = sapRows + stream2UploadedFiles.Count,
            Status = CurrentStatus,
            Message = StatusMessage
        });

        // Tutup SAP GUI otomatis setelah sync SAP selesai agar hemat RAM server
        if (runSap && TelegramConfig.AutoCloseSapAfterSync && _watchdogService.IsSapRunning())
        {
            var closeRes = _watchdogService.TryCloseSap();
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = "Auto-Close SAP GUI",
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Success,
                Message = closeRes.Message
            });
        }

        // Kirim Notifikasi Telegram jika aktif
        if (TelegramConfig.IsEnabled && TelegramConfig.NotifyOnUploadSuccess)
        {
            var icon = CurrentStatus == BotStatus.Success ? "✅" : (CurrentStatus == BotStatus.Warning ? "⚠️" : "❌");
            var tgMsg = $"{icon} <b>[DARBOT SYNC: {System.Net.WebUtility.HtmlEncode(syncLabel)}]</b>\n" +
                        $"PC: <code>{Environment.MachineName}</code>\n" +
                        $"Waktu: {DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB\n" +
                        $"Status: <b>{CurrentStatus}</b>\n" +
                        $"Detail: {System.Net.WebUtility.HtmlEncode(StatusMessage)}";
            _ = _telegramService.SendMessageAsync(TelegramConfig, tgMsg);
        }
    }

    [RelayCommand]
    public async Task TestTelegramAsync()
    {
        if (string.IsNullOrWhiteSpace(TelegramConfig.BotToken) || string.IsNullOrWhiteSpace(TelegramConfig.ChatId))
        {
            TelegramTestStatusText = "⚠️ Isi Bot Token dan Chat ID Telegram terlebih dahulu!";
            StatusMessage = TelegramTestStatusText;
            System.Windows.MessageBox.Show(TelegramTestStatusText, "Darbot - Tes Telegram", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        TelegramTestStatusText = "⏳ Sedang mengirim pesan tes ke Telegram...";
        var prevEnabled = TelegramConfig.IsEnabled;
        TelegramConfig.IsEnabled = true;

        var msg = $"🤖 <b>[TES KONEKSI DARBOT]</b>\n" +
                  $"PC Server: <code>{Environment.MachineName}</code>\n" +
                  $"Waktu: {DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB\n" +
                  $"Status: Koneksi Bot Telegram <b>BERHASIL</b> terhubung!";

        var res = await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, msg, GetMainTelegramKeyboard());
        if (res.Success)
        {
            _ = _telegramService.RegisterBotCommandsAsync(TelegramConfig);
        }
        TelegramConfig.IsEnabled = prevEnabled || res.Success;
        TelegramTestStatusText = res.Success ? $"✅ {res.Message}" : $"❌ {res.Message}";
        StatusMessage = TelegramTestStatusText;

        System.Windows.MessageBox.Show(
            TelegramTestStatusText,
            res.Success ? "Darbot - Telegram Berhasil" : "Darbot - Telegram Gagal",
            System.Windows.MessageBoxButton.OK,
            res.Success ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Error);
    }

    [RelayCommand]
    public async Task RunMyInvoiceSapPostingAsync()
    {
        if (IsRunning) return;

        if (string.IsNullOrWhiteSpace(MyInvoiceConfig.BaseUrl) || string.IsNullOrWhiteSpace(MyInvoiceConfig.ApiToken))
        {
            StatusMessage = "⚠️ Isi URL Web MyInvoice dan API Token (DARBOT_SAP_TOKEN) di menu Konfigurasi Sistem terlebih dahulu!";
            MyInvoiceTestStatusText = StatusMessage;
            return;
        }

        IsRunning = true;
        CurrentStatus = BotStatus.Running;
        ProgressValue = 15;
        PhaseStatusText = "MyInvoice ➔ SAP: Mengambil antrean transaksi siap posting...";
        StatusMessage = "Menarik antrean transaksi dari Web MyInvoice...";

        try
        {
            var fetch = await _myInvoiceSapService.FetchQueueAsync(MyInvoiceConfig);
            if (!fetch.Success)
            {
                // Auto-backoff 15 menit jika koneksi gagal agar tidak memicu blokir firewall hosting
                _myInvoiceBackoffUntil = DateTime.Now.AddMinutes(15);

                CurrentStatus = BotStatus.Error;
                StatusMessage = fetch.Message;
                PhaseStatusText = fetch.Message;
                ProgressValue = 100;
                IsRunning = false;

                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "MyInvoice ➔ SAP (Fetch Queue)",
                    FileName = "-",
                    RecordCount = 0,
                    Status = BotStatus.Error,
                    Message = $"{fetch.Message} (Jeda otomatis 15 menit)"
                });

                // Anti-spam Telegram: kirim alert error koneksi maksimal 1 kali per 30 menit
                if (TelegramConfig.IsEnabled && (DateTime.Now - _lastMyInvoiceErrorAlertTime).TotalMinutes >= 30)
                {
                    _lastMyInvoiceErrorAlertTime = DateTime.Now;
                    await _telegramService.SendMessageAsync(
                        TelegramConfig,
                        $"❌ <b>[MYINVOICE ➔ SAP GAGAL]</b>\n{System.Net.WebUtility.HtmlEncode(fetch.Message)}\n\n<i>Darbot otomatis jeda 15 menit agar ramah firewall hosting (alert berikutnya maks. 30 menit lagi).</i>",
                        queueIfOffline: false);
                }
                return;
            }

            // Koneksi sukses: reset backoff & cooldown error
            _myInvoiceBackoffUntil = DateTime.MinValue;
            _lastMyInvoiceErrorAlertTime = DateTime.MinValue;

            if (fetch.Items.Count == 0)
            {
                CurrentStatus = BotStatus.Success;
                StatusMessage = "Antrean MyInvoice kosong (tidak ada transaksi berstatus 'queued').";
                PhaseStatusText = StatusMessage;
                ProgressValue = 100;
                IsRunning = false;
                LastRunTime = DateTime.Now.ToString("dd MMM yyyy, HH:mm:ss");
                // Jangan kirim notif Telegram jika antrean kosong agar tidak mengganggu HP
                return;
            }

            int postedCount = 0;
            int failedCount = 0;
            var postedLogs = new List<string>();
            var failedLogs = new List<string>();

            for (int i = 0; i < fetch.Items.Count; i++)
            {
                var item = fetch.Items[i];
                ProgressValue = 20 + ((i + 1) * 75.0 / fetch.Items.Count);
                PhaseStatusText = $"Posting ({i + 1}/{fetch.Items.Count}): {item.ReferenceNo} ({item.CustomerName})...";

                var postRes = await _sapAutomationService.PostJournalF02Async(
                    item,
                    SapConfig,
                    docType: MyInvoiceConfig.DocType,
                    customerPostingKey: MyInvoiceConfig.CustomerPostingKey,
                    customerReconAccount: MyInvoiceConfig.CustomerReconAccount,
                    statusCallback: (msg) => PhaseStatusText = msg);

                if (postRes.Success)
                {
                    postedCount++;
                    await _myInvoiceSapService.ReportSuccessAsync(MyInvoiceConfig, item.Id, postRes.DocumentNumber, postRes.Message);
                    postedLogs.Add($"• {item.ReferenceNo} ➔ Doc SAP: <b>{postRes.DocumentNumber}</b> (Rp {item.Amount:N0})");

                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = DateTime.Now,
                        Step = $"Post SAP ({item.Tcode})",
                        FileName = item.ReferenceNo,
                        RecordCount = 1,
                        Status = BotStatus.Success,
                        Message = $"Posted! Doc SAP: {postRes.DocumentNumber} | {item.CustomerName} | Rp {item.Amount:N0}"
                    });
                }
                else
                {
                    failedCount++;
                    await _myInvoiceSapService.ReportFailedAsync(MyInvoiceConfig, item.Id, postRes.Message);
                    failedLogs.Add($"• {item.ReferenceNo} ➔ ❌ {System.Net.WebUtility.HtmlEncode(postRes.Message)}");

                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = DateTime.Now,
                        Step = $"Post SAP Gagal ({item.Tcode})",
                        FileName = item.ReferenceNo,
                        RecordCount = 0,
                        Status = BotStatus.Error,
                        Message = postRes.Message
                    });
                }
            }

            ProgressValue = 100;
            LastRunTime = DateTime.Now.ToString("dd MMM yyyy, HH:mm:ss");
            _lastSapPostingActivity = DateTime.Now; // Catat aktivitas terakhir untuk Auto-Close SAP setelah idle 5 menit
            CurrentStatus = failedCount == 0 ? BotStatus.Success : (postedCount > 0 ? BotStatus.Warning : BotStatus.Error);
            StatusMessage = $"Posting MyInvoice ➔ SAP selesai: {postedCount} Sukses, {failedCount} Gagal dari {fetch.Items.Count} transaksi.";
            PhaseStatusText = StatusMessage;

            if (TelegramConfig.IsEnabled)
            {
                var icon = failedCount == 0 ? "✅" : (postedCount > 0 ? "⚠️" : "❌");
                var details = string.Join("\n", postedLogs.Concat(failedLogs));
                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"{icon} <b>[LAPORAN POSTING MYINVOICE ➔ SAP]</b>\n" +
                    $"PC: <code>{Environment.MachineName}</code>\n" +
                    $"Hasil: <b>{postedCount} Sukses</b>, <b>{failedCount} Gagal</b>\n\n{details}");
            }
        }
        catch (Exception ex)
        {
            CurrentStatus = BotStatus.Error;
            StatusMessage = $"Error Posting MyInvoice ➔ SAP: {ex.Message}";
            PhaseStatusText = StatusMessage;
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    public async Task TestMyInvoiceConnectionAsync()
    {
        if (string.IsNullOrWhiteSpace(MyInvoiceConfig.BaseUrl) || string.IsNullOrWhiteSpace(MyInvoiceConfig.ApiToken))
        {
            MyInvoiceTestStatusText = "⚠️ Isi URL MyInvoice dan API Token (DARBOT_SAP_TOKEN) terlebih dahulu!";
            System.Windows.MessageBox.Show(MyInvoiceTestStatusText, "Darbot - Tes MyInvoice", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        MyInvoiceTestStatusText = "⏳ Menghubungi API MyInvoice...";
        var res = await _myInvoiceSapService.FetchQueueAsync(MyInvoiceConfig);
        MyInvoiceTestStatusText = res.Success
            ? $"✅ Koneksi MyInvoice SUKSES! ({res.Items.Count} antrean ditemukan)."
            : $"❌ {res.Message}";

        // Jika saat tes ternyata menarik item, kembalikan statusnya atau informasikan
        System.Windows.MessageBox.Show(
            MyInvoiceTestStatusText,
            res.Success ? "Darbot - Koneksi MyInvoice Berhasil" : "Darbot - Koneksi MyInvoice Gagal",
            System.Windows.MessageBoxButton.OK,
            res.Success ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Error);
    }

    [RelayCommand]
    public void InstallWatchdog()
    {
        SaveSettings();
        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Atlaz.UI.exe");
        var res = _watchdogService.InstallOrUpdateExternalWatchdog(TelegramConfig, exePath, _configFilePath);
        StatusMessage = res.Message;
        RefreshWatchdogStatus();

        if (res.Success && TelegramConfig.IsEnabled)
        {
            _ = _telegramService.SendMessageAsync(
                TelegramConfig,
                $"🛡️ <b>[WATCHDOG AKTIF]</b>\nPC: <code>{Environment.MachineName}</code>\nWatchdog otomatis memantau <b>Atlaz</b>, <b>SAP GUI</b>, &amp; <b>Jaringan</b> setiap {Math.Max(1, TelegramConfig.MonitorIntervalMinutes)} menit.");
        }
    }

    [RelayCommand]
    public void UninstallWatchdog()
    {
        var res = _watchdogService.UninstallExternalWatchdog();
        StatusMessage = res.Message;
        RefreshWatchdogStatus();

        // Kirim heartbeat awal & daftarkan tombol menu Telegram saat Darbot menyala
        _ = SendHeartbeatIfDueAsync(force: true);
        if (TelegramConfig.IsEnabled)
        {
            _ = _telegramService.RegisterBotCommandsAsync(TelegramConfig);
        }
    }

    private async void OnTelegramCommandPollTick(object? sender, EventArgs e)
    {
        if (_isPollingTelegram || !TelegramConfig.IsEnabled || !TelegramConfig.EnableRemoteCommands)
            return;

        _isPollingTelegram = true;
        try
        {
            var (commands, documents) = await _telegramService.PollAuthorizedUpdatesAsync(TelegramConfig);
            foreach (var rawCmd in commands)
            {
                await HandleTelegramCommandAsync(rawCmd);
            }
            foreach (var doc in documents)
            {
                await HandleTelegramDocumentAsync(doc);
            }
        }
        catch
        {
            // Abaikan error sementara saat polling
        }
        finally
        {
            _isPollingTelegram = false;
        }
    }

    private static string? NormalizeTelegramDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        var formats = new[] { "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "yyyy/MM/dd" };
        if (DateTime.TryParseExact(clean, formats, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var dt))
        {
            return dt.ToString("yyyy-MM-dd");
        }
        return clean;
    }

    private async Task HandleTelegramDocumentAsync(TelegramIncomingDocument doc)
    {
        var caption = (doc.Caption ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(caption))
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                "⚠️ <b>Caption belum diisi!</b>\nUntuk menempelkan surat massal ke MyInvoice, kirim ulang file dengan format caption:\n\n" +
                "• <code>WADY | Private | 11-12-2026 20-12-2026</code>\n" +
                "• <code>WADY | Lion</code> <i>(otomatis periode 10-harian aktif)</i>\n" +
                "• <code>WADY</code> <i>(semua operator di WADY)</i>",
                GetMainTelegramKeyboard());
            return;
        }

        // Parse format: LOKASI | OPERATOR | DD-MM-YYYY DD-MM-YYYY (atau YYYY-MM-DD)
        var segments = caption.Split('|').Select(s => s.Trim()).ToArray();
        var location = segments.Length > 0 ? segments[0].ToUpperInvariant() : string.Empty;
        string? airline = segments.Length > 1 && !string.IsNullOrWhiteSpace(segments[1]) ? segments[1] : null;
        string? startDate = null;
        string? endDate = null;

        if (segments.Length > 2 && !string.IsNullOrWhiteSpace(segments[2]))
        {
            var dateParts = segments[2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (dateParts.Length >= 2)
            {
                startDate = NormalizeTelegramDate(dateParts[0]);
                endDate = NormalizeTelegramDate(dateParts[1]);
            }
        }

        if (string.IsNullOrWhiteSpace(location))
        {
            await _telegramService.SendMessageAsync(TelegramConfig, "⚠️ Kode lokasi (contoh: <code>WADY</code>) tidak terbaca dari caption.", queueIfOffline: false);
            return;
        }

        await _telegramService.SendMessageAsync(
            TelegramConfig,
            $"📎 Menerima file <code>{System.Net.WebUtility.HtmlEncode(doc.FileName)}</code>...\n" +
            $"Mengunggah &amp; menempelkan massal ke <b>{System.Net.WebUtility.HtmlEncode(location)}</b>" +
            (!string.IsNullOrWhiteSpace(airline) ? $" | Operator: <b>{System.Net.WebUtility.HtmlEncode(airline)}</b>" : "") + "...",
            queueIfOffline: false);

        var dl = await _telegramService.DownloadFileAsync(TelegramConfig, doc.FileId);
        if (!dl.Success || dl.Bytes.Length == 0)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ Gagal mengunduh file dari Telegram: {System.Net.WebUtility.HtmlEncode(dl.Message)}",
                GetMainTelegramKeyboard());
            return;
        }

        var res = await _myInvoiceSapService.AttachLetterBulkAsync(
            MyInvoiceConfig, dl.Bytes, doc.FileName, location, airline, startDate, endDate);

        ExecutionHistory.Insert(0, new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now,
            Step = "Telegram (Upload Surat Massal)",
            FileName = doc.FileName,
            RecordCount = res.UpdatedCount,
            Status = res.Success ? BotStatus.Success : BotStatus.Error,
            Message = res.Message
        });

        StatusMessage = res.Success ? $"✅ {res.Message}" : $"❌ {res.Message}";

        if (res.Success)
        {
            var periodInfo = !string.IsNullOrEmpty(res.StartDate) && !string.IsNullOrEmpty(res.EndDate)
                ? $"{res.StartDate} s.d. {res.EndDate}"
                : "Periode 10-harian aktif";

            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"✅ <b>[UPLOAD SURAT MASSAL BERHASIL]</b>\n" +
                $"• File: <code>{System.Net.WebUtility.HtmlEncode(doc.FileName)}</code>\n" +
                $"• Lokasi: <b>{System.Net.WebUtility.HtmlEncode(location)}</b>\n" +
                (!string.IsNullOrWhiteSpace(airline) ? $"• Operator: <b>{System.Net.WebUtility.HtmlEncode(airline)}</b>\n" : "") +
                $"• Periode: <code>{System.Net.WebUtility.HtmlEncode(periodInfo)}</code>\n" +
                $"• Ditempelkan ke: <b>{res.UpdatedCount} penerbangan sekaligus!</b>",
                GetMainTelegramKeyboard());
        }
        else
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ <b>[UPLOAD SURAT MASSAL GAGAL]</b>\nDetail: {System.Net.WebUtility.HtmlEncode(res.Message)}",
                GetMainTelegramKeyboard());
        }
    }

    private string[][] GetMainTelegramKeyboard() => AiConfig.IsPersonalMode
        ? new[]
        {
            new[] { "📸 Foto Layar PC", "📷 Foto Webcam" },
            new[] { "🖥️ Cek Kesehatan PC", "📋 Daftar Tugas AI" },
            new[] { "🛑 Tutup Browser / Media", "💡 Panduan AI Agent" },
            new[] { "🔄 Restart PC Ini", "⏻ Matikan PC Ini" }
        }
        : new[]
        {
            new[] { "📄 Menu MyInvoice", "🌐 Menu Darsana" },
            new[] { "🖥️ Menu Server & AI", "⚡ Kontrol PC (WoL / Power)" }
        };

    private static string[][] GetMyInvoiceTelegramKeyboard() => new[]
    {
        new[] { "🔍 Cek VerbillReport", "📥 Tarik Stream MyInvoice" },
        new[] { "📄 Post MyInvoice ➔ SAP", "💾 Backup MyInvoice" },
        new[] { "⬅️ Kembali ke Menu Utama" }
    };

    private static string[][] GetDarsanaTelegramKeyboard() => new[]
    {
        new[] { "🚀 Upload Semua", "📑 Upload SAP" },
        new[] { "✈️ Upload Movement", "🛫 Upload Enroute" },
        new[] { "🏢 Upload Terminal", "⬅️ Kembali ke Menu Utama" }
    };

    private static string[][] GetServerTelegramKeyboard() => new[]
    {
        new[] { "📊 Cek Status", "📸 Foto Layar PC" },
        new[] { "🖥️ Cek Kesehatan PC", "📋 Daftar Tugas AI" },
        new[] { "🛑 Tutup Browser / Media", "🔑 Ubah Password SAP" },
        new[] { "⬅️ Kembali ke Menu Utama" }
    };

    private string[][] GetWakeOnLanTelegramKeyboard()
    {
        var rows = new List<string[]>();
        foreach (var d in WolDevices)
        {
            rows.Add(new[] { $"⚡ Nyalakan: {d.Name}", $"⏻ Matikan: {d.Name}" });
        }
        rows.Add(new[] { "⬅️ Kembali ke Menu Utama" });
        return rows.ToArray();
    }

    private async Task HandleTelegramCommandAsync(string rawCmd)
    {
        var trimmed = rawCmd.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;

        // Jika bot sedang menunggu konfirmasi Matikan PC dari user
        if (_pendingShutdownDevice != null)
        {
            var lowerReply = trimmed.ToLowerInvariant();
            if (lowerReply is "/batal" or "batal" or "tidak" or "no" or "❌ batal" || trimmed == "🔄 Menu Utama")
            {
                _pendingShutdownDevice = null;
                await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "❎ Perintah matikan PC dibatalkan.", GetMainTelegramKeyboard());
                return;
            }

            if (lowerReply is "ok" or "oke" or "ya" or "yes" or "y" or "✅ ya, matikan pc")
            {
                var dev = _pendingShutdownDevice;
                _pendingShutdownDevice = null;
                var (ok, msg) = await ShutdownTargetPcAsync(dev.Name, dev.MacAddress);
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = $"Telegram Shutdown ({dev.Name})",
                    FileName = dev.MacAddress,
                    RecordCount = ok ? 1 : 0,
                    Status = ok ? BotStatus.Success : BotStatus.Error,
                    Message = msg
                });
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"{(ok ? "⏻" : "❌")} <b>[MATIKAN PC]</b>\nKomputer: <b>{System.Net.WebUtility.HtmlEncode(dev.Name)}</b>\nHasil: {System.Net.WebUtility.HtmlEncode(msg)}",
                    GetMainTelegramKeyboard());
                return;
            }

            _pendingShutdownDevice = null;
        }

        // Jika bot sedang menunggu konfirmasi eksekusi SQL UPDATE dari user
        if (!string.IsNullOrWhiteSpace(_pendingSqlUpdateQuery))
        {
            var lowerReply = trimmed.ToLowerInvariant();
            if (lowerReply is "/batal" or "batal" or "tidak" or "no" or "❌ batal" || trimmed == "🔄 Menu Utama")
            {
                _pendingSqlUpdateQuery = null;
                _pendingSqlDbName = null;
                await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "❎ Eksekusi SQL UPDATE dibatalkan.", GetMainTelegramKeyboard());
                return;
            }

            if (lowerReply is "ok" or "oke" or "ya" or "yes" or "y" or "✅ ya, jalankan update")
            {
                var db = _pendingSqlDbName;
                var sql = _pendingSqlUpdateQuery;
                _pendingSqlUpdateQuery = null;
                _pendingSqlDbName = null;
                await RunValidatedLocalDbSqlAsync(db, sql, isWrite: true);
                return;
            }

            _pendingSqlUpdateQuery = null;
            _pendingSqlDbName = null;
        }

        // Jika bot sedang menunggu konfirmasi pembukaan file dari user
        if (_pendingFileConfirmations.Count > 0)
        {
            var lowerReply = trimmed.ToLowerInvariant();
            if (lowerReply is "/batal" or "batal" or "tidak" or "no" or "❌ batal" || trimmed == "🔄 Menu Utama")
            {
                _pendingFileConfirmations.Clear();
                _pendingFileSendScreenshot = false;
                await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "❎ Pembukaan file dibatalkan.", GetMainTelegramKeyboard());
                return;
            }

            string? chosenPath = null;
            if (lowerReply is "ok" or "oke" or "ya" or "yes" or "y" or "buka" or "✅ ya, buka file ini")
            {
                chosenPath = _pendingFileConfirmations[0];
            }
            else if (int.TryParse(trimmed, out int idx) && idx >= 1 && idx <= _pendingFileConfirmations.Count)
            {
                chosenPath = _pendingFileConfirmations[idx - 1];
            }
            else if (trimmed.StartsWith("📂 "))
            {
                var numPart = trimmed.Substring(3).Split('.')[0].Trim();
                if (int.TryParse(numPart, out int btnIdx) && btnIdx >= 1 && btnIdx <= _pendingFileConfirmations.Count)
                {
                    chosenPath = _pendingFileConfirmations[btnIdx - 1];
                }
            }

            if (chosenPath != null)
            {
                var doCap = _pendingFileSendScreenshot;
                _pendingFileConfirmations.Clear();
                _pendingFileSendScreenshot = false;
                await OpenLocalFileAndNotifyAsync(chosenPath, doCap);
                return;
            }

            // Jika user mengirim perintah baru lain, bersihkan pending confirmation dan lanjut proses biasa
            _pendingFileConfirmations.Clear();
            _pendingFileSendScreenshot = false;
        }

        // Jika bot sedang menunggu input Password SAP baru dari user
        if (_awaitingNewSapPassword)
        {
            if (trimmed.Equals("/batal", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("batal", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "🔄 Menu Utama")
            {
                _awaitingNewSapPassword = false;
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    "❎ Pengubahan Password SAP dibatalkan.",
                    GetMainTelegramKeyboard());
                return;
            }

            _awaitingNewSapPassword = false;
            SapConfig.EncryptedPassword = trimmed;
            SaveSettings();

            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = "Telegram (Ubah Password SAP)",
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Success,
                Message = "Password SAP berhasil diperbarui melalui Bot Telegram."
            });

            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"✅ <b>[PASSWORD SAP DIPERBARUI]</b>\nPC: <code>{Environment.MachineName}</code>\nPassword SAP baru telah disimpan ke konfigurasi Darbot.\n<i>(Demi keamanan, Anda dapat menghapus pesan password Anda di atas).</i>",
                GetMainTelegramKeyboard());
            return;
        }

        // Mapping tombol shortcut keyboard Telegram ke perintah internal
        if (trimmed == "📄 Menu MyInvoice") trimmed = "/menu_myinvoice";
        else if (trimmed == "🌐 Menu Darsana") trimmed = "/menu_darsana";
        else if (trimmed is "🖥️ Cek Server / SAP" or "🖥️ Menu Server & AI") trimmed = "/menu_server";
        else if (trimmed is "⚡ Nyalakan PC" or "⚡ Nyalakan PC (Daftar)" or "⚡ Kontrol PC (WoL / Power)") trimmed = "/listpc";
        else if (trimmed == "📊 Cek Status") trimmed = "/status";
        else if (trimmed == "🚀 Upload Semua") trimmed = "/sync";
        else if (trimmed == "📑 Upload SAP") trimmed = "/sap";
        else if (trimmed == "✈️ Upload Movement") trimmed = "/movement";
        else if (trimmed == "🛫 Upload Enroute") trimmed = "/enroute";
        else if (trimmed == "🏢 Upload Terminal") trimmed = "/terminal";
        else if (trimmed == "📄 Post MyInvoice ➔ SAP") trimmed = "/postinvoice";
        else if (trimmed == "🔍 Cek VerbillReport") trimmed = "/cekverbill";
        else if (trimmed == "📥 Tarik Stream MyInvoice") trimmed = "/tarikstream";
        else if (trimmed == "💾 Backup MyInvoice") trimmed = "/backup";
        else if (trimmed == "🔑 Ubah Password SAP") trimmed = "/setpasssap";
        else if (trimmed == "📸 Foto Layar PC") trimmed = "/ss";
        else if (trimmed == "📷 Foto Webcam") trimmed = "/webcam";
        else if (trimmed == "🖥️ Cek Kesehatan PC") trimmed = "/health";
        else if (trimmed == "📋 Daftar Tugas AI") trimmed = "/listtugas";
        else if (trimmed == "🛑 Tutup Browser / Media") trimmed = "/tutupbrowser";
        else if (trimmed == "💡 Panduan AI Agent") trimmed = "/panduanai";
        else if (trimmed == "🔄 Restart PC Ini") trimmed = "/restart_pc_ini";
        else if (trimmed == "⏻ Matikan PC Ini") trimmed = "/matikan_pc_ini";
        else if (trimmed == "🔄 Menu Utama" || trimmed == "⬅️ Kembali ke Menu Utama") trimmed = "/menu";
        else if (trimmed.StartsWith("⚡ Nyalakan:", StringComparison.OrdinalIgnoreCase))
        {
            var pcName = trimmed.Substring("⚡ Nyalakan:".Length).Trim();
            trimmed = $"/wake {pcName}";
        }
        else if (trimmed.StartsWith("⏻ Matikan:", StringComparison.OrdinalIgnoreCase))
        {
            var pcName = trimmed.Substring("⏻ Matikan:".Length).Trim();
            trimmed = $"/matikan {pcName}";
        }

        // Jika bukan perintah /slash, teruskan ke AI Custom Agent (bahasa manusia bebas!)
        if (!trimmed.StartsWith("/"))
        {
            if (AiConfig.AiAgentEnabled)
            {
                await HandleFreeTextAiCommandAsync(trimmed);
            }
            return;
        }

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;

        var cmd = parts[0].ToLowerInvariant().Split('@')[0]; // dukung format /wake@namabot

        if (cmd is "/menu_myinvoice")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                "📄 <b>[MENU MYINVOICE]</b>\nPilih aksi di bawah ini:\n\n<i>💡 Tip Upload Surat Massal: kirim file PDF/foto dengan caption</i>\n<code>WADY | Private | 11-12-2026 20-12-2026</code>",
                GetMyInvoiceTelegramKeyboard());
            return;
        }
        else if (cmd is "/menu_darsana")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                "🌐 <b>[MENU WEB DARSANA]</b>\nPilih modul data yang ingin diunduh &amp; diunggah ke Darsana:",
                GetDarsanaTelegramKeyboard());
            return;
        }
        else if (cmd is "/menu_server")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                "🖥️ <b>[MENU CEK SERVER &amp; SAP]</b>\nPilih aksi untuk memantau status atau mengubah password SAP:",
                GetServerTelegramKeyboard());
            return;
        }
        else if (cmd is "/wake" or "/wol" or "/nyalakan")
        {
            string targetMac = TelegramConfig.WakeOnLanMacAddress;
            string targetLabel = "Default";

            if (parts.Length > 1)
            {
                var arg = string.Join(" ", parts.Skip(1)).Trim();
                // Cari berdasarkan Nama Komputer di daftar WolDevices (case-insensitive)
                var matchedDevice = WolDevices.FirstOrDefault(d =>
                    string.Equals(d.Name, arg, StringComparison.OrdinalIgnoreCase));

                if (matchedDevice != null)
                {
                    targetMac = matchedDevice.MacAddress;
                    targetLabel = matchedDevice.Name;
                }
                else if (arg.Contains('-') || arg.Contains(':'))
                {
                    targetMac = arg;
                    targetLabel = "MAC Langsung";
                }
                else
                {
                    var available = WolDevices.Count > 0
                        ? string.Join("\n", WolDevices.Select(d => $"• <code>/wake {System.Net.WebUtility.HtmlEncode(d.Name)}</code> ({d.MacAddress})"))
                        : "• <i>Belum ada komputer terdaftar di menu Wake-on-LAN.</i>";

                    await _telegramService.SendMessageAsync(
                        TelegramConfig,
                        $"❌ Komputer dengan nama <b>{System.Net.WebUtility.HtmlEncode(arg)}</b> tidak ditemukan.\n\nDaftar komputer yang tersedia:\n{available}",
                        queueIfOffline: false);
                    return;
                }
            }
            else if (WolDevices.Count > 0)
            {
                targetMac = WolDevices[0].MacAddress;
                targetLabel = WolDevices[0].Name;
            }

            // Cek apakah komputer target sudah menyala di jaringan lokal (via hostname atau ARP/MAC)
            bool alreadyOnline = await IsTargetPcOnlineAsync(targetLabel, targetMac);
            if (alreadyOnline)
            {
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = $"Telegram WoL ({targetLabel})",
                    FileName = targetMac,
                    RecordCount = 1,
                    Status = BotStatus.Success,
                    Message = $"Komputer '{targetLabel}' sudah dalam kondisi menyala."
                });

                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"✅ <b>[WAKE-ON-LAN]</b>\n" +
                    $"Komputer: <b>{System.Net.WebUtility.HtmlEncode(targetLabel)}</b> (<code>{System.Net.WebUtility.HtmlEncode(targetMac)}</code>)\n" +
                    $"Status: <b>Komputer SUDAH NYALA</b> (terdeteksi aktif di jaringan).",
                    GetMainTelegramKeyboard());
                return;
            }

            var res = _telegramService.SendWakeOnLan(targetMac);

            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = $"Telegram WoL ({targetLabel})",
                FileName = targetMac,
                RecordCount = res.Success ? 1 : 0,
                Status = res.Success ? BotStatus.Success : BotStatus.Error,
                Message = res.Message
            });

            var icon = res.Success ? "⚡" : "❌";
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"{icon} <b>[WAKE-ON-LAN]</b>\n" +
                $"Pengirim (Server): <code>{Environment.MachineName}</code>\n" +
                $"Komputer: <b>{System.Net.WebUtility.HtmlEncode(targetLabel)}</b> (<code>{System.Net.WebUtility.HtmlEncode(targetMac)}</code>)\n" +
                $"Status: {(res.Success ? "<b>Komputer kondisi MATI — akan dinyalakan sekarang...</b>" : System.Net.WebUtility.HtmlEncode(res.Message))}",
                GetMainTelegramKeyboard());

            // Pantau di latar belakang hingga 45 detik untuk memberi kabar begitu komputer benar-benar sudah menyala
            if (res.Success)
            {
                _ = Task.Run(async () =>
                {
                    for (int attempt = 0; attempt < 9; attempt++)
                    {
                        await Task.Delay(5000);
                        if (await IsTargetPcOnlineAsync(targetLabel, targetMac))
                        {
                            await _telegramService.SendMessageWithKeyboardAsync(
                                TelegramConfig,
                                $"✅ <b>[WAKE-ON-LAN]</b>\nKomputer <b>{System.Net.WebUtility.HtmlEncode(targetLabel)}</b> <b>SUDAH NYALA!</b>",
                                GetMainTelegramKeyboard());
                            return;
                        }
                    }
                });
            }
        }
        else if (cmd is "/matikan" or "/shutdown")
        {
            WakeOnLanDevice? targetDev = null;
            if (parts.Length > 1)
            {
                var arg = string.Join(" ", parts.Skip(1)).Trim();
                targetDev = WolDevices.FirstOrDefault(d => string.Equals(d.Name, arg, StringComparison.OrdinalIgnoreCase));
            }
            else if (WolDevices.Count > 0)
            {
                targetDev = WolDevices[0];
            }

            if (targetDev == null)
            {
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    "❌ Komputer tidak ditemukan di daftar Wake-on-LAN.",
                    GetMainTelegramKeyboard());
                return;
            }

            _pendingShutdownDevice = targetDev;
            var kb = new[]
            {
                new[] { "✅ Ya, Matikan PC", "❌ Batal" }
            };
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"⚠️ <b>[KONFIRMASI MATIKAN PC]</b>\nApakah Anda yakin ingin mematikan (Shutdown) komputer:\n• Nama: <b>{System.Net.WebUtility.HtmlEncode(targetDev.Name)}</b>\n• MAC: <code>{System.Net.WebUtility.HtmlEncode(targetDev.MacAddress)}</code>\n\n<i>Klik tombol di bawah atau balas <b>ya</b> untuk mematikan.</i>",
                kb);
            return;
        }
        else if (cmd is "/restart_pc_ini")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"🔄 <b>[RESTART PC]</b>\nPC <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code> akan di-restart dalam 5 detik...",
                GetMainTelegramKeyboard());
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "shutdown",
                Arguments = "/r /t 5 /f",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return;
        }
        else if (cmd is "/matikan_pc_ini")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"⏻ <b>[MATIKAN PC]</b>\nPC <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code> akan dimatikan dalam 5 detik...",
                GetMainTelegramKeyboard());
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "shutdown",
                Arguments = "/s /t 5 /f",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return;
        }
        else if (cmd is "/listpc" or "/pc" or "/list")
        {
            var listText = WolDevices.Count > 0
                ? string.Join("\n", WolDevices.Select(d => $"• <b>{System.Net.WebUtility.HtmlEncode(d.Name)}</b> — <code>{d.MacAddress}</code>" + (string.IsNullOrWhiteSpace(d.Note) ? "" : $" ({System.Net.WebUtility.HtmlEncode(d.Note)})")))
                : "<i>Belum ada komputer terdaftar. Tambahkan di menu Wake-on-LAN (PC) pada aplikasi Darbot.</i>";

            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"🖥️ <b>[PILIH KOMPUTER UNTUK DINYALAKAN]</b>\n{listText}\n\n👇 <i>Tinggal klik tombol nama komputer di bawah:</i>",
                GetWakeOnLanTelegramKeyboard());
        }
        else if (cmd is "/status")
        {
            var sapRunning = _watchdogService.IsSapRunning();
            await _telegramService.SendMessageAsync(
                TelegramConfig,
                $"📊 <b>[STATUS DARBOT]</b>\n" +
                $"PC Server: <code>{Environment.MachineName}</code>\n" +
                $"Status Bot: <b>{CurrentStatus}</b>\n" +
                $"SAP GUI: {(sapRunning ? "✅ Aktif" : "⚠️ Tertutup")}\n" +
                $"Run Terakhir: {LastRunTime}\n" +
                $"Jadwal Berikutnya: {NextScheduleTime}",
                queueIfOffline: false);
        }
        else if (cmd is "/sync" or "/run" or "/sap" or "/movement" or "/enroute" or "/terminal")
        {
            if (IsRunning)
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "⏳ Darbot sedang menjalankan sinkronisasi. Mohon tunggu selesai.", queueIfOffline: false);
            }
            else
            {
                string mode = "all";
                if (cmd == "/sap") mode = "sap";
                else if (cmd == "/movement") mode = "movement";
                else if (cmd == "/enroute") mode = "enroute";
                else if (cmd == "/terminal") mode = "terminal";
                else if (parts.Length > 1) mode = parts[1].Trim().ToLowerInvariant();

                var label = mode switch
                {
                    "sap" => "SAP Saja",
                    "movement" => "Movement Saja",
                    "enroute" => "Enroute Charge Saja",
                    "terminal" => "Terminal Charge Saja",
                    _ => "Semua Data (SAP + Stream2)"
                };

                await _telegramService.SendMessageAsync(TelegramConfig, $"🚀 Perintah diterima! Menjalankan unduh &amp; upload: <b>{label}</b>...", queueIfOffline: false);
                _ = RunSelectiveSyncByModeAsync(mode);
            }
        }
        else if (cmd is "/postinvoice" or "/myinvoice")
        {
            if (IsRunning)
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "⏳ Darbot sedang menjalankan proses lain. Mohon tunggu selesai.", queueIfOffline: false);
            }
            else
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "📄 Perintah diterima! Mengecek antrean <b>MyInvoice ➔ Post ke SAP</b>...", queueIfOffline: false);
                _ = RunMyInvoiceSapPostingAsync();
            }
        }
        else if (cmd is "/cekverbill" or "/verbill")
        {
            if (_isRunningMyInvoiceStreamSync)
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "⏳ Pengecekan VerbillReport sedang berjalan. Mohon tunggu selesai.", queueIfOffline: false);
            }
            else
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "🔍 Perintah diterima! Login ke Stream2 mengecek laporan <b>VerbillReport (Approved)</b>...", queueIfOffline: false);
                _ = ExecuteCheckVerbillReportAsync(triggeredBySchedule: false);
            }
        }
        else if (cmd is "/tarikstream" or "/syncstream" or "/streammyinvoice")
        {
            if (_isRunningMyInvoiceStreamSync)
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "⏳ Proses Tarik Data Stream MyInvoice sedang berjalan. Mohon tunggu selesai.", queueIfOffline: false);
            }
            else
            {
                string? startDate = parts.Length > 1 ? NormalizeTelegramDate(parts[1]) : null;
                string? endDate = parts.Length > 2 ? NormalizeTelegramDate(parts[2]) : null;
                var periodLabel = !string.IsNullOrEmpty(startDate) && !string.IsNullOrEmpty(endDate)
                    ? $" ({startDate} s.d. {endDate})"
                    : " (periode 10-harian aktif)";

                await _telegramService.SendMessageAsync(TelegramConfig, $"📥 Perintah diterima! Menarik data <b>Web Stream ke MyInvoice</b>{periodLabel}...", queueIfOffline: false);
                _ = ExecuteMyInvoiceStreamSyncAsync(startDate, endDate);
            }
        }
        else if (cmd is "/backup" or "/backupmyinvoice")
        {
            if (_isRunningBackup)
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "⏳ Proses Backup MyInvoice sedang berjalan. Mohon tunggu selesai.", queueIfOffline: false);
            }
            else
            {
                await _telegramService.SendMessageAsync(TelegramConfig, "💾 Perintah diterima! Memulai <b>Backup Database &amp; File PDF MyInvoice</b> ke PC Lokal...", queueIfOffline: false);
                _ = ExecuteMyInvoiceBackupAsync(triggeredBySchedule: false);
            }
        }
        else if (cmd is "/setpasssap" or "/passsap" or "/gantipass")
        {
            if (parts.Length > 1)
            {
                var newPass = trimmed.Substring(parts[0].Length).Trim();
                SapConfig.EncryptedPassword = newPass;
                SaveSettings();

                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "Telegram (Ubah Password SAP)",
                    FileName = "-",
                    RecordCount = 0,
                    Status = BotStatus.Success,
                    Message = "Password SAP berhasil diperbarui melalui Bot Telegram."
                });

                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"✅ <b>[PASSWORD SAP DIPERBARUI]</b>\nPC: <code>{Environment.MachineName}</code>\nPassword SAP baru telah disimpan ke konfigurasi Darbot.\n<i>(Demi keamanan, Anda dapat menghapus pesan password Anda di atas).</i>",
                    GetMainTelegramKeyboard());
            }
            else
            {
                _awaitingNewSapPassword = true;
                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    "🔑 <b>[UBAH PASSWORD SAP]</b>\nSilakan ketik &amp; kirim <b>Password SAP baru</b> Anda sekarang.\n<i>(Atau kirim <code>/batal</code> untuk membatalkan).</i>",
                    queueIfOffline: false);
            }
        }
        else if (cmd is "/ss" or "/screenshot" or "/fotolayar")
        {
            await ExecuteAiActionPlanAsync(new AiActionPlan { Action = "desktop_screenshot", Summary = "Foto layar desktop PC" }, "Manual /ss");
        }
        else if (cmd is "/webcam" or "/kamera")
        {
            await ExecuteAiActionPlanAsync(new AiActionPlan { Action = "webcam_photo", Summary = "Ambil foto dari webcam PC" }, "Manual /webcam");
        }
        else if (cmd is "/health" or "/kesehatan")
        {
            await ExecuteAiActionPlanAsync(new AiActionPlan { Action = "system_health", Summary = "Cek kesehatan PC" }, "Manual /health");
        }
        else if (cmd is "/tutupbrowser" or "/stopbrowser" or "/stopyoutube")
        {
            await ExecuteAiActionPlanAsync(new AiActionPlan { Action = "browser_close", Summary = "Tutup browser aktif" }, "Manual /tutupbrowser");
        }
        else if (cmd is "/listtugas" or "/tugas")
        {
            await SendScheduledAiTasksListAsync();
        }
        else if (cmd is "/bataltugas")
        {
            var idArg = parts.Length > 1 ? parts[1].Trim().ToUpperInvariant() : "ALL";
            await CancelScheduledAiTaskAsync(idArg);
        }
        else if (cmd is "/panduanai")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                "🤖 <b>[PANDUAN AI CUSTOM AGENT DARBOT]</b>\n" +
                $"Mode Perangkat: <b>{(AiConfig.IsPersonalMode ? "💻 Personal Use" : "🖥️ Server Kantor")}</b>\n\n" +
                "Kirim pesan bahasa bebas langsung di chat ini:\n" +
                "• <code>Buka youtube mainkan lagu Padi Kasih Tak Sampai sekarang</code>\n" +
                "• <code>Buka https://darsana.airnavsub.id capture kirim sekarang</code>\n" +
                "• <code>Buka presensi capture kirim jam 10 hari ini</code> <i>(pakai profil tersimpan)</i>\n" +
                "• <code>Buka https://... user admin pass 12345 capture jam 14:30</code>\n" +
                "• <code>Foto layar PC sekarang</code>\n" +
                "• <code>Tutup browser</code> / <code>Stop youtube</code>\n" +
                "• <code>/listtugas</code> atau <code>/bataltugas ALL</code>",
                GetMainTelegramKeyboard());
        }
        else if (cmd is "/help" or "/start" or "/menu")
        {
            var menuText = AiConfig.IsPersonalMode
                ? $"🤖 <b>[DARBOT PERSONAL AGENT — {System.Net.WebUtility.HtmlEncode(Environment.MachineName)}]</b>\n" +
                  "Mode: <b>💻 Personal Use (Ringan)</b>\n" +
                  "Ketik perintah bebas apa saja (YouTube, buka web + capture, foto layar, jadwal tugas) atau pakai tombol di bawah:"
                : $"🤖 <b>[MENU SHORTCUT DARBOT - DARSONO ROBOT]</b>\n" +
                  "Mode: <b>🖥️ Server Kantor</b>\n" +
                  "Pilih kategori menu di bawah, atau langsung ketik perintah bebas AI Agent (misal: <i>Buka youtube mainkan lagu Padi sekarang</i>):";

            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                menuText,
                GetMainTelegramKeyboard());
        }
    }

    [RelayCommand]
    private void SetDeviceMode(string mode)
    {
        AiConfig.DeviceMode = string.Equals(mode, "Personal", StringComparison.OrdinalIgnoreCase) ? "Personal" : "Server";
        SaveSettings();
        StatusMessage = AiConfig.IsPersonalMode
            ? "💻 Mode Personal Use aktif — fitur server (SAP/Darsana/MyInvoice) dinonaktifkan otomatis agar ringan."
            : "🖥️ Mode Server aktif — seluruh otomasi kantor & AI Agent aktif.";
    }

    [RelayCommand]
    private void AddWebProfile()
    {
        var name = (NewProfileName ?? string.Empty).Trim();
        var url = (NewProfileUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
        {
            AiProfileStatusText = "⚠️ Nama Profil dan URL Web wajib diisi.";
            return;
        }

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        var existing = WebProfiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) WebProfiles.Remove(existing);

        WebProfiles.Add(new WebAppProfile
        {
            Name = name,
            Url = url,
            Username = (NewProfileUsername ?? string.Empty).Trim(),
            Password = NewProfilePassword ?? string.Empty
        });

        NewProfileName = string.Empty;
        NewProfileUrl = string.Empty;
        NewProfileUsername = string.Empty;
        NewProfilePassword = string.Empty;
        SaveSettings();
        AiProfileStatusText = $"✅ Profil web '{name}' berhasil disimpan (panggil dari Telegram tanpa ketik password!).";
    }

    [RelayCommand]
    private void RemoveWebProfile(WebAppProfile? profile)
    {
        if (profile == null) return;
        WebProfiles.Remove(profile);
        SaveSettings();
        AiProfileStatusText = $"🗑️ Profil web '{profile.Name}' dihapus.";
    }

    [RelayCommand]
    public async Task TestDesktopScreenshotToTelegramAsync()
    {
        await ExecuteAiActionPlanAsync(
            new AiActionPlan { Action = "desktop_screenshot", Summary = "Tes Foto Layar Desktop dari UI Darbot" },
            "Tes UI Darbot");
    }

    private async Task HandleFreeTextAiCommandAsync(string userMessage)
    {
        try
        {
            StatusMessage = $"🤖 AI Agent memproses: {userMessage}";
            var plan = await _aiAgentService.PlanActionAsync(userMessage, AiConfig, WebProfiles);

            if (string.Equals(plan.Action, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    plan.Reply ?? "Maaf Pak, saya belum memahami perintah tersebut. Ketik /panduanai untuk melihat contoh.",
                    GetMainTelegramKeyboard());
                return;
            }

            // Jika punya profil web tersimpan yang cocok, isi URL/User/Pass secara lokal (password tidak pernah dikirim ke Gemini)
            if (string.Equals(plan.Action, "web_capture", StringComparison.OrdinalIgnoreCase))
            {
                WebAppProfile? prof = null;
                if (!string.IsNullOrWhiteSpace(plan.ProfileName))
                {
                    prof = WebProfiles.FirstOrDefault(p => string.Equals(p.Name, plan.ProfileName.Trim(), StringComparison.OrdinalIgnoreCase));
                }
                prof ??= WebProfiles.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Name) && userMessage.Contains(p.Name, StringComparison.OrdinalIgnoreCase));

                if (prof != null)
                {
                    if (string.IsNullOrWhiteSpace(plan.Url)) plan.Url = prof.Url;
                    if (string.IsNullOrWhiteSpace(plan.Username)) plan.Username = prof.Username;
                    if (string.IsNullOrWhiteSpace(plan.Password)) plan.Password = prof.Password;
                    plan.ProfileName = prof.Name;
                }
            }

            // Cross-check waktu jadwal dari teks asli jika Gemini lupa mengisi schedule_at
            var rawSched = (plan.ScheduleAt ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(rawSched) || string.Equals(rawSched, "now", StringComparison.OrdinalIgnoreCase))
            {
                var detectedLocalSched = AiAgentService.ExtractScheduleTime(userMessage.ToLowerInvariant(), DateTime.Now);
                if (!string.Equals(detectedLocalSched, "now", StringComparison.OrdinalIgnoreCase))
                {
                    rawSched = detectedLocalSched;
                    plan.ScheduleAt = rawSched;
                }
            }

            // Cek apakah perintah dijadwalkan di masa depan (dukung format spasi, ISO T, maupun HH:mm)
            DateTime scheduledTime = DateTime.MinValue;
            bool hasValidSchedule = false;
            if (!string.IsNullOrWhiteSpace(rawSched) &&
                !string.Equals(rawSched, "now", StringComparison.OrdinalIgnoreCase))
            {
                var schedFormats = new[]
                {
                    "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd HH:mm:ss",
                    "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "dd-MM-yyyy HH:mm"
                };
                if (DateTime.TryParseExact(rawSched, schedFormats, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out scheduledTime) ||
                    DateTime.TryParse(rawSched, out scheduledTime))
                {
                    hasValidSchedule = true;
                }
            }

            if (hasValidSchedule && scheduledTime > DateTime.Now.AddSeconds(5))
            {
                var task = new ScheduledAiTask
                {
                    ScheduledAt = scheduledTime,
                    OriginalPrompt = userMessage,
                    Plan = plan,
                    Executed = false
                };
                ScheduledAiTasks.Add(task);
                SaveScheduledAiTasks();

                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "AI Agent (Dijadwalkan)",
                    FileName = task.Id,
                    RecordCount = 1,
                    Status = BotStatus.Success,
                    Message = $"Dijadwalkan {scheduledTime:dd/MM/yyyy HH:mm}: {plan.Summary}"
                });

                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"⏰ <b>[TUGAS AI DIJADWALKAN]</b>\n" +
                    $"• ID Tugas: <code>{task.Id}</code>\n" +
                    $"• Waktu Eksekusi: <b>{scheduledTime:dd/MM/yyyy HH:mm} WIB</b>\n" +
                    $"• Rencana Aksi: {System.Net.WebUtility.HtmlEncode(plan.Summary)}\n\n" +
                    $"<i>Ketik <code>/listtugas</code> untuk melihat daftar atau <code>/bataltugas {task.Id}</code> untuk membatalkan.</i>",
                    GetMainTelegramKeyboard());
                return;
            }

            // Eksekusi langsung sekarang
            await ExecuteAiActionPlanAsync(plan, userMessage);
        }
        catch (Exception ex)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ <b>[AI AGENT ERROR]</b>\nDetail: {System.Net.WebUtility.HtmlEncode(ex.Message)}",
                GetMainTelegramKeyboard());
        }
    }

    private async Task ExecuteAiActionPlanAsync(AiActionPlan plan, string sourcePrompt)
    {
        var action = (plan.Action ?? "unknown").Trim().ToLowerInvariant();
        try
        {
            if (action == "desktop_screenshot")
            {
                var png = CaptureDesktopScreenshotPng();
                if (png != null && png.Length > 0)
                {
                    var caption = $"📸 <b>[FOTO LAYAR PC]</b>\nPC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>\nWaktu: <code>{DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB</code>";
                    await _telegramService.SendPhotoAsync(TelegramConfig, png, $"desktop_{DateTime.Now:yyyyMMdd_HHmmss}.png", caption, GetMainTelegramKeyboard());
                    StatusMessage = "✅ Foto layar PC berhasil dikirim ke Telegram.";
                }
                else
                {
                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "❌ Gagal mengambil foto layar desktop PC.", GetMainTelegramKeyboard());
                }
            }
            else if (action == "youtube_play")
            {
                var query = string.IsNullOrWhiteSpace(plan.Query) ? "musik santai" : plan.Query.Trim();
                if (plan.VolumePercent.HasValue)
                {
                    SetWindowsMasterVolume(plan.VolumePercent.Value);
                }

                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"🎵 Membuka YouTube di PC <code>{Environment.MachineName}</code> &amp; mencari: <b>{System.Net.WebUtility.HtmlEncode(query)}</b>" +
                    (plan.FullScreen ? " (Full Screen)" : "") +
                    (plan.VolumePercent.HasValue ? $" (Volume {plan.VolumePercent}%)" : "") + "...",
                    queueIfOffline: false);

                var res = await _browserAutomationService.PlayYouTubeAsync(query, AiConfig.PreferredBrowser, plan.FullScreen, plan.VolumePercent);
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "AI Agent (YouTube)",
                    FileName = query,
                    RecordCount = 1,
                    Status = res.Success ? BotStatus.Success : BotStatus.Error,
                    Message = res.Message
                });

                if (res.Success && res.ScreenshotPng != null && res.ScreenshotPng.Length > 0)
                {
                    var caption = $"🎵 <b>[YOUTUBE DIPUTAR]</b>\nJudul: <b>{System.Net.WebUtility.HtmlEncode(res.PageTitle ?? query)}</b>\nPC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>\n<i>Ketik \"Tutup browser\" untuk menghentikan.</i>";
                    await _telegramService.SendPhotoAsync(TelegramConfig, res.ScreenshotPng, "youtube.png", caption, GetMainTelegramKeyboard());
                }
                else
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        res.Success ? $"🎵 {System.Net.WebUtility.HtmlEncode(res.Message)}" : $"❌ {System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
            else if (action == "set_volume")
            {
                int vol = Math.Clamp(plan.VolumePercent ?? 50, 0, 100);
                SetWindowsMasterVolume(vol);
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"🔊 Volume PC <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code> berhasil diatur ke <b>{vol}%</b>.",
                    GetMainTelegramKeyboard());
            }
            else if (action == "web_capture")
            {
                if (string.IsNullOrWhiteSpace(plan.Url))
                {
                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "⚠️ URL tujuan tidak ditemukan. Sebutkan URL atau nama profil web tersimpan.", GetMainTelegramKeyboard());
                    return;
                }

                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"🌐 Membuka <code>{System.Net.WebUtility.HtmlEncode(plan.Url)}</code>" +
                    (!string.IsNullOrWhiteSpace(plan.Username) ? " + login otomatis" : "") + " &amp; mengambil capture halaman...",
                    queueIfOffline: false);

                var res = await _browserAutomationService.OpenLoginAndCaptureAsync(
                    plan.Url, plan.Username, plan.Password, AiConfig.PreferredBrowser);

                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "AI Agent (Web Capture)",
                    FileName = plan.ProfileName ?? plan.Url,
                    RecordCount = 1,
                    Status = res.Success ? BotStatus.Success : BotStatus.Error,
                    Message = res.Message
                });

                if (res.Success && res.ScreenshotPng != null && res.ScreenshotPng.Length > 0)
                {
                    var caption =
                        $"🌐 <b>[CAPTURE HALAMAN WEB]</b>\n" +
                        $"Judul: <b>{System.Net.WebUtility.HtmlEncode(res.PageTitle ?? "-")}</b>\n" +
                        $"URL: <code>{System.Net.WebUtility.HtmlEncode(res.FinalUrl ?? plan.Url)}</code>\n" +
                        $"Waktu: <code>{DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB</code>";
                    await _telegramService.SendPhotoAsync(TelegramConfig, res.ScreenshotPng, "web_capture.png", caption, GetMainTelegramKeyboard());
                }
                else
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"❌ <b>[WEB CAPTURE GAGAL]</b>\n{System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
            else if (action == "browser_steps")
            {
                if (plan.VolumePercent.HasValue)
                {
                    SetWindowsMasterVolume(plan.VolumePercent.Value);
                }

                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"🌐 Menjalankan aksi browser dinamis: <b>{System.Net.WebUtility.HtmlEncode(plan.Summary)}</b>...",
                    queueIfOffline: false);

                var res = await _browserAutomationService.ExecuteStepsAsync(
                    plan.Steps ?? new List<BrowserStep>(),
                    plan.Visible,
                    plan.FullScreen,
                    AiConfig.PreferredBrowser);

                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "AI Agent (Browser Dinamis)",
                    FileName = res.FinalUrl ?? "-",
                    RecordCount = plan.Steps?.Count ?? 0,
                    Status = res.Success ? BotStatus.Success : BotStatus.Error,
                    Message = res.Message
                });

                if (res.Success && res.ScreenshotPng != null && res.ScreenshotPng.Length > 0)
                {
                    var caption =
                        $"🌐 <b>[AKSI BROWSER SELESAI]</b>\n" +
                        $"Judul: <b>{System.Net.WebUtility.HtmlEncode(res.PageTitle ?? "-")}</b>\n" +
                        $"URL: <code>{System.Net.WebUtility.HtmlEncode(res.FinalUrl ?? "-")}</code>\n" +
                        $"PC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>";
                    await _telegramService.SendPhotoAsync(TelegramConfig, res.ScreenshotPng, "browser_action.png", caption, GetMainTelegramKeyboard());
                }
                else
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        res.Success ? $"✅ {System.Net.WebUtility.HtmlEncode(res.Message)}" : $"❌ {System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
            else if (action == "open_file")
            {
                await ExecuteOpenFileActionAsync(plan.Query ?? sourcePrompt, plan.SendScreenshot);
            }
            else if (action == "search_files")
            {
                await ExecuteSearchFilesActionAsync(plan.Query ?? string.Empty, plan.ProfileName, sourcePrompt, plan.SendScreenshot);
            }
            else if (action == "run_powershell")
            {
                var script = (plan.PowerShellScript ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(script))
                {
                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "⚠️ Perintah PowerShell kosong.", GetMainTelegramKeyboard());
                    return;
                }

                if (IsDangerousPowerShell(script))
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"🛡️ <b>[DIBLOKIR PENGAMAN DARBOT]</b>\nPerintah berisiko destruktif ditolak demi keamanan PC Anda:\n<code>{System.Net.WebUtility.HtmlEncode(script)}</code>",
                        GetMainTelegramKeyboard());
                    return;
                }

                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"⚡ Menjalankan di PC <code>{Environment.MachineName}</code>: <b>{System.Net.WebUtility.HtmlEncode(plan.Summary)}</b>...",
                    queueIfOffline: false);

                var (ok, output) = await RunSafePowerShellAsync(script);
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "AI Agent (PowerShell)",
                    FileName = "-",
                    RecordCount = 1,
                    Status = ok ? BotStatus.Success : BotStatus.Error,
                    Message = plan.Summary
                });

                var safeOutput = output.Length > 2500 ? output[..2500] + "\n... (dipotong)" : output;
                var encodedOutput = System.Net.WebUtility.HtmlEncode(safeOutput);
                if (encodedOutput.Length > 3400) encodedOutput = encodedOutput[..3400] + "\n...";

                var replyBody = string.IsNullOrWhiteSpace(encodedOutput)
                    ? $"✅ Selesai dijalankan: <b>{System.Net.WebUtility.HtmlEncode(plan.Summary)}</b>\n<i>(Tidak ada output / file yang cocok tidak ditemukan).</i>"
                    : $"{(ok ? "✅" : "⚠️")} <b>{System.Net.WebUtility.HtmlEncode(plan.Summary)}</b>\n<pre>{encodedOutput}</pre>";

                if (plan.SendScreenshot)
                {
                    await Task.Delay(2000);
                    var png = CaptureDesktopScreenshotPng();
                    if (png != null && png.Length > 0)
                    {
                        var photoCaption = replyBody.Length > 950 ? replyBody[..950] + "..." : replyBody;
                        await _telegramService.SendPhotoAsync(TelegramConfig, png, "ps_capture.png", photoCaption, GetMainTelegramKeyboard());
                        return;
                    }
                }

                var sendRes = await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, replyBody, GetMainTelegramKeyboard());
                if (!sendRes.Success)
                {
                    // Fallback jika pesan terlalu panjang atau gagal parse HTML
                    var plainSummary = $"✅ {plan.Summary}\n\n" + (safeOutput.Length > 1500 ? safeOutput[..1500] + "..." : safeOutput);
                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, System.Net.WebUtility.HtmlEncode(plainSummary), GetMainTelegramKeyboard());
                }
            }
            else if (action == "chat_reply")
            {
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    System.Net.WebUtility.HtmlEncode(plan.Reply ?? "Siap Pak!"),
                    GetMainTelegramKeyboard());
            }
            else if (action == "query_local_db")
            {
                await ExecuteLocalDbQueryAsync(plan.DatabaseName, plan.SqlQuery, plan.Summary);
            }
            else if (action == "webcam_photo")
            {
                if (!AiConfig.AllowWebcamCapture)
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        "⚠️ <b>Fitur Webcam Belum Diaktifkan.</b>\nDemi privasi &amp; transparansi, centang dulu opsi <b>\"Izinkan Ambil Foto Webcam dari Telegram\"</b> di menu Konfigurasi Sistem Darbot lalu klik Simpan.",
                        GetMainTelegramKeyboard());
                    return;
                }

                await _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"📷 Mengambil foto dari webcam PC <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code> (notifikasi ditampilkan di layar)...",
                    queueIfOffline: false);

                // Tampilkan notifikasi transparan di taskbar Windows agar selalu diketahui pengguna di depan PC
                ShowTransparentCameraNotice();

                var camRes = await _browserAutomationService.CaptureWebcamAsync(AiConfig.PreferredBrowser);
                ExecutionHistory.Insert(0, new ExecutionHistoryItem
                {
                    Timestamp = DateTime.Now,
                    Step = "AI Agent (Webcam)",
                    FileName = camRes.PageTitle ?? "-",
                    RecordCount = camRes.Success ? 1 : 0,
                    Status = camRes.Success ? BotStatus.Success : BotStatus.Error,
                    Message = camRes.Message
                });

                if (camRes.Success && camRes.ScreenshotPng != null && camRes.ScreenshotPng.Length > 0)
                {
                    var caption =
                        $"📷 <b>[FOTO WEBCAM PC]</b>\n" +
                        $"Kamera: <b>{System.Net.WebUtility.HtmlEncode(camRes.PageTitle ?? "Webcam")}</b>\n" +
                        $"PC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>\n" +
                        $"Waktu: <code>{DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB</code>";
                    await _telegramService.SendPhotoAsync(TelegramConfig, camRes.ScreenshotPng, $"webcam_{DateTime.Now:yyyyMMdd_HHmmss}.png", caption, GetMainTelegramKeyboard());
                }
                else
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"❌ <b>[WEBCAM GAGAL]</b>\n{System.Net.WebUtility.HtmlEncode(camRes.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
            else if (action == "browser_close")
            {
                var closeRes = _browserAutomationService.CloseActiveBrowser();
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"🛑 {System.Net.WebUtility.HtmlEncode(closeRes.Message)}",
                    GetMainTelegramKeyboard());
            }
            else if (action == "system_health")
            {
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    BuildSystemHealthHtml(),
                    GetMainTelegramKeyboard());
            }
            else if (action == "list_tasks")
            {
                await SendScheduledAiTasksListAsync();
            }
            else if (action == "cancel_task")
            {
                await CancelScheduledAiTaskAsync(plan.TaskId ?? "ALL");
            }
            else
            {
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    System.Net.WebUtility.HtmlEncode(plan.Reply ?? $"ℹ️ Perintah diterima ({action}), namun belum ada aksi yang cocok."),
                    GetMainTelegramKeyboard());
            }
        }
        catch (Exception ex)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ Gagal menjalankan aksi '{action}': {System.Net.WebUtility.HtmlEncode(ex.Message)}",
                GetMainTelegramKeyboard());
        }
    }

    private async Task SendScheduledAiTasksListAsync()
    {
        var pending = ScheduledAiTasks.Where(t => !t.Executed).OrderBy(t => t.ScheduledAt).ToList();
        if (pending.Count == 0)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                "📋 Tidak ada tugas AI custom yang sedang terjadwal.",
                GetMainTelegramKeyboard());
            return;
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("📋 <b>[DAFTAR TUGAS AI TERJADWAL]</b>");
        foreach (var t in pending)
        {
            sb.AppendLine($"• <code>{t.Id}</code> — <b>{t.ScheduledAt:dd/MM/yyyy HH:mm}</b> | {System.Net.WebUtility.HtmlEncode(t.Plan.Summary)}");
        }
        sb.AppendLine("\n<i>Ketik <code>/bataltugas ID</code> atau <code>/bataltugas ALL</code> untuk membatalkan.</i>");

        await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, sb.ToString().TrimEnd(), GetMainTelegramKeyboard());
    }

    private async Task CancelScheduledAiTaskAsync(string idOrAll)
    {
        if (string.Equals(idOrAll, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            var count = ScheduledAiTasks.Count(t => !t.Executed);
            ScheduledAiTasks.Clear();
            SaveScheduledAiTasks();
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"🗑️ {count} tugas AI terjadwal berhasil dibatalkan.",
                GetMainTelegramKeyboard());
            return;
        }

        var target = ScheduledAiTasks.FirstOrDefault(t => string.Equals(t.Id, idOrAll, StringComparison.OrdinalIgnoreCase));
        if (target == null)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"⚠️ Tugas dengan ID <code>{System.Net.WebUtility.HtmlEncode(idOrAll)}</code> tidak ditemukan.",
                GetMainTelegramKeyboard());
            return;
        }

        ScheduledAiTasks.Remove(target);
        SaveScheduledAiTasks();
        await _telegramService.SendMessageWithKeyboardAsync(
            TelegramConfig,
            $"🗑️ Tugas <code>{target.Id}</code> ({System.Net.WebUtility.HtmlEncode(target.Plan.Summary)}) dibatalkan.",
            GetMainTelegramKeyboard());
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static void SetWindowsMasterVolume(int percent)
    {
        try
        {
            const byte VK_VOLUME_DOWN = 0xAE;
            const byte VK_VOLUME_UP = 0xAF;
            const uint KEYEVENTF_KEYUP = 0x0002;

            // Turunkan ke 0 dulu (50 langkah x 2% = 100%)
            for (int i = 0; i < 50; i++)
            {
                keybd_event(VK_VOLUME_DOWN, 0, 0, UIntPtr.Zero);
                keybd_event(VK_VOLUME_DOWN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }

            // Naikkan ke target percent (tiap 1 langkah = 2%)
            int stepsUp = Math.Clamp(percent, 0, 100) / 2;
            for (int i = 0; i < stepsUp; i++)
            {
                keybd_event(VK_VOLUME_UP, 0, 0, UIntPtr.Zero);
                keybd_event(VK_VOLUME_UP, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
        }
        catch { }
    }

    private async Task ExecuteSearchFilesActionAsync(string rawQuery, string? folderHint, string sourcePrompt, bool sendScreenshot)
    {
        var query = (rawQuery ?? string.Empty).Trim().Trim('"', '\'', '*');
        var downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var docsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        var searchDirs = new List<string>();
        var hint = (folderHint ?? string.Empty).Trim().ToLowerInvariant();
        if (hint.Contains("download")) searchDirs.Add(downloadsDir);
        else if (hint.Contains("doc") || hint.Contains("dokumen")) searchDirs.Add(docsDir);
        else if (hint.Contains("desktop")) searchDirs.Add(desktopDir);
        else
        {
            searchDirs.Add(downloadsDir);
            searchDirs.Add(docsDir);
            searchDirs.Add(desktopDir);
        }

        searchDirs = searchDirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // Jika user juga meminta "buka folder", buka folder utamanya di Windows Explorer
        if (sourcePrompt.Contains("buka folder", StringComparison.OrdinalIgnoreCase) && searchDirs.Count > 0)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = searchDirs[0],
                    UseShellExecute = true
                });
            }
            catch { }
        }

        var tokens = query.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t is not ("file" or "di" or "folder" or "download" or "downloads" or "dokumen" or "documents" or "desktop"))
            .ToList();

        string? extFilter = null;
        var nameTokens = new List<string>();
        foreach (var tok in tokens)
        {
            var cleanExt = tok.TrimStart('.');
            if (cleanExt is "ppt" or "pptx" or "pdf" or "xls" or "xlsx" or "doc" or "docx" or "txt" or "csv" or "zip" or "jpg" or "jpeg" or "png")
            {
                extFilter = cleanExt;
            }
            else if (!string.IsNullOrWhiteSpace(tok))
            {
                nameTokens.Add(tok);
            }
        }

        var found = new List<FileInfo>();
        foreach (var dir in searchDirs)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    var fi = new FileInfo(f);
                    var ext = fi.Extension.TrimStart('.').ToLowerInvariant();
                    if (extFilter != null && ext != extFilter) continue;
                    var lowerName = fi.Name.ToLowerInvariant();
                    if (nameTokens.All(nt => lowerName.Contains(nt)))
                    {
                        found.Add(fi);
                    }
                }
            }
            catch { }
        }

        var ordered = found.OrderByDescending(f => f.LastWriteTime).ToList();
        var folderLabel = string.Join(", ", searchDirs.Select(Path.GetFileName));

        if (ordered.Count == 0)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"🔍 Tidak ditemukan file yang cocok dengan <code>{System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(query) ? "*" : query)}</code> di folder <b>{System.Net.WebUtility.HtmlEncode(folderLabel)}</b>.",
                GetMainTelegramKeyboard());
            return;
        }

        var topShow = ordered.Take(15).ToList();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"🔍 <b>Ditemukan {ordered.Count} file</b> di <i>{System.Net.WebUtility.HtmlEncode(folderLabel)}</i> (menampilkan {topShow.Count} terbaru):\n");
        for (int i = 0; i < topShow.Count; i++)
        {
            var f = topShow[i];
            sb.AppendLine($"<b>{i + 1}.</b> <code>{System.Net.WebUtility.HtmlEncode(f.Name)}</code> <i>({MyInvoiceBackupService.FormatSize(f.Length)}, {f.LastWriteTime:dd/MM/yy})</i>");
        }
        sb.AppendLine("\n<i>Klik tombol di bawah atau balas angka (1-" + Math.Min(5, topShow.Count) + ") untuk langsung membuka file!</i>");

        // Simpan 5 file teratas agar bisa langsung dibuka dengan 1 klik tombol
        var quickOpen = topShow.Take(5).ToList();
        _pendingFileConfirmations = quickOpen.Select(x => x.FullName).ToList();
        _pendingFileSendScreenshot = sendScreenshot;

        var kbRows = new List<string[]>();
        for (int i = 0; i < quickOpen.Count; i++)
        {
            var shortName = quickOpen[i].Name.Length > 34 ? quickOpen[i].Name[..34] + "..." : quickOpen[i].Name;
            kbRows.Add(new[] { $"📂 {i + 1}. {shortName}" });
        }
        kbRows.Add(new[] { "⬅️ Kembali ke Menu Utama" });

        await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, sb.ToString().TrimEnd(), kbRows.ToArray());
    }

    private async Task ExecuteOpenFileActionAsync(string rawQuery, bool sendScreenshot)
    {
        var query = (rawQuery ?? string.Empty).Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(query))
        {
            await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "⚠️ Nama file yang ingin dibuka belum disebutkan.", GetMainTelegramKeyboard());
            return;
        }

        // Jika user langsung memberi path lengkap yang valid -> buka langsung tanpa konfirmasi
        if (File.Exists(query))
        {
            await OpenLocalFileAndNotifyAsync(query, sendScreenshot);
            return;
        }

        var searchDirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var allFiles = new List<FileInfo>();
        foreach (var dir in searchDirs)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    allFiles.Add(new FileInfo(f));
                }
            }
            catch { }
        }

        // 1. Cek Exact Match (nama file lengkap persis, misal "AdMedika_Sosialisasi_AirNav_Surabaya.pptx") -> langsung buka TANPA konfirmasi!
        var exactMatch = allFiles
            .Where(f => string.Equals(f.Name, query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime)
            .FirstOrDefault();

        if (exactMatch != null)
        {
            await OpenLocalFileAndNotifyAsync(exactMatch.FullName, sendScreenshot);
            return;
        }

        // 2. Pencarian kata kunci (fuzzy): pisahkan ekstensi (ppt/pptx/pdf/xlsx/docx) & kata kunci nama
        var tokens = query.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t is not ("buka" or "file" or "dokumen" or "di" or "folder" or "download" or "downloads"))
            .ToList();

        string? extFilter = null;
        var nameTokens = new List<string>();
        foreach (var tok in tokens)
        {
            var cleanExt = tok.TrimStart('.');
            if (cleanExt is "ppt" or "pptx" or "pdf" or "xls" or "xlsx" or "doc" or "docx" or "txt" or "jpg" or "png")
            {
                extFilter = cleanExt;
            }
            else
            {
                nameTokens.Add(tok);
            }
        }

        var matches = allFiles.Where(f =>
        {
            var ext = f.Extension.TrimStart('.').ToLowerInvariant();
            if (extFilter != null)
            {
                if (extFilter == "ppt" && ext is not ("ppt" or "pptx")) return false;
                if (extFilter == "doc" && ext is not ("doc" or "docx")) return false;
                if (extFilter == "xls" && ext is not ("xls" or "xlsx")) return false;
                if (extFilter is not ("ppt" or "doc" or "xls") && ext != extFilter) return false;
            }
            var lowerName = f.Name.ToLowerInvariant();
            return nameTokens.All(nt => lowerName.Contains(nt));
        })
        .OrderByDescending(f => f.LastWriteTime)
        .Take(5)
        .ToList();

        if (matches.Count == 0)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ Tidak ditemukan file yang cocok dengan <code>{System.Net.WebUtility.HtmlEncode(query)}</code> di folder Downloads / Documents / Desktop.",
                GetMainTelegramKeyboard());
            return;
        }

        // Simpan kandidat untuk konfirmasi user di Telegram
        _pendingFileConfirmations = matches.Select(m => m.FullName).ToList();
        _pendingFileSendScreenshot = sendScreenshot;

        if (matches.Count == 1)
        {
            var f = matches[0];
            var folderName = Path.GetFileName(f.DirectoryName ?? "");
            var kb = new[]
            {
                new[] { "✅ Ya, Buka File Ini", "❌ Batal" }
            };
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❓ <b>Apakah benar file ini yang ingin Anda buka?</b>\n\n" +
                $"📄 <code>{System.Net.WebUtility.HtmlEncode(f.Name)}</code>\n" +
                $"📁 Folder: <i>{System.Net.WebUtility.HtmlEncode(folderName)}</i>\n\n" +
                $"<i>Klik tombol di bawah atau balas <b>ok</b> untuk membuka.</i>",
                kb);
        }
        else
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"❓ <b>Ditemukan {matches.Count} file yang cocok. Pilih file yang ingin dibuka:</b>\n");
            var kbRows = new List<string[]>();
            for (int i = 0; i < matches.Count; i++)
            {
                var f = matches[i];
                var shortLabel = f.Name.Length > 34 ? f.Name[..34] + "..." : f.Name;
                sb.AppendLine($"<b>{i + 1}.</b> <code>{System.Net.WebUtility.HtmlEncode(f.Name)}</code>");
                kbRows.Add(new[] { $"📂 {i + 1}. {shortLabel}" });
            }
            sb.AppendLine("\n<i>Klik salah satu tombol di bawah, balas angka (1-" + matches.Count + "), atau klik Batal.</i>");
            kbRows.Add(new[] { "❌ Batal" });

            await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, sb.ToString().TrimEnd(), kbRows.ToArray());
        }
    }

    private async Task OpenLocalFileAndNotifyAsync(string fullPath, bool sendScreenshot)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true
            });

            var fileName = Path.GetFileName(fullPath);
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = "AI Agent (Buka File)",
                FileName = fileName,
                RecordCount = 1,
                Status = BotStatus.Success,
                Message = $"Membuka file: {fullPath}"
            });

            var msg = $"✅ File dibuka di PC <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>:\n📄 <code>{System.Net.WebUtility.HtmlEncode(fileName)}</code>";

            if (sendScreenshot)
            {
                await Task.Delay(2500);
                var png = CaptureDesktopScreenshotPng();
                if (png != null && png.Length > 0)
                {
                    await _telegramService.SendPhotoAsync(TelegramConfig, png, "open_file.png", msg, GetMainTelegramKeyboard());
                    return;
                }
            }

            await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, msg, GetMainTelegramKeyboard());
        }
        catch (Exception ex)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ Gagal membuka file <code>{System.Net.WebUtility.HtmlEncode(Path.GetFileName(fullPath))}</code>: {System.Net.WebUtility.HtmlEncode(ex.Message)}",
                GetMainTelegramKeyboard());
        }
    }

    private static async Task<(bool Success, string Message)> ShutdownTargetPcAsync(string targetLabel, string targetMac)
    {
        try
        {
            // Jika target adalah PC ini sendiri
            if (!string.IsNullOrWhiteSpace(targetLabel) &&
                string.Equals(targetLabel.Trim(), Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "shutdown",
                    Arguments = "/s /t 5 /f",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return (true, $"Perintah Shutdown dikirim ke PC lokal '{targetLabel}' (mati dalam 5 detik).");
            }

            // Cari IP target dari tabel ARP berdasarkan MAC, atau gunakan nama komputer di LAN
            string? targetHost = null;
            var normMac = (targetMac ?? string.Empty).Replace(":", "-").Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(normMac))
            {
                using var arpProc = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "arp",
                        Arguments = "-a",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                arpProc.Start();
                var arpOut = await arpProc.StandardOutput.ReadToEndAsync();
                await arpProc.WaitForExitAsync();

                foreach (var line in arpOut.Split('\n'))
                {
                    if (line.ToLowerInvariant().Contains(normMac))
                    {
                        var tokens = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                        if (tokens.Length > 0 && System.Net.IPAddress.TryParse(tokens[0], out _))
                        {
                            targetHost = tokens[0];
                            break;
                        }
                    }
                }
            }

            targetHost ??= targetLabel?.Trim();
            if (string.IsNullOrWhiteSpace(targetHost))
            {
                return (false, "IP maupun nama komputer target tidak ditemukan.");
            }

            using var proc = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "shutdown",
                    Arguments = $"/s /m \\\\{targetHost} /t 5 /f",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            var err = (await proc.StandardError.ReadToEndAsync()).Trim();
            await proc.WaitForExitAsync();

            if (proc.ExitCode == 0)
            {
                return (true, $"Perintah Shutdown berhasil dikirim ke '{targetLabel}' ({targetHost}). Komputer akan mati dalam 5 detik.");
            }

            return (false, $"Gagal mematikan '{targetLabel}' ({targetHost}): {(string.IsNullOrWhiteSpace(err) ? $"ExitCode {proc.ExitCode} (pastikan akun Windows sama / Remote Shutdown diizinkan)" : err)}");
        }
        catch (Exception ex)
        {
            return (false, $"Error shutdown '{targetLabel}': {ex.Message}");
        }
    }

    private static async Task<bool> IsTargetPcOnlineAsync(string targetLabel, string targetMac)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();

            // 1. Coba ping langsung berdasarkan nama komputer (jika nama sesuai hostname di LAN)
            if (!string.IsNullOrWhiteSpace(targetLabel) &&
                !string.Equals(targetLabel, "Default", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(targetLabel, "MAC Langsung", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var reply = await ping.SendPingAsync(targetLabel.Trim(), 800);
                    if (reply.Status == System.Net.NetworkInformation.IPStatus.Success) return true;
                }
                catch { }
            }

            // 2. Cari IP berdasarkan MAC Address di tabel ARP Windows (`arp -a`) lalu ping IP-nya
            var normMac = (targetMac ?? string.Empty).Replace(":", "-").Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(normMac))
            {
                using var proc = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "arp",
                        Arguments = "-a",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                proc.Start();
                var arpOut = await proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();

                foreach (var line in arpOut.Split('\n'))
                {
                    if (line.ToLowerInvariant().Contains(normMac))
                    {
                        var tokens = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                        if (tokens.Length > 0 && System.Net.IPAddress.TryParse(tokens[0], out _))
                        {
                            var reply = await ping.SendPingAsync(tokens[0], 800);
                            if (reply.Status == System.Net.NetworkInformation.IPStatus.Success) return true;
                        }
                    }
                }
            }
        }
        catch { }

        return false;
    }

    private static void ApplyWindowsStartupSetting(bool enable)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;

            const string appName = "DarbotDarsonoRobot";
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(appName, $"\"{exePath}\" --tray");
                }
            }
            else
            {
                key.DeleteValue(appName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    private static bool IsDangerousPowerShell(string script)
    {
        var lower = script.ToLowerInvariant();
        string[] blocked =
        {
            "format-volume", "clear-disk", "remove-partition", "reg delete",
            "rm -rf", "rd /s", "rmdir /s", "del /s", "del /f",
            "remove-item -recurse", "remove-item -force", "-recurse -force",
            "cipher /w", "bcdedit", "diskpart"
        };
        return blocked.Any(b => lower.Contains(b));
    }

    private async Task ExecuteLocalDbQueryAsync(string? dbName, string? sqlQuery, string summary)
    {
        var mysqlExe = string.IsNullOrWhiteSpace(AiConfig.MysqlExePath)
            ? @"C:\xampp\mysql\bin\mysql.exe"
            : AiConfig.MysqlExePath.Trim();

        if (!File.Exists(mysqlExe))
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ <code>mysql.exe</code> tidak ditemukan di <code>{System.Net.WebUtility.HtmlEncode(mysqlExe)}</code>. Periksa path di Konfigurasi Sistem.",
                GetMainTelegramKeyboard());
            return;
        }

        var targetDb = !string.IsNullOrWhiteSpace(dbName) ? dbName.Trim() : AiConfig.LocalDbDefaultName?.Trim();
        var sql = (sqlQuery ?? string.Empty).Trim().TrimEnd(';');

        if (string.IsNullOrWhiteSpace(sql))
        {
            await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, "⚠️ Query SQL kosong.", GetMainTelegramKeyboard());
            return;
        }

        // Pengaman ketat: izinkan SELECT/SHOW/DESCRIBE/EXPLAIN langsung, atau UPDATE (dengan wajib WHERE & konfirmasi Telegram)
        var upperSql = sql.ToUpperInvariant();
        bool isReadOnly = upperSql.StartsWith("SELECT ") || upperSql.StartsWith("SHOW ") ||
                          upperSql.StartsWith("DESCRIBE ") || upperSql.StartsWith("DESC ") ||
                          upperSql.StartsWith("EXPLAIN ");
        bool isSafeUpdate = upperSql.StartsWith("UPDATE ") && upperSql.Contains(" WHERE ");
        string[] forbidden = { ";", "INSERT ", "DELETE ", "DROP ", "ALTER ", "TRUNCATE ", "CREATE ", "REPLACE ", "GRANT " };

        if ((!isReadOnly && !isSafeUpdate) || forbidden.Any(f => upperSql.Contains(f)))
        {
            var reason = upperSql.StartsWith("UPDATE ") && !upperSql.Contains(" WHERE ")
                ? "Query <code>UPDATE</code> wajib memiliki klausa <code>WHERE</code> agar tidak mengubah seluruh tabel!"
                : "Hanya query <code>SELECT</code> / <code>SHOW</code> / <code>DESCRIBE</code> atau <code>UPDATE ... WHERE ...</code> yang diizinkan.";
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"🛡️ <b>[DIBLOKIR PENGAMAN DARBOT]</b>\n{reason}",
                GetMainTelegramKeyboard());
            return;
        }

        if (isSafeUpdate)
        {
            _pendingSqlDbName = targetDb;
            _pendingSqlUpdateQuery = sql;
            var kb = new[]
            {
                new[] { "✅ Ya, Jalankan UPDATE", "❌ Batal" }
            };
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"⚠️ <b>[KONFIRMASI UPDATE DATABASE LOKAL]</b>\n" +
                $"• Database: <code>{System.Net.WebUtility.HtmlEncode(targetDb ?? "-")}</code>\n" +
                $"• Query SQL:\n<pre>{System.Net.WebUtility.HtmlEncode(sql)}</pre>\n\n" +
                $"<i>Klik tombol di bawah atau balas <b>ok</b> untuk menjalankan UPDATE.</i>",
                kb);
            return;
        }

        await RunValidatedLocalDbSqlAsync(targetDb, sql, isWrite: false);
    }

    private async Task RunValidatedLocalDbSqlAsync(string? targetDb, string sql, bool isWrite)
    {
        var mysqlExe = string.IsNullOrWhiteSpace(AiConfig.MysqlExePath)
            ? @"C:\xampp\mysql\bin\mysql.exe"
            : AiConfig.MysqlExePath.Trim();

        try
        {
            var argsList = new List<string>
            {
                $"--host={(string.IsNullOrWhiteSpace(AiConfig.LocalDbHost) ? "127.0.0.1" : AiConfig.LocalDbHost.Trim())}",
                $"--port={(string.IsNullOrWhiteSpace(AiConfig.LocalDbPort) ? "3306" : AiConfig.LocalDbPort.Trim())}",
                $"--user={(string.IsNullOrWhiteSpace(AiConfig.LocalDbUser) ? "root" : AiConfig.LocalDbUser.Trim())}",
                "--table",
                "--default-character-set=utf8mb4"
            };
            if (!string.IsNullOrEmpty(AiConfig.LocalDbPassword))
            {
                argsList.Add($"--password={AiConfig.LocalDbPassword}");
            }
            if (!string.IsNullOrWhiteSpace(targetDb))
            {
                argsList.Add(targetDb);
            }
            argsList.Add("-e");
            argsList.Add(sql);

            using var proc = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = mysqlExe,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            foreach (var a in argsList) proc.StartInfo.ArgumentList.Add(a);

            proc.Start();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await proc.WaitForExitAsync(cts.Token);

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();

            if (proc.ExitCode != 0)
            {
                await _telegramService.SendMessageWithKeyboardAsync(
                    TelegramConfig,
                    $"❌ <b>[QUERY DB GAGAL]</b>\nDB: <code>{System.Net.WebUtility.HtmlEncode(targetDb ?? "-")}</code>\nError: <code>{System.Net.WebUtility.HtmlEncode(stderr)}</code>",
                    GetMainTelegramKeyboard());
                return;
            }

            var title = isWrite ? "✅ <b>[UPDATE DATABASE BERHASIL]</b>" : "🗄️ <b>[HASIL CEK DATABASE]</b>";
            var safeOut = isWrite
                ? (string.IsNullOrWhiteSpace(stdout) ? "Query UPDATE berhasil dijalankan." : stdout)
                : (string.IsNullOrWhiteSpace(stdout) ? "(0 baris ditemukan)" : (stdout.Length > 2800 ? stdout[..2800] + "\n..." : stdout));
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"{title} ({System.Net.WebUtility.HtmlEncode(targetDb ?? "-")})\n<pre>{System.Net.WebUtility.HtmlEncode(safeOut)}</pre>",
                GetMainTelegramKeyboard());
        }
        catch (Exception ex)
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"❌ Error query database lokal: {System.Net.WebUtility.HtmlEncode(ex.Message)}",
                GetMainTelegramKeyboard());
        }
    }

    private static async Task<(bool Success, string Output)> RunSafePowerShellAsync(string script)
    {
        try
        {
            var wrappedScript = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [System.Text.Encoding]::UTF8;\n" + script;
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(wrappedScript));

            var stdoutSb = new System.Text.StringBuilder();
            var stderrSb = new System.Text.StringBuilder();

            using var proc = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.OutputDataReceived += (_, e) => { if (e.Data != null && stdoutSb.Length < 8000) stdoutSb.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null && stderrSb.Length < 4000) stderrSb.AppendLine(e.Data); };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            bool timedOut = false;
            try
            {
                await proc.WaitForExitAsync(cts.Token);
                // Beri jeda singkat agar buffer terakhir selesai dibaca (tanpa menunggu child GUI process seperti Explorer/PowerPoint!)
                await Task.Delay(300);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: false); } catch { }
            }

            var stdout = stdoutSb.ToString().Trim();
            var stderr = stderrSb.ToString().Trim();
            if (stderr.StartsWith("#< CLIXML", StringComparison.OrdinalIgnoreCase))
            {
                stderr = string.Empty;
            }

            if (timedOut && string.IsNullOrWhiteSpace(stdout))
            {
                return (true, "Perintah dijalankan di latar belakang (batas tunggu 25 detik).");
            }

            var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : (string.IsNullOrWhiteSpace(stdout) ? stderr : $"{stdout}\n{stderr}");
            return (timedOut || proc.ExitCode == 0, combined);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    [System.Runtime.InteropServices.DllImport("avicap32.dll", EntryPoint = "capCreateCaptureWindowA")]
    private static extern IntPtr capCreateCaptureWindowA(string lpszWindowName, int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hwndParent, int nID);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageA")]
    private static extern IntPtr SendMessageWin32(IntPtr hWnd, int wMsg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageA")]
    private static extern IntPtr SendMessageWin32Str(IntPtr hWnd, int wMsg, IntPtr wParam, string lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    private static void ShowTransparentCameraNotice()
    {
        try
        {
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                using var notify = new System.Windows.Forms.NotifyIcon
                {
                    Icon = System.Drawing.SystemIcons.Information,
                    Visible = true,
                    BalloonTipTitle = "Darbot — Akses Webcam",
                    BalloonTipText = "Darbot sedang mengambil 1 foto dari webcam atas perintah Telegram."
                };
                notify.ShowBalloonTip(3000);
            });
        }
        catch { }
    }

    private static (bool Success, byte[]? PngBytes, string Error) CaptureWebcamPhotoPng()
    {
        const int WM_CAP_DRIVER_CONNECT = 0x40A;
        const int WM_CAP_DRIVER_DISCONNECT = 0x40B;
        const int WM_CAP_FILE_SAVEDIB = 0x419;
        const int WM_CAP_GRAB_FRAME = 0x43C;

        IntPtr hWnd = IntPtr.Zero;
        var tempBmp = Path.Combine(Path.GetTempPath(), $"darbot_cam_{Guid.NewGuid():N}.bmp");
        try
        {
            hWnd = capCreateCaptureWindowA("DarbotCam", 0, 0, 0, 640, 480, IntPtr.Zero, 0);
            if (hWnd == IntPtr.Zero)
            {
                return (false, null, "Tidak dapat menginisialisasi jendela kamera Windows.");
            }

            var connected = SendMessageWin32(hWnd, WM_CAP_DRIVER_CONNECT, IntPtr.Zero, IntPtr.Zero);
            if (connected == IntPtr.Zero)
            {
                return (false, null, "Webcam tidak terdeteksi atau sedang dipakai oleh aplikasi lain.");
            }

            // Tunggu kamera menyala & menyesuaikan cahaya (auto-exposure)
            Thread.Sleep(1200);
            SendMessageWin32(hWnd, WM_CAP_GRAB_FRAME, IntPtr.Zero, IntPtr.Zero);
            SendMessageWin32Str(hWnd, WM_CAP_FILE_SAVEDIB, IntPtr.Zero, tempBmp);
            SendMessageWin32(hWnd, WM_CAP_DRIVER_DISCONNECT, IntPtr.Zero, IntPtr.Zero);

            if (!File.Exists(tempBmp))
            {
                return (false, null, "Gagal menyimpan frame gambar dari webcam.");
            }

            using var bmp = new System.Drawing.Bitmap(tempBmp);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return (true, ms.ToArray(), string.Empty);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
        finally
        {
            if (hWnd != IntPtr.Zero)
            {
                try { DestroyWindow(hWnd); } catch { }
            }
            try { if (File.Exists(tempBmp)) File.Delete(tempBmp); } catch { }
        }
    }

    private static byte[]? CaptureDesktopScreenshotPng()
    {
        try
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen;
            if (screen == null) return null;
            var bounds = screen.Bounds;
            using var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private string BuildSystemHealthHtml()
    {
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("🖥️ <b>[KESEHATAN PC DARBOT]</b>");
        sb.AppendLine($"• Nama PC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>");
        sb.AppendLine($"• Mode: <b>{(AiConfig.IsPersonalMode ? "💻 Personal Use" : "🖥️ Server Kantor")}</b>");
        sb.AppendLine($"• Uptime: <b>{(int)uptime.TotalDays} hari {uptime.Hours} jam {uptime.Minutes} mnt</b>");
        if (AiConfig.IsServerMode)
        {
            sb.AppendLine($"• SAP GUI: {(_watchdogService.IsSapRunning() ? "✅ Aktif" : "⚠️ Tertutup")}");
        }

        sb.AppendLine("\n<b>Penyimpanan Harddisk:</b>");
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
            double totalGb = drive.TotalSize / (1024.0 * 1024 * 1024);
            string warn = freeGb < 5 ? " ⚠️" : "";
            sb.AppendLine($"  • Drive <code>{drive.Name}</code>: Sisa <b>{freeGb:0.1} GB</b> / {totalGb:0.1} GB{warn}");
        }

        var pendingTasks = ScheduledAiTasks.Count(t => !t.Executed);
        sb.AppendLine($"\n• Tugas AI Terjadwal: <b>{pendingTasks}</b>");
        return sb.ToString().TrimEnd();
    }

    private void SaveScheduledAiTasks()
    {
        try
        {
            var pending = ScheduledAiTasks.Where(t => !t.Executed).ToList();
            var json = JsonSerializer.Serialize(pending, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_aiTasksFilePath, json);
        }
        catch { }
    }

    private void LoadScheduledAiTasks()
    {
        try
        {
            if (!File.Exists(_aiTasksFilePath)) return;
            var json = File.ReadAllText(_aiTasksFilePath);
            var loaded = JsonSerializer.Deserialize<List<ScheduledAiTask>>(json);
            if (loaded == null) return;
            ScheduledAiTasks.Clear();
            foreach (var t in loaded.Where(x => !x.Executed))
            {
                ScheduledAiTasks.Add(t);
            }
        }
        catch { }
    }

    private void RefreshWatchdogStatus()
    {
        WatchdogStatusText = _watchdogService.IsExternalWatchdogInstalled()
            ? $"Watchdog Eksternal: AKTIF (cek tiap {Math.Max(1, TelegramConfig.MonitorIntervalMinutes)} menit)"
            : "Watchdog Eksternal: Belum aktif";
    }

    private async void OnHealthMonitorTick(object? sender, EventArgs e)
    {
        try
        {
            // 1. Cek Jaringan
            var netOk = await _watchdogService.IsNetworkAvailableAsync();
            if (!netOk)
            {
                if (_networkDownSince == null)
                {
                    _networkDownSince = DateTime.Now;
                    StatusMessage = $"⚠️ Jaringan terdeteksi PUTUS pada {_networkDownSince:HH:mm:ss} WIB.";
                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = DateTime.Now,
                        Step = "Health Monitor (Jaringan)",
                        FileName = "-",
                        RecordCount = 0,
                        Status = BotStatus.Error,
                        Message = "Koneksi jaringan/internet terputus."
                    });
                }
            }
            else
            {
                if (_networkDownSince != null)
                {
                    var downSince = _networkDownSince.Value;
                    _networkDownSince = null;
                    if (TelegramConfig.IsEnabled && TelegramConfig.NotifyOnAppClosedOrNetworkDown)
                    {
                        await _telegramService.FlushQueuedMessagesAsync(TelegramConfig);
                        await _telegramService.SendMessageAsync(
                            TelegramConfig,
                            $"🌐 <b>[INFO JARINGAN PULIH]</b>\nPC: <code>{Environment.MachineName}</code>\nTerputus sejak: <b>{downSince:dd/MM/yyyy HH:mm:ss}</b>\nPulih kembali: <b>{DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB</b>",
                            queueIfOffline: false);
                    }
                }
                else if (TelegramConfig.IsEnabled)
                {
                    await _telegramService.FlushQueuedMessagesAsync(TelegramConfig);
                }
            }

            // 0. Cek Uptime PC (Notif Telegram jika Personal Use >= 2 hari belum mati, atau Server >= 14 hari belum restart)
            if (TelegramConfig.IsEnabled && _lastUptimeAlertDate.Date != DateTime.Now.Date)
            {
                var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
                if (AiConfig.IsPersonalMode && uptime.TotalDays >= 2)
                {
                    _lastUptimeAlertDate = DateTime.Now;
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"⏰ <b>[WAKTUNYA DIMATIKAN]</b>\nPC Pribadi <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code> sudah menyala selama <b>{(int)uptime.TotalDays} hari {uptime.Hours} jam</b> tanpa mati.\n\n<i>Klik tombol <b>⏻ Matikan PC Ini</b> di bawah atau matikan PC agar tetap awet.</i>",
                        GetMainTelegramKeyboard());
                }
                else if (AiConfig.IsServerMode && uptime.TotalDays >= 14)
                {
                    _lastUptimeAlertDate = DateTime.Now;
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"🔄 <b>[WAKTUNYA RESTART]</b>\nPC Server Kantor <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code> sudah menyala selama <b>{(int)uptime.TotalDays} hari {uptime.Hours} jam</b> tanpa restart.\n\n<i>Disarankan restart berkala agar performa RAM &amp; SAP tetap optimal.</i>",
                        GetMainTelegramKeyboard());
                }
            }

            // Mode Personal Use: lewati seluruh background task Server (Heartbeat Darsana, Auto-Poll MyInvoice, Auto-Close SAP)
            if (AiConfig.IsPersonalMode) return;

            // 2. SAP GUI tidak dipaksa buka 24 jam — otomatis dibuka 1 jam sebelum jadwal di OnSchedulerTick agar hemat RAM

            // 3. Kirim sinyal Heartbeat ke server hosting tiap 3 menit (deteksi PC mati mendadak / offline)
            await SendHeartbeatIfDueAsync(force: false);

            // 4. Auto-poll antrean MyInvoice -> SAP (minimal 5 menit agar aman dari blokir firewall hosting + hormati backoff 15 menit)
            if (MyInvoiceConfig.IsEnabled &&
                !IsRunning &&
                DateTime.Now >= _myInvoiceBackoffUntil &&
                !string.IsNullOrWhiteSpace(MyInvoiceConfig.ApiToken) &&
                (DateTime.Now - _lastMyInvoicePoll).TotalMinutes >= Math.Max(5, MyInvoiceConfig.AutoPollMinutes))
            {
                _lastMyInvoicePoll = DateTime.Now;
                _ = RunMyInvoiceSapPostingAsync();
            }

            // 5. Opsi A: Auto-Close SAP GUI setelah idle (default 5 menit tanpa antrean posting baru) agar hemat RAM
            if (TelegramConfig.AutoCloseSapAfterSync &&
                !IsRunning &&
                _lastSapPostingActivity != DateTime.MinValue)
            {
                var idleLimit = Math.Max(1, MyInvoiceConfig.SapIdleCloseMinutes);
                if ((DateTime.Now - _lastSapPostingActivity).TotalMinutes >= idleLimit)
                {
                    _lastSapPostingActivity = DateTime.MinValue;
                    if (_watchdogService.IsSapRunning())
                    {
                        var closeRes = _watchdogService.TryCloseSap();
                        ExecutionHistory.Insert(0, new ExecutionHistoryItem
                        {
                            Timestamp = DateTime.Now,
                            Step = $"Auto-Close SAP (Idle {idleLimit} mnt)",
                            FileName = "-",
                            RecordCount = 0,
                            Status = BotStatus.Success,
                            Message = closeRes.Message
                        });

                        if (TelegramConfig.IsEnabled)
                        {
                            await _telegramService.SendMessageAsync(
                                TelegramConfig,
                                $"💤 <b>[AUTO-CLOSE SAP GUI]</b>\nPC: <code>{Environment.MachineName}</code>\nTidak ada antrean posting baru selama {idleLimit} menit. SAP GUI ditutup otomatis agar RAM server hemat.");
                        }
                    }
                }
            }
        }
        catch
        {
            // Abaikan error background monitor agar tidak mengganggu UI
        }
    }

    private async Task SendHeartbeatIfDueAsync(bool force)
    {
        if (string.IsNullOrWhiteSpace(DarsanaConfig.DashboardUrl))
            return;

        if (!force && DateTime.Now < _heartbeatBackoffUntil)
            return;

        // Interval Heartbeat 3 menit (ramah firewall shared hosting, tetap jauh di bawah timeout 15 menit)
        if (!force && (DateTime.Now - _lastHeartbeatSent).TotalMinutes < 3)
            return;

        var res = await _telegramService.SendHeartbeatAsync(
            DarsanaConfig.DashboardUrl,
            TelegramConfig,
            CurrentStatus.ToString(),
            _watchdogService.IsSapRunning());

        if (res.Ok)
        {
            _lastHeartbeatSent = DateTime.Now;
            _heartbeatBackoffUntil = DateTime.MinValue;
        }
        else
        {
            // Jika gagal hubungi hosting, jeda 10 menit agar tidak menembak berulang
            _heartbeatBackoffUntil = DateTime.Now.AddMinutes(10);
        }

        // Jika admin klik tombol "Refresh SAP" di halaman /finance Web Darsana, langsung jalankan Upload SAP Saja!
        if (res.RefreshSapRequested && !IsRunning)
        {
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = "Trigger Web Darsana (Refresh SAP)",
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Running,
                Message = "Menerima perintah 'Refresh SAP' dari halaman /finance Web Darsana. Memulai ekspor & upload SAP..."
            });

            if (TelegramConfig.IsEnabled)
            {
                _ = _telegramService.SendMessageAsync(
                    TelegramConfig,
                    $"🌐 <b>[TRIGGER WEB DARSANA: REFRESH SAP]</b>\nPC: <code>{Environment.MachineName}</code>\nMemulai ekspor &amp; upload data SAP (ZFM001) ke Web Darsana...");
            }

            _ = RunSelectiveSyncByModeAsync("sap");
        }
    }

    public void NotifyAppClosing()
    {
        try
        {
            if (TelegramConfig.IsEnabled && TelegramConfig.NotifyOnAppClosedOrNetworkDown)
            {
                var msg = $"🚨 <b>[ALERT ATLAZ DITUTUP]</b>\n" +
                          $"PC: <code>{Environment.MachineName}</code>\n" +
                          $"Waktu: {DateTime.Now:dd/MM/yyyy HH:mm:ss} WIB\n" +
                          $"Aplikasi <b>Atlaz.UI</b> baru saja ditutup. " +
                          (TelegramConfig.AutoReopenAtlazWatchdog ? "Watchdog akan otomatis membuka ulang jika aktif." : "");

                // Tunggu maksimal 3 detik agar pesan sempat terkirim sebelum proses berakhir
                _telegramService.SendMessageAsync(TelegramConfig, msg, queueIfOffline: false)
                    .Wait(TimeSpan.FromSeconds(3));
            }
        }
        catch
        {
            // Abaikan error saat shutdown
        }
    }

    [RelayCommand]
    public void SaveSettings()
    {
        try
        {
            var configData = new
            {
                Schedule,
                SapConfig,
                DarsanaConfig,
                Stream2Config,
                TelegramConfig,
                MyInvoiceConfig,
                AiConfig,
                WebProfiles,
                AdminAuth,
                WolDevices,
                IsTestControlsVisible
            };

            var json = JsonSerializer.Serialize(configData, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configFilePath, json);
            ApplyWindowsStartupSetting(AiConfig.RunAtWindowsStartup);
            StatusMessage = "Pengaturan berhasil disimpan ke penyimpanan lokal!";
            UpdateNextScheduleTimeDisplay();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Gagal menyimpan pengaturan: {ex.Message}";
        }
    }

    [RelayCommand]
    public Task RunCheckVerbillReportAsync() => ExecuteCheckVerbillReportAsync(triggeredBySchedule: false);

    private async Task ExecuteCheckVerbillReportAsync(bool triggeredBySchedule)
    {
        if (_isRunningMyInvoiceStreamSync)
        {
            StatusMessage = "⏳ Pengecekan VerbillReport Stream2 sedang berjalan...";
            return;
        }

        _isRunningMyInvoiceStreamSync = true;
        var stepLabel = triggeredBySchedule ? "Cek Otomatis VerbillReport (Tgl 2/12/22)" : "Cek Manual VerbillReport Stream2";
        try
        {
            StatusMessage = "🔍 Login ke Stream2 (/index.php/verbillreport) mengecek laporan Approved...";
            PhaseStatusText = "Menghubungi portal Stream2 (verbillreport)...";

            var res = await _stream2AutomationService.CheckVerbillReportAsync(
                Stream2Config.Url,
                Stream2Config.Username,
                Stream2Config.EncryptedPassword,
                msg =>
                {
                    PhaseStatusText = msg;
                    StatusMessage = $"🔍 {msg}";
                });

            bool isNewApproved = false;
            var latest = res.LatestApproved;
            if (res.Success && latest != null)
            {
                isNewApproved = !string.Equals(
                    MyInvoiceConfig.LastSeenApprovedVerbillKey,
                    latest.UniqueKey,
                    StringComparison.OrdinalIgnoreCase);

                if (isNewApproved)
                {
                    MyInvoiceConfig.LastSeenApprovedVerbillKey = latest.UniqueKey;
                    SaveSettings();
                }
            }

            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = stepLabel,
                FileName = latest != null ? $"{latest.Cabang} - {latest.Detail}" : "-",
                RecordCount = res.ApprovedRows.Count,
                Status = res.Success ? BotStatus.Success : BotStatus.Error,
                Message = isNewApproved ? $"[BARU APPROVED] {res.Message}" : res.Message
            });

            StatusMessage = res.Success ? $"✅ {res.Message}" : $"❌ {res.Message}";
            PhaseStatusText = res.Message;

            if (TelegramConfig.IsEnabled)
            {
                if (res.Success && latest != null && (isNewApproved || !triggeredBySchedule))
                {
                    var header = isNewApproved
                        ? "🆕 <b>[LAPORAN STREAM VERBILLREPORT APPROVED BARU!]</b>"
                        : "🔍 <b>[CEK STREAM VERBILLREPORT]</b>";

                    var tgMsg =
                        $"{header}\n" +
                        $"• Cabang: <b>{System.Net.WebUtility.HtmlEncode(latest.Cabang)}</b>\n" +
                        $"• Detail: <code>{System.Net.WebUtility.HtmlEncode(latest.Detail)}</code>\n" +
                        $"• Waktu: <code>{System.Net.WebUtility.HtmlEncode(latest.Timestamp)}</code>\n" +
                        $"• Jumlah Data: <b>{System.Net.WebUtility.HtmlEncode(latest.Summary)}</b>\n" +
                        $"• Status: <b>{System.Net.WebUtility.HtmlEncode(latest.Status.ToUpperInvariant())} ✅</b>\n" +
                        (isNewApproved ? "\n💡 <i>Laporan baru sudah Approved! Silakan klik <b>📥 Tarik Stream MyInvoice</b> di menu MyInvoice.</i>" : "\n<i>(Laporan ini sama dengan pengecekan terakhir).</i>");

                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, tgMsg, GetMainTelegramKeyboard());
                }
                else if (res.Success && latest == null && !triggeredBySchedule)
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"ℹ️ <b>[CEK STREAM VERBILLREPORT]</b>\n{System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
                else if (!res.Success && !triggeredBySchedule)
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"❌ <b>[CEK STREAM VERBILLREPORT GAGAL]</b>\nDetail: {System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Error Cek VerbillReport: {ex.Message}";
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = stepLabel,
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Error,
                Message = ex.Message
            });
        }
        finally
        {
            _isRunningMyInvoiceStreamSync = false;
        }
    }

    [RelayCommand]
    public Task RunMyInvoiceStreamSyncAsync() => ExecuteMyInvoiceStreamSyncAsync(null, null, triggeredBySchedule: false);

    private async Task ExecuteMyInvoiceStreamSyncAsync(string? startDate, string? endDate, bool triggeredBySchedule = false)
    {
        if (_isRunningMyInvoiceStreamSync)
        {
            StatusMessage = "⏳ Tarik data Stream MyInvoice sedang berjalan...";
            return;
        }

        _isRunningMyInvoiceStreamSync = true;
        var stepLabel = triggeredBySchedule ? "Cek Otomatis Stream 10-Harian" : "Tarik Stream MyInvoice";
        try
        {
            StatusMessage = "📥 Menarik data dari Web Stream ke MyInvoice...";
            PhaseStatusText = "Menghubungi API /api/advance-extend/sync-stream MyInvoice...";

            var res = await _myInvoiceSapService.SyncStreamAsync(MyInvoiceConfig, startDate, endDate);

            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = stepLabel,
                FileName = !string.IsNullOrEmpty(res.StartDate) ? $"{res.StartDate} s.d. {res.EndDate}" : "-",
                RecordCount = res.InsertedCount,
                Status = res.Success ? BotStatus.Success : BotStatus.Error,
                Message = res.Message
            });

            StatusMessage = res.Success ? $"✅ {res.Message}" : $"❌ {res.Message}";
            PhaseStatusText = res.Message;

            if (TelegramConfig.IsEnabled)
            {
                if (res.Success)
                {
                    // Jika dijalankan otomatis oleh jadwal tgl 2/12/22, kirim notif Telegram HANYA jika ada data report baru
                    if (triggeredBySchedule && res.InsertedCount <= 0)
                    {
                        return;
                    }

                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine(triggeredBySchedule
                        ? "🆕 <b>[LAPORAN STREAM 10-HARIAN BARU TERSEDIA!]</b>"
                        : "📥 <b>[TARIK STREAM MYINVOICE SELESAI]</b>");
                    if (!string.IsNullOrEmpty(res.StartDate) && !string.IsNullOrEmpty(res.EndDate))
                    {
                        sb.AppendLine($"• Periode: <code>{System.Net.WebUtility.HtmlEncode(res.StartDate)}</code> s.d. <code>{System.Net.WebUtility.HtmlEncode(res.EndDate)}</code>");
                    }
                    sb.AppendLine($"• Data baru ditarik: <b>{res.InsertedCount} flight</b>");
                    sb.AppendLine($"• Sudah ada (dilewati): {res.SkippedCount} flight");

                    if (res.Breakdown != null && res.Breakdown.Count > 0)
                    {
                        sb.AppendLine("\n<b>Rincian per Lokasi &amp; Maskapai:</b>");
                        foreach (var item in res.Breakdown.Take(20))
                        {
                            sb.AppendLine($"  • [{System.Net.WebUtility.HtmlEncode(item.Location)}] {System.Net.WebUtility.HtmlEncode(item.Airline)}: <b>{item.Count}</b>");
                        }
                        if (res.Breakdown.Count > 20)
                        {
                            sb.AppendLine($"  <i>...dan {res.Breakdown.Count - 20} grup lainnya.</i>");
                        }
                    }

                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, sb.ToString().TrimEnd(), GetMainTelegramKeyboard());
                }
                else if (!triggeredBySchedule)
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"❌ <b>[TARIK STREAM MYINVOICE GAGAL]</b>\nDetail: {System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Error Tarik Stream MyInvoice: {ex.Message}";
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = stepLabel,
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Error,
                Message = ex.Message
            });
        }
        finally
        {
            _isRunningMyInvoiceStreamSync = false;
        }
    }

    [RelayCommand]
    public Task RunMyInvoiceBackupAsync() => ExecuteMyInvoiceBackupAsync(triggeredBySchedule: false);

    private async Task ExecuteMyInvoiceBackupAsync(bool triggeredBySchedule)
    {
        if (_isRunningBackup)
        {
            StatusMessage = "⏳ Backup MyInvoice sedang berjalan...";
            return;
        }

        _isRunningBackup = true;
        var modeLabel = triggeredBySchedule ? "Backup Otomatis MyInvoice" : "Backup Manual MyInvoice";
        try
        {
            StatusMessage = "💾 Memulai backup MyInvoice (Database + File PDF)...";
            PhaseStatusText = "Menghubungi API Backup MyInvoice via HTTPS...";

            var res = await _myInvoiceBackupService.RunBackupAsync(
                MyInvoiceConfig,
                msg =>
                {
                    PhaseStatusText = msg;
                    StatusMessage = $"💾 {msg}";
                });

            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = modeLabel,
                FileName = res.DatabaseFileName ?? "-",
                RecordCount = res.FilesDownloaded,
                Status = res.Success ? BotStatus.Success : BotStatus.Error,
                Message = res.Message
            });

            StatusMessage = res.Success ? $"✅ {res.Message}" : $"❌ {res.Message}";
            PhaseStatusText = res.Message;

            if (TelegramConfig.IsEnabled)
            {
                if (res.Success)
                {
                    var dbSizeStr = MyInvoiceBackupService.FormatSize(res.DatabaseSizeBytes);
                    var filesSizeStr = MyInvoiceBackupService.FormatSize(res.FilesDownloadedBytes);
                    var tgMsg =
                        $"💾 <b>[{modeLabel.ToUpperInvariant()} BERHASIL]</b>\n" +
                        $"PC: <code>{Environment.MachineName}</code>\n" +
                        $"• Database: <code>{System.Net.WebUtility.HtmlEncode(res.DatabaseFileName ?? "-")}</code> ({dbSizeStr})\n" +
                        (MyInvoiceConfig.BackupIncludeFiles
                            ? $"• File PDF baru diunduh: <b>{res.FilesDownloaded} file</b> ({filesSizeStr})\n" +
                              $"• File sudah ada (dilewati): {res.FilesSkipped} file\n" +
                              (res.FilesFailed > 0 ? $"• ⚠️ Gagal unduh: {res.FilesFailed} file\n" : "")
                            : "• Sinkronisasi file PDF: Nonaktif\n") +
                        (res.OldDatabasesDeleted > 0 ? $"• Pembersihan DB lama: {res.OldDatabasesDeleted} file dihapus\n" : "") +
                        $"• Folder Lokal: <code>{System.Net.WebUtility.HtmlEncode(res.BackupRootFolder)}</code>";

                    await _telegramService.SendMessageWithKeyboardAsync(TelegramConfig, tgMsg, GetMainTelegramKeyboard());
                }
                else
                {
                    await _telegramService.SendMessageWithKeyboardAsync(
                        TelegramConfig,
                        $"❌ <b>[{modeLabel.ToUpperInvariant()} GAGAL]</b>\nPC: <code>{Environment.MachineName}</code>\nDetail: {System.Net.WebUtility.HtmlEncode(res.Message)}",
                        GetMainTelegramKeyboard());
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Error Backup MyInvoice: {ex.Message}";
            ExecutionHistory.Insert(0, new ExecutionHistoryItem
            {
                Timestamp = DateTime.Now,
                Step = modeLabel,
                FileName = "-",
                RecordCount = 0,
                Status = BotStatus.Error,
                Message = ex.Message
            });
        }
        finally
        {
            _isRunningBackup = false;
        }
    }

    [RelayCommand]
    public void OpenBackupFolder()
    {
        try
        {
            var folder = string.IsNullOrWhiteSpace(MyInvoiceConfig.BackupFolder)
                ? @"C:\Backup_Darbot\MyInvoice"
                : MyInvoiceConfig.BackupFolder.Trim();
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Gagal membuka folder backup: {ex.Message}";
        }
    }

    private void OnSchedulerTick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;

        // 0. Eksekusi Tugas AI Custom yang Dijadwalkan (berjalan di Mode Server maupun Mode Personal Use)
        var dueTasks = ScheduledAiTasks.Where(t => !t.Executed && t.ScheduledAt <= now).ToList();
        foreach (var task in dueTasks)
        {
            task.Executed = true;
            SaveScheduledAiTasks();
            _ = ExecuteAiActionPlanAsync(task.Plan, task.OriginalPrompt);
        }

        // 0b. Jadwal Restart / Matikan PC Otomatis Berkala (berjalan di Mode Server maupun Mode Personal Use)
        if (AiConfig.PcPowerScheduleEnabled &&
            TimeSpan.TryParse(AiConfig.PcPowerTime, out var powerTime))
        {
            int intervalDays = Math.Max(1, AiConfig.PcPowerIntervalDays);
            bool dueByDay = AiConfig.LastPcPowerActionDate == DateTime.MinValue ||
                            now.Date >= AiConfig.LastPcPowerActionDate.Date.AddDays(intervalDays);

            if (dueByDay && now.Hour == powerTime.Hours && now.Minute == powerTime.Minutes)
            {
                AiConfig.LastPcPowerActionDate = now;
                SaveSettings();

                // Pengaman mutlak: Server Mode SELALU Restart (tidak pernah Shutdown); Personal Mode mengikuti aksi (default Shutdown)
                bool isShutdown = AiConfig.IsPersonalMode &&
                                  !string.Equals(AiConfig.PcPowerAction?.Trim(), "Restart", StringComparison.OrdinalIgnoreCase)
                                  || (AiConfig.IsPersonalMode && string.Equals(AiConfig.PcPowerAction?.Trim(), "Shutdown", StringComparison.OrdinalIgnoreCase));
                if (AiConfig.IsServerMode) isShutdown = false;
                string flag = isShutdown ? "/s" : "/r";
                string label = isShutdown ? "SHUTDOWN TERJADWAL" : "RESTART TERJADWAL";

                if (TelegramConfig.IsEnabled)
                {
                    _ = _telegramService.SendMessageAsync(
                        TelegramConfig,
                        $"{(isShutdown ? "⏻" : "🔄")} <b>[{label}]</b>\nPC: <code>{System.Net.WebUtility.HtmlEncode(Environment.MachineName)}</code>\nJadwal setiap <b>{intervalDays} hari</b> pukul <b>{AiConfig.PcPowerTime} WIB</b>. PC akan {(isShutdown ? "dimatikan" : "di-restart")} dalam 10 detik...",
                        queueIfOffline: false);
                }

                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "shutdown",
                        Arguments = $"{flag} /t 10 /f",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch { }
                return;
            }
        }

        // Jika Mode Personal Use, jangan jalankan jadwal-jadwal server kantor (SAP, Backup MyInvoice, VerbillReport)
        if (AiConfig.IsPersonalMode) return;

        // Jadwal Backup Otomatis Harian MyInvoice (berjalan mandiri via HTTPS, tidak mengganggu SAP)
        if (MyInvoiceConfig.BackupEnabled &&
            !_isRunningBackup &&
            !string.IsNullOrWhiteSpace(MyInvoiceConfig.ApiToken) &&
            _lastMyInvoiceBackupDate.Date != now.Date &&
            TimeSpan.TryParse(MyInvoiceConfig.BackupDailyTime, out var backupTime))
        {
            if (now.Hour == backupTime.Hours && now.Minute == backupTime.Minutes)
            {
                _lastMyInvoiceBackupDate = now;
                _ = ExecuteMyInvoiceBackupAsync(triggeredBySchedule: true);
            }
        }

        // Jadwal Otomatis Cek Laporan Stream VerbillReport 10-Harian (default tgl 2, 12, 22 setiap bulan)
        // Login langsung ke https://stream2.airnavindonesia.co.id/index.php/verbillreport pakai akun Stream2 di Darbot
        if (MyInvoiceConfig.Stream10DayCheckEnabled &&
            !_isRunningMyInvoiceStreamSync &&
            !string.IsNullOrWhiteSpace(Stream2Config.Username) &&
            !string.IsNullOrWhiteSpace(Stream2Config.EncryptedPassword) &&
            _lastStream10DayCheckDate.Date != now.Date &&
            TimeSpan.TryParse(MyInvoiceConfig.Stream10DayCheckTime, out var streamCheckTime))
        {
            var scheduledDays = (MyInvoiceConfig.Stream10DayDays ?? "2,12,22")
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), out int d) ? d : -1)
                .Where(d => d >= 1 && d <= 31)
                .ToHashSet();

            if (scheduledDays.Contains(now.Day) &&
                now.Hour == streamCheckTime.Hours &&
                now.Minute == streamCheckTime.Minutes)
            {
                _lastStream10DayCheckDate = now;
                _ = ExecuteCheckVerbillReportAsync(triggeredBySchedule: true);
            }
        }

        if (!Schedule.IsEnabled || IsRunning) return;

        // Pre-Launch SAP GUI otomatis (default 60 menit / 1 jam sebelum jadwal harian)
        if (TelegramConfig.AutoReopenSap &&
            Schedule.IntervalType != ScheduleIntervalType.EveryNMinutes &&
            IsDayActive(now.DayOfWeek) &&
            _lastPreLaunchSapDate.Date != now.Date &&
            TimeSpan.TryParse(Schedule.ScheduledTimeString, out var schedTime))
        {
            var preLaunchMin = Math.Max(5, TelegramConfig.PreLaunchSapMinutesBefore);
            var targetToday = now.Date.Add(schedTime);
            var preLaunchAt = targetToday.AddMinutes(-preLaunchMin);

            if (now >= preLaunchAt && now < targetToday)
            {
                _lastPreLaunchSapDate = now;
                if (!_watchdogService.IsSapRunning())
                {
                    var launchRes = _watchdogService.TryLaunchSap(TelegramConfig.SapExecutablePath);
                    ExecutionHistory.Insert(0, new ExecutionHistoryItem
                    {
                        Timestamp = now,
                        Step = $"Pre-Launch SAP ({preLaunchMin} mnt sblm jadwal)",
                        FileName = "-",
                        RecordCount = 0,
                        Status = launchRes.Success ? BotStatus.Success : BotStatus.Warning,
                        Message = launchRes.Message
                    });

                    if (TelegramConfig.IsEnabled)
                    {
                        _ = _telegramService.SendMessageAsync(
                            TelegramConfig,
                            $"⏰ <b>[PRE-LAUNCH SAP GUI]</b>\nPC: <code>{Environment.MachineName}</code>\nJadwal Sync: <b>{Schedule.ScheduledTimeString} WIB</b>\nTindakan ({preLaunchMin} menit sebelumnya): {System.Net.WebUtility.HtmlEncode(launchRes.Message)}");
                    }
                }
            }
        }

        if (ShouldRunNow(now))
        {
            _lastTriggerDate = now;
            _ = RunManualSyncAsync();
        }

        UpdateNextScheduleTimeDisplay();
    }

    private bool ShouldRunNow(DateTime now)
    {
        if (Schedule.IntervalType == ScheduleIntervalType.EveryNMinutes)
        {
            var minutes = Math.Max(1, Schedule.IntervalMinutes);
            if (_lastTriggerDate == DateTime.MinValue)
            {
                _lastTriggerDate = now;
                return false;
            }

            return (now - _lastTriggerDate).TotalMinutes >= minutes;
        }
        else
        {
            if (!IsDayActive(now.DayOfWeek)) return false;

            if (TimeSpan.TryParse(Schedule.ScheduledTimeString, out var targetTime))
            {
                var isSameTime = now.Hour == targetTime.Hours && now.Minute == targetTime.Minutes;
                var alreadyRanToday = _lastTriggerDate.Date == now.Date && 
                                      _lastTriggerDate.Hour == now.Hour && 
                                      _lastTriggerDate.Minute == now.Minute;

                return isSameTime && !alreadyRanToday;
            }

            return false;
        }
    }

    private bool IsDayActive(DayOfWeek day)
    {
        return day switch
        {
            DayOfWeek.Monday => Schedule.RunOnMonday,
            DayOfWeek.Tuesday => Schedule.RunOnTuesday,
            DayOfWeek.Wednesday => Schedule.RunOnWednesday,
            DayOfWeek.Thursday => Schedule.RunOnThursday,
            DayOfWeek.Friday => Schedule.RunOnFriday,
            DayOfWeek.Saturday => Schedule.RunOnSaturday,
            DayOfWeek.Sunday => Schedule.RunOnSunday,
            _ => false
        };
    }

    private void UpdateNextScheduleTimeDisplay()
    {
        if (!Schedule.IsEnabled)
        {
            NextScheduleTime = "Jadwal Dinonaktifkan";
            return;
        }

        if (Schedule.IntervalType == ScheduleIntervalType.EveryNMinutes)
        {
            var next = (_lastTriggerDate == DateTime.MinValue ? DateTime.Now : _lastTriggerDate).AddMinutes(Math.Max(1, Schedule.IntervalMinutes));
            NextScheduleTime = $"Tiap {Schedule.IntervalMinutes} mnt (~{next:HH:mm:ss} WIB)";
        }
        else
        {
            NextScheduleTime = $"Pukul {Schedule.ScheduledTimeString} WIB (Hari Kerja)";
        }
    }

    private void LoadSavedSettings()
    {
        try
        {
            if (File.Exists(_configFilePath))
            {
                var json = File.ReadAllText(_configFilePath);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("Schedule", out var schedElem))
                {
                    var loadedSched = JsonSerializer.Deserialize<ScheduleConfig>(schedElem.GetRawText());
                    if (loadedSched != null) Schedule = loadedSched;
                }

                if (root.TryGetProperty("SapConfig", out var sapElem))
                {
                    var loadedSap = JsonSerializer.Deserialize<SapConnectionConfig>(sapElem.GetRawText());
                    if (loadedSap != null) SapConfig = loadedSap;
                }

                if (root.TryGetProperty("DarsanaConfig", out var darElem))
                {
                    var loadedDar = JsonSerializer.Deserialize<WebDarsanaConfig>(darElem.GetRawText());
                    if (loadedDar != null) DarsanaConfig = loadedDar;
                }

                if (root.TryGetProperty("Stream2Config", out var stElem))
                {
                    var loadedSt = JsonSerializer.Deserialize<Stream2Config>(stElem.GetRawText());
                    if (loadedSt != null) Stream2Config = loadedSt;
                }

                if (root.TryGetProperty("TelegramConfig", out var tgElem))
                {
                    var loadedTg = JsonSerializer.Deserialize<TelegramConfig>(tgElem.GetRawText());
                    if (loadedTg != null) TelegramConfig = loadedTg;
                }

                if (root.TryGetProperty("MyInvoiceConfig", out var myInvElem))
                {
                    var loadedMyInv = JsonSerializer.Deserialize<MyInvoiceConfig>(myInvElem.GetRawText());
                    if (loadedMyInv != null) MyInvoiceConfig = loadedMyInv;
                }

                if (root.TryGetProperty("AiConfig", out var aiElem))
                {
                    var loadedAi = JsonSerializer.Deserialize<AiAgentConfig>(aiElem.GetRawText());
                    if (loadedAi != null)
                    {
                        if (string.Equals(loadedAi.GeminiModel, "gemini-2.5-flash", StringComparison.OrdinalIgnoreCase))
                        {
                            loadedAi.GeminiModel = "gemini-3.5-flash-lite";
                        }
                        AiConfig = loadedAi;
                    }
                }

                if (root.TryGetProperty("WebProfiles", out var profElem))
                {
                    var loadedProf = JsonSerializer.Deserialize<List<WebAppProfile>>(profElem.GetRawText());
                    if (loadedProf != null)
                    {
                        WebProfiles.Clear();
                        foreach (var p in loadedProf) WebProfiles.Add(p);
                    }
                }

                if (root.TryGetProperty("AdminAuth", out var authElem))
                {
                    var loadedAuth = JsonSerializer.Deserialize<AdminAuthConfig>(authElem.GetRawText());
                    if (loadedAuth != null) AdminAuth = loadedAuth;
                }

                if (root.TryGetProperty("WolDevices", out var wolElem))
                {
                    var loadedWol = JsonSerializer.Deserialize<List<WakeOnLanDevice>>(wolElem.GetRawText());
                    if (loadedWol != null)
                    {
                        WolDevices.Clear();
                        foreach (var item in loadedWol) WolDevices.Add(item);
                    }
                }

                if (root.TryGetProperty("IsTestControlsVisible", out var testElem))
                {
                    IsTestControlsVisible = testElem.GetBoolean();
                }
            }

            // Jika daftar komputer WoL masih kosong, tambahkan 1 default agar siap pakai
            if (WolDevices.Count == 0 && !string.IsNullOrWhiteSpace(TelegramConfig.WakeOnLanMacAddress))
            {
                WolDevices.Add(new WakeOnLanDevice
                {
                    Name = "pc-utama",
                    MacAddress = TelegramConfig.WakeOnLanMacAddress,
                    Note = "Komputer default"
                });
            }
        }
        catch
        {
            // Default config digunakan jika file belum ada/corrupt
        }
    }

    private void LoadMockHistory()
    {
        ExecutionHistory.Add(new ExecutionHistoryItem
        {
            Timestamp = DateTime.Now.AddDays(-1).AddHours(-4),
            Step = "Scheduled Run",
            FileName = "realisasi_20261015_0800_ZFM001.csv",
            RecordCount = 1388,
            Status = BotStatus.Success,
            Message = "Sinkronisasi terjadwal 4-tahap berhasil"
        });
    }
}
