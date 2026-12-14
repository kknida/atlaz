using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public interface IWatchdogService
{
    /// <summary>
    /// Cek apakah proses SAP GUI (saplogon / saplgpad) sedang berjalan.
    /// </summary>
    bool IsSapRunning();

    /// <summary>
    /// Membuka aplikasi SAP Logon jika tertutup.
    /// </summary>
    (bool Success, string Message) TryLaunchSap(string? customSapPath = null);

    /// <summary>
    /// Menutup aplikasi SAP GUI setelah proses export & upload selesai agar hemat RAM.
    /// </summary>
    (bool Success, string Message) TryCloseSap();

    /// <summary>
    /// Cek apakah koneksi jaringan/internet ke Telegram & Hosting aktif.
    /// </summary>
    Task<bool> IsNetworkAvailableAsync(string? targetHost = null, CancellationToken ct = default);

    /// <summary>
    /// Membuat skrip Watchdog eksternal dan mendaftarkannya ke Windows Task Scheduler
    /// agar jika Atlaz atau SAP tertutup, otomatis dibuka kembali + kirim alert Telegram.
    /// </summary>
    (bool Success, string Message) InstallOrUpdateExternalWatchdog(TelegramConfig telegramConfig, string atlazExePath, string configFilePath);

    /// <summary>
    /// Menghapus task Watchdog eksternal dari Windows Task Scheduler.
    /// </summary>
    (bool Success, string Message) UninstallExternalWatchdog();

    /// <summary>
    /// Cek apakah task Watchdog eksternal sudah terdaftar di Windows Task Scheduler.
    /// </summary>
    bool IsExternalWatchdogInstalled();
}
