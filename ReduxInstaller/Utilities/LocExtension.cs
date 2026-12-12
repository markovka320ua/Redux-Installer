using System.Windows.Data;
using System.Windows.Markup;
using ReduxInstaller.Services;

namespace ReduxInstaller.Utilities
{
    /// <summary>
    /// {u:Loc Key} — a live binding to the localization indexer: the text updates as soon as the language changes.
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public class LocExtension : MarkupExtension
    {
        public string Key { get; set; }

        public LocExtension(string key)
        {
            Key = key;
        }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            var binding = new Binding($"[{Key}]")
            {
                Source = LocalizationService.Instance,
                Mode = BindingMode.OneWay
            };
            return binding.ProvideValue(serviceProvider);
        }
    }

    /// <summary>Shortcuts for code-behind.</summary>
    public static class L
    {
        public static string T(string key) => LocalizationService.Instance.GetString(key);
        public static string F(string key, params object?[] args) => LocalizationService.Instance.Format(key, args);
    }
}
