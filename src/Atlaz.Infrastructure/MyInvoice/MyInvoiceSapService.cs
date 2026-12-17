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
            Timeout = TimeSpan.FromSeconds(25)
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
}
