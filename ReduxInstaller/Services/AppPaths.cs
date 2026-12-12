namespace ReduxInstaller.Services
{
    /// <summary>
    /// Central place for every folder the app writes to.
    /// Set the REDUX_INSTALLER_HOME environment variable to relocate all app data (portable / test runs).
    /// </summary>
    public static class AppPaths
    {
        public static string DataDir { get; } = ResolveDataDir();

        public static string Logs => Ensure(Path.Combine(DataDir, "Logs"));
        public static string Cache => Ensure(Path.Combine(DataDir, "Cache"));
        public static string Temp => Ensure(Path.Combine(DataDir, "Temp"));

        public static string SettingsFile => Path.Combine(DataDir, "settings.json");
        public static string HistoryFile => Path.Combine(DataDir, "history.json");

        private static string ResolveDataDir()
        {
            var overrideDir = Environment.GetEnvironmentVariable("REDUX_INSTALLER_HOME");
            var candidates = new[]
            {
                string.IsNullOrWhiteSpace(overrideDir) ? null : overrideDir,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReduxInstaller"),
                Path.Combine(Path.GetTempPath(), "ReduxInstaller")
            };

            foreach (var dir in candidates)
            {
                if (dir == null) continue;
                try
                {
                    Directory.CreateDirectory(dir);
                    return dir;
                }
                catch
                {
                    // try the next candidate
                }
            }

            return Path.GetTempPath();
        }

        private static string Ensure(string dir)
        {
            try { Directory.CreateDirectory(dir); } catch { /* reported by the caller when it writes */ }
            return dir;
        }
    }
}
