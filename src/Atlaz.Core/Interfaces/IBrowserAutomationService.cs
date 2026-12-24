using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public interface IBrowserAutomationService
{
    Task<BrowserActionResult> PlayYouTubeAsync(
        string query,
        string preferredBrowser = "Auto",
        bool fullScreen = false,
        int? volumePercent = null,
        CancellationToken ct = default);

    Task<BrowserActionResult> OpenLoginAndCaptureAsync(
        string url,
        string? username,
        string? password,
        string preferredBrowser = "Auto",
        CancellationToken ct = default);

    Task<BrowserActionResult> ExecuteStepsAsync(
        List<BrowserStep> steps,
        bool visible = true,
        bool fullScreen = false,
        string preferredBrowser = "Auto",
        CancellationToken ct = default);

    Task<BrowserActionResult> CaptureWebcamAsync(
        string preferredBrowser = "Auto",
        CancellationToken ct = default);

    (bool Success, string Message) CloseActiveBrowser();
}
