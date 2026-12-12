using System.ComponentModel;
using System.Reflection;
using System.Text.Json;

namespace ReduxInstaller.Services
{
    /// <summary>
    /// Strings are embedded in the EXE (Resources/Localization/&lt;culture&gt;/strings.json).
    /// The indexer raises change notifications, so every {Loc Key} binding in XAML
    /// switches language instantly without restarting the app.
    /// </summary>
    public sealed class LocalizationService : INotifyPropertyChanged
    {
        public const string FallbackLanguage = "en-US";

        public static readonly (string Code, string Name)[] Languages =
        {
            ("uk-UA", "Українська"),
            ("en-US", "English"),
            ("ru-RU", "Русский")
        };

        private Dictionary<string, string> _strings = new();
        private readonly Dictionary<string, string> _fallback;

        public static LocalizationService Instance { get; } = new();

        public event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler? LanguageChanged;

        public string CurrentLanguage { get; private set; }

        private LocalizationService()
        {
            _fallback = Load(FallbackLanguage);
            CurrentLanguage = Normalize(SettingsService.Instance.GetLanguage());
            _strings = CurrentLanguage == FallbackLanguage ? _fallback : Load(CurrentLanguage);
        }

        public string this[string key] => GetString(key);

        public string GetString(string key)
        {
            if (_strings.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value)) return value;
            if (_fallback.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback)) return fallback;
            return key;
        }

        public string Format(string key, params object?[] args)
        {
            try
            {
                return string.Format(GetString(key), args);
            }
            catch (FormatException)
            {
                return GetString(key);
            }
        }

        public void SetLanguage(string languageCode)
        {
            var code = Normalize(languageCode);
            if (code == CurrentLanguage) return;

            CurrentLanguage = code;
            _strings = code == FallbackLanguage ? _fallback : Load(code);

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        private static string Normalize(string? code)
        {
            foreach (var (known, _) in Languages)
            {
                if (string.Equals(known, code, StringComparison.OrdinalIgnoreCase)) return known;
            }
            return "uk-UA";
        }

        private static Dictionary<string, string> Load(string cultureName)
        {
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                var suffix = $".{cultureName.Replace('-', '_')}.strings.json";
                var altSuffix = $".{cultureName}.strings.json";
                var resourceName = assembly.GetManifestResourceNames().FirstOrDefault(n =>
                    n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    n.EndsWith(altSuffix, StringComparison.OrdinalIgnoreCase));

                if (resourceName != null)
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream != null)
                    {
                        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
                        if (parsed != null) return parsed;
                    }
                }

                LoggingService.Instance.Warning($"Localization resource not found for '{cultureName}'");
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error($"Failed to load localization '{cultureName}'", ex);
            }

            return new Dictionary<string, string>();
        }
    }
}
