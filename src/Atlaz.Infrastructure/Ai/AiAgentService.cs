using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.Ai;

public class AiAgentService : IAiAgentService
{
    private static readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<AiActionPlan> PlanActionAsync(
        string userMessage,
        AiAgentConfig config,
        IEnumerable<WebAppProfile> savedProfiles,
        CancellationToken ct = default)
    {
        var profilesList = savedProfiles?.ToList() ?? new List<WebAppProfile>();
        var now = DateTime.Now;

        string? geminiError = null;

        // Jika Gemini API Key diisi, gunakan Gemini untuk pemahaman bahasa manusia yang akurat
        if (!string.IsNullOrWhiteSpace(config?.GeminiApiKey))
        {
            try
            {
                var (aiPlan, err) = await CallGeminiPlannerAsync(userMessage, config, profilesList, now, ct);
                if (aiPlan != null && !string.IsNullOrWhiteSpace(aiPlan.Action))
                {
                    return aiPlan;
                }
                geminiError = err;
            }
            catch (Exception ex)
            {
                geminiError = ex.Message;
            }
        }

        // Fallback Parser Lokal (tetap jalan meski tanpa API Key!)
        var localPlan = ParseLocally(userMessage, profilesList, now);
        if (localPlan.Action == "unknown" && !string.IsNullOrWhiteSpace(geminiError))
        {
            localPlan.Reply += $"\n\n<i>⚠️ Info Gemini API: {System.Net.WebUtility.HtmlEncode(geminiError)}</i>";
        }
        return localPlan;
    }

