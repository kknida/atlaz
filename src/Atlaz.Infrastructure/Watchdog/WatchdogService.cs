using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.Watchdog;

public class WatchdogService : IWatchdogService
{
    private const string TaskName = "AtlazWatchdogMonitor";

    public bool IsSapRunning()
    {
        try
        {
            return Process.GetProcessesByName("saplogon").Length > 0 ||
                   Process.GetProcessesByName("saplgpad").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) TryLaunchSap(string? customSapPath = null)
    {
        if (IsSapRunning())
        {
            return (true, "SAP Logon sudah berjalan.");
        }

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(customSapPath))
        {
            candidates.Add(customSapPath.Trim());
        }

        candidates.Add(@"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplogon.exe");
        candidates.Add(@"C:\Program Files\SAP\FrontEnd\SAPgui\saplogon.exe");
        candidates.Add(@"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplgpad.exe");
        candidates.Add(@"C:\Program Files\SAP\FrontEnd\SAPgui\saplgpad.exe");

        var exePath = candidates.FirstOrDefault(File.Exists);
        if (string.IsNullOrEmpty(exePath))
        {
            return (false, "File saplogon.exe tidak ditemukan di komputer ini.");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true
            });
            return (true, $"SAP Logon berhasil dibuka ulang ({exePath}).");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal membuka SAP Logon: {ex.Message}");
        }
    }

    public (bool Success, string Message) TryCloseSap()
    {
        try
        {
            var procs = Process.GetProcessesByName("saplogon")
                .Concat(Process.GetProcessesByName("saplgpad"))
                .ToList();

            if (procs.Count == 0)
            {
                return (true, "SAP GUI sudah dalam keadaan tertutup.");
            }

            foreach (var p in procs)
            {
                try
                {
                    if (!p.CloseMainWindow())
                    {
                        p.Kill();
                    }
                    else if (!p.WaitForExit(3000))
                    {
                        p.Kill();
                    }
                }
                catch { }
            }

            return (true, $"Berhasil menutup {procs.Count} proses SAP GUI agar RAM server tetap hemat.");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal menutup SAP GUI: {ex.Message}");
        }
    }

    public async Task<bool> IsNetworkAvailableAsync(string? targetHost = null, CancellationToken ct = default)
    {
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            return false;
        }

        var hostToCheck = string.IsNullOrWhiteSpace(targetHost) ? "api.telegram.org" : targetHost.Trim();
        try
        {
            using var tcpClient = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            await tcpClient.ConnectAsync(hostToCheck, 443, cts.Token);
            return tcpClient.Connected;
        }
        catch
        {
            return false;
        }
    }

    public bool IsExternalWatchdogInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(4000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public (bool Success, string Message) InstallOrUpdateExternalWatchdog(
        TelegramConfig telegramConfig,
        string atlazExePath,
        string configFilePath)
    {
        try
        {
            var watchdogDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Atlaz",
                "watchdog");
            Directory.CreateDirectory(watchdogDir);

            var psScriptPath = Path.Combine(watchdogDir, "AtlazWatchdog.ps1");
            var vbsLauncherPath = Path.Combine(watchdogDir, "run_watchdog.vbs");
            var stateFilePath = Path.Combine(watchdogDir, "watchdog_state.json");

            var intervalMinutes = Math.Max(1, telegramConfig.MonitorIntervalMinutes);

            var psScript = $@"
$ErrorActionPreference = 'SilentlyContinue'
$configPath = '{configFilePath.Replace("'", "''")}'
$atlazExe = '{atlazExePath.Replace("'", "''")}'
$statePath = '{stateFilePath.Replace("'", "''")}'

if (-not (Test-Path $configPath)) {{ exit 0 }}
$cfg = Get-Content $configPath -Raw | ConvertFrom-Json
$tg = $cfg.TelegramConfig
if (-not $tg) {{ exit 0 }}

function Send-TgAlert($msg) {{
    if (-not $tg.IsEnabled) {{ return $false }}
    $token = $tg.BotToken
    $chatId = $tg.ChatId
    if ([string]::IsNullOrWhiteSpace($token) -or [string]::IsNullOrWhiteSpace($chatId)) {{ return $false }}
    try {{
        $uri = ""https://api.telegram.org/bot$token/sendMessage""
        $body = @{{
            chat_id = $chatId
            text = $msg
            parse_mode = 'HTML'
            disable_web_page_preview = $true
        }} | ConvertTo-Json -Compress
        Invoke-RestMethod -Uri $uri -Method Post -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) -ContentType 'application/json; charset=utf-8' -TimeoutSec 10 | Out-Null
        return $true
    }} catch {{
        return $false
    }}
}}

function Test-TcpPort($hostName, $port) {{
    try {{
        $tcp = New-Object System.Net.Sockets.TcpClient
        $iar = $tcp.BeginConnect($hostName, $port, $null, $null)
        $ok = $iar.AsyncWaitHandle.WaitOne(4000, $false)
        if ($ok -and $tcp.Connected) {{ $tcp.EndConnect($iar); $tcp.Close(); return $true }}
        $tcp.Close(); return $false
    }} catch {{ return $false }}
}}

$state = @{{ NetworkDownSince = '' }}
if (Test-Path $statePath) {{
    try {{
        $loaded = Get-Content $statePath -Raw | ConvertFrom-Json
        if ($loaded.NetworkDownSince) {{ $state.NetworkDownSince = $loaded.NetworkDownSince }}
    }} catch {{}}
}}

$nowStr = (Get-Date).ToString('dd/MM/yyyy HH:mm:ss')
$pcName = $env:COMPUTERNAME

# 1. Cek Koneksi Jaringan
$netOk = Test-TcpPort 'api.telegram.org' 443
if (-not $netOk) {{
    if ([string]::IsNullOrWhiteSpace($state.NetworkDownSince)) {{
        $state.NetworkDownSince = $nowStr
        $state | ConvertTo-Json | Set-Content $statePath
    }}
}} else {{
    if (-not [string]::IsNullOrWhiteSpace($state.NetworkDownSince)) {{
        if ($tg.NotifyOnAppClosedOrNetworkDown) {{
            Send-TgAlert ""🌐 <b>[INFO JARINGAN PULIH]</b>`nPC: <code>$pcName</code>`nJaringan sempat terputus sejak: <b>$($state.NetworkDownSince)</b>`nPulih kembali pada: <b>$nowStr</b>""
        }}
        $state.NetworkDownSince = ''
        $state | ConvertTo-Json | Set-Content $statePath
    }}
}}

# 2. Cek apakah Darbot (Atlaz.UI) sedang berjalan
$atlazProc = Get-Process -Name 'Atlaz.UI' -ErrorAction SilentlyContinue
if (-not $atlazProc -and $tg.AutoReopenAtlazWatchdog) {{
    if ($tg.NotifyOnAppClosedOrNetworkDown) {{
        Send-TgAlert ""🚨 <b>[ALERT DARBOT TERTUTUP]</b>`nPC: <code>$pcName</code>`nWaktu: $nowStr`nAplikasi <b>Darbot</b> terdeteksi tertutup/crash. Watchdog sedang membuka ulang aplikasi secara otomatis...""
    }}
    if (Test-Path $atlazExe) {{
        Start-Process -FilePath $atlazExe
    }}
}}
";

            File.WriteAllText(psScriptPath, psScript);

            var vbsContent = $"CreateObject(\"Wscript.Shell\").Run \"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"\"{psScriptPath}\"\"\", 0, False";
            File.WriteAllText(vbsLauncherPath, vbsContent);

            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Create /TN \"{TaskName}\" /TR \"wscript.exe \\\"{vbsLauncherPath}\\\"\" /SC MINUTE /MO {intervalMinutes} /F",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            var stdout = proc?.StandardOutput.ReadToEnd() ?? string.Empty;
            var stderr = proc?.StandardError.ReadToEnd() ?? string.Empty;
            proc?.WaitForExit(8000);

            if (proc?.ExitCode == 0)
            {
                return (true, $"Watchdog berhasil dipasang (cek otomatis tiap {intervalMinutes} menit di Windows Task Scheduler).");
            }

            return (false, $"Gagal mendaftarkan Watchdog: {stderr} {stdout}".Trim());
        }
        catch (Exception ex)
        {
            return (false, $"Error pasang Watchdog: {ex.Message}");
        }
    }

    public (bool Success, string Message) UninstallExternalWatchdog()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Delete /TN \"{TaskName}\" /F",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
            return (true, "Watchdog eksternal berhasil dinonaktifkan.");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal menghapus Watchdog: {ex.Message}");
        }
    }
}
