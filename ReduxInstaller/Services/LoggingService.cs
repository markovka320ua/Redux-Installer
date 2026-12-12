namespace ReduxInstaller.Services
{
    public enum LogLevel
    {
        Debug,
        Info,
        Warning,
        Error
    }

    public class LoggingService
    {
        private static readonly object Sync = new();
        private readonly string _logDirectory;

        public static LoggingService Instance { get; } = new();

        private LoggingService()
        {
            _logDirectory = AppPaths.Logs;
            CleanOldLogs();
        }

        private void CleanOldLogs()
        {
            try
            {
                foreach (var file in Directory.GetFiles(_logDirectory, "*.log"))
                {
                    if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-14))
                    {
                        try { File.Delete(file); } catch { /* ignore */ }
                    }
                }
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            try
            {
                var logFilePath = Path.Combine(_logDirectory, $"ReduxInstaller_{DateTime.Now:yyyyMMdd}.log");
                var exceptionText = exception != null ? $"{Environment.NewLine}    {exception}" : "";
                var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level.ToString().ToUpperInvariant()}] {message}{exceptionText}{Environment.NewLine}";

                lock (Sync)
                {
                    File.AppendAllText(logFilePath, entry);
                }
            }
            catch
            {
                // Logging must never crash the application
            }
        }

        public void Debug(string message, Exception? exception = null) => Log(LogLevel.Debug, message, exception);
        public void Info(string message, Exception? exception = null) => Log(LogLevel.Info, message, exception);
        public void Warning(string message, Exception? exception = null) => Log(LogLevel.Warning, message, exception);
        public void Error(string message, Exception? exception = null) => Log(LogLevel.Error, message, exception);

        public string GetLogDirectory() => _logDirectory;

        public void OpenLogDirectory()
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"\"{_logDirectory}\"");
            }
            catch (Exception ex)
            {
                Error("Failed to open log directory", ex);
            }
        }
    }
}
