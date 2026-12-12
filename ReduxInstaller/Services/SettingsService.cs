using System.Globalization;
using System.Text.Json;

namespace ReduxInstaller.Services
{
    public class AppSettings
    {
        public string? GtaVPath { get; set; }

        /// <summary>null = follow the Windows display language on first start.</summary>
        public string? Language { get; set; }

        public string AccentTheme { get; set; } = "pink";
        public long SpeedLimitBytesPerSecond { get; set; }
        public bool MinimizeToTray { get; set; }
        public bool CheckUpdatesOnStart { get; set; } = true;

        /// <summary>Download new versions in the background and apply them on the next start.</summary>
        public bool AutoUpdate { get; set; } = true;

        /// <summary>Every game folder the user has used (Legacy, Enhanced, …). <see cref="GtaVPath"/> is the active one.</summary>
        public List<string> GameFolders { get; set; } = new();

        /// <summary>Keep downloaded archives so a Redux can be re-installed without downloading it again.</summary>
        public bool KeepArchives { get; set; } = true;

        /// <summary>null = "Library" inside the app data folder.</summary>
        public string? LibraryFolder { get; set; }

        /// <summary>Catalog entries the user has already seen (for the "new" marker).</summary>
        public List<string> SeenMods { get; set; } = new();
        public bool SeenModsInitialized { get; set; }

        /// <summary>The user's own FPS preset: settings.xml element → value.</summary>
        public Dictionary<string, string>? CustomFpsPreset { get; set; }

        public bool OnboardingDone { get; set; }
    }

    public class SettingsService
    {
        private readonly string _settingsFilePath;
        private readonly AppSettings _settings;

        public static SettingsService Instance { get; } = new();

        public AppSettings Settings => _settings;

        public event EventHandler? SettingsChanged;

        private SettingsService()
        {
            _settingsFilePath = AppPaths.SettingsFile;
            _settings = LoadSettings();
        }

        private AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    var json = File.ReadAllText(_settingsFilePath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings != null)
                    {
                        settings.GameFolders ??= new List<string>();
                        settings.SeenMods ??= new List<string>();
                        return settings;
                    }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to load settings", ex);
            }

            return new AppSettings();
        }

        public void SaveSettings()
        {
            try
            {
                var json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_settingsFilePath, json);
                SettingsChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to save settings", ex);
            }
        }

        public string? GetGtaVPath() => _settings.GtaVPath;

        public void SetGtaVPath(string? path)
        {
            _settings.GtaVPath = Normalize(path);
            if (_settings.GtaVPath != null) Remember(_settings.GtaVPath);
            SaveSettings();
        }

        private static string? Normalize(string? path)
            => string.IsNullOrWhiteSpace(path) ? null : path.Trim().TrimEnd('\\', '/');

        private bool Remember(string path)
        {
            if (_settings.GameFolders.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase))) return false;
            _settings.GameFolders.Add(path);
            return true;
        }

        /// <summary>Known game folders, the active one included.</summary>
        public IReadOnlyList<string> GetGameFolders()
        {
            var folders = _settings.GameFolders.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            var active = _settings.GtaVPath;
            if (!string.IsNullOrEmpty(active) && !folders.Any(f => string.Equals(f, active, StringComparison.OrdinalIgnoreCase)))
            {
                folders.Insert(0, active);
            }

            return folders;
        }

        /// <summary>Adds folders to the known list without switching to them.</summary>
        public void AddGameFolders(IEnumerable<string> paths)
        {
            var changed = false;
            foreach (var path in paths)
            {
                var normalized = Normalize(path);
                if (normalized != null) changed |= Remember(normalized);
            }

            if (changed) SaveSettings();
        }

        public void RemoveGameFolder(string path)
        {
            _settings.GameFolders.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(_settings.GtaVPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _settings.GtaVPath = _settings.GameFolders.FirstOrDefault();
            }

            SaveSettings();
        }

        public bool IsGtaVPathSet()
            => !string.IsNullOrEmpty(_settings.GtaVPath) && Directory.Exists(_settings.GtaVPath);

        public string GetLanguage()
        {
            if (!string.IsNullOrWhiteSpace(_settings.Language))
            {
                return _settings.Language!;
            }

            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
            {
                "uk" => "uk-UA",
                "ru" => "ru-RU",
                "en" => "en-US",
                _ => "uk-UA"
            };
        }

        public void SetLanguage(string language)
        {
            _settings.Language = language;
            SaveSettings();
        }

        public string GetAccentTheme() => string.IsNullOrWhiteSpace(_settings.AccentTheme) ? "pink" : _settings.AccentTheme;

        public void SetAccentTheme(string themeId)
        {
            _settings.AccentTheme = themeId;
            SaveSettings();
        }

        public long GetSpeedLimit() => Math.Max(0, _settings.SpeedLimitBytesPerSecond);

        public void SetSpeedLimit(long bytesPerSecond)
        {
            _settings.SpeedLimitBytesPerSecond = Math.Max(0, bytesPerSecond);
            SaveSettings();
        }

        public bool MinimizeToTray
        {
            get => _settings.MinimizeToTray;
            set { _settings.MinimizeToTray = value; SaveSettings(); }
        }

        public bool CheckUpdatesOnStart
        {
            get => _settings.CheckUpdatesOnStart;
            set { _settings.CheckUpdatesOnStart = value; SaveSettings(); }
        }

        public bool AutoUpdate
        {
            get => _settings.AutoUpdate;
            set { _settings.AutoUpdate = value; SaveSettings(); }
        }

        public bool KeepArchives
        {
            get => _settings.KeepArchives;
            set { _settings.KeepArchives = value; SaveSettings(); }
        }

        public string? LibraryFolder
        {
            get => string.IsNullOrWhiteSpace(_settings.LibraryFolder) ? null : _settings.LibraryFolder;
            set { _settings.LibraryFolder = string.IsNullOrWhiteSpace(value) ? null : value; SaveSettings(); }
        }

        public bool OnboardingDone
        {
            get => _settings.OnboardingDone;
            set { _settings.OnboardingDone = value; SaveSettings(); }
        }

        public Dictionary<string, string>? CustomFpsPreset
        {
            get => _settings.CustomFpsPreset;
            set { _settings.CustomFpsPreset = value; SaveSettings(); }
        }
    }
}
