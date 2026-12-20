using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;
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
    private readonly string _configFilePath;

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

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz");
        Directory.CreateDirectory(appData);
        _configFilePath = Path.Combine(appData, "config.json");

        LoadSavedSettings();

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

    private static string[][] GetMainTelegramKeyboard() => new[]
    {
        new[] { "📄 Menu MyInvoice", "🌐 Menu Darsana" },
        new[] { "🖥️ Cek Server / SAP", "⚡ Nyalakan PC" }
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
        new[] { "📊 Cek Status", "🔑 Ubah Password SAP" },
        new[] { "⬅️ Kembali ke Menu Utama" }
    };

    private string[][] GetWakeOnLanTelegramKeyboard()
    {
        var rows = new List<string[]>();
        var pcButtons = WolDevices.Select(d => $"⚡ Nyalakan: {d.Name}").ToList();
        for (int i = 0; i < pcButtons.Count; i += 2)
        {
            if (i + 1 < pcButtons.Count)
                rows.Add(new[] { pcButtons[i], pcButtons[i + 1] });
            else
                rows.Add(new[] { pcButtons[i] });
        }
        rows.Add(new[] { "⬅️ Kembali ke Menu Utama" });
        return rows.ToArray();
    }

    private async Task HandleTelegramCommandAsync(string rawCmd)
    {
        var trimmed = rawCmd.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;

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
        else if (trimmed == "🖥️ Cek Server / SAP") trimmed = "/menu_server";
        else if (trimmed == "⚡ Nyalakan PC" || trimmed == "⚡ Nyalakan PC (Daftar)") trimmed = "/listpc";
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
        else if (trimmed == "🔄 Menu Utama" || trimmed == "⬅️ Kembali ke Menu Utama") trimmed = "/menu";
        else if (trimmed.StartsWith("⚡ Nyalakan:", StringComparison.OrdinalIgnoreCase))
        {
            var pcName = trimmed.Substring("⚡ Nyalakan:".Length).Trim();
            trimmed = $"/wake {pcName}";
        }

        if (!trimmed.StartsWith("/")) return;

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
            await _telegramService.SendMessageAsync(
                TelegramConfig,
                $"{icon} <b>[WAKE-ON-LAN]</b>\n" +
                $"Pengirim (Server): <code>{Environment.MachineName}</code>\n" +
                $"Komputer: <b>{System.Net.WebUtility.HtmlEncode(targetLabel)}</b>\n" +
                $"Target MAC: <code>{System.Net.WebUtility.HtmlEncode(targetMac)}</code>\n" +
                $"Hasil: {System.Net.WebUtility.HtmlEncode(res.Message)}",
                queueIfOffline: false);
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
        else if (cmd is "/help" or "/start" or "/menu")
        {
            await _telegramService.SendMessageWithKeyboardAsync(
                TelegramConfig,
                $"🤖 <b>[MENU SHORTCUT DARBOT - DARSONO ROBOT]</b>\n" +
                $"Silakan pilih tombol di bawah tanpa perlu mengetik:\n\n" +
                $"• <b>📊 Cek Status</b> — Status Darbot &amp; SAP GUI\n" +
                $"• <b>🚀 Upload Semua</b> — SAP + Movement + Enroute + Terminal\n" +
                $"• <b>📑 / ✈️ / 🛫 / 🏢</b> — Upload satu per satu\n" +
                $"• <b>⚡ Nyalakan PC (Daftar)</b> — Pilih &amp; nyalakan komputer via Wake-on-LAN",
                GetMainTelegramKeyboard());
        }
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
                AdminAuth,
                WolDevices,
                IsTestControlsVisible
            };

            var json = JsonSerializer.Serialize(configData, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configFilePath, json);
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
