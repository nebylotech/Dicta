using System.IO;
using System.Text;

namespace Dicta;

internal static class AppLog
{
    private static readonly object Sync = new();
    private static readonly string LogDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dicta");

    public static string LogPath { get; } = Path.Combine(LogDirectory, "app.log");

    public static void Write(string tag, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{tag}] {message}{Environment.NewLine}";
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}
