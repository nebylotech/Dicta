using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace Dicta;

/// <summary>
/// Minimal self-updater: reads latest.json ({"version":"x.y.z","x64":"https://.../Dicta-Setup-x64.exe","arm64":"..."}),
/// downloads the installer and runs it silently (/S /R). Disabled while UpdateManifestUrl is empty.
/// The URL can be overridden with the DICTA_UPDATE_URL environment variable.
/// </summary>
internal static class UpdateChecker
{
    private const string UpdateManifestUrl = "https://github.com/nebylotech/dicta/releases/latest/download/latest.json";

    private sealed record Manifest(string Version, string Url);

    public static async Task<bool> CheckAndApplyAsync(Func<bool> isIdle, CancellationToken ct = default)
    {
        var manifestUrl = Environment.GetEnvironmentVariable("DICTA_UPDATE_URL");
        if (string.IsNullOrWhiteSpace(manifestUrl)) manifestUrl = UpdateManifestUrl;
        if (string.IsNullOrWhiteSpace(manifestUrl)) return false;

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Dicta-Updater");

            var json = await http.GetStringAsync(manifestUrl, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var archKey = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                          System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
            var manifest = new Manifest(
                root.GetProperty("version").GetString() ?? "",
                root.GetProperty(archKey).GetString() ?? "");

            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            if (!Version.TryParse(manifest.Version, out var latest) || latest <= current || string.IsNullOrEmpty(manifest.Url))
                return false;

            AppLog.Write("Update", $"New version {latest} available (current {current}); downloading...");

            var setupPath = Path.Combine(Path.GetTempPath(), $"Dicta-Setup-{latest}.exe");
            await using (var net = await http.GetStreamAsync(manifest.Url, ct))
            await using (var file = File.Create(setupPath))
                await net.CopyToAsync(file, ct);

            // Wait until the user is not dictating, then hand over to the installer.
            while (!isIdle()) await Task.Delay(2000, ct);

            AppLog.Write("Update", "Launching silent installer.");
            Process.Start(new ProcessStartInfo(setupPath, "/S /R") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Write("Warn", $"Update check failed: {ex.Message}");
            return false;
        }
    }
}
