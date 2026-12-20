using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.MyInvoice;

public class MyInvoiceSapService : IMyInvoiceSapService
{
    private static readonly HttpClient _httpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(120)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36 Darbot/1.0");
        return client;
    }

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<(bool Success, string Message, List<MyInvoiceSapQueueItem> Items)> FetchQueueAsync(
        MyInvoiceConfig config,
        CancellationToken ct = default)
    {
        if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            return (false, "URL Web MyInvoice belum diisi.", new());
        }

        if (string.IsNullOrWhiteSpace(config.ApiToken))
        {
            return (false, "API Token MyInvoice (DARBOT_SAP_TOKEN) belum diisi.", new());
        }

        try
        {
            var url = $"{config.BaseUrl.Trim().TrimEnd('/')}/api/sap/queue";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiToken.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _httpClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                return (false, $"Gagal mengambil antrean MyInvoice (HTTP {(int)resp.StatusCode}): {body}", new());
            }

            using var doc = JsonDocument.Parse(body);
            var items = new List<MyInvoiceSapQueueItem>();
            if (doc.RootElement.TryGetProperty("items", out var itemsElem) && itemsElem.ValueKind == JsonValueKind.Array)
            {
                items = JsonSerializer.Deserialize<List<MyInvoiceSapQueueItem>>(itemsElem.GetRawText(), _jsonOptions) ?? new();
            }

            return (true, $"Berhasil menarik {items.Count} antrean transaksi dari MyInvoice.", items);
        }
        catch (Exception ex)
        {
            return (false, $"Error menghubungi MyInvoice: {ex.Message}", new());
        }
    }

    public async Task<(bool Success, string Message)> ReportSuccessAsync(
        MyInvoiceConfig config,
        int invoiceId,
        string sapDocumentNumber,
        string message,
        CancellationToken ct = default)
    {
        try
        {
            var url = $"{config.BaseUrl.Trim().TrimEnd('/')}/api/sap/queue/{invoiceId}/success";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiToken.Trim());
            req.Content = JsonContent.Create(new
            {
                sap_document_number = sapDocumentNumber,
                message = message
            });

            using var resp = await _httpClient.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                return (true, $"Status Posted ({sapDocumentNumber}) dilaporkan ke MyInvoice.");
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Gagal update status sukses di MyInvoice (HTTP {(int)resp.StatusCode}): {body}");
        }
        catch (Exception ex)
        {
            return (false, $"Error lapor sukses ke MyInvoice: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> ReportFailedAsync(
        MyInvoiceConfig config,
        int invoiceId,
        string errorMessage,
        CancellationToken ct = default)
    {
        try
        {
            var url = $"{config.BaseUrl.Trim().TrimEnd('/')}/api/sap/queue/{invoiceId}/failed";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiToken.Trim());
            req.Content = JsonContent.Create(new
            {
                error_message = errorMessage
            });

            using var resp = await _httpClient.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                return (true, "Status gagal dilaporkan ke MyInvoice.");
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Gagal update status error di MyInvoice (HTTP {(int)resp.StatusCode}): {body}");
        }
        catch (Exception ex)
        {
            return (false, $"Error lapor gagal ke MyInvoice: {ex.Message}");
        }
    }

    public async Task<MyInvoiceStreamSyncResult> SyncStreamAsync(
        MyInvoiceConfig config,
        string? startDate = null,
        string? endDate = null,
        CancellationToken ct = default)
    {
        var result = new MyInvoiceStreamSyncResult();

        if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            result.Success = false;
            result.Message = "URL Web MyInvoice belum diisi.";
            return result;
        }

        if (string.IsNullOrWhiteSpace(config.ApiToken))
        {
            result.Success = false;
            result.Message = "API Token MyInvoice (DARBOT_SAP_TOKEN) belum diisi.";
            return result;
        }

        try
        {
            var url = $"{config.BaseUrl.Trim().TrimEnd('/')}/api/advance-extend/sync-stream";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiToken.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            var payload = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(startDate)) payload["start_date"] = startDate.Trim();
            if (!string.IsNullOrWhiteSpace(endDate)) payload["end_date"] = endDate.Trim();
            req.Content = JsonContent.Create(payload);

            using var resp = await _httpClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                result.Success = false;
                result.Message = $"Gagal tarik data Stream MyInvoice (HTTP {(int)resp.StatusCode}): {(body.Length > 220 ? body[..220] + "..." : body)}";
                return result;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            result.Success = true;
            if (root.TryGetProperty("period", out var periodElem) && periodElem.ValueKind == JsonValueKind.Object)
            {
                if (periodElem.TryGetProperty("start_date", out var sd)) result.StartDate = sd.GetString() ?? string.Empty;
                if (periodElem.TryGetProperty("end_date", out var ed)) result.EndDate = ed.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("inserted_count", out var ins) && ins.TryGetInt32(out int insCount))
                result.InsertedCount = insCount;

            if (root.TryGetProperty("skipped_count", out var skip) && skip.TryGetInt32(out int skipCount))
                result.SkippedCount = skipCount;

            if (root.TryGetProperty("message", out var msg))
                result.Message = msg.GetString() ?? string.Empty;

            if (root.TryGetProperty("breakdown", out var bdElem) && bdElem.ValueKind == JsonValueKind.Array)
            {
                result.Breakdown = JsonSerializer.Deserialize<List<MyInvoiceStreamBreakdownItem>>(bdElem.GetRawText(), _jsonOptions) ?? new();
            }

            if (string.IsNullOrWhiteSpace(result.Message))
            {
                result.Message = $"Tarik data Stream selesai: {result.InsertedCount} flight baru, {result.SkippedCount} sudah ada.";
            }

            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Error menghubungi API Sync Stream MyInvoice: {ex.Message}";
            return result;
        }
    }

    public async Task<MyInvoiceAttachLetterResult> AttachLetterBulkAsync(
        MyInvoiceConfig config,
        byte[] fileBytes,
        string fileName,
        string location,
        string? airline = null,
        string? startDate = null,
        string? endDate = null,
        CancellationToken ct = default)
    {
        var result = new MyInvoiceAttachLetterResult
        {
            FileName = fileName,
            Location = location,
            Airline = airline ?? string.Empty
        };

        if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            result.Success = false;
            result.Message = "URL Web MyInvoice belum diisi.";
            return result;
        }

        if (string.IsNullOrWhiteSpace(config.ApiToken))
        {
            result.Success = false;
            result.Message = "API Token MyInvoice (DARBOT_SAP_TOKEN) belum diisi.";
            return result;
        }

        try
        {
            var url = $"{config.BaseUrl.Trim().TrimEnd('/')}/api/advance-extend/attach-letter-bulk";
            using var content = new MultipartFormDataContent();

            var fileContent = new ByteArrayContent(fileBytes);
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            var mime = ext switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => "application/octet-stream"
            };
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
            content.Add(fileContent, "file", fileName);
            content.Add(new StringContent(location.Trim()), "location");

            if (!string.IsNullOrWhiteSpace(airline) && !airline.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                content.Add(new StringContent(airline.Trim()), "airline");
            if (!string.IsNullOrWhiteSpace(startDate))
                content.Add(new StringContent(startDate.Trim()), "start_date");
            if (!string.IsNullOrWhiteSpace(endDate))
                content.Add(new StringContent(endDate.Trim()), "end_date");

            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiToken.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Content = content;

            using var resp = await _httpClient.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                string errMsg = body;
                try
                {
                    using var errDoc = JsonDocument.Parse(body);
                    if (errDoc.RootElement.TryGetProperty("message", out var m))
                        errMsg = m.GetString() ?? body;
                }
                catch { }

                result.Success = false;
                result.Message = $"Gagal tempel surat (HTTP {(int)resp.StatusCode}): {(errMsg.Length > 220 ? errMsg[..220] + "..." : errMsg)}";
                return result;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            result.Success = true;
            if (root.TryGetProperty("updated_count", out var uc) && uc.TryGetInt32(out int count))
                result.UpdatedCount = count;
            if (root.TryGetProperty("period", out var pElem) && pElem.ValueKind == JsonValueKind.Object)
            {
                if (pElem.TryGetProperty("start_date", out var sd)) result.StartDate = sd.GetString() ?? string.Empty;
                if (pElem.TryGetProperty("end_date", out var ed)) result.EndDate = ed.GetString() ?? string.Empty;
            }
            if (root.TryGetProperty("message", out var msg))
                result.Message = msg.GetString() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(result.Message))
                result.Message = $"Surat berhasil ditempelkan ke {result.UpdatedCount} penerbangan.";

            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Error upload surat massal ke MyInvoice: {ex.Message}";
            return result;
        }
    }
}