    private async Task<(AiActionPlan? Plan, string? Error)> CallGeminiPlannerAsync(
        string userMessage,
        AiAgentConfig config,
        List<WebAppProfile> savedProfiles,
        DateTime now,
        CancellationToken ct)
    {
        var preferredModel = string.IsNullOrWhiteSpace(config.GeminiModel) ? "gemini-3.5-flash-lite" : config.GeminiModel.Trim();
        var apiKey = config.GeminiApiKey.Trim();

        var profileHint = savedProfiles.Count > 0
            ? string.Join(", ", savedProfiles.Select(p => $"{p.Name} ({p.Url})"))
            : "(belum ada profil web tersimpan)";

        var systemPrompt =
            "Kamu adalah otak AI Autonomous Agent untuk aplikasi Windows bernama Darbot.\n" +
            "Kamu BISA menjalankan PERINTAH BARU APA SAJA di PC Windows & Browser secara dinamis tanpa perlu kode baru!\n" +
            $"Waktu lokal saat ini: {now:yyyy-MM-dd HH:mm} (Hari: {now:dddd}).\n" +
            $"Daftar profil web tersimpan (tanpa password): {profileHint}.\n\n" +
            "Ubah pesan pengguna menjadi SATU objek JSON valid (tanpa markdown/backtick) dengan struktur:\n" +
            "{\n" +
            "  \"action\": \"browser_steps\" | \"youtube_play\" | \"web_capture\" | \"open_file\" | \"search_files\" | \"webcam_photo\" | \"query_local_db\" | \"run_powershell\" | \"desktop_screenshot\" | \"browser_close\" | \"set_volume\" | \"system_health\" | \"list_tasks\" | \"cancel_task\" | \"chat_reply\",\n" +
            "  \"schedule_at\": \"now\" atau \"yyyy-MM-dd HH:mm\",\n" +
            "  \"profile_name\": string atau null,\n" +
            "  \"url\": string atau null,\n" +
            "  \"username\": string atau null,\n" +
            "  \"password\": string atau null,\n" +
            "  \"query\": string atau null,\n" +
            "  \"fullscreen\": true/false,\n" +
            "  \"volume\": angka 0-100 atau null,\n" +
            "  \"visible\": true (tampilkan jendela browser di monitor) atau false (background headless),\n" +
            "  \"send_screenshot\": true/false,\n" +
            "  \"steps\": [ { \"op\": \"goto\"|\"wait\"|\"click\"|\"type\"|\"press_enter\"|\"login\"|\"eval\"|\"screenshot\", \"url\": \"...\", \"selector\": \"...\", \"text\": \"...\", \"press_enter\": true/false, \"js\": \"...\", \"ms\": 2000 } ],\n" +
            "  \"powershell\": \"perintah PowerShell Windows yang aman (untuk buka aplikasi, cek file, cek baterai/wifi/ip, dll)\",\n" +
            "  \"database\": \"nama database MySQL lokal jika diminta cek database\",\n" +
            "  \"sql\": \"query SELECT / SHOW / DESCRIBE (HANYA read-only!)\",\n" +
            "  \"task_id\": string atau null,\n" +
            "  \"summary\": \"ringkasan singkat rencana aksi dalam Bahasa Indonesia\",\n" +
            "  \"reply\": \"jawaban teks ramah jika action=chat_reply\"\n" +
            "}\n\n" +
            "Aturan memilih action:\n" +
            "1. Putar lagu/video YouTube -> action=\"youtube_play\", isi \"query\" HANYA judul lagu/artis bersih, isi fullscreen & volume jika diminta.\n" +
            "2. Buka website apa saja / cari di Google / buka Facebook / berita / klik menu di web -> action=\"browser_steps\", visible=true (kecuali hanya minta capture diam-diam -> visible=false), send_screenshot=true, susun array \"steps\" (contoh buka browser cari facebook: [{\"op\":\"goto\",\"url\":\"https://www.google.com/search?q=facebook\"},{\"op\":\"screenshot\"}]).\n" +
            "3. Buka profil web tersimpan / login web lalu capture -> action=\"web_capture\", isi profile_name / url / username / password.\n" +
            "4. Membuka FILE dokumen lokal di PC (misal 'buka file ppt admedika', 'buka AdMedika_Sosialisasi_AirNav_Surabaya.pptx') -> action=\"open_file\", isi \"query\" dengan nama file/kata kunci bersih, set send_screenshot=true jika juga minta capture.\n" +
            "5. MENCARI / MELIHAT daftar file lokal di PC (misal 'cari file .docx di folder download', 'buka folder download cari file .pptx', 'ada file pdf apa di dokumen') -> action=\"search_files\", isi \"query\" dengan kata kunci/ekstensi (contoh: \".docx\", \".pptx\", \"admedika\"), dan isi \"profile_name\" dengan nama folder jika disebut (\"Downloads\", \"Documents\", \"Desktop\", atau null untuk semua).\n" +
            "6. Buka aplikasi Windows (kalkulator, notepad, explorer, folder), cek baterai, cek Wi-Fi/IP -> action=\"run_powershell\" dengan perintah PowerShell aman (JANGAN hapus/format disk!). Set send_screenshot=true jika juga diminta capture/foto layar.\n" +
            "7. Foto layar desktop -> action=\"desktop_screenshot\". Foto dari webcam/kamera PC -> action=\"webcam_photo\". Tutup browser/stop youtube -> action=\"browser_close\". Atur volume -> action=\"set_volume\".\n" +
            "8. Cek/baca data atau UPDATE data di database MySQL lokal (misal 'cek log terakhir atas nama Budi di database presensi', 'update status menjadi aktif untuk id 5 di tabel users db presensi') -> action=\"query_local_db\", isi \"database\" dengan nama DB, dan \"sql\" dengan query SELECT/SHOW/DESCRIBE atau UPDATE (WAJIB pakai klausa WHERE jika UPDATE; DILARANG DELETE/DROP/TRUNCATE).\n" +
            "6. Jika pengguna hanya bertanya/ngobrol umum (matematika, tanya saran, buat teks) -> action=\"chat_reply\", isi \"reply\" dengan jawaban langsung yang membantu!\n" +
            "7. Hitung \"schedule_at\" akurat berdasarkan waktu saat ini.";

        var reqBody = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = systemPrompt + "\n\nPesan Pengguna:\n" + userMessage } }
                }
            },
            generationConfig = new
            {
                temperature = 0.1,
                responseMimeType = "application/json"
            }
        };

        var payloadJson = JsonSerializer.Serialize(reqBody);
        var modelsToTry = new List<string> { preferredModel };
        if (!modelsToTry.Contains("gemini-3.5-flash-lite", StringComparer.OrdinalIgnoreCase)) modelsToTry.Add("gemini-3.5-flash-lite");
        if (!modelsToTry.Contains("gemini-2.5-flash-lite", StringComparer.OrdinalIgnoreCase)) modelsToTry.Add("gemini-2.5-flash-lite");
        if (!modelsToTry.Contains("gemini-2.0-flash", StringComparer.OrdinalIgnoreCase)) modelsToTry.Add("gemini-2.0-flash");

        string? lastError = null;
        foreach (var model in modelsToTry)
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";

            // Retry 1x jika HTTP 503 (high demand sesaat di server Google)
            HttpResponseMessage? resp = null;
            string json = string.Empty;
            int statusCode = 0;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                resp?.Dispose();
                resp = await _httpClient.SendAsync(req, ct);
                json = await resp.Content.ReadAsStringAsync(ct);
                statusCode = (int)resp.StatusCode;

                if (resp.IsSuccessStatusCode) break;
                if (statusCode == 503 && attempt == 0)
                {
                    await Task.Delay(1500, ct);
                    continue;
                }
                break;
            }

            using (resp)
            {
                if (resp == null || !resp.IsSuccessStatusCode)
                {
                    var shortErr = json.Length > 180 ? json[..180] + "..." : json;
                    lastError = $"HTTP {statusCode} ({model}): {shortErr}";
                    // Jika 404 (model tidak tersedia) atau 503/429 (model lagi sibuk), otomatis coba model cadangan berikutnya!
                    if (statusCode is 404 or 503 or 429) continue;
                    return (null, lastError);
                }

                // Jika model cadangan berhasil, perbarui config.GeminiModel agar panggilan berikutnya langsung cepat
                config.GeminiModel = model;

                using var doc = JsonDocument.Parse(json);
                var text = doc.RootElement
                    .GetProperty("candidates")[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString();

                if (string.IsNullOrWhiteSpace(text)) return (null, "Respons Gemini kosong.");

                text = text.Trim();
                if (text.StartsWith("```"))
                {
                    text = Regex.Replace(text, @"^```[a-zA-Z]*\s*", "");
                    text = Regex.Replace(text, @"\s*```$", "");
                }

                return (JsonSerializer.Deserialize<AiActionPlan>(text, _jsonOptions), null);
            }
        }

        // Jika semua kandidat 404, coba auto-discover model aktif dari /v1beta/models
        var discoveredModel = await DiscoverAvailableFlashModelAsync(apiKey, ct);
        if (!string.IsNullOrWhiteSpace(discoveredModel))
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(discoveredModel)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
            using var resp = await _httpClient.SendAsync(req, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
            {
                config.GeminiModel = discoveredModel;
                using var doc = JsonDocument.Parse(json);
                var text = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    text = Regex.Replace(text.Trim(), @"^```[a-zA-Z]*\s*|\s*```$", "");
                    return (JsonSerializer.Deserialize<AiActionPlan>(text, _jsonOptions), null);
                }
            }
        }

        return (null, lastError ?? "Tidak ada model Gemini yang tersedia.");
    }

    private static async Task<string?> DiscoverAvailableFlashModelAsync(string apiKey, CancellationToken ct)
    {
        try
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models?key={Uri.EscapeDataString(apiKey)}";
            using var resp = await _httpClient.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var m in models.EnumerateArray())
            {
                var name = m.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                if (!name.Contains("flash", StringComparison.OrdinalIgnoreCase)) continue;
                if (m.TryGetProperty("supportedGenerationMethods", out var methods) &&
                    methods.EnumerateArray().Any(x => x.GetString() == "generateContent"))
                {
                    return name.Replace("models/", "");
                }
            }
        }
        catch { }
        return null;
    }

    private static AiActionPlan ParseLocally(string raw, List<WebAppProfile> profiles, DateTime now)
    {
        var text = raw.Trim();
        var lower = text.ToLowerInvariant();
        var scheduleAt = ExtractScheduleTime(lower, now);

        // 1. Tutup browser / stop YouTube
        if (Regex.IsMatch(lower, @"\b(tutup|close|stop|matikan|hentikan)\b.*\b(browser|youtube|lagu|musik|video|chrome|edge)\b"))
        {
            return new AiActionPlan
            {
                Action = "browser_close",
                ScheduleAt = scheduleAt,
                Summary = "Menutup browser / menghentikan pemutaran media"
            };
        }

        // 2. Cek kesehatan PC
        if (Regex.IsMatch(lower, @"\b(kesehatan|health|ram|harddisk|disk|uptime|spek)\b"))
        {
            return new AiActionPlan
            {
                Action = "system_health",
                ScheduleAt = scheduleAt,
                Summary = "Mengecek status kesehatan PC (RAM, Disk, Uptime)"
            };
        }

        // 3. Daftar / batal tugas
        if (Regex.IsMatch(lower, @"\b(daftar|list|lihat|cek)\s+(tugas|jadwal\s+ai)\b"))
        {
            return new AiActionPlan
            {
                Action = "list_tasks",
                ScheduleAt = "now",
                Summary = "Menampilkan daftar tugas AI yang terjadwal"
            };
        }

        if (Regex.IsMatch(lower, @"\b(batal|batalkan|hapus)\s+(semua\s+)?tugas\b"))
        {
            var idMatch = Regex.Match(text, @"\b([A-Z0-9]{6})\b");
            return new AiActionPlan
            {
                Action = "cancel_task",
                ScheduleAt = "now",
                TaskId = lower.Contains("semua") ? "ALL" : (idMatch.Success ? idMatch.Groups[1].Value : "ALL"),
                Summary = "Membatalkan tugas AI terjadwal"
            };
        }

        // 4. YouTube Play
        bool wantFullScreen = Regex.IsMatch(lower, @"\b(full\s*screen|layar\s+penuh)\b");
        int? wantVolume = ExtractVolumePercent(lower);

        if (lower.Contains("youtube") || Regex.IsMatch(lower, @"\b(mainkan|putar|putarkan|play)\b.*\b(lagu|musik|video)\b"))
        {
            var query = CleanYouTubeQuery(text);
            return new AiActionPlan
            {
                Action = "youtube_play",
                ScheduleAt = scheduleAt,
                Query = string.IsNullOrWhiteSpace(query) ? "musik santai" : query,
                FullScreen = wantFullScreen,
                VolumePercent = wantVolume,
                Summary = $"Buka YouTube & putar: {query}" +
                          (wantFullScreen ? " (Full Screen)" : "") +
                          (wantVolume.HasValue ? $" (Volume {wantVolume}%)" : "")
            };
        }

        // 4b. Atur Volume PC Saja
        if (wantVolume.HasValue && Regex.IsMatch(lower, @"\b(volume|vol|suara|audio|mute)\b"))
        {
            return new AiActionPlan
            {
                Action = "set_volume",
                ScheduleAt = scheduleAt,
                VolumePercent = wantVolume.Value,
                Summary = $"Atur volume PC ke {wantVolume.Value}%"
            };
        }

        // 5. Buka Web / Login / Capture halaman
        var urlMatch = Regex.Match(text, @"(https?://[^\s]+|\b[a-zA-Z0-9\-]+\.(?:id|com|co\.id|org|net|go\.id)(?:/[^\s]*)?)", RegexOptions.IgnoreCase);
        var matchedProfile = profiles.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p.Name) &&
            lower.Contains(p.Name.Trim().ToLowerInvariant()));

        if (urlMatch.Success || matchedProfile != null)
        {
            var url = urlMatch.Success ? urlMatch.Groups[1].Value.TrimEnd(',', '.', ';') : matchedProfile!.Url;
            if (!string.IsNullOrWhiteSpace(url) && !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }

            var userMatch = Regex.Match(text, @"\b(?:user(?:name)?|login)\s*[:=]?\s*([^\s,]+)", RegexOptions.IgnoreCase);
            var passMatch = Regex.Match(text, @"\b(?:pass(?:word|wod)?|sandi|pwd)\s*[:=]?\s*([^\s,]+)", RegexOptions.IgnoreCase);

            return new AiActionPlan
            {
                Action = "web_capture",
                ScheduleAt = scheduleAt,
                ProfileName = matchedProfile?.Name,
                Url = url,
                Username = userMatch.Success ? userMatch.Groups[1].Value : null,
                Password = passMatch.Success ? passMatch.Groups[1].Value : null,
                Summary = $"Buka {(matchedProfile != null ? matchedProfile.Name : url)} & kirim capture ke Telegram"
            };
        }

        // 6. Cari File Lokal (fallback lokal cepat)
        if (Regex.IsMatch(lower, @"\b(cari|list|daftar|lihat)\s+file\b"))
        {
            string? folderHint = lower.Contains("download") ? "Downloads"
                : (lower.Contains("dokumen") || lower.Contains("document")) ? "Documents"
                : lower.Contains("desktop") ? "Desktop" : null;
            var q = Regex.Replace(text, @"\b(buka|folder|downloads?|dokumen|documents?|desktop|cari|list|daftar|lihat|file|dengan|ekstensi|berformat|di|dalam|capture)\b", " ", RegexOptions.IgnoreCase);
            q = Regex.Replace(q, @"[""'`]", "").Trim();
            q = Regex.Replace(q, @"\s+", " ");
            return new AiActionPlan
            {
                Action = "search_files",
                ScheduleAt = scheduleAt,
                ProfileName = folderHint,
                Query = q,
                SendScreenshot = lower.Contains("capture"),
                Summary = $"Mencari file '{q}' di {(folderHint ?? "Downloads/Documents/Desktop")}"
            };
        }

        // 7. Foto Webcam
        if (Regex.IsMatch(lower, @"\b(webcam|kamera|camera)\b"))
        {
            return new AiActionPlan
            {
                Action = "webcam_photo",
                ScheduleAt = scheduleAt,
                Summary = "Mengambil foto dari webcam PC"
            };
        }

        // 8. Screenshot Desktop
        if (Regex.IsMatch(lower, @"\b(foto\s+layar|screenshot|capture\s+layar|tangkap\s+layar|screen)\b"))
        {
            return new AiActionPlan
            {
                Action = "desktop_screenshot",
                ScheduleAt = scheduleAt,
                Summary = "Mengambil foto layar desktop PC"
            };
        }

        return new AiActionPlan
        {
            Action = "unknown",
            ScheduleAt = "now",
            Reply = "Maaf Pak, saya belum menangkap perintahnya. Coba contoh:\n" +
                    "• <code>Buka youtube mainkan lagu Padi sekarang</code>\n" +
                    "• <code>Buka https://darsana.airnavsub.id capture kirim sekarang</code>\n" +
                    "• <code>Buka [nama_profil] capture kirim jam 10 hari ini</code>\n" +
                    "• <code>Foto layar PC sekarang</code>\n" +
                    "• <code>Tutup browser</code>\n\n" +
                    "<i>(Tip: Masukkan Gemini API Key gratis di Konfigurasi Sistem agar AI lebih pintar memahami kalimat bebas!)</i>"
        };
    }

    public static string ExtractScheduleTime(string lower, DateTime now)
    {
        if (lower.Contains("sekarang") || lower.Contains("skrg"))
        {
            return "now";
        }

        // "N menit lagi"
        var minMatch = Regex.Match(lower, @"(\d+)\s*menit\s*lagi");
        if (minMatch.Success && int.TryParse(minMatch.Groups[1].Value, out int mins))
        {
            return now.AddMinutes(Math.Max(1, mins)).ToString("yyyy-MM-dd HH:mm");
        }

        // "N jam lagi"
        var hourLaterMatch = Regex.Match(lower, @"(\d+)\s*jam\s*lagi");
        if (hourLaterMatch.Success && int.TryParse(hourLaterMatch.Groups[1].Value, out int hrs))
        {
            return now.AddHours(Math.Max(1, hrs)).ToString("yyyy-MM-dd HH:mm");
        }

        // "jam 10", "jam 10:30", "pukul 14.15", "jam 10 hari ini", "besok jam 08:00"
        var timeMatch = Regex.Match(lower, @"\b(?:jam|pukul)\s+(\d{1,2})(?:[:.](\d{2}))?\b");
        if (timeMatch.Success && int.TryParse(timeMatch.Groups[1].Value, out int hour) && hour >= 0 && hour <= 23)
        {
            int minute = 0;
            if (timeMatch.Groups[2].Success) int.TryParse(timeMatch.Groups[2].Value, out minute);
            minute = Math.Clamp(minute, 0, 59);

            var targetDate = lower.Contains("besok") ? now.Date.AddDays(1) : now.Date;
            var target = targetDate.AddHours(hour).AddMinutes(minute);
            if (!lower.Contains("hari ini") && !lower.Contains("besok") && target <= now)
            {
                target = target.AddDays(1);
            }
            return target.ToString("yyyy-MM-dd HH:mm");
        }

        return "now";
    }

    private static int? ExtractVolumePercent(string lower)
    {
        if (Regex.IsMatch(lower, @"\b(mute|bisu|matikan\s+suara)\b")) return 0;
        var m = Regex.Match(lower, @"\b(?:volume|vol|suara|audio)\s*(?:ke|di|=|:)?\s*(\d{1,3})\s*%?");
        if (m.Success && int.TryParse(m.Groups[1].Value, out int v))
        {
            return Math.Clamp(v, 0, 100);
        }
        return null;
    }

    private static string CleanYouTubeQuery(string input)
    {
        var q = input;
        q = Regex.Replace(q, @"\b(?:dengan|pakai|mode)?\s*(?:layar\s+)?full\s*screen\b", " ", RegexOptions.IgnoreCase);
        q = Regex.Replace(q, @"\b(?:dengan|pakai|mode)?\s*layar\s+penuh\b", " ", RegexOptions.IgnoreCase);
        q = Regex.Replace(q, @"\b(?:dengan|atur)?\s*(?:volume|vol|suara|audio)\s*(?:ke|di|=|:)?\s*\d{1,3}\s*%?", " ", RegexOptions.IgnoreCase);
        q = Regex.Replace(q, @"\b(buka|bukakan|tolong|coba|youtube|yt|mainkan|putar|putarkan|play|cari|carikan|lagu|musik|video|di|ke|sekarang|skrg|hari\s+ini|besok|dengan|dan)\b", " ", RegexOptions.IgnoreCase);
        q = Regex.Replace(q, @"\b(?:jam|pukul)\s+\d{1,2}(?:[:.]\d{2})?\b", " ", RegexOptions.IgnoreCase);
        q = Regex.Replace(q, @"\d+\s*(?:menit|jam)\s*lagi", " ", RegexOptions.IgnoreCase);
        q = Regex.Replace(q, @"\s+", " ").Trim();
        return q;
    }
}
