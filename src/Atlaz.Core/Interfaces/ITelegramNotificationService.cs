using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public interface ITelegramNotificationService
{
    /// <summary>
    /// Kirim pesan ke Telegram Bot API. Jika jaringan sedang putus, pesan dapat diantrekan atau mengembalikan false.
    /// </summary>
    Task<(bool Success, string Message)> SendMessageAsync(
        TelegramConfig config,
        string message,
        bool queueIfOffline = true,
        CancellationToken ct = default);

    /// <summary>
    /// Kirim pesan-pesan yang sempat tertunda di antrean saat jaringan putus.
    /// </summary>
    Task FlushQueuedMessagesAsync(TelegramConfig config, CancellationToken ct = default);

    /// <summary>
    /// Cek perintah masuk dari Telegram (getUpdates) yang hanya berasal dari ChatId resmi.
    /// </summary>
    Task<List<string>> PollAuthorizedCommandsAsync(TelegramConfig config, CancellationToken ct = default);

    /// <summary>
    /// Cek perintah teks maupun dokumen/foto masuk dari ChatId resmi.
    /// </summary>
    Task<(List<string> Commands, List<TelegramIncomingDocument> Documents)> PollAuthorizedUpdatesAsync(
        TelegramConfig config,
        CancellationToken ct = default);

    /// <summary>
    /// Unduh file dokumen/foto dari server Telegram berdasarkan file_id.
    /// </summary>
    Task<(bool Success, byte[] Bytes, string Message)> DownloadFileAsync(
        TelegramConfig config,
        string fileId,
        CancellationToken ct = default);

    /// <summary>
    /// Kirim Magic Packet Wake-on-LAN (UDP Broadcast Port 9) ke MAC Address target.
    /// </summary>
    (bool Success, string Message) SendWakeOnLan(string macAddress);

    /// <summary>
    /// Kirim sinyal Heartbeat ke Web Darsana sekaligus cek apakah ada perintah "Refresh SAP" dari halaman /finance.
    /// </summary>
    Task<(bool Ok, bool RefreshSapRequested)> SendHeartbeatAsync(string dashboardUrl, TelegramConfig config, string botStatus, bool sapRunning, CancellationToken ct = default);

    /// <summary>
    /// Kirim pesan Telegram disertai tombol shortcut (ReplyKeyboardMarkup) agar user cukup klik tanpa mengetik.
    /// </summary>
    Task<(bool Success, string Message)> SendMessageWithKeyboardAsync(
        TelegramConfig config,
        string message,
        string[][] keyboardRows,
        CancellationToken ct = default);

    /// <summary>
    /// Daftarkan daftar perintah resmi ke tombol Menu Telegram (setMyCommands).
    /// </summary>
    Task RegisterBotCommandsAsync(TelegramConfig config, CancellationToken ct = default);

    /// <summary>
    /// Kirim gambar (PNG/JPG) ke Telegram beserta caption (misal screenshot layar atau capture halaman web).
    /// </summary>
    Task<(bool Success, string Message)> SendPhotoAsync(
        TelegramConfig config,
        byte[] photoBytes,
        string fileName,
        string caption,
        string[][]? keyboardRows = null,
        CancellationToken ct = default);
}
