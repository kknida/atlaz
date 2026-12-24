using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.Browser;

public class BrowserAutomationService : IBrowserAutomationService
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly object _lock = new();
    private Process? _activeVisibleBrowser;
    private string? _activeVisibleProfileDir;

    public async Task<BrowserActionResult> PlayYouTubeAsync(
        string query,
        string preferredBrowser = "Auto",
        bool fullScreen = false,
        int? volumePercent = null,
        CancellationToken ct = default)
    {
        var browserExe = FindBrowserExecutable(preferredBrowser);
        if (browserExe == null)
        {
            return new BrowserActionResult
            {
                Success = false,
                Message = "Google Chrome maupun Microsoft Edge tidak ditemukan di PC ini."
            };
        }

        // Tutup browser media sebelumnya milik Darbot agar lagu tidak bertumpuk
        CloseActiveBrowser();

        var port = GetFreeTcpPort();
        var profileDir = Path.Combine(Path.GetTempPath(), $"darbot_yt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(profileDir);

        var searchUrl = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}";
        var windowFlag = fullScreen ? "--start-fullscreen" : "--start-maximized";
        var args = $"--remote-debugging-port={port} --user-data-dir=\"{profileDir}\" --no-first-run --no-default-browser-check {windowFlag} --autoplay-policy=no-user-gesture-required \"{searchUrl}\"";

        Process? proc = null;
        try
        {
            proc = Process.Start(new ProcessStartInfo
            {
                FileName = browserExe,
                Arguments = args,
                UseShellExecute = false
            });

            lock (_lock)
            {
                _activeVisibleBrowser = proc;
                _activeVisibleProfileDir = profileDir;
            }

            var wsUrl = await WaitForPageWebSocketUrlAsync(port, ct);
            if (string.IsNullOrWhiteSpace(wsUrl))
            {
                return new BrowserActionResult
                {
                    Success = true,
                    Message = $"Browser dibuka untuk mencari '{query}' di YouTube (mode standar)."
                };
            }

            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(wsUrl), ct);
            int msgId = 1;

            await SendCdpAsync(ws, msgId++, "Page.enable", null, ct);
            await Task.Delay(3800, ct);

            // Cari video pertama pada hasil pencarian YouTube lalu buka & putar langsung
            var findVideoJs = @"
                (() => {
                    const links = Array.from(document.querySelectorAll('a#video-title'));
                    const first = links.find(a => a.href && a.href.includes('/watch?v='));
                    if (first) {
                        return JSON.stringify({ href: first.href, title: (first.getAttribute('title') || first.innerText || '').trim() });
                    }
                    return '';
                })()";

            var evalRes = await EvalJsStringAsync(ws, msgId++, findVideoJs, ct);
            string videoTitle = query;
            string finalUrl = searchUrl;

            if (!string.IsNullOrWhiteSpace(evalRes))
            {
                try
                {
                    using var vDoc = JsonDocument.Parse(evalRes);
                    var href = vDoc.RootElement.GetProperty("href").GetString();
                    var title = vDoc.RootElement.GetProperty("title").GetString();
                    if (!string.IsNullOrWhiteSpace(title)) videoTitle = title;
                    if (!string.IsNullOrWhiteSpace(href))
                    {
                        finalUrl = href;
                        await SendCdpAsync(ws, msgId++, "Page.navigate", new { url = href }, ct);
                        await Task.Delay(4000, ct);

                        // Pastikan video diputar, atur volume, dan aktifkan fullscreen jika diminta
                        var volJs = volumePercent.HasValue
                            ? $"v.volume = {(Math.Clamp(volumePercent.Value, 0, 100) / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture)}; v.muted = {(volumePercent.Value == 0 ? "true" : "false")};"
                            : "v.muted = false;";
                        var fsJs = fullScreen
                            ? "const fsBtn = document.querySelector('.ytp-fullscreen-button'); if (fsBtn) fsBtn.click();"
                            : "";

                        await EvalJsStringAsync(ws, msgId++, $@"
                            (() => {{
                                const v = document.querySelector('video');
                                if (v) {{ {volJs} v.play().catch(()=>{{}}); }}
                                {fsJs}
                                return 'ok';
                            }})()", ct);
                        await Task.Delay(1500, ct);
                    }
                }
                catch { }
            }

            var png = await CaptureScreenshotAsync(ws, msgId++, ct);

            return new BrowserActionResult
            {
                Success = true,
                PageTitle = videoTitle,
                FinalUrl = finalUrl,
                ScreenshotPng = png,
                Message = $"Memutar di YouTube: {videoTitle}"
            };
        }
        catch (Exception ex)
        {
            return new BrowserActionResult
            {
                Success = false,
                Message = $"Gagal membuka YouTube: {ex.Message}"
            };
        }
    }

    public async Task<BrowserActionResult> OpenLoginAndCaptureAsync(
        string url,
        string? username,
        string? password,
        string preferredBrowser = "Auto",
        CancellationToken ct = default)
    {
        var browserExe = FindBrowserExecutable(preferredBrowser);
        if (browserExe == null)
        {
            return new BrowserActionResult
            {
                Success = false,
                Message = "Google Chrome maupun Microsoft Edge tidak ditemukan di PC ini."
            };
        }

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        var port = GetFreeTcpPort();
        var profileDir = Path.Combine(Path.GetTempPath(), $"darbot_cap_{Guid.NewGuid():N}");
        Directory.CreateDirectory(profileDir);

        var args = $"--headless=new --disable-gpu --window-size=1366,900 --remote-debugging-port={port} --user-data-dir=\"{profileDir}\" --no-first-run --no-default-browser-check --ignore-certificate-errors \"{url}\"";

        Process? proc = null;
        try
        {
            proc = Process.Start(new ProcessStartInfo
            {
                FileName = browserExe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            var wsUrl = await WaitForPageWebSocketUrlAsync(port, ct);
            if (string.IsNullOrWhiteSpace(wsUrl))
            {
                return new BrowserActionResult
                {
                    Success = false,
                    Message = "Browser headless gagal memulai sesi DevTools (CDP)."
                };
            }

            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(wsUrl), ct);
            int msgId = 1;

            await SendCdpAsync(ws, msgId++, "Page.enable", null, ct);
            await Task.Delay(3500, ct);

            // Jika kredensial diberikan, coba login otomatis ke form halaman
            bool attemptedLogin = false;
            if (!string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(password))
            {
                attemptedLogin = true;
                var userJson = JsonSerializer.Serialize(username);
                var passJson = JsonSerializer.Serialize(password);

                var loginJs = $@"
                (() => {{
                    const setVal = (el, val) => {{
                        if (!el) return;
                        const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value')?.set;
                        if (setter) setter.call(el, val); else el.value = val;
                        el.dispatchEvent(new Event('input', {{ bubbles: true }}));
                        el.dispatchEvent(new Event('change', {{ bubbles: true }}));
                    }};

                    const passInput = document.querySelector('input[type=""password""]');
                    if (!passInput) return 'NO_LOGIN_FORM';

                    const form = passInput.closest('form') || document;
                    const candidates = Array.from(form.querySelectorAll('input[type=""email""], input[type=""text""], input:not([type])'))
                        .filter(el => el !== passInput && el.offsetParent !== null && !el.disabled && el.type !== 'hidden');

                    const userInput = candidates.find(el => /user|email|login|nip|nik|akun|id/i.test((el.name || '') + ' ' + (el.id || '') + ' ' + (el.placeholder || '')))
                        || candidates[0];

                    if (userInput) setVal(userInput, {userJson});
                    setVal(passInput, {passJson});

                    const submitBtn = form.querySelector('button[type=""submit""], input[type=""submit""], button:not([type=""button""])');
                    if (submitBtn) {{
                        submitBtn.click();
                        return 'CLICKED_SUBMIT';
                    }}
                    if (passInput.form) {{
                        passInput.form.submit();
                        return 'SUBMITTED_FORM';
                    }}
                    return 'FILLED_ONLY';
                }})()";

                await EvalJsStringAsync(ws, msgId++, loginJs, ct);
                // Tunggu redirect / dashboard selesai dimuat
                await Task.Delay(5500, ct);
            }

            var pageTitle = await EvalJsStringAsync(ws, msgId++, "document.title || ''", ct);
            var finalUrl = await EvalJsStringAsync(ws, msgId++, "window.location.href || ''", ct);
            var png = await CaptureScreenshotAsync(ws, msgId++, ct);

            if (png == null || png.Length == 0)
            {
                return new BrowserActionResult
                {
                    Success = false,
                    Message = "Halaman berhasil dibuka tetapi gagal mengambil screenshot."
                };
            }

            return new BrowserActionResult
            {
                Success = true,
                PageTitle = pageTitle,
                FinalUrl = finalUrl,
                ScreenshotPng = png,
                Message = attemptedLogin
                    ? $"Login & capture halaman berhasil: {pageTitle}"
                    : $"Capture halaman berhasil: {pageTitle}"
            };
        }
        catch (Exception ex)
        {
            return new BrowserActionResult
            {
                Success = false,
                Message = $"Gagal membuka/capture web: {ex.Message}"
            };
        }
        finally
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch { }

            try
            {
                if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
            }
            catch { }
        }
    }

    public async Task<BrowserActionResult> ExecuteStepsAsync(
        List<BrowserStep> steps,
        bool visible = true,
        bool fullScreen = false,
        string preferredBrowser = "Auto",
        CancellationToken ct = default)
    {
        if (steps == null || steps.Count == 0)
        {
            return new BrowserActionResult { Success = false, Message = "Daftar langkah browser kosong." };
        }

        var browserExe = FindBrowserExecutable(preferredBrowser);
        if (browserExe == null)
        {
            return new BrowserActionResult { Success = false, Message = "Google Chrome maupun Microsoft Edge tidak ditemukan di PC ini." };
        }

        if (visible) CloseActiveBrowser();

        var firstGoto = steps.FirstOrDefault(s => string.Equals(s.Op, "goto", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(s.Url));
        var startUrl = firstGoto?.Url ?? "about:blank";
        if (startUrl != "about:blank" && !startUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !startUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            startUrl = "https://" + startUrl;
        }

        var port = GetFreeTcpPort();
        var profileDir = Path.Combine(Path.GetTempPath(), $"darbot_uni_{Guid.NewGuid():N}");
        Directory.CreateDirectory(profileDir);

        var modeFlags = visible
            ? $"{(fullScreen ? "--start-fullscreen" : "--start-maximized")} --autoplay-policy=no-user-gesture-required"
            : "--headless=new --disable-gpu --window-size=1366,900";

        var args = $"--remote-debugging-port={port} --user-data-dir=\"{profileDir}\" --no-first-run --no-default-browser-check --ignore-certificate-errors {modeFlags} \"{startUrl}\"";

        Process? proc = null;
        try
        {
            proc = Process.Start(new ProcessStartInfo
            {
                FileName = browserExe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = !visible
            });

            if (visible)
            {
                lock (_lock)
                {
                    _activeVisibleBrowser = proc;
                    _activeVisibleProfileDir = profileDir;
                }
            }

            var wsUrl = await WaitForPageWebSocketUrlAsync(port, ct);
            if (string.IsNullOrWhiteSpace(wsUrl))
            {
                return new BrowserActionResult { Success = visible, Message = visible ? $"Browser dibuka ke {startUrl}." : "Browser headless gagal memulai sesi DevTools." };
            }

            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(wsUrl), ct);
            int msgId = 1;
            await SendCdpAsync(ws, msgId++, "Page.enable", null, ct);
            await Task.Delay(3000, ct);

            byte[]? lastScreenshot = null;
            bool skippedFirstGoto = false;

            foreach (var step in steps)
            {
                var op = (step.Op ?? string.Empty).Trim().ToLowerInvariant();
                if (op == "goto" && !string.IsNullOrWhiteSpace(step.Url))
                {
                    if (!skippedFirstGoto && step == firstGoto)
                    {
                        skippedFirstGoto = true;
                        continue;
                    }
                    var u = step.Url.Trim();
                    if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) u = "https://" + u;
                    await SendCdpAsync(ws, msgId++, "Page.navigate", new { url = u }, ct);
                    await Task.Delay(3500, ct);
                }
                else if (op == "wait")
                {
                    await Task.Delay(Math.Clamp(step.Ms > 0 ? step.Ms : 2000, 300, 15000), ct);
                }
                else if (op == "type" && !string.IsNullOrWhiteSpace(step.Text))
                {
                    var selJson = JsonSerializer.Serialize(step.Selector ?? "input[type=\"text\"], input[type=\"search\"], textarea");
                    var txtJson = JsonSerializer.Serialize(step.Text);
                    var js = $@"
                    (() => {{
                        const el = document.querySelector({selJson}) || document.activeElement;
                        if (!el) return 'NOT_FOUND';
                        el.focus();
                        const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value')?.set;
                        if (setter) setter.call(el, {txtJson}); else el.value = {txtJson};
                        el.dispatchEvent(new Event('input', {{ bubbles: true }}));
                        el.dispatchEvent(new Event('change', {{ bubbles: true }}));
                        return 'OK';
                    }})()";
                    await EvalJsStringAsync(ws, msgId++, js, ct);
                    await Task.Delay(500, ct);

                    if (step.PressEnter)
                    {
                        msgId = await SendRealEnterKeyAsync(ws, msgId, ct);
                        await Task.Delay(2500, ct);
                    }
                }
                else if (op is "press_enter" or "enter" or "submit")
                {
                    msgId = await SendRealEnterKeyAsync(ws, msgId, ct);
                    await Task.Delay(2500, ct);
                }
                else if (op == "click")
                {
                    var selJson = JsonSerializer.Serialize(step.Selector ?? string.Empty);
                    var txtJson = JsonSerializer.Serialize(step.Text ?? string.Empty);
                    var js = $@"
                    (() => {{
                        const sel = {selJson};
                        const txt = ({txtJson}).toLowerCase();
                        let el = sel ? document.querySelector(sel) : null;
                        if (!el && txt) {{
                            const all = Array.from(document.querySelectorAll('a, button, input[type=""submit""], [role=""button""]'));
                            el = all.find(x => (x.innerText || x.value || x.getAttribute('aria-label') || '').toLowerCase().includes(txt));
                        }}
                        if (el) {{ el.click(); return 'CLICKED'; }}
                        return 'NOT_FOUND';
                    }})()";
                    await EvalJsStringAsync(ws, msgId++, js, ct);
                    await Task.Delay(2500, ct);
                }
                else if (op == "login" && !string.IsNullOrWhiteSpace(step.Username) && !string.IsNullOrWhiteSpace(step.Password))
                {
                    var userJson = JsonSerializer.Serialize(step.Username);
                    var passJson = JsonSerializer.Serialize(step.Password);
                    var loginJs = $@"
                    (() => {{
                        const setVal = (el, val) => {{
                            if (!el) return;
                            const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value')?.set;
                            if (setter) setter.call(el, val); else el.value = val;
                            el.dispatchEvent(new Event('input', {{ bubbles: true }}));
                            el.dispatchEvent(new Event('change', {{ bubbles: true }}));
                        }};
                        const passInput = document.querySelector('input[type=""password""]');
                        if (!passInput) return 'NO_LOGIN_FORM';
                        const form = passInput.closest('form') || document;
                        const candidates = Array.from(form.querySelectorAll('input[type=""email""], input[type=""text""], input:not([type])'))
                            .filter(el => el !== passInput && el.offsetParent !== null && !el.disabled && el.type !== 'hidden');
                        const userInput = candidates.find(el => /user|email|login|nip|nik|akun|id/i.test((el.name || '') + ' ' + (el.id || '') + ' ' + (el.placeholder || ''))) || candidates[0];
                        if (userInput) setVal(userInput, {userJson});
                        setVal(passInput, {passJson});
                        const submitBtn = form.querySelector('button[type=""submit""], input[type=""submit""], button:not([type=""button""])');
                        if (submitBtn) {{ submitBtn.click(); return 'CLICKED_SUBMIT'; }}
                        if (passInput.form) {{ passInput.form.submit(); return 'SUBMITTED'; }}
                        return 'FILLED';
                    }})()";
                    await EvalJsStringAsync(ws, msgId++, loginJs, ct);
                    await Task.Delay(4500, ct);
                }
                else if (op == "eval" && !string.IsNullOrWhiteSpace(step.Js))
                {
                    await EvalJsStringAsync(ws, msgId++, step.Js, ct);
                    await Task.Delay(1000, ct);
                }
                else if (op == "screenshot")
                {
                    lastScreenshot = await CaptureScreenshotAsync(ws, msgId++, ct);
                }
            }

            var pageTitle = await EvalJsStringAsync(ws, msgId++, "document.title || ''", ct);
            var finalUrl = await EvalJsStringAsync(ws, msgId++, "window.location.href || ''", ct);
            lastScreenshot ??= await CaptureScreenshotAsync(ws, msgId++, ct);

            return new BrowserActionResult
            {
                Success = true,
                PageTitle = pageTitle,
                FinalUrl = finalUrl,
                ScreenshotPng = lastScreenshot,
                Message = $"Aksi browser selesai: {pageTitle}"
            };
        }
        catch (Exception ex)
        {
            return new BrowserActionResult { Success = false, Message = $"Gagal menjalankan aksi browser: {ex.Message}" };
        }
        finally
        {
            if (!visible)
            {
                try { if (proc != null && !proc.HasExited) { proc.Kill(true); proc.WaitForExit(3000); } } catch { }
                try { if (Directory.Exists(profileDir)) Directory.Delete(profileDir, true); } catch { }
            }
        }
    }

    public async Task<BrowserActionResult> CaptureWebcamAsync(
        string preferredBrowser = "Auto",
        CancellationToken ct = default)
    {
        var browserExe = FindBrowserExecutable(preferredBrowser);
        if (browserExe == null)
        {
            return new BrowserActionResult { Success = false, Message = "Browser (Chrome/Edge/Brave) tidak ditemukan untuk mengakses webcam." };
        }

        var httpPort = GetFreeTcpPort();
        var cdpPort = GetFreeTcpPort();
        var profileDir = Path.Combine(Path.GetTempPath(), $"darbot_cam_{Guid.NewGuid():N}");
        Directory.CreateDirectory(profileDir);

        const string html = @"<!DOCTYPE html><html><body>
<video id='v' autoplay playsinline muted></video>
<canvas id='c'></canvas>
<script>
window.__darbotCamResult = null;
(async () => {
  try {
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
      window.__darbotCamResult = JSON.stringify({ ok: false, error: 'Browser tidak mendukung mediaDevices.' });
      return;
    }
    // Minta akses singkat agar enumerateDevices menampilkan seluruh daftar kamera & labelnya
    try {
      const initStream = await navigator.mediaDevices.getUserMedia({ video: true });
      initStream.getTracks().forEach(t => t.stop());
    } catch {}

    const devices = await navigator.mediaDevices.enumerateDevices();
    const cams = devices.filter(d => d.kind === 'videoinput');
    if (!cams.length) {
      window.__darbotCamResult = JSON.stringify({ ok: false, error: 'Tidak ada kamera/webcam yang terdeteksi di PC ini.' });
      return;
    }

    const errors = [];
    for (let i = 0; i < cams.length; i++) {
      const cam = cams[i];
      const label = cam.label || ('Kamera #' + (i + 1));
      let stream = null;
      try {
        stream = await navigator.mediaDevices.getUserMedia({
          video: cam.deviceId ? { deviceId: { exact: cam.deviceId }, width: { ideal: 1280 }, height: { ideal: 720 } } : true,
          audio: false
        });
        const v = document.getElementById('v');
        v.srcObject = stream;
        await new Promise((res, rej) => {
          v.onloadedmetadata = () => { v.play().then(res).catch(rej); };
          setTimeout(() => rej(new Error('Timeout metadata kamera')), 5000);
        });
        // Tunggu 1 detik agar auto-exposure kamera menyesuaikan cahaya
        await new Promise(r => setTimeout(r, 1000));
        if (v.videoWidth > 0 && v.videoHeight > 0) {
          const c = document.getElementById('c');
          c.width = v.videoWidth;
          c.height = v.videoHeight;
          c.getContext('2d').drawImage(v, 0, 0);
          const dataUrl = c.toDataURL('image/png');
          stream.getTracks().forEach(t => t.stop());
          window.__darbotCamResult = JSON.stringify({ ok: true, camera: label, dataUrl });
          return;
        }
        throw new Error('Frame kamera kosong (0x0)');
      } catch (err) {
        if (stream) stream.getTracks().forEach(t => t.stop());
        errors.push(label + ': ' + (err.message || err));
      }
    }

    window.__darbotCamResult = JSON.stringify({ ok: false, error: 'Semua kamera gagal diakses (' + errors.join('; ') + ')' });
  } catch (e) {
    window.__darbotCamResult = JSON.stringify({ ok: false, error: e.message || String(e) });
  }
})();
</script></body></html>";

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{httpPort}/");
        listener.Start();

        var serveTask = Task.Run(async () =>
        {
            try
            {
                var ctx = await listener.GetContextAsync();
                var buf = Encoding.UTF8.GetBytes(html);
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.ContentLength64 = buf.Length;
                await ctx.Response.OutputStream.WriteAsync(buf, 0, buf.Length);
                ctx.Response.Close();
            }
            catch { }
        }, ct);

        var url = $"http://127.0.0.1:{httpPort}/";
        var args = $"--headless=new --disable-gpu --use-fake-ui-for-media-stream --remote-debugging-port={cdpPort} --user-data-dir=\"{profileDir}\" --no-first-run --no-default-browser-check \"{url}\"";

        Process? proc = null;
        try
        {
            proc = Process.Start(new ProcessStartInfo
            {
                FileName = browserExe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            var wsUrl = await WaitForPageWebSocketUrlAsync(cdpPort, ct);
            if (string.IsNullOrWhiteSpace(wsUrl))
            {
                return new BrowserActionResult { Success = false, Message = "Gagal memulai sesi browser untuk akses webcam." };
            }

            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri(wsUrl), ct);
            int msgId = 1;

            // Poll hasil capture dari halaman hingga 20 detik
            var deadline = DateTime.UtcNow.AddSeconds(20);
            string rawResult = string.Empty;
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                rawResult = await EvalJsStringAsync(ws, msgId++, "window.__darbotCamResult || ''", ct);
                if (!string.IsNullOrWhiteSpace(rawResult)) break;
                await Task.Delay(500, ct);
            }

            if (string.IsNullOrWhiteSpace(rawResult))
            {
                return new BrowserActionResult { Success = false, Message = "Timeout: tidak ada kamera yang merespons dalam 20 detik." };
            }

            using var doc = JsonDocument.Parse(rawResult);
            var ok = doc.RootElement.TryGetProperty("ok", out var okElem) && okElem.GetBoolean();
            if (!ok)
            {
                var err = doc.RootElement.TryGetProperty("error", out var eElem) ? (eElem.GetString() ?? "Gagal akses kamera.") : "Gagal akses kamera.";
                return new BrowserActionResult { Success = false, Message = err };
            }

            var camName = doc.RootElement.TryGetProperty("camera", out var cElem) ? (cElem.GetString() ?? "Webcam") : "Webcam";
            var dataUrl = doc.RootElement.TryGetProperty("dataUrl", out var dElem) ? (dElem.GetString() ?? string.Empty) : string.Empty;
            var commaIdx = dataUrl.IndexOf(',');
            if (commaIdx < 0)
            {
                return new BrowserActionResult { Success = false, Message = "Data gambar kamera tidak valid." };
            }

            var pngBytes = Convert.FromBase64String(dataUrl[(commaIdx + 1)..]);
            return new BrowserActionResult
            {
                Success = true,
                PageTitle = camName,
                ScreenshotPng = pngBytes,
                Message = $"Foto berhasil diambil dari {camName}"
            };
        }
        catch (Exception ex)
        {
            return new BrowserActionResult { Success = false, Message = $"Error akses webcam: {ex.Message}" };
        }
        finally
        {
            try { listener.Stop(); } catch { }
            try { if (proc != null && !proc.HasExited) { proc.Kill(true); proc.WaitForExit(3000); } } catch { }
            try { if (Directory.Exists(profileDir)) Directory.Delete(profileDir, true); } catch { }
        }
    }

    public (bool Success, string Message) CloseActiveBrowser()
    {
        lock (_lock)
        {
            bool closed = false;
            try
            {
                if (_activeVisibleBrowser != null && !_activeVisibleBrowser.HasExited)
                {
                    _activeVisibleBrowser.Kill(entireProcessTree: true);
                    _activeVisibleBrowser.WaitForExit(3000);
                    closed = true;
                }
            }
            catch { }
            finally
            {
                _activeVisibleBrowser = null;
            }

            if (!string.IsNullOrEmpty(_activeVisibleProfileDir))
            {
                var dir = _activeVisibleProfileDir;
                _activeVisibleProfileDir = null;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500);
                    try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
                });
            }

            return closed
                ? (true, "Browser aktif milik Darbot berhasil ditutup.")
                : (true, "Tidak ada browser aktif milik Darbot yang sedang berjalan.");
        }
    }

    private static string? FindBrowserExecutable(string preferred)
    {
        var pref = (preferred ?? "Auto").Trim();

        // Jika user langsung mengisi path .exe kustom (misal C:\...\brave.exe)
        if (pref.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(pref))
        {
            return pref;
        }

        var bravePaths = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"BraveSoftware\Brave-Browser\Application\brave.exe")
        };

        var chromePaths = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
        };

        var edgePaths = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")
        };

        IEnumerable<string> searchOrder = pref.ToLowerInvariant() switch
        {
            "brave" => bravePaths.Concat(chromePaths).Concat(edgePaths),
            "edge" => edgePaths.Concat(chromePaths).Concat(bravePaths),
            "chrome" => chromePaths.Concat(bravePaths).Concat(edgePaths),
            _ => chromePaths.Concat(bravePaths).Concat(edgePaths)
        };

        return searchOrder.FirstOrDefault(File.Exists);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<string?> WaitForPageWebSocketUrlAsync(int port, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            try
            {
                var json = await _http.GetStringAsync($"http://127.0.0.1:{port}/json/list", ct);
                using var doc = JsonDocument.Parse(json);
                foreach (var target in doc.RootElement.EnumerateArray())
                {
                    if (target.TryGetProperty("type", out var t) && t.GetString() == "page" &&
                        target.TryGetProperty("webSocketDebuggerUrl", out var ws))
                    {
                        var url = ws.GetString();
                        if (!string.IsNullOrWhiteSpace(url)) return url;
                    }
                }
            }
            catch { }

            await Task.Delay(350, ct);
        }
        return null;
    }

    private static async Task<JsonDocument?> SendCdpAsync(ClientWebSocket ws, int id, string method, object? parameters, CancellationToken ct)
    {
        var payload = parameters == null
            ? JsonSerializer.Serialize(new { id, method })
            : JsonSerializer.Serialize(new { id, method, @params = parameters });

        var bytes = Encoding.UTF8.GetBytes(payload);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);

        var deadline = DateTime.UtcNow.AddSeconds(25);
        var buffer = new byte[65536];

        while (DateTime.UtcNow < deadline && ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult recv;
            do
            {
                recv = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (recv.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, recv.Count);
            } while (!recv.EndOfMessage);

            var respText = Encoding.UTF8.GetString(ms.ToArray());
            try
            {
                var doc = JsonDocument.Parse(respText);
                if (doc.RootElement.TryGetProperty("id", out var idElem) && idElem.GetInt32() == id)
                {
                    return doc;
                }
                doc.Dispose();
            }
            catch { }
        }

        return null;
    }

    private static async Task<string> EvalJsStringAsync(ClientWebSocket ws, int id, string expression, CancellationToken ct)
    {
        using var doc = await SendCdpAsync(ws, id, "Runtime.evaluate", new { expression, returnByValue = true }, ct);
        if (doc == null) return string.Empty;
        try
        {
            if (doc.RootElement.TryGetProperty("result", out var r1) &&
                r1.TryGetProperty("result", out var r2) &&
                r2.TryGetProperty("value", out var val))
            {
                return val.ValueKind == JsonValueKind.String ? (val.GetString() ?? string.Empty) : val.ToString();
            }
        }
        catch { }
        return string.Empty;
    }

    private static async Task<int> SendRealEnterKeyAsync(ClientWebSocket ws, int msgId, CancellationToken ct)
    {
        // Kirim tombol Enter asli melalui CDP Input.dispatchKeyEvent (memicu keydown/keypress/keyup & form submit!)
        await SendCdpAsync(ws, msgId++, "Input.dispatchKeyEvent", new
        {
            type = "rawKeyDown",
            key = "Enter",
            code = "Enter",
            windowsVirtualKeyCode = 13,
            nativeVirtualKeyCode = 13,
            text = "\r"
        }, ct);

        await SendCdpAsync(ws, msgId++, "Input.dispatchKeyEvent", new
        {
            type = "char",
            key = "Enter",
            code = "Enter",
            windowsVirtualKeyCode = 13,
            nativeVirtualKeyCode = 13,
            text = "\r"
        }, ct);

        await SendCdpAsync(ws, msgId++, "Input.dispatchKeyEvent", new
        {
            type = "keyUp",
            key = "Enter",
            code = "Enter",
            windowsVirtualKeyCode = 13,
            nativeVirtualKeyCode = 13
        }, ct);

        return msgId;
    }

    private static async Task<byte[]?> CaptureScreenshotAsync(ClientWebSocket ws, int id, CancellationToken ct)
    {
        using var doc = await SendCdpAsync(ws, id, "Page.captureScreenshot", new { format = "png" }, ct);
        if (doc == null) return null;
        try
        {
            if (doc.RootElement.TryGetProperty("result", out var r1) &&
                r1.TryGetProperty("data", out var dataElem))
            {
                var b64 = dataElem.GetString();
                if (!string.IsNullOrWhiteSpace(b64))
                {
                    return Convert.FromBase64String(b64);
                }
            }
        }
        catch { }
        return null;
    }
}
