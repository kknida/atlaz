using System.Net.Http.Json;
using System.Text.Json;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.Notification;

public class TelegramNotificationService : ITelegramNotificationService
{
    private static readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly string _queueFilePath;
    private readonly SemaphoreSlim _queueLock = new(1, 1);

    public TelegramNotificationService()
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atlaz");
        Directory.CreateDirectory(appData);
        _queueFilePath = Path.Combine(appData, "telegram_queue.json");
    }

    public async Task<(bool Success, string Message)> SendMessageAsync(
        TelegramConfig config,
        string message,
        bool queueIfOffline = true,
        CancellationToken ct = default)
    {
        if (config == null || !config.IsEnabled)
        {
            return (false, "Notifikasi Telegram tidak aktif.");
        }

        var token = config.BotToken?.Trim();
        var chatId = config.ChatId?.Trim();

        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
        {
            return (false, "Bot Token atau Chat ID Telegram belum diisi.");
        }

        try
        {
            var url = $"https://api.telegram.org/bot{token}/sendMessage";
            var payload = new
            {
                chat_id = chatId,
                text = message,
                parse_mode = "HTML",
                disable_web_page_preview = true
            };

            using var response = await _httpClient.PostAsJsonAsync(url, payload, ct);
            if (response.IsSuccessStatusCode)
            {
                return (true, "Pesan Telegram berhasil dikirim.");
            }

            var errorBody = await response.Content.ReadAsStringAsync(ct);
            return (false, $"Gagal kirim Telegram (HTTP {(int)response.StatusCode}): {errorBody}");
        }
        catch (Exception ex)
        {
            if (queueIfOffline)
            {
                await EnqueueMessageAsync(message, ct);
            }
            return (false, $"Gagal kirim Telegram (jaringan/timeout): {ex.Message}");
        }
    }

    public async Task FlushQueuedMessagesAsync(TelegramConfig config, CancellationToken ct = default)
    {
        if (config == null || !config.IsEnabled || string.IsNullOrWhiteSpace(config.BotToken) || string.IsNullOrWhiteSpace(config.ChatId))
        {
            return;
        }

        await _queueLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_queueFilePath)) return;

            var json = await File.ReadAllTextAsync(_queueFilePath, ct);
            var queue = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            if (queue.Count == 0) return;

            var remaining = new List<string>();
            foreach (var msg in queue)
            {
                var res = await SendMessageAsync(config, msg, queueIfOffline: false, ct);
                if (!res.Success)
                {
                    remaining.Add(msg);
                    break; // Jaringan masih bermasalah, hentikan flush
                }
                await Task.Delay(300, ct);
            }

            if (remaining.Count == 0)
            {
                File.Delete(_queueFilePath);
            }
            else
            {
                // Pertahankan pesan yang belum terkirim
                var sentCount = queue.Count - remaining.Count;
                var unsent = queue.Skip(sentCount).ToList();
                await File.WriteAllTextAsync(_queueFilePath, JsonSerializer.Serialize(unsent), ct);
            }
        }
        catch
        {
            // Abaikan error flush sementara
        }
        finally
        {
            _queueLock.Release();
        }
    }

    private async Task EnqueueMessageAsync(string message, CancellationToken ct)
    {
        await _queueLock.WaitAsync(ct);
        try
        {
            var queue = new List<string>();
            if (File.Exists(_queueFilePath))
            {
                var existing = await File.ReadAllTextAsync(_queueFilePath, ct);
                queue = JsonSerializer.Deserialize<List<string>>(existing) ?? new List<string>();
            }

            // Batasi antrean maksimal 20 pesan agar tidak menumpuk
            if (queue.Count >= 20)
            {
                queue.RemoveAt(0);
            }

            queue.Add($"<i>[Terkirim tertunda - {DateTime.Now:dd/MM HH:mm:ss}]</i>\n{message}");
            await File.WriteAllTextAsync(_queueFilePath, JsonSerializer.Serialize(queue), ct);
        }
        catch
        {
            // Abaikan error tulis antrean
        }
        finally
        {
            _queueLock.Release();
        }
    }
}
