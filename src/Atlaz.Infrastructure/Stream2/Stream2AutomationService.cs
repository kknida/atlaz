using System.Net;
using System.Text.RegularExpressions;
using Atlaz.Core.Interfaces;

namespace Atlaz.Infrastructure.Stream2;

public class Stream2AutomationService : IStream2AutomationService
{
    public async Task<Stream2DownloadResult> DownloadReportsAsync(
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
        CancellationToken ct = default)
    {
        var result = new Stream2DownloadResult();
        Directory.CreateDirectory(outputDirectory);

        var dateStr = targetDate.ToString("yyyy-MM-dd");
        baseUrl = baseUrl.TrimEnd('/');

        var cookieContainer = new CookieContainer();
        using var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) => true // Bypass self-signed SSL bila ada di intranet
        };

        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromMinutes(3)
        };
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");

        try
        {
            statusCallback?.Invoke($"Membuka portal {baseUrl}...");

            // 1. Ambil halaman awal / login untuk session cookie awal
            var initialResponse = await client.GetAsync("/", ct);
            var initialHtml = await initialResponse.Content.ReadAsStringAsync(ct);

            statusCallback?.Invoke($"Melakukan login sebagai {username}...");

            // Form login post payload (CodeIgniter umum menggunakan POST ke /index.php/login, /index.php/auth/login, atau root /)
            string loginEndpoint = "/index.php/login";
            var actionMatch = Regex.Match(initialHtml, @"<form[^>]+action=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (actionMatch.Success)
            {
                var detectedAction = actionMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(detectedAction))
                {
                    loginEndpoint = detectedAction;
                }
            }

            var loginData = new Dictionary<string, string>
            {
                { "username", username },
                { "password", password }
            };

            // Jika ada CSRF token CodeIgniter di form login
            var csrfMatch = Regex.Match(initialHtml, @"<input[^>]+name=[""']([a-zA-Z0-9_]*csrf[a-zA-Z0-9_]*)[""'][^>]+value=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (csrfMatch.Success)
            {
                loginData[csrfMatch.Groups[1].Value] = csrfMatch.Groups[2].Value;
            }

            var postContent = new FormUrlEncodedContent(loginData);
            var loginResponse = await client.PostAsync(loginEndpoint, postContent, ct);
            var loginHtml = await loginResponse.Content.ReadAsStringAsync(ct);

            statusCallback?.Invoke($"Login terkonfirmasi. Mengunduh laporan H-1 cabang {branchCode}...");

            // 2. Unduh Laporan 1: Data Terminal Charge (.xls)
            // https://stream2.airnavindonesia.co.id/index.php/report/Rdatatnc/exportdata?startdate=YYYY-MM-DD&enddate=YYYY-MM-DD&selectcabang=WARR
            if (downloadTerminal)
            {
                try
                {
                    statusCallback?.Invoke($"Mengunduh Data Terminal Charge ({dateStr})...");
                    var tncUrl = $"/index.php/report/Rdatatnc/exportdata?startdate={dateStr}&enddate={dateStr}&selectcabang={Uri.EscapeDataString(branchCode)}";
                    var tncFile = Path.Combine(outputDirectory, $"TerminalCharge_{targetDate:yyyyMMdd}.xls");
                    
                    var downloaded = await DownloadReportFileAsync(client, tncUrl, tncFile, new[] { "Terminal", "example1", "Aircraft ID" }, ct);
                    if (downloaded)
                    {
                        result.DownloadedFiles.Add(tncFile);
                        statusCallback?.Invoke($"Data Terminal Charge tersimpan: {Path.GetFileName(tncFile)}");
                    }
                    else
                    {
                        statusCallback?.Invoke("Peringatan: Terminal Charge tidak valid atau sesi login ditolak.");
                    }
                }
                catch (Exception ex)
                {
                    statusCallback?.Invoke($"Gagal unduh Terminal Charge: {ex.Message}");
                }
            }

            // 3. Unduh Laporan 2: Data Enroute Charge (.xls)
            // https://stream2.airnavindonesia.co.id/index.php/report/Rdataenc/exportdata?start=YYYY-MM-DD&end=YYYY-MM-DD&selectcabang=WARR
            if (downloadEnroute)
            {
                try
                {
                    statusCallback?.Invoke($"Mengunduh Data Enroute Charge ({dateStr})...");
                    var encUrl = $"/index.php/report/Rdataenc/exportdata?start={dateStr}&end={dateStr}&selectcabang={Uri.EscapeDataString(branchCode)}";
                    var encFile = Path.Combine(outputDirectory, $"EnrouteCharge_{targetDate:yyyyMMdd}.xls");

                    var downloaded = await DownloadReportFileAsync(client, encUrl, encFile, new[] { "Enroute", "example1", "Aircraft ID" }, ct);
                    if (downloaded)
                    {
                        result.DownloadedFiles.Add(encFile);
                        statusCallback?.Invoke($"Data Enroute Charge tersimpan: {Path.GetFileName(encFile)}");
                    }
                    else
                    {
                        statusCallback?.Invoke("Peringatan: Enroute Charge tidak valid atau sesi login ditolak.");
                    }
                }
                catch (Exception ex)
                {
                    statusCallback?.Invoke($"Gagal unduh Enroute Charge: {ex.Message}");
                }
            }

            // 4. Unduh Laporan 3: Data Movement (.xls)
            // https://stream2.airnavindonesia.co.id/index.php/report/Rdatamovcabang/exportdata?start=YYYY-MM-DD&end=YYYY-MM-DD&selectcabang=WARR
            if (downloadMovement)
            {
                try
                {
                    statusCallback?.Invoke($"Mengunduh Data Movement ({dateStr})...");
                    var movUrl = $"/index.php/report/Rdatamovcabang/exportdata?start={dateStr}&end={dateStr}&selectcabang={Uri.EscapeDataString(branchCode)}";
                    var movFile = Path.Combine(outputDirectory, $"Movement_{targetDate:yyyyMMdd}.xls");

                    var downloaded = await DownloadReportFileAsync(client, movUrl, movFile, new[] { "Movement", "ACID", "ADEP", "table" }, ct);
                    if (downloaded)
                    {
                        result.DownloadedFiles.Add(movFile);
                        statusCallback?.Invoke($"Data Movement tersimpan: {Path.GetFileName(movFile)}");
                    }
                    else
                    {
                        statusCallback?.Invoke("Peringatan: Movement tidak valid atau sesi login ditolak.");
                    }
                }
                catch (Exception ex)
                {
                    statusCallback?.Invoke($"Gagal unduh Data Movement: {ex.Message}");
                }
            }

            result.Success = result.TotalDownloaded > 0;
            result.Message = result.Success 
                ? $"Berhasil mengunduh {result.TotalDownloaded} file report Stream2 ke folder lokal."
                : "Tidak ada file yang berhasil diunduh. Pastikan PC terhubung ke intranet AirNav dan kredensial Stream2 valid.";
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Error Stream2: {ex.Message}";
            statusCallback?.Invoke($"Error: {ex.Message}");
        }

        return result;
    }

    private static async Task<bool> DownloadReportFileAsync(
        HttpClient client, 
        string requestUri, 
        string destinationFilePath, 
        string[] expectedKeywords, 
        CancellationToken ct)
    {
        using var response = await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            return false;
        }

        var contentBytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (contentBytes.Length < 50)
        {
            return false;
        }

        // Validasi isi teks apakah benar HTML table report atau form login
        var textPreview = System.Text.Encoding.UTF8.GetString(contentBytes, 0, Math.Min(contentBytes.Length, 4096));
        
        // Bila respons berisi login form, berarti autentikasi gagal / redirect
        if (textPreview.Contains("name=\"password\"", StringComparison.OrdinalIgnoreCase) && 
            textPreview.Contains("login", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Cek setidaknya ada salah satu expected keyword
        bool keywordFound = false;
        foreach (var kw in expectedKeywords)
        {
            if (textPreview.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                keywordFound = true;
                break;
            }
        }

        if (!keywordFound && !textPreview.Contains("<table", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Simpan file ke disk (.xls)
        await File.WriteAllBytesAsync(destinationFilePath, contentBytes, ct);
        return true;
    }

    public async Task<VerbillCheckResult> CheckVerbillReportAsync(
        string baseUrl,
        string username,
        string password,
        Action<string>? statusCallback = null,
        CancellationToken ct = default)
    {
        var result = new VerbillCheckResult();
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            result.Success = false;
            result.Message = "URL Web Stream2 belum diisi di Konfigurasi Sistem.";
            return result;
        }
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            result.Success = false;
            result.Message = "Username / Password Stream2 belum diisi di Konfigurasi Sistem.";
            return result;
        }

        baseUrl = baseUrl.Trim().TrimEnd('/');
        var cookieContainer = new CookieContainer();
        using var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) => true
        };

        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromSeconds(60)
        };
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");

        try
        {
            statusCallback?.Invoke($"Membuka {baseUrl}/index.php/verbillreport...");
            var initialResp = await client.GetAsync("/index.php/verbillreport", ct);
            var initialHtml = await initialResp.Content.ReadAsStringAsync(ct);

            // Jika diarahkan ke halaman login, lakukan POST login
            if (initialHtml.Contains("name=\"password\"", StringComparison.OrdinalIgnoreCase) ||
                initialHtml.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                statusCallback?.Invoke($"Login ke Stream2 sebagai {username}...");
                string loginEndpoint = "/index.php/login";
                var actionMatch = Regex.Match(initialHtml, @"<form[^>]+action=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (actionMatch.Success && !string.IsNullOrWhiteSpace(actionMatch.Groups[1].Value))
                {
                    loginEndpoint = actionMatch.Groups[1].Value.Trim();
                }

                var loginData = new Dictionary<string, string>
                {
                    { "username", username.Trim() },
                    { "password", password }
                };

                var csrfMatch = Regex.Match(initialHtml, @"<input[^>]+name=[""']([a-zA-Z0-9_]*csrf[a-zA-Z0-9_]*)[""'][^>]+value=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (csrfMatch.Success)
                {
                    loginData[csrfMatch.Groups[1].Value] = csrfMatch.Groups[2].Value;
                }

                var loginResp = await client.PostAsync(loginEndpoint, new FormUrlEncodedContent(loginData), ct);
                var loginHtml = await loginResp.Content.ReadAsStringAsync(ct);

                if (loginHtml.Contains("name=\"password\"", StringComparison.OrdinalIgnoreCase) &&
                    !loginHtml.Contains("verbillreport", StringComparison.OrdinalIgnoreCase) &&
                    !loginHtml.Contains("logout", StringComparison.OrdinalIgnoreCase))
                {
                    result.Success = false;
                    result.Message = "Login ke Stream2 gagal. Periksa Username & Password Stream2 di Konfigurasi Sistem.";
                    return result;
                }
            }

            // Ambil tabel data verbillreport melalui AJAX POST loadverbillreport
            statusCallback?.Invoke("Memuat daftar laporan VerbillReport (cek status Approved)...");
            using var ajaxReq = new HttpRequestMessage(HttpMethod.Post, "/index.php/verbillreport/loadverbillreport");
            ajaxReq.Headers.Add("X-Requested-With", "XMLHttpRequest");
            ajaxReq.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                { "entries", "25" },
                { "search", "" },
                { "page", "1" }
            });

            using var ajaxResp = await client.SendAsync(ajaxReq, ct);
            var ajaxBody = await ajaxResp.Content.ReadAsStringAsync(ct);

            if (!ajaxResp.IsSuccessStatusCode)
            {
                result.Success = false;
                result.Message = $"Gagal memuat tabel verbillreport (HTTP {(int)ajaxResp.StatusCode}).";
                return result;
            }

            // Format respons: HTML_TABLE|*|INFO_PAGING|*|PAGINATION_HTML
            var tableHtml = ajaxBody.Split(new[] { "|*|" }, StringSplitOptions.None)[0];
            var trMatches = Regex.Matches(tableHtml, @"<tr[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match trMatch in trMatches)
            {
                var trContent = trMatch.Groups[1].Value;
                if (trContent.Contains("<th", StringComparison.OrdinalIgnoreCase) ||
                    trContent.Contains("TIMESTAMP", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var tdMatches = Regex.Matches(trContent, @"<td[^>]*>(.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (tdMatches.Count < 6) continue;

                var cols = tdMatches.Cast<Match>()
                    .Select(m => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(m.Groups[1].Value, "<.*?>", " "), @"\s+", " ")).Trim())
                    .ToList();

                var item = new VerbillReportItem
                {
                    Timestamp = cols.Count > 0 ? cols[0] : string.Empty,
                    Cabang = cols.Count > 1 ? cols[1] : string.Empty,
                    Detail = cols.Count > 2 ? cols[2] : string.Empty,
                    User = cols.Count > 3 ? cols[3] : string.Empty,
                    Summary = cols.Count > 5 ? Regex.Replace(cols[5], @"[^0-9]", "") : "0",
                    Status = cols.Count > 7 && !string.IsNullOrWhiteSpace(cols[7])
                        ? cols[7]
                        : (cols.Count > 6 ? cols[6] : "pending")
                };

                result.AllRows.Add(item);
                if (item.IsApproved)
                {
                    result.ApprovedRows.Add(item);
                }
            }

            result.Success = true;
            result.Message = result.ApprovedRows.Count > 0
                ? $"Terbaca {result.AllRows.Count} baris VerbillReport ({result.ApprovedRows.Count} berstatus Approved). Terbaru: {result.LatestApproved!.Cabang} - {result.LatestApproved.Detail} ({result.LatestApproved.Timestamp})."
                : $"Terbaca {result.AllRows.Count} baris VerbillReport, belum ada yang berstatus Approved.";

            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Error cek VerbillReport Stream2: {ex.Message}";
            return result;
        }
    }
}

