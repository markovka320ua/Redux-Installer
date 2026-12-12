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
            _settings.GtaVPath = string.IsNullOrWhiteSpace(path) ? null : path.TrimEnd('\\', '/');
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
    }
}
