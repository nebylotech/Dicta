using Microsoft.Win32;

namespace Dicta;

internal static class SystemIntegration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Dicta";

    public static int Install(string? exePath = null)
    {
        var targetExe = string.IsNullOrWhiteSpace(exePath)
            ? Environment.ProcessPath
            : exePath;

        if (string.IsNullOrWhiteSpace(targetExe))
        {
            AppLog.Write("Error", "Install failed: cannot resolve executable path.");
            return 1;
        }

        try
        {
            using (var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true))
            {
                runKey.SetValue(RunValueName, $"\"{targetExe}\"", RegistryValueKind.String);
            }
            AppLog.Write("Install", $"Autostart registered: {targetExe}");

            SetDword(@"Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0);
            SetDword(@"Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1);
            SetDword(@"Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1);
            SetDword(@"Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0);
            SetDword(@"Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0);

            AppLog.Write("Install", "Disabled Windows online speech / input personalization.");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Write("Error", $"Install failed: {ex.Message}");
            return 1;
        }
    }

    public static int Uninstall()
    {
        try
        {
            using (var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
            {
                runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            AppLog.Write("Install", "Removed Dicta from Windows autostart.");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Write("Error", $"Uninstall failed: {ex.Message}");
            return 1;
        }
    }

    private static void SetDword(string subKeyPath, string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }
}
