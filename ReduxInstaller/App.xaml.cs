using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller
{
    public partial class App : Application
    {
        /// <summary>Passed to the new process when the app restarts itself (update / "run as administrator").</summary>
        public const string RestartArgument = "--restarted";

        private static Mutex? _singleInstance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (!AcquireSingleInstance(e.Args.Contains(RestartArgument)))
            {
                ActivateRunningInstance();
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                LoggingService.Instance.Error("Fatal error", args.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                LoggingService.Instance.Warning("Unobserved task exception", args.Exception);
                args.SetObserved();
            };

            LoggingService.Instance.Info($"Redux Installer {UpdateService.Instance.GetCurrentVersion()} starting");

            // An update downloaded during the previous session: swap the exe before anything is shown.
            if (UpdateService.Instance.TryApplyPendingOnStartup(e.Args.Contains(RestartArgument)))
            {
                Shutdown();
                return;
            }

            ThemeService.Apply(SettingsService.Instance.GetAccentTheme());
            UpdateService.Instance.CleanupAfterUpdate();
            CleanupTemp();

            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        private static bool AcquireSingleInstance(bool isRestart)
        {
            try
            {
                var name = @"Local\ReduxInstaller.SingleInstance";
#if DEBUG
                // Scripted test runs (their own data folder) must not collide with the copy the user has open.
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOTS"))) name += ".Shots";
#endif
                _singleInstance = new Mutex(false, name);
                // After a self-restart the previous process may still be closing: give it a moment.
                return _singleInstance.WaitOne(isRestart ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                return true; // the previous owner is gone; the mutex is ours
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Single-instance check failed", ex);
                return true;
            }
        }

        private static void ActivateRunningInstance()
        {
            try
            {
                using var current = Process.GetCurrentProcess();
                foreach (var process in Process.GetProcessesByName(current.ProcessName))
                {
                    using (process)
                    {
                        if (process.Id == current.Id || process.MainWindowHandle == IntPtr.Zero) continue;
                        ShowWindow(process.MainWindowHandle, 9 /* SW_RESTORE */);
                        SetForegroundWindow(process.MainWindowHandle);
                        return;
                    }
                }
            }
            catch
            {
                // best effort
            }
        }

        private static void CleanupTemp()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(AppPaths.Temp, "redux_*.download"))
                {
                    try { File.Delete(file); }
                    catch { /* in use */ }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Temp cleanup failed", ex);
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LoggingService.Instance.Error("Unhandled UI exception", e.Exception);
            e.Handled = true;

            try
            {
                NotificationService.Instance.ShowError(L.T("ErrorUnexpectedTitle"), e.Exception.Message);
            }
            catch
            {
                // nothing else we can do
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            LoggingService.Instance.Info("Redux Installer closed");
            try { _singleInstance?.ReleaseMutex(); }
            catch { /* not owned */ }
            _singleInstance?.Dispose();
            base.OnExit(e);
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    }
}
