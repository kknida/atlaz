using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Atlaz.Core.Interfaces;
using Atlaz.Core.Models;

namespace Atlaz.Infrastructure.Sap;

public class SapGuiAutomationService : ISapAutomationService
{
    public bool IsSapGuiInstalled()
    {
        try
        {
            var type = Type.GetTypeFromProgID("SapROTWr.SapROTWrapper");
            if (type != null) return true;

            var defaultPath32 = @"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplogon.exe";
            var defaultPath64 = @"C:\Program Files\SAP\FrontEnd\SAPgui\saplogon.exe";
            return File.Exists(defaultPath32) || File.Exists(defaultPath64);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Melakukan diagnosis langkah-per-langkah kesiapan SAP GUI Scripting.
    /// Mengembalikan daftar hasil cek (langkah, status, pesan).
    /// </summary>
    public List<(string Langkah, bool Sukses, string Pesan)> Diagnose()
    {
        var hasil = new List<(string, bool, string)>();

        // Langkah 1: Cek apakah COM class terdaftar
        var rotType = Type.GetTypeFromProgID("SapROTWr.SapROTWrapper");
        bool comTerdaftar = rotType != null;
        hasil.Add(("1. COM SapROTWr terdaftar",
            comTerdaftar,
            comTerdaftar
                ? "✔ Komponen SAP GUI Scripting terdeteksi di registri Windows."
                : "✘ 'SapROTWr.SapROTWrapper' tidak ditemukan. Pastikan SAP GUI sudah terinstal dengan opsi Scripting."));

        if (!comTerdaftar) return hasil;

        // Langkah 2: Cek proses saplogon berjalan
        var proses = Process.GetProcessesByName("saplogon");
        bool sapBerjalan = proses.Length > 0;
        hasil.Add(("2. Proses saplogon.exe berjalan",
            sapBerjalan,
            sapBerjalan
                ? $"✔ SAP Logon sedang berjalan ({proses.Length} proses)."
                : "✘ SAP Logon tidak berjalan. Buka SAP Logon terlebih dahulu sebelum menjalankan Atlaz."));

        if (!sapBerjalan) return hasil;

        // Langkah 3: Cek GetROTEntry("SAPGUI")
        object? rotWrapper = null;
        object? sapRotObj = null;
        try
        {
            rotWrapper = Activator.CreateInstance(rotType!);
            sapRotObj = rotType!.InvokeMember("GetROTEntry",
                System.Reflection.BindingFlags.InvokeMethod, null, rotWrapper, ["SAPGUI"]);

            bool rotBerhasil = sapRotObj != null;
            hasil.Add(("3. GetROTEntry('SAPGUI') berhasil",
                rotBerhasil,
                rotBerhasil
                    ? "✔ SAP GUI ROT entry ditemukan."
                    : "✘ GetROTEntry mengembalikan null. Kemungkinan: (a) Tidak ada koneksi SAP yang terbuka, atau (b) Scripting belum diaktifkan di SAP GUI Options."));

            if (!rotBerhasil) return hasil;

            // Langkah 4: Cek GetScriptingEngine
            var sapRotType = sapRotObj!.GetType();
            var engine = sapRotType.InvokeMember("GetScriptingEngine",
                System.Reflection.BindingFlags.InvokeMethod, null, sapRotObj, null);
            bool engineOk = engine != null;
            hasil.Add(("4. Scripting Engine aktif",
                engineOk,
                engineOk
                    ? "✔ SAP GUI Scripting Engine aktif dan siap digunakan."
                    : "✘ Scripting Engine tidak aktif. Di SAP: Options → Accessibility & Scripting → centang 'Enable Scripting'. Hubungi Basis jika perlu aktivasi server-side (sapgui/user_scripting=TRUE)."));
        }
        catch (Exception ex)
        {
            hasil.Add(("3-4. Uji COM", false, $"✘ Terjadi exception saat uji COM: {ex.Message}"));
        }
        finally
        {
            ReleaseCom(sapRotObj);
            ReleaseCom(rotWrapper);
        }

        return hasil;
    }


    public async Task<SapExecutionResult> ExecuteZfm001DownloadAsync(
        string systemId,
        string client,
        string username,
        string password,
        string fmArea,
        string budgetCategory,
        string version,
        string fiscalYear,
        string fromPeriod,
        string toPeriod,
        string fundsCenterFrom,
        string fundsCenterTo,
        string commitmentItem,
        string outputDirectory,
        Action<string>? statusCallback = null,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            object? rotWrapper = null;
            object? sapRotObj = null;
            object? sapGuiApp = null;
            object? connection = null;
            object? session = null;

            try
            {
                statusCallback?.Invoke("Memeriksa proses SAP GUI...");

                // Pastikan folder output ada
                Directory.CreateDirectory(outputDirectory);
                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var outputFilePath = Path.Combine(outputDirectory, $"ZFM001_{timestamp}.csv");

                // 1. Cek apakah saplogon sedang berjalan, jika belum jalankan
                var sapLogonProcesses = Process.GetProcessesByName("saplogon");
                if (sapLogonProcesses.Length == 0)
                {
                    statusCallback?.Invoke("Membuka aplikasi SAP Logon...");
                    var sapPaths = new[]
                    {
                        @"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplogon.exe",
                        @"C:\Program Files\SAP\FrontEnd\SAPgui\saplogon.exe"
                    };

                    var exePath = sapPaths.FirstOrDefault(File.Exists);
                    if (exePath != null)
                    {
                        Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
                        Thread.Sleep(5000); // Tunggu GUI terinisialisasi lebih lama
                    }
                    else
                    {
                        throw new FileNotFoundException("SAP Logon (saplogon.exe) tidak ditemukan pada direktori standar. Pastikan SAP GUI sudah terinstal.");
                    }
                }

                statusCallback?.Invoke("Menghubungkan ke SAP GUI Scripting Engine...");

                // 2. Akses COM Scripting Wrapper (Late-binding)
                var rotType = Type.GetTypeFromProgID("SapROTWr.SapROTWrapper")
                    ?? throw new InvalidOperationException("Komponen SAP GUI Scripting (SapROTWr.SapROTWrapper) tidak terdaftar di Windows. Pastikan SAP GUI diinstal beserta komponen SAP GUI Scripting.");

                rotWrapper = Activator.CreateInstance(rotType);

                // Coba retry hingga 5 kali untuk menunggu ROT SAPGUI aktif
                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    try
                    {
                        sapRotObj = rotType.InvokeMember("GetROTEntry", System.Reflection.BindingFlags.InvokeMethod, null, rotWrapper, new object[] { "SAPGUI" });
                        if (sapRotObj != null) break;
                    }
                    catch
                    {
                        // Tunggu dan coba kembali
                    }
                    Thread.Sleep(1000);
                }

                if (sapRotObj == null)
                {
                    throw new InvalidOperationException("Gagal mendapatkan entri ROT SAPGUI. Kemungkinan penyebab:\n1. SAP Logon belum terbuka atau baru dibuka (buka jendela SAP Logon terlebih dahulu).\n2. Fitur Scripting belum diaktifkan di SAP GUI (Buka SAP Logon -> Options -> Accessibility & Scripting -> Scripting -> Centang 'Enable scripting').\n3. Aplikasi Atlaz dan SAP GUI berjalan di level hak akses (privilege) yang berbeda (misal yang satu Run as Administrator, yang lain tidak).");
                }

                var sapRotType = sapRotObj.GetType();
                sapGuiApp = sapRotType.InvokeMember("GetScriptingEngine", System.Reflection.BindingFlags.InvokeMethod, null, sapRotObj, null);

                if (sapGuiApp == null)
                {
                    throw new InvalidOperationException("Scripting Support tidak aktif di SAP GUI atau server. Pastikan 'Enable scripting' dicentang di SAP GUI Options dan parameter sapgui/user_scripting=TRUE di server SAP.");
                }


                // 3. Akses atau Buka Koneksi & Sesi SAP (Smart Multi-Connection Scanner)
                var appType = sapGuiApp.GetType();
                var appChildren = appType.InvokeMember("Children", System.Reflection.BindingFlags.GetProperty, null, sapGuiApp, null);
                var appChildrenCount = 0;
                if (appChildren != null)
                {
                    try
                    {
                        appChildrenCount = (int)appChildren.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, appChildren, null)!;
                    }
                    catch { }
                }

                // Cek apakah sudah ada koneksi dan sesi yang terbuka di layar pengguna
                if (appChildrenCount > 0)
                {
                    statusCallback?.Invoke($"Memeriksa {appChildrenCount} koneksi SAP yang sedang terbuka...");
                    for (int c = 0; c < appChildrenCount; c++)
                    {
                        try
                        {
                            var candConn = appChildren!.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, appChildren, new object[] { c });
                            if (candConn == null) continue;

                            var candConnType = candConn.GetType();
                            var candSessions = candConnType.InvokeMember("Children", System.Reflection.BindingFlags.GetProperty, null, candConn, null);
                            if (candSessions == null) continue;

                            int sCount = (int)candSessions.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, candSessions, null)!;
                            if (sCount > 0)
                            {
                                for (int s = 0; s < sCount; s++)
                                {
                                    var candSession = candSessions.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, candSessions, new object[] { s });
                                    if (candSession != null)
                                    {
                                        connection = candConn;
                                        session = candSession;
                                        statusCallback?.Invoke($"Menggunakan sesi SAP aktif (Koneksi #{c + 1}, Sesi #{s + 1})...");
                                        break;
                                    }
                                }
                            }
                        }
                        catch { }

                        if (session != null) break;
                    }
                }

                // Jika belum ada sesi aktif, coba buka koneksi baru berdasarkan SystemId yang dikonfigurasi
                if (session == null)
                {
                    statusCallback?.Invoke($"Tidak ada sesi aktif. Membuka koneksi baru ke: '{systemId}'...");
                    try
                    {
                        connection = appType.InvokeMember("OpenConnection", System.Reflection.BindingFlags.InvokeMethod, null, sapGuiApp, new object[] { systemId, true });
                    }
                    catch (Exception exOpen)
                    {
                        var inner = exOpen.InnerException?.Message ?? exOpen.Message;
                        throw new InvalidOperationException($"Gagal membuka koneksi SAP '{systemId}'. Pastikan nama ini persis sama dengan nama entri di daftar SAP Logon Anda.\nDetail: {inner}");
                    }

                    if (connection == null)
                    {
                        throw new InvalidOperationException($"Koneksi ke SAP Server '{systemId}' tidak ditemukan. Pastikan nama koneksi sesuai dengan entri di SAP Logon.");
                    }

                    // Polling tunggu jendela sesi selesai render
                    var connType = connection.GetType();
                    for (int waitAttempt = 1; waitAttempt <= 12; waitAttempt++)
                    {
                        Thread.Sleep(800);
                        try
                        {
                            var children = connType.InvokeMember("Children", System.Reflection.BindingFlags.GetProperty, null, connection, null);
                            if (children != null)
                            {
                                int cCount = (int)children.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, children, null)!;
                                if (cCount > 0)
                                {
                                    session = children.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, children, new object[] { 0 });
                                    if (session != null) break;
                                }
                            }
                        }
                        catch { }
                    }
                }

                if (session == null)
                {
                    throw new InvalidOperationException($"Tidak dapat mendeteksi sesi SAP GUI aktif.\n\n" +
                        "Langkah verifikasi:\n" +
                        "1. Jika Anda sudah login ke SAP secara manual, pastikan jendela SAP tidak terminimize/terblokir popup modal dialog.\n" +
                        "2. Buka SAP GUI -> Options -> Accessibility & Scripting -> Scripting -> Pastikan 'Enable scripting' telah dicentang dan HAPUS centang pada 'Notify when a script attaches'.\n" +
                        "3. Pastikan aplikasi Atlaz dan SAP GUI berjalan pada tingkat hak akses (privilege) yang sama (keduanya Normal User, atau keduanya Run as Administrator).");
                }

                var sessionType = session.GetType();

                // 4. Proses Login (hanya jika masih di layar login SAP wnd[0]/usr/txtRSYST-BNAME)
                bool isLoginScreen = false;
                try
                {
                    var userBox = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[0]/usr/txtRSYST-BNAME" });
                    isLoginScreen = userBox != null;
                }
                catch { }

                if (isLoginScreen)
                {
                    statusCallback?.Invoke($"Melakukan login otomatis (Client: {client}, User: {username})...");
                    FindAndSetText(session, sessionType, "wnd[0]/usr/txtRSYST-MANDT", client);
                    FindAndSetText(session, sessionType, "wnd[0]/usr/txtRSYST-BNAME", username);
                    FindAndSetText(session, sessionType, "wnd[0]/usr/pwdRSYST-BCODE", password);
                    FindAndSetText(session, sessionType, "wnd[0]/usr/txtRSYST-LANGU", "EN"); // Default English

                    // Tekan Enter untuk Login
                    SendVKey(session, sessionType, 0); // VKey 0 = Enter

                    // Handle Dialog Informasi / Lisensi multi-logon jika ada
                    HandlePossiblePopups(session, sessionType);
                }
                else
                {
                    statusCallback?.Invoke("Sesi SAP sudah dalam posisi login. Melanjutkan langsung ke transaksi...");
                }

                // 5. Buka Transaksi ZFM001 (pastikan tidak ada popup wnd[1] yang menghalangi)
                HandlePossiblePopups(session, sessionType);
                statusCallback?.Invoke("Membuka transaksi /nZFM001...");
                FindAndSetText(session, sessionType, "wnd[0]/tbar[0]/okcd", "/nZFM001");
                SendVKey(session, sessionType, 0); // Enter
                Thread.Sleep(1500);
                HandlePossiblePopups(session, sessionType);

                // 6. Layar Seleksi Pass 1 (Sesuai VBScript)
                statusCallback?.Invoke($"Mengisi parameter seleksi ZFM001 (FM Area: {fmArea}, Funds Center: {fundsCenterFrom} sd {fundsCenterTo})...");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt$4FFIKRS", fmArea);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt_4FFICTR-LOW", fundsCenterFrom);
                if (!string.IsNullOrWhiteSpace(fundsCenterTo))
                {
                    TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt_4FFICTR-HIGH", fundsCenterTo);
                }
                else
                {
                    TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt_4FFICTR-HIGH", fundsCenterFrom);
                }

                // Fallback ID alternatif jika varian layar memakai form standar
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtP_FIKRS", fmArea);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtS_FICTR-LOW", fundsCenterFrom);
                if (!string.IsNullOrWhiteSpace(fundsCenterTo))
                {
                    TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtS_FICTR-HIGH", fundsCenterTo);
                }

                // Execute Pass 1 (F8)
                HandlePossiblePopups(session, sessionType);
                SendVKey(session, sessionType, 8); // F8
                Thread.Sleep(1500);

                // Layar Seleksi Pass 2 (Sesuai VBScript: isi ulang jika diminta konfirmasi)
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt$4FFIKRS", fmArea);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt_4FFICTR-LOW", fundsCenterFrom);
                if (!string.IsNullOrWhiteSpace(fundsCenterTo))
                {
                    TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxt_4FFICTR-HIGH", fundsCenterTo);
                }

                // 7. Atur Tipe File (Spreadsheet) via btn[7] -> OK -> Execute (F8) (Sesuai VBScript langkah 4)
                statusCallback?.Invoke("Mengatur format ekspor Spreadsheet Report Writer (btn[7])...");
                TryPressButton(session, sessionType, "wnd[0]/tbar[1]/btn[7]");
                Thread.Sleep(1000);

                // Tekan OK pada dialog tipe dokumen
                TryPressButton(session, sessionType, "wnd[1]/tbar[0]/btn[0]");
                Thread.Sleep(500);

                // Execute F8
                HandlePossiblePopups(session, sessionType);
                SendVKey(session, sessionType, 8);
                Thread.Sleep(2000);

                // 8. Ekspor ke Local File via btn[14] dan LGRWO-OUT_FILE (Sesuai VBScript langkah 5 & 6)
                statusCallback?.Invoke($"Mengekspor file CSV ke: {Path.GetFileName(outputFilePath)}...");
                TryPressButton(session, sessionType, "wnd[0]/tbar[1]/btn[14]");
                Thread.Sleep(1000);

                // Isi langsung lokasi file CSV lengkap
                TrySetTextIfExists(session, sessionType, "wnd[1]/usr/ctxtLGRWO-OUT_FILE", outputFilePath);
                TryPressButton(session, sessionType, "wnd[1]/tbar[0]/btn[0]"); // Simpan / Generate
                Thread.Sleep(1000);

                // 9. Konfirmasi Popup SPOP bila muncul (Sesuai VBScript langkah 7)
                TryPressButton(session, sessionType, "wnd[2]/usr/btnSPOP-VAROPTION2");
                TryPressButton(session, sessionType, "wnd[1]/usr/btnSPOP-VAROPTION1");
                Thread.Sleep(1500);

                // Verifikasi file benar-benar tertulis di disk
                for (int i = 0; i < 8; i++)
                {
                    if (File.Exists(outputFilePath) && new FileInfo(outputFilePath).Length > 0)
                    {
                        break;
                    }
                    Thread.Sleep(500);
                }

                if (!File.Exists(outputFilePath) || new FileInfo(outputFilePath).Length == 0)
                {
                    // Fallback jika tombol toolbar di server Anda memakai ALV list menu
                    ExportReportToCsv(session, sessionType, outputFilePath);
                }

                // 10. Tutup file CSV / Excel yang terbuka otomatis oleh SAP GUI
                statusCallback?.Invoke("Menutup jendela viewer/Excel file CSV hasil ekspor...");
                CloseExportedCsvViewer(outputFilePath);

                // 11. Logout dari SAP (Clean Logout)
                statusCallback?.Invoke("Menutup sesi transaksi dan logout dari SAP (/nex)...");
                FindAndSetText(session, sessionType, "wnd[0]/tbar[0]/okcd", "/nex");
                SendVKey(session, sessionType, 0);

                stopwatch.Stop();
                return new SapExecutionResult
                {
                    Success = true,
                    ExportedFilePath = outputFilePath,
                    Duration = stopwatch.Elapsed,
                    Message = "Otomasi SAP GUI berhasil: login, transaksi ZFM001 Report Writer, ekspor CSV, dan logout tuntas."
                };

            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                var deepError = GetFullErrorMessage(ex);
                statusCallback?.Invoke($"Gagal pada otomasi SAP: {deepError}");
                return new SapExecutionResult
                {
                    Success = false,
                    Duration = stopwatch.Elapsed,
                    Message = $"Error SAP Automation: {deepError}"
                };
            }

            finally
            {
                // Graceful cleanup COM objects
                ReleaseCom(session);
                ReleaseCom(connection);
                ReleaseCom(sapGuiApp);
                ReleaseCom(sapRotObj);
                ReleaseCom(rotWrapper);
            }
        }, ct);
    }

    private static void FindAndSetText(object session, Type sessionType, string elementId, string text)
    {
        var element = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { elementId });
        if (element != null)
        {
            element.GetType().InvokeMember("Text", System.Reflection.BindingFlags.SetProperty, null, element, new object[] { text });
        }
    }

    private static void TrySetTextIfExists(object session, Type sessionType, string elementId, string text)
    {
        try
        {
            FindAndSetText(session, sessionType, elementId, text);
        }
        catch
        {
            // Element id mungkin berbeda tergantung konfigurasi varian ZFM001
        }
    }

    private static void TryPressButton(object session, Type sessionType, string buttonId)
    {
        try
        {
            var btn = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { buttonId });
            if (btn != null)
            {
                btn.GetType().InvokeMember("Press", System.Reflection.BindingFlags.InvokeMethod, null, btn, null);
            }
        }
        catch { }
    }


    private static void SendVKey(object session, Type sessionType, int vkey)
    {
        var window = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[0]" });
        if (window != null)
        {
            window.GetType().InvokeMember("SendVKey", System.Reflection.BindingFlags.InvokeMethod, null, window, new object[] { vkey });
        }
    }

    private static void HandlePossiblePopups(object session, Type sessionType)
    {
        try
        {
            // Cek jika ada dialog modal wnd[1] seperti Copyright atau Multi Logon
            var popup = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[1]" });
            if (popup != null)
            {
                // Pilih opsi "Continue with this logon" (radio button 1) jika ada, lalu Enter
                try
                {
                    var radio = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[1]/usr/radMULTI_LOGON_OPT1" });
                    if (radio != null)
                    {
                        radio.GetType().InvokeMember("Select", System.Reflection.BindingFlags.InvokeMethod, null, radio, null);
                    }
                }
                catch { }

                var popWindow = popup.GetType();
                popWindow.InvokeMember("SendVKey", System.Reflection.BindingFlags.InvokeMethod, null, popup, new object[] { 0 }); // Enter
            }
        }
        catch
        {
            // Tidak ada popup
        }
    }

    private static void ExportReportToCsv(object session, Type sessionType, string outputFilePath)
    {
        var dir = Path.GetDirectoryName(outputFilePath) ?? "";
        var fileName = Path.GetFileName(outputFilePath);

        bool exportBerhasil = false;

        // Opsi 1: Menu Report -> Export / Save to Local File (mbar menu[0])
        try
        {
            // Coba trigger menu Report -> Export (umumnya menu[0]/menu[1] atau menu[0]/menu[2] atau menu[0]/menu[3])
            string[] possibleMenuPaths = new[]
            {
                "wnd[0]/mbar/menu[0]/menu[1]",       // Report -> Export
                "wnd[0]/mbar/menu[0]/menu[2]",       // Report -> Export/Save
                "wnd[0]/mbar/menu[0]/menu[3]/menu[2]", // List -> Export -> Spreadsheet / Local File
                "wnd[0]/mbar/menu[0]/menu[1]/menu[2]"
            };

            foreach (var menuPath in possibleMenuPaths)
            {
                try
                {
                    var menuElem = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { menuPath });
                    if (menuElem != null)
                    {
                        menuElem.GetType().InvokeMember("Select", System.Reflection.BindingFlags.InvokeMethod, null, menuElem, null);
                        Thread.Sleep(1000);
                        if (ProcessExportDialog(session, sessionType, dir, fileName))
                        {
                            exportBerhasil = true;
                            break;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }

        // Opsi 2: Toolbar command %PC jika menu bar tidak langsung membuka dialog
        if (!exportBerhasil)
        {
            try
            {
                FindAndSetText(session, sessionType, "wnd[0]/tbar[0]/okcd", "%PC");
                SendVKey(session, sessionType, 0); // Enter
                Thread.Sleep(1000);
                exportBerhasil = ProcessExportDialog(session, sessionType, dir, fileName);
            }
            catch { }
        }

        // Opsi 3: Toolbar ALV Export Button
        if (!exportBerhasil)
        {
            try
            {
                // Tombol icon export di toolbar ALV grid (btn[45] atau btn[43])
                string[] possibleButtons = new[]
                {
                    "wnd[0]/tbar[1]/btn[45]",
                    "wnd[0]/tbar[1]/btn[43]",
                    "wnd[0]/tbar[1]/btn[48]"
                };

                foreach (var btnId in possibleButtons)
                {
                    try
                    {
                        var btn = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { btnId });
                        if (btn != null)
                        {
                            btn.GetType().InvokeMember("Press", System.Reflection.BindingFlags.InvokeMethod, null, btn, null);
                            Thread.Sleep(1000);
                            if (ProcessExportDialog(session, sessionType, dir, fileName))
                            {
                                exportBerhasil = true;
                                break;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Berikan toleransi hingga 3 detik untuk penulisan file ke disk oleh SAP GUI
        for (int i = 0; i < 6; i++)
        {
            if (File.Exists(outputFilePath) && new FileInfo(outputFilePath).Length > 0)
            {
                return;
            }
            Thread.Sleep(500);
        }

        if (!File.Exists(outputFilePath) || new FileInfo(outputFilePath).Length == 0)
        {
            throw new InvalidOperationException($"Proses ekspor selesai tetapi file hasil unduhan SAP '{fileName}' tidak ditemukan di folder '{dir}'. Pastikan dialog ekspor disimpan ke format .csv.");
        }
    }

    private static bool ProcessExportDialog(object session, Type sessionType, string dir, string fileName)
    {
        try
        {
            // Cek jika muncul dialog pilihan format (wnd[1])
            var popup = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[1]" });
            if (popup != null)
            {
                // Pilih opsi format: Spreadsheet / Text with Tabs / Unconverted
                TrySelectRadio(session, sessionType, "wnd[1]/usr/radRB_OTHERS");
                TrySelectRadio(session, sessionType, "wnd[1]/usr/radRB_1");
                SendVKey(session, sessionType, 0); // Enter konfirmasi format
                Thread.Sleep(1000);
            }

            // Dialog simpan direktori & nama file (wnd[1] berikutnya)
            var saveDialog = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[1]" });
            if (saveDialog != null)
            {
                // Masukkan Folder & Nama File CSV
                TrySetTextIfExists(session, sessionType, "wnd[1]/usr/ctxtDY_PATH", dir);
                TrySetTextIfExists(session, sessionType, "wnd[1]/usr/ctxtDY_FILENAME", fileName);

                // Tekan tombol Generate / Tombol Hijau / Tombol Simpan
                var generateBtn = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[1]/tbar[0]/btn[0]" });
                if (generateBtn != null)
                {
                    generateBtn.GetType().InvokeMember("Press", System.Reflection.BindingFlags.InvokeMethod, null, generateBtn, null);
                }
                else
                {
                    SendVKey(session, sessionType, 0); // Enter
                }
                return true;
            }
        }
        catch { }

        return false;
    }


    private static void TrySelectRadio(object session, Type sessionType, string elementId)
    {
        try
        {
            var elem = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { elementId });
            elem?.GetType().InvokeMember("Select", System.Reflection.BindingFlags.InvokeMethod, null, elem, null);
        }
        catch { }
    }

    private static string GetFullErrorMessage(Exception ex)
    {
        var messages = new List<string>();
        var curr = ex;
        while (curr != null)
        {
            if (!string.IsNullOrWhiteSpace(curr.Message))
            {
                messages.Add(curr.Message);
            }
            curr = curr.InnerException;
        }

        // Ambil pesan paling spesifik (InnerException terdalam) jika ada TargetInvocationException
        return messages.Count > 1 
            ? string.Join(" -> ", messages) 
            : (messages.FirstOrDefault() ?? "Terjadi kesalahan COM SAP GUI yang tidak diketahui.");
    }

    private static void CloseExportedCsvViewer(string filePath)
    {
        try
        {
            var fileNameWithoutExt = Path.GetFileNameWithoutExtension(filePath);
            var fullFileName = Path.GetFileName(filePath);

            // 1. Cek proses Excel yang membuka file hasil unduhan
            var excelProcesses = Process.GetProcessesByName("EXCEL");
            foreach (var proc in excelProcesses)
            {
                try
                {
                    if (proc.MainWindowTitle.Contains(fileNameWithoutExt, StringComparison.OrdinalIgnoreCase) ||
                        proc.MainWindowTitle.Contains(fullFileName, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(1000))
                        {
                            proc.Kill();
                        }
                    }
                }
                catch { }
            }

            // 2. Cek jika terbuka di Notepad atau viewer teks lain
            var textProcesses = Process.GetProcessesByName("notepad");
            foreach (var proc in textProcesses)
            {
                try
                {
                    if (proc.MainWindowTitle.Contains(fileNameWithoutExt, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(1000))
                        {
                            proc.Kill();
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    public async Task<SapPostingResult> PostJournalF02Async(
        MyInvoiceSapQueueItem item,
        SapConnectionConfig sapConfig,
        string docType = "DD",
        string customerPostingKey = "04",
        string customerReconAccount = "1108011002",
        Action<string>? statusCallback = null,
        CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var result = new SapPostingResult();
            object? rotWrapper = null;
            object? sapRotObj = null;
            object? sapGuiApp = null;
            object? connection = null;
            object? session = null;

            try
            {
                statusCallback?.Invoke($"[{item.ReferenceNo}] Memeriksa & menghubungkan ke SAP GUI...");

                // 0. Pastikan SAP Logon berjalan; jika belum, buka otomatis
                if (Process.GetProcessesByName("saplogon").Length == 0 && Process.GetProcessesByName("saplgpad").Length == 0)
                {
                    var sapExe = FindSapLogonPath();
                    if (!string.IsNullOrEmpty(sapExe))
                    {
                        statusCallback?.Invoke($"[{item.ReferenceNo}] Membuka SAP Logon secara otomatis...");
                        Process.Start(new ProcessStartInfo { FileName = sapExe, UseShellExecute = true });
                        Thread.Sleep(4000);
                    }
                }

                var rotType = Type.GetTypeFromProgID("SapROTWr.SapROTWrapper")
                    ?? throw new InvalidOperationException("Komponen SAP GUI Scripting (SapROTWr.SapROTWrapper) tidak ditemukan di PC ini.");
                rotWrapper = Activator.CreateInstance(rotType);

                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    try
                    {
                        sapRotObj = rotType.InvokeMember("GetROTEntry", System.Reflection.BindingFlags.InvokeMethod, null, rotWrapper, new object[] { "SAPGUI" });
                        if (sapRotObj != null) break;
                    }
                    catch { }
                    Thread.Sleep(800);
                }

                if (sapRotObj == null)
                {
                    throw new InvalidOperationException("SAP Logon belum terbuka atau Scripting belum diaktifkan di SAP GUI Options.");
                }

                sapGuiApp = sapRotObj.GetType().InvokeMember("GetScriptingEngine", System.Reflection.BindingFlags.InvokeMethod, null, sapRotObj, null)
                    ?? throw new InvalidOperationException("SAP GUI Scripting Engine tidak aktif (pastikan sapgui/user_scripting=TRUE di server SAP).");

                var appType = sapGuiApp.GetType();
                var appChildren = appType.InvokeMember("Children", System.Reflection.BindingFlags.GetProperty, null, sapGuiApp, null);
                int cCount = 0;
                if (appChildren != null)
                {
                    try
                    {
                        cCount = (int)appChildren.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, appChildren, null)!;
                    }
                    catch { }
                }

                // 1a. Pindai semua koneksi & sesi yang sudah terbuka
                for (int c = 0; c < cCount && session == null; c++)
                {
                    try
                    {
                        var candConn = appChildren!.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, appChildren, new object[] { c });
                        var candSessions = candConn?.GetType().InvokeMember("Children", System.Reflection.BindingFlags.GetProperty, null, candConn, null);
                        if (candSessions == null) continue;
                        int sCount = (int)candSessions.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, candSessions, null)!;
                        if (sCount > 0)
                        {
                            connection = candConn;
                            session = candSessions.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, candSessions, new object[] { 0 });
                        }
                    }
                    catch { }
                }

                // 1b. Jika belum ada sesi terbuka, otomatis buka koneksi ke SystemId dari Konfigurasi SAP
                if (session == null && !string.IsNullOrWhiteSpace(sapConfig.SystemId))
                {
                    statusCallback?.Invoke($"[{item.ReferenceNo}] Tidak ada sesi aktif (Koneksi={cCount}). Membuka koneksi SAP '{sapConfig.SystemId}'...");
                    try
                    {
                        connection = appType.InvokeMember("OpenConnection", System.Reflection.BindingFlags.InvokeMethod, null, sapGuiApp, new object[] { sapConfig.SystemId, true });
                        if (connection != null)
                        {
                            var connType = connection.GetType();
                            for (int w = 1; w <= 12 && session == null; w++)
                            {
                                Thread.Sleep(800);
                                try
                                {
                                    var ch = connType.InvokeMember("Children", System.Reflection.BindingFlags.GetProperty, null, connection, null);
                                    if (ch != null)
                                    {
                                        int sc = (int)ch.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, ch, null)!;
                                        if (sc > 0)
                                        {
                                            session = ch.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, ch, new object[] { 0 });
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch (Exception exOpen)
                    {
                        var inner = exOpen.InnerException?.Message ?? exOpen.Message;
                        throw new InvalidOperationException($"Gagal membuka koneksi SAP '{sapConfig.SystemId}' (Koneksi terbuka={cCount}). Detail: {inner}");
                    }
                }

                if (session == null)
                {
                    throw new InvalidOperationException(
                        $"Tidak ada sesi SAP GUI Scripting yang terdeteksi (Koneksi={cCount}). " +
                        "Pastikan: (1) Sudah login ke SAP GUI, (2) 'Enable scripting' aktif di SAP Options & hapus centang 'Notify when a script attaches', " +
                        "(3) Parameter server sapgui/user_scripting=TRUE sudah aktif oleh tim IT SAP, (4) Privilege Darbot & SAP sama.");
                }

                var sessionType = session.GetType();

                // 1c. Jika masih di layar login SAP, otomatis login dengan Konfigurasi SAP
                bool isLoginScreen = false;
                try
                {
                    var userBox = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[0]/usr/txtRSYST-BNAME" });
                    isLoginScreen = userBox != null;
                }
                catch { }

                if (isLoginScreen)
                {
                    statusCallback?.Invoke($"[{item.ReferenceNo}] Login otomatis ke SAP (Client {sapConfig.Client}, User {sapConfig.Username})...");
                    FindAndSetText(session, sessionType, "wnd[0]/usr/txtRSYST-MANDT", sapConfig.Client);
                    FindAndSetText(session, sessionType, "wnd[0]/usr/txtRSYST-BNAME", sapConfig.Username);
                    FindAndSetText(session, sessionType, "wnd[0]/usr/pwdRSYST-BCODE", sapConfig.EncryptedPassword);
                    FindAndSetText(session, sessionType, "wnd[0]/usr/txtRSYST-LANGU", "EN");
                    SendVKey(session, sessionType, 0);
                    Thread.Sleep(2500);
                    HandleMultiLogonPopupIfAny(session, sessionType);
                }
                var tcode = string.IsNullOrWhiteSpace(item.Tcode) ? "F-02" : item.Tcode.Trim().ToUpperInvariant();
                var sapDocDate = ToSapDate(item.DocumentDate);
                var sapPostDate = ToSapDate(item.PostingDate);
                var refText = (item.ReferenceNo ?? "").Trim();
                if (refText.Length > 16) refText = refText.Substring(0, 16);
                var hdrText = (item.HeaderText ?? "").Trim();
                if (hdrText.Length > 25) hdrText = hdrText.Substring(0, 25);
                var lineText = (item.LineText ?? "").Trim();
                if (lineText.Length > 50) lineText = lineText.Substring(0, 50);

                // 1. Maksimalkan jendela & buka T-Code (default /nF-02)
                statusCallback?.Invoke($"[{item.ReferenceNo}] Membuka T-Code /n{tcode}...");
                try
                {
                    var wnd0 = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[0]" });
                    wnd0?.GetType().InvokeMember("Maximize", System.Reflection.BindingFlags.InvokeMethod, null, wnd0, null);
                }
                catch { }

                TrySetTextIfExists(session, sessionType, "wnd[0]/tbar[0]/okcd", $"/n{tcode}");
                SendVKey(session, sessionType, 0);
                Thread.Sleep(1000);

                // 2. Isi Header Dokumen (F-02 sesuai rekaman asli SAP AirNav)
                statusCallback?.Invoke($"[{item.ReferenceNo}] Mengisi Header Dokumen ({docType} / {item.CompanyCode})...");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBKPF-BLDAT", sapDocDate);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBKPF-BLART", string.IsNullOrWhiteSpace(docType) ? "DD" : docType.Trim());
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBKPF-BUKRS", item.CompanyCode);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBKPF-BUDAT", sapPostDate);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBKPF-WAERS", item.Currency);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBKPF-WWERT", sapDocDate);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/txtBKPF-XBLNR", refText);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/txtBKPF-BKTXT", hdrText);

                // 3. Baris 1: PPh Pasal 23 (Debit - PK 40)
                statusCallback?.Invoke($"[{item.ReferenceNo}] Input Baris 1: PPh 23 ({item.GlPph23}) = {item.Pph23:N0}...");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-NEWBS", "40");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-NEWKO", item.GlPph23);
                SendVKey(session, sessionType, 0);
                Thread.Sleep(800);
                ThrowIfSapStatusBarError(session, sessionType, "Header / Baris 1 (PPh 23)");

                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/txtBSEG-WRBTR", FormatSapAmount(item.Pph23));
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-MWSKZ", item.TaxCodePph);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-SGTXT", lineText);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/subBLOCK:SAPLKACB:1016/ctxtCOBL-PRCTR", item.ProfitCenter);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/subBLOCK:SAPLKACB:1006/ctxtCOBL-PRCTR", item.ProfitCenter);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtCOBL-PRCTR", item.ProfitCenter);

                // 4. Baris 2: Pendapatan Advance/Extend (Kredit - PK 50) -> Amount = DPP
                statusCallback?.Invoke($"[{item.ReferenceNo}] Input Baris 2: Pendapatan ({item.GlAccount}) DPP={item.Dpp:N0}...");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-NEWBS", "50");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-NEWKO", item.GlAccount);
                SendVKey(session, sessionType, 0);
                Thread.Sleep(800);
                ThrowIfSapStatusBarError(session, sessionType, "Masuk Baris 2 Pendapatan (PK 50)");

                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/txtBSEG-WRBTR", FormatSapAmount(item.Dpp));
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-MWSKZ", item.TaxCode);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-SGTXT", lineText);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/subBLOCK:SAPLKACB:1013/ctxtCOBL-KOSTL", item.CostCenter);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/subBLOCK:SAPLKACB:1006/ctxtCOBL-KOSTL", item.CostCenter);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtCOBL-KOSTL", item.CostCenter);

                // 4b. Layar Pajak (Taxes -> btn[5] -> isi BSET-FWSTE[1,0] = PPN -> Enter -> btn[13])
                statusCallback?.Invoke($"[{item.ReferenceNo}] Input Pajak PPN = {item.Ppn:N0}...");
                TryPressButton(session, sessionType, "wnd[0]/tbar[1]/btn[5]");
                Thread.Sleep(800);
                ThrowIfSapStatusBarError(session, sessionType, "Buka Layar Pajak (btn[5])");

                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/sub:SAPLTAX1:0300/txtBSET-FWSTE[1,0]", FormatSapAmount(item.Ppn));
                SendVKey(session, sessionType, 0);
                Thread.Sleep(700);
                TryPressButton(session, sessionType, "wnd[0]/tbar[1]/btn[13]");
                Thread.Sleep(800);

                // 5. Baris 3: Piutang Usaha Customer (Debit - PK 04)
                var custPk = string.IsNullOrWhiteSpace(customerPostingKey) ? "04" : customerPostingKey.Trim();
                statusCallback?.Invoke($"[{item.ReferenceNo}] Input Baris 3: Customer ({item.CustomerCode}) = {item.Amount:N0}...");
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-NEWBS", custPk);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-NEWKO", item.CustomerCode);
                SendVKey(session, sessionType, 0);
                Thread.Sleep(800);
                ThrowIfSapStatusBarError(session, sessionType, $"Masuk Baris 3 Customer (PK {custPk})");

                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/txtBSEG-WRBTR", FormatSapAmount(item.Amount));
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-SGTXT", lineText);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-ZFBDT", sapDocDate);
                TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-ZTERM", item.PaymentTerms);

                // Ubah G/L Reconciliation Account pada Baris 3 Customer (misal 1102010001 -> 1108011002)
                if (!string.IsNullOrWhiteSpace(customerReconAccount))
                {
                    var reconAcc = customerReconAccount.Trim();
                    TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtBSEG-HKONT", reconAcc);
                    TrySetTextIfExists(session, sessionType, "wnd[0]/usr/ctxtRF05A-HKONT", reconAcc);
                }

                // 6. Document -> Simulate (mbar/menu[0]/menu[3]) lalu POST (tbar[0]/btn[11])
                statusCallback?.Invoke($"[{item.ReferenceNo}] Simulate & POST dokumen ke SAP...");
                TrySelectMenu(session, sessionType, "wnd[0]/mbar/menu[0]/menu[3]");
                Thread.Sleep(1000);
                ThrowIfSapStatusBarError(session, sessionType, "Simulate Dokumen");

                TryPressButton(session, sessionType, "wnd[0]/tbar[0]/btn[11]");
                Thread.Sleep(1500);

                // Jika muncul warning (W), tekan Enter untuk konfirmasi
                var (msgType, msgText) = ReadSapStatusBar(session, sessionType);
                if (msgType == "W")
                {
                    SendVKey(session, sessionType, 0);
                    Thread.Sleep(1200);
                    (msgType, msgText) = ReadSapStatusBar(session, sessionType);
                }

                if (msgType is "E" or "A")
                {
                    throw new InvalidOperationException($"SAP menolak posting: {msgText}");
                }

                // Ekstrak nomor dokumen SAP (misal: Document 1900001234 was posted in company code 1000)
                var docMatch = Regex.Match(msgText ?? "", @"\b(\d{8,12})\b");
                if (docMatch.Success)
                {
                    result.Success = true;
                    result.DocumentNumber = docMatch.Groups[1].Value;
                    result.Message = msgText ?? $"Document {result.DocumentNumber} posted.";
                }
                else
                {
                    throw new InvalidOperationException($"Posting selesai namun nomor dokumen SAP tidak terbaca di status bar: '{msgText}'");
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = GetFullErrorMessage(ex);
            }
            finally
            {
                ReleaseCom(session);
                ReleaseCom(connection);
                ReleaseCom(sapGuiApp);
                ReleaseCom(sapRotObj);
                ReleaseCom(rotWrapper);
            }

            return result;
        }, ct);
    }

    private static string ToSapDate(string ymd)
    {
        if (DateTime.TryParseExact(ymd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("dd.MM.yyyy");
        if (DateTime.TryParse(ymd, out var dt2))
            return dt2.ToString("dd.MM.yyyy");
        return DateTime.Today.ToString("dd.MM.yyyy");
    }

    private static string FormatSapAmount(decimal value)
    {
        return Math.Round(value, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
    }

    private static (string Type, string Text) ReadSapStatusBar(object session, Type sessionType)
    {
        try
        {
            var sbar = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[0]/sbar" });
            if (sbar != null)
            {
                var t = sbar.GetType().InvokeMember("MessageType", System.Reflection.BindingFlags.GetProperty, null, sbar, null)?.ToString() ?? "";
                var txt = sbar.GetType().InvokeMember("Text", System.Reflection.BindingFlags.GetProperty, null, sbar, null)?.ToString() ?? "";
                return (t.Trim().ToUpperInvariant(), txt.Trim());
            }
        }
        catch { }
        return ("", "");
    }

    private static void ThrowIfSapStatusBarError(object session, Type sessionType, string stage)
    {
        var (msgType, msgText) = ReadSapStatusBar(session, sessionType);
        if (msgType is "E" or "A")
        {
            throw new InvalidOperationException($"Error SAP pada {stage}: {msgText}");
        }
    }

    private static void TrySelectMenu(object session, Type sessionType, string elementId)
    {
        try
        {
            var elem = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { elementId });
            elem?.GetType().InvokeMember("Select", System.Reflection.BindingFlags.InvokeMethod, null, elem, null);
        }
        catch { }
    }

    private static string? FindSapLogonPath()
    {
        var candidates = new[]
        {
            @"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplogon.exe",
            @"C:\Program Files\SAP\FrontEnd\SAPgui\saplogon.exe",
            @"C:\Program Files (x86)\SAP\FrontEnd\SAPgui\saplgpad.exe",
            @"C:\Program Files\SAP\FrontEnd\SAPgui\saplgpad.exe"
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static void HandleMultiLogonPopupIfAny(object session, Type sessionType)
    {
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var popup = sessionType.InvokeMember("FindById", System.Reflection.BindingFlags.InvokeMethod, null, session, new object[] { "wnd[1]" });
                if (popup == null) break;

                // Pilih opsi 1: "Continue with this logon and end any other logons in the system."
                TrySelectRadio(session, sessionType, "wnd[1]/usr/radMULTI_LOGON_OPT1");
                TryPressButton(session, sessionType, "wnd[1]/tbar[0]/btn[0]");
                Thread.Sleep(1200);
            }
        }
        catch { }
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj != null && Marshal.IsComObject(comObj))
        {
            try
            {
                Marshal.FinalReleaseComObject(comObj);
            }
            catch { }
        }
    }
}


