using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.Notification;

public class TelegramNotificationService : ITelegramNotificationService
{
    private static readonly HttpClient _httpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36 Darbot/1.0");
        return client;
    }

    private readonly string _queueFilePath;
    private readonly SemaphoreSlim _queueLock = new(1, 1);
    private long _lastUpdateId = 0;
    private bool _isFirstPoll = true;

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

    public async Task<List<string>> PollAuthorizedCommandsAsync(TelegramConfig config, CancellationToken ct = default)
    {
        var (commands, _) = await PollAuthorizedUpdatesAsync(config, ct);
        return commands;
    }

    public async Task<(List<string> Commands, List<TelegramIncomingDocument> Documents)> PollAuthorizedUpdatesAsync(
        TelegramConfig config,
        CancellationToken ct = default)
    {
        var commands = new List<string>();
        var documents = new List<TelegramIncomingDocument>();
        if (config == null || !config.IsEnabled || !config.EnableRemoteCommands)
        {
            return (commands, documents);
        }

        var token = config.BotToken?.Trim();
        var allowedChatId = config.ChatId?.Trim();
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(allowedChatId))
        {
            return (commands, documents);
        }

        try
        {
            var offsetParam = _lastUpdateId > 0 ? $"?offset={_lastUpdateId + 1}&timeout=2" : "?timeout=1";
            var url = $"https://api.telegram.org/bot{token}/getUpdates{offsetParam}";

            using var response = await _httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode) return (commands, documents);

            var json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ok", out var okElem) || !okElem.GetBoolean())
                return (commands, documents);

            if (!doc.RootElement.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array)
                return (commands, documents);

            foreach (var item in results.EnumerateArray())
            {
                if (item.TryGetProperty("update_id", out var uidElem))
                {
                    var uid = uidElem.GetInt64();
                    if (uid > _lastUpdateId) _lastUpdateId = uid;
                }

                // Pada poll pertama saat aplikasi baru dibuka, lewati pesan lama agar tidak mengeksekusi perintah lampau
                if (_isFirstPoll) continue;

                if (!item.TryGetProperty("message", out var msgElem)) continue;
                if (!msgElem.TryGetProperty("chat", out var chatElem)) continue;
                if (!chatElem.TryGetProperty("id", out var chatIdElem)) continue;

                var incomingChatId = chatIdElem.ToString().Trim();
                if (!string.Equals(incomingChatId, allowedChatId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (msgElem.TryGetProperty("text", out var textElem))
                {
                    var text = textElem.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        commands.Add(text);
                    }
                }

                var caption = msgElem.TryGetProperty("caption", out var capElem)
                    ? (capElem.GetString()?.Trim() ?? string.Empty)
                    : string.Empty;

                if (msgElem.TryGetProperty("document", out var docElem) && docElem.ValueKind == JsonValueKind.Object)
                {
                    var fileId = docElem.TryGetProperty("file_id", out var fid) ? (fid.GetString() ?? string.Empty) : string.Empty;
                    var fileName = docElem.TryGetProperty("file_name", out var fn) ? (fn.GetString() ?? "surat.pdf") : "surat.pdf";
                    if (!string.IsNullOrWhiteSpace(fileId))
                    {
                        documents.Add(new TelegramIncomingDocument
                        {
                            FileId = fileId,
                            FileName = fileName,
                            Caption = caption
                        });
                    }
                }
                else if (msgElem.TryGetProperty("photo", out var photoElem) && photoElem.ValueKind == JsonValueKind.Array)
                {
                    JsonElement? bestPhoto = null;
                    foreach (var p in photoElem.EnumerateArray()) bestPhoto = p;
                    if (bestPhoto.HasValue && bestPhoto.Value.TryGetProperty("file_id", out var pfid))
                    {
                        var fileId = pfid.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(fileId))
                        {
                            documents.Add(new TelegramIncomingDocument
                            {
                                FileId = fileId,
                                FileName = $"surat_{DateTime.Now:yyyyMMdd_HHmmss}.jpg",
                                Caption = caption
                            });
                        }
                    }
                }
            }

            _isFirstPoll = false;
        }
        catch
        {
            // Abaikan error sementara saat polling
        }

        return (commands, documents);
    }

    public async Task<(bool Success, byte[] Bytes, string Message)> DownloadFileAsync(
        TelegramConfig config,
        string fileId,
        CancellationToken ct = default)
    {
        try
        {
            var token = config.BotToken.Trim();
            var getFileUrl = $"https://api.telegram.org/bot{token}/getFile?file_id={Uri.EscapeDataString(fileId)}";
            using var resp = await _httpClient.GetAsync(getFileUrl, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                return (false, Array.Empty<byte>(), $"Gagal getFile Telegram (HTTP {(int)resp.StatusCode}).");
            }

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var resElem) ||
                !resElem.TryGetProperty("file_path", out var fpElem))
            {
                return (false, Array.Empty<byte>(), "file_path tidak ditemukan dari respons Telegram.");
            }

            var filePath = fpElem.GetString();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return (false, Array.Empty<byte>(), "file_path Telegram kosong.");
            }

            var downloadUrl = $"https://api.telegram.org/file/bot{token}/{filePath}";
            var bytes = await _httpClient.GetByteArrayAsync(downloadUrl, ct);
            return (true, bytes, "OK");
        }
        catch (Exception ex)
        {
            return (false, Array.Empty<byte>(), $"Gagal mengunduh file dari Telegram: {ex.Message}");
        }
    }

    public (bool Success, string Message) SendWakeOnLan(string macAddress)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(macAddress))
            {
                return (false, "MAC Address target Wake-on-LAN masih kosong.");
            }

            var parts = macAddress.Trim().Split(new[] { ':', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 6)
            {
                return (false, $"Format MAC Address tidak valid: {macAddress} (harus 6 pasang hex, contoh: 60-02-92-61-B8-E5).");
            }

            var macBytes = parts.Select(p => Convert.ToByte(p, 16)).ToArray();

            // Bangun Magic Packet: 6 byte 0xFF + 16 kali pengulangan 6-byte MAC Address (total 102 byte)
            var magicPacket = new byte[6 + 16 * 6];
            for (int i = 0; i < 6; i++)
            {
                magicPacket[i] = 0xFF;
            }
            for (int i = 1; i <= 16; i++)
            {
                Buffer.BlockCopy(macBytes, 0, magicPacket, i * 6, 6);
            }

            using var udpClient = new UdpClient();
            udpClient.EnableBroadcast = true;
            udpClient.Connect(IPAddress.Broadcast, 9);
            var sent = udpClient.Send(magicPacket, magicPacket.Length);
            udpClient.Close();

            return (true, $"Magic Packet Wake-on-LAN ({sent} bytes) berhasil dikirim ke MAC {macAddress.Trim()} via UDP Broadcast Port 9.");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal mengirim Wake-on-LAN ke {macAddress}: {ex.Message}");
        }
    }

    public async Task<(bool Ok, bool RefreshSapRequested)> SendHeartbeatAsync(
        string dashboardUrl,
        TelegramConfig config,
        string botStatus,
        bool sapRunning,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dashboardUrl)) return (false, false);

        try
        {
            var baseUrl = dashboardUrl.Trim().TrimEnd('/');
            var url = $"{baseUrl}/api/darbot/heartbeat";

            var payload = new
            {
                pc_name = Environment.MachineName,
                status = botStatus,
                sap_running = sapRunning,
                telegram_bot_token = config?.IsEnabled == true ? (config.BotToken?.Trim() ?? "") : "",
                telegram_chat_id = config?.IsEnabled == true ? (config.ChatId?.Trim() ?? "") : "",
                timeout_minutes = 15
            };

            using var resp = await _httpClient.PostAsJsonAsync(url, payload, ct);
            if (!resp.IsSuccessStatusCode) return (false, false);

            var body = await resp.Content.ReadAsStringAsync(ct);
            bool refreshRequested = false;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("refresh_sap_requested", out var flagElem))
                {
                    refreshRequested = flagElem.ValueKind == JsonValueKind.True;
                }
            }
            catch { }

            return (true, refreshRequested);
        }
        catch
        {
            return (false, false);
        }
    }

    public async Task<(bool Success, string Message)> SendMessageWithKeyboardAsync(
        TelegramConfig config,
        string message,
        string[][] keyboardRows,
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
            var keyboard = keyboardRows
                .Select(row => row.Select(label => new { text = label }).ToArray())
                .ToArray();

            var payload = new
            {
                chat_id = chatId,
                text = message,
                parse_mode = "HTML",
                disable_web_page_preview = true,
                reply_markup = new
                {
                    keyboard = keyboard,
                    resize_keyboard = true,
                    is_persistent = true
                }
            };

            using var response = await _httpClient.PostAsJsonAsync(url, payload, ct);
            if (response.IsSuccessStatusCode)
            {
                return (true, "Pesan & tombol shortcut berhasil dikirim.");
            }

            var errorBody = await response.Content.ReadAsStringAsync(ct);
            return (false, $"Gagal kirim Telegram (HTTP {(int)response.StatusCode}): {errorBody}");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal kirim Telegram: {ex.Message}");
        }
    }

    public async Task RegisterBotCommandsAsync(TelegramConfig config, CancellationToken ct = default)
    {
        if (config == null || !config.IsEnabled || string.IsNullOrWhiteSpace(config.BotToken))
            return;

        try
        {
            var url = $"https://api.telegram.org/bot{config.BotToken.Trim()}/setMyCommands";
            var payload = new
            {
                commands = new[]
                {
                    new { command = "menu", description = "Tampilkan tombol shortcut utama" },
                    new { command = "status", description = "Cek status Darbot & SAP GUI" },
                    new { command = "sync", description = "Upload semua data (SAP + Stream2)" },
                    new { command = "sap", description = "Upload data SAP saja" },
                    new { command = "movement", description = "Upload data Movement saja" },
                    new { command = "enroute", description = "Upload data Enroute saja" },
                    new { command = "terminal", description = "Upload data Terminal saja" },
                    new { command = "postinvoice", description = "Posting antrean MyInvoice ke SAP (F-02)" },
                    new { command = "cekverbill", description = "Cek laporan VerbillReport (Approved) di Stream2" },
                    new { command = "tarikstream", description = "Tarik data Web Stream di MyInvoice (Advance/Extend)" },
                    new { command = "backup", description = "Backup Database & PDF MyInvoice ke PC Lokal" },
                    new { command = "ss", description = "Ambil foto layar desktop PC sekarang" },
                    new { command = "health", description = "Cek kesehatan PC (Uptime, Harddisk, Tugas AI)" },
                    new { command = "listtugas", description = "Lihat daftar tugas AI custom terjadwal" },
                    new { command = "tutupbrowser", description = "Tutup browser / hentikan YouTube" },
                    new { command = "panduanai", description = "Lihat contoh perintah bahasa bebas AI Agent" },
                    new { command = "setpasssap", description = "Ubah Password SAP baru dari Telegram" },
                    new { command = "listpc", description = "Pilih & nyalakan komputer (Wake-on-LAN)" }
                }
            };
            await _httpClient.PostAsJsonAsync(url, payload, ct);
        }
        catch
        {
            // Abaikan error sementara
        }
    }

    public async Task<(bool Success, string Message)> SendPhotoAsync(
        TelegramConfig config,
        byte[] photoBytes,
        string fileName,
        string caption,
        string[][]? keyboardRows = null,
        CancellationToken ct = default)
    {
        if (config == null || !config.IsEnabled || string.IsNullOrWhiteSpace(config.BotToken) || string.IsNullOrWhiteSpace(config.ChatId))
        {
            return (false, "Konfigurasi Telegram belum lengkap.");
        }

        try
        {
            var url = $"https://api.telegram.org/bot{config.BotToken.Trim()}/sendPhoto";
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(config.ChatId.Trim()), "chat_id");
            content.Add(new StringContent("HTML"), "parse_mode");

            if (!string.IsNullOrWhiteSpace(caption))
            {
                var safeCaption = caption.Length > 1000 ? caption[..1000] + "..." : caption;
                content.Add(new StringContent(safeCaption), "caption");
            }

            if (keyboardRows != null && keyboardRows.Length > 0)
            {
                var markup = JsonSerializer.Serialize(new
                {
                    keyboard = keyboardRows,
                    resize_keyboard = true,
                    is_persistent = true
                });
                content.Add(new StringContent(markup), "reply_markup");
            }

            var photoContent = new ByteArrayContent(photoBytes);
            photoContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            content.Add(photoContent, "photo", string.IsNullOrWhiteSpace(fileName) ? "capture.png" : fileName);

            using var resp = await _httpClient.PostAsync(url, content, ct);
            if (resp.IsSuccessStatusCode)
            {
                return (true, "Foto berhasil dikirim ke Telegram.");
            }

            var err = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Gagal kirim foto Telegram (HTTP {(int)resp.StatusCode}): {err}");
        }
        catch (Exception ex)
        {
            return (false, $"Error kirim foto Telegram: {ex.Message}");
        }
    }
}
