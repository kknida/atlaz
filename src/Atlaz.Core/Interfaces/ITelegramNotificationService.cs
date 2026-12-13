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
}
