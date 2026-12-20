using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.MyInvoice;

public class MyInvoiceBackupService : IMyInvoiceBackupService
{
    private static readonly HttpClient _httpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Darbot/1.0");
        return client;
    }

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private class ManifestResponse
    {
        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;

        [JsonPropertyName("total_files")]
        public int TotalFiles { get; set; }

        [JsonPropertyName("total_size_bytes")]
        public long TotalSizeBytes { get; set; }

        [JsonPropertyName("files")]
        public List<ManifestFileItem> Files { get; set; } = new();
    }

    private class ManifestFileItem
    {
        [JsonPropertyName("path")]
        public string Path { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("modified_at")]
        public long ModifiedAt { get; set; }
    }

    public async Task<MyInvoiceBackupResult> RunBackupAsync(
        MyInvoiceConfig config,
        Action<string>? statusCallback = null,
        CancellationToken ct = default)
    {
        var result = new MyInvoiceBackupResult();

        if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            result.Success = false;
            result.Message = "URL Web MyInvoice belum diisi di Konfigurasi Sistem.";
            return result;
        }

        if (string.IsNullOrWhiteSpace(config.ApiToken))
        {
            result.Success = false;
            result.Message = "API Token MyInvoice (DARBOT_SAP_TOKEN) belum diisi di Konfigurasi Sistem.";
            return result;
        }

        var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
        var token = config.ApiToken.Trim();
        var rootFolder = string.IsNullOrWhiteSpace(config.BackupFolder)
            ? @"C:\Backup_Darbot\MyInvoice"
            : config.BackupFolder.Trim();

        result.BackupRootFolder = rootFolder;
        var dbFolder = Path.Combine(rootFolder, "database");
        var filesFolder = Path.Combine(rootFolder, "files");

        try
        {
            Directory.CreateDirectory(dbFolder);
            if (config.BackupIncludeFiles)
            {
                Directory.CreateDirectory(filesFolder);
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Gagal membuat folder backup '{rootFolder}': {ex.Message}";
            return result;
        }

        // 1. Backup Database (.sql.gz)
        try
        {
            statusCallback?.Invoke("Mengunduh backup database MyInvoice (.sql.gz)...");
            var dbUrl = $"{baseUrl}/api/backup/database";
            using var req = new HttpRequestMessage(HttpMethod.Get, dbUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var errText = await resp.Content.ReadAsStringAsync(ct);
                result.Success = false;
                result.Message = $"Gagal unduh database MyInvoice (HTTP {(int)resp.StatusCode}): {Truncate(errText, 200)}";
                return result;
            }

            var fileName = resp.Content.Headers.ContentDisposition?.FileNameStar
                           ?? resp.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                           ?? $"myinvoice_db_{DateTime.Now:yyyyMMdd_HHmmss}.sql.gz";

            // Pastikan nama file aman
            fileName = Path.GetFileName(fileName);
            if (!fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                fileName = $"myinvoice_db_{DateTime.Now:yyyyMMdd_HHmmss}.sql.gz";
            }

            var finalDbPath = Path.Combine(dbFolder, fileName);
            var tempDbPath = finalDbPath + ".part";

            await using (var srcStream = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dstStream = new FileStream(tempDbPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                await srcStream.CopyToAsync(dstStream, ct);
            }

            if (File.Exists(finalDbPath)) File.Delete(finalDbPath);
            File.Move(tempDbPath, finalDbPath);

            var dbInfo = new FileInfo(finalDbPath);
            result.DatabaseFileName = fileName;
            result.DatabaseSizeBytes = dbInfo.Length;

            // Hapus backup database lama sesuai retensi
            result.OldDatabasesDeleted = CleanupOldDatabaseBackups(dbFolder, Math.Max(1, config.BackupRetentionDays), finalDbPath);
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = $"Error saat backup database MyInvoice: {ex.Message}";
            return result;
        }

        // 2. Backup File Dokumen (Incremental Sync)
        if (config.BackupIncludeFiles)
        {
            try
            {
                statusCallback?.Invoke("Mengambil daftar file dokumen MyInvoice (manifest)...");
                var manifestUrl = $"{baseUrl}/api/backup/files/manifest";
                using var req = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var resp = await _httpClient.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    result.Success = true; // DB sudah berhasil, laporkan warning manifest
                    result.Message = $"Database sukses ({FormatSize(result.DatabaseSizeBytes)}), namun gagal baca manifest file (HTTP {(int)resp.StatusCode}): {Truncate(body, 150)}";
                    return result;
                }

                var manifest = JsonSerializer.Deserialize<ManifestResponse>(body, _jsonOptions);
                var allFiles = manifest?.Files ?? new List<ManifestFileItem>();
                result.FilesTotalOnServer = allFiles.Count;

                // Filter file yang perlu diunduh (belum ada atau ukuran/waktu berbeda)
                var toDownload = new List<(ManifestFileItem Item, string LocalPath, DateTime ServerUtc)>();
                foreach (var item in allFiles)
                {
                    if (string.IsNullOrWhiteSpace(item.Path)) continue;
                    var relativeWinPath = item.Path.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                    if (relativeWinPath.Contains("..")) continue;

                    var localPath = Path.Combine(filesFolder, relativeWinPath);
                    var serverUtc = DateTimeOffset.FromUnixTimeSeconds(item.ModifiedAt).UtcDateTime;

                    if (File.Exists(localPath))
                    {
                        var fi = new FileInfo(localPath);
                        if (fi.Length == item.Size && Math.Abs((fi.LastWriteTimeUtc - serverUtc).TotalSeconds) <= 5)
                        {
                            result.FilesSkipped++;
                            continue;
                        }
                    }

                    toDownload.Add((item, localPath, serverUtc));
                }

                for (int i = 0; i < toDownload.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (item, localPath, serverUtc) = toDownload[i];
                    statusCallback?.Invoke($"Mengunduh file baru ({i + 1}/{toDownload.Count}): {Path.GetFileName(localPath)}");

                    try
                    {
                        var parentDir = Path.GetDirectoryName(localPath);
                        if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

                        var dlUrl = $"{baseUrl}/api/backup/files/download?path={Uri.EscapeDataString(item.Path)}";
                        using var dlReq = new HttpRequestMessage(HttpMethod.Get, dlUrl);
                        dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                        using var dlResp = await _httpClient.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, ct);
                        if (!dlResp.IsSuccessStatusCode)
                        {
                            result.FilesFailed++;
                            continue;
                        }

                        var partPath = localPath + ".part";
                        await using (var src = await dlResp.Content.ReadAsStreamAsync(ct))
                        await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            await src.CopyToAsync(dst, ct);
                        }

                        if (File.Exists(localPath)) File.Delete(localPath);
                        File.Move(partPath, localPath);
                        File.SetLastWriteTimeUtc(localPath, serverUtc);

                        var downloadedInfo = new FileInfo(localPath);
                        result.FilesDownloaded++;
                        result.FilesDownloadedBytes += downloadedInfo.Length;
                    }
                    catch
                    {
                        result.FilesFailed++;
                    }

                    // Jeda ramah server & rate-limit (~200ms per file)
                    if (i + 1 < toDownload.Count)
                    {
                        await Task.Delay(200, ct);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Success = true;
                result.Message = $"Database sukses ({FormatSize(result.DatabaseSizeBytes)}), namun sinkronisasi file terganggu: {ex.Message}";
                return result;
            }
        }

        result.Success = true;
        result.Message = config.BackupIncludeFiles
            ? $"Backup MyInvoice selesai! DB: {result.DatabaseFileName} ({FormatSize(result.DatabaseSizeBytes)}) | File baru: {result.FilesDownloaded} ({FormatSize(result.FilesDownloadedBytes)}), dilewati: {result.FilesSkipped}" +
              (result.FilesFailed > 0 ? $", gagal: {result.FilesFailed}" : "")
            : $"Backup DB MyInvoice selesai: {result.DatabaseFileName} ({FormatSize(result.DatabaseSizeBytes)})";

        return result;
    }

    private static int CleanupOldDatabaseBackups(string dbFolder, int retentionDays, string newestFilePath)
    {
        int deleted = 0;
        try
        {
            var cutoff = DateTime.Now.AddDays(-retentionDays);
            var files = Directory.GetFiles(dbFolder, "myinvoice_db_*.sql.gz");
            foreach (var f in files)
            {
                if (string.Equals(f, newestFilePath, StringComparison.OrdinalIgnoreCase)) continue;
                var fi = new FileInfo(f);
                if (fi.LastWriteTime < cutoff)
                {
                    File.Delete(f);
                    deleted++;
                }
            }
        }
        catch
        {
            // Abaikan error pembersihan retensi
        }
        return deleted;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.2} MB";
        return $"{mb / 1024.0:0.2} GB";
    }

    private static string Truncate(string input, int maxLen)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var clean = input.Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= maxLen ? clean : clean[..maxLen] + "...";
    }
}
