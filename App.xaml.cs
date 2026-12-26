using System.Threading;
using System.Windows;

namespace Dicta;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length > 0)
        {
            var flag = e.Args[0].ToLowerInvariant();
            if (flag == "--install")
            {
                var code = SystemIntegration.Install();
                Shutdown(code);
                return;
            }
            if (flag == "--reset-audio")
            {
                AudioDucker.ResetAllTo100();
                Shutdown(0);
                return;
            }
            if (flag == "--uninstall")
            {
                var code = SystemIntegration.Uninstall();
                Shutdown(code);
                return;
            }
        }

        _singleInstance = new Mutex(true, @"Global\Dicta_VoiceInput_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            AppLog.Write("Lifecycle", "Another Dicta instance is already running; exiting.");
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
        AudioDucker.RecoverFromCrash();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AppLog.Write("Lifecycle", $"Starting Dicta daemon (pid={Environment.ProcessId})");

        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Write("Error", $"Unhandled dispatcher exception: {args.Exception}");
            args.Handled = false;
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        AppLog.Write("Lifecycle", $"Exiting Dicta (code={e.ApplicationExitCode})");
        base.OnExit(e);
    }
}
