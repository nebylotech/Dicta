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

    private sealed record Manifest(string Version, string Url, string Sha256);

    // Only HTTPS downloads from GitHub are accepted.
    private static bool IsTrustedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host == "github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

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
                root.GetProperty(archKey).GetString() ?? "",
                root.GetProperty(archKey + "_sha256").GetString() ?? "");

            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            if (!Version.TryParse(manifest.Version, out var latest) || latest <= current || string.IsNullOrEmpty(manifest.Url))
                return false;
            if (!IsTrustedUrl(manifest.Url) || manifest.Sha256.Length != 64)
            {
                AppLog.Write("Warn", "Update rejected: untrusted URL or missing SHA-256.");
                return false;
            }

            AppLog.Write("Update", $"New version {latest} available (current {current}); downloading...");

            // User-private folder (not the shared %TEMP%) so other local processes can't swap the file.
            var updateDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dicta", "updates");
            Directory.CreateDirectory(updateDir);
            var setupPath = Path.Combine(updateDir, $"Dicta-Setup-{latest}.exe");
            await using (var net = await http.GetStreamAsync(manifest.Url, ct))
            await using (var file = File.Create(setupPath))
                await net.CopyToAsync(file, ct);

            var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(setupPath)));
            if (!actual.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(setupPath);
                AppLog.Write("Warn", "Update rejected: SHA-256 mismatch.");
                return false;
            }

            // Wait until the user is not dictating, then hand over to the installer.
            while (!isIdle()) await Task.Delay(2000, ct);

            // Re-verify right before launch (the file may have been touched while waiting).
            actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(setupPath)));
            if (!actual.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase)) return false;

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
