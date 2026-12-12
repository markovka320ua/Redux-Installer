using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    public partial class SettingsView : UserControl
    {
        private static readonly long[] SpeedOptionsMb = { 0, 1, 2, 5, 10 };

        private readonly SettingsService _settings = SettingsService.Instance;

        public SettingsView()
        {
            InitializeComponent();
            BuildSwatches();
            BuildLanguages();
            BuildSpeeds();

            UpdatesToggle.IsChecked = _settings.CheckUpdatesOnStart;
            TrayToggle.IsChecked = _settings.MinimizeToTray;

            var elevated = IsElevated();
            AdminText.Text = L.T(elevated ? "SettingsAdminOn" : "SettingsAdminText");
            AdminButton.IsEnabled = !elevated;

            Loaded += (_, _) =>
            {
                AppState.Instance.Changed += OnStateChanged;
                RenderGame();
            };
            Unloaded += (_, _) => AppState.Instance.Changed -= OnStateChanged;
        }

        private void OnStateChanged(object? sender, EventArgs e) => RenderGame();

        private void RenderGame()
        {
            var state = AppState.Instance;
            var path = _settings.GetGtaVPath();

            PathText.Text = string.IsNullOrWhiteSpace(path) ? L.T("SettingsGamePathNone") : path;
            PathText.ToolTip = path;
            PathDot.Fill = Ui.Res<Brush>(state.IsGameFound ? "SuccessBrush" : "WarningBrush");
            PathChipText.Text = state.IsGameFound ? state.PlatformName : L.T("TileGameMissing");
            OpenGameButton.Visibility = state.IsGameFound ? Visibility.Visible : Visibility.Collapsed;
        }

        #region Appearance

        private void BuildSwatches()
        {
            var current = _settings.GetAccentTheme();
            foreach (var theme in ThemeService.Themes)
            {
                var swatch = new RadioButton
                {
                    Style = Ui.Res<Style>("Swatch"),
                    Background = theme.Preview,
                    Tag = theme.Id,
                    IsChecked = string.Equals(theme.Id, current, StringComparison.OrdinalIgnoreCase),
                    ToolTip = L.T("Theme_" + theme.Id)
                };
                swatch.Click += (_, _) =>
                {
                    ThemeService.Apply(theme.Id);
                    _settings.SetAccentTheme(theme.Id);
                };
                Swatches.Children.Add(swatch);
            }
        }

        private void BuildLanguages()
        {
            var current = LocalizationService.Instance.CurrentLanguage;
            foreach (var (code, name) in LocalizationService.Languages)
            {
                var item = new RadioButton
                {
                    Style = Ui.Res<Style>("SegmentItem"),
                    GroupName = "Language",
                    Content = name,
                    IsChecked = code == current
                };
                item.Click += (_, _) =>
                {
                    if (LocalizationService.Instance.CurrentLanguage == code) return;
                    _settings.SetLanguage(code);
                    LocalizationService.Instance.SetLanguage(code); // the shell re-creates this page
                };
                Languages.Children.Add(item);
            }
        }

        #endregion

        #region Behavior

        private void BuildSpeeds()
        {
            var currentMb = _settings.GetSpeedLimit() / (1024 * 1024);
            var selected = SpeedOptionsMb.Contains(currentMb) ? currentMb : 0;

            foreach (var mb in SpeedOptionsMb)
            {
                var item = new RadioButton
                {
                    Style = Ui.Res<Style>("SegmentItem"),
                    GroupName = "Speed",
                    Padding = new Thickness(13, 0, 13, 0),
                    Content = mb == 0 ? L.T("SpeedUnlimited") : L.F("SpeedMb", mb),
                    IsChecked = mb == selected
                };
                item.Click += (_, _) => _settings.SetSpeedLimit(mb * 1024 * 1024);
                Speeds.Children.Add(item);
            }
        }

        private void UpdatesToggle_Click(object sender, RoutedEventArgs e) => _settings.CheckUpdatesOnStart = UpdatesToggle.IsChecked == true;

        private void TrayToggle_Click(object sender, RoutedEventArgs e) => _settings.MinimizeToTray = TrayToggle.IsChecked == true;

        #endregion

        #region Game folder

        private async void Browse_Click(object sender, RoutedEventArgs e) => await GameFolderActions.BrowseAsync();

        private async void Detect_Click(object sender, RoutedEventArgs e)
        {
            DetectButton.IsEnabled = false;
            try
            {
                await GameFolderActions.AutoDetectAsync();
            }
            finally
            {
                DetectButton.IsEnabled = true;
            }
        }

        private void OpenGame_Click(object sender, RoutedEventArgs e) => GameFolderActions.OpenFolder(_settings.GetGtaVPath());

        #endregion

        #region Maintenance

        private void Logs_Click(object sender, RoutedEventArgs e) => LoggingService.Instance.OpenLogDirectory();

        private async void ClearCache_Click(object sender, RoutedEventArgs e)
        {
            var freed = await Task.Run(() => ReduxCatalogService.Instance.ClearCache());
            NotificationService.Instance.ShowSuccess(L.T("SettingsCacheDone"), L.F("SettingsCacheFreed", Fmt.Bytes(freed)));
        }

        private async void Admin_Click(object sender, RoutedEventArgs e)
        {
            if (InstallCoordinator.Instance.IsBusy)
            {
                await NotificationService.Instance.AlertAsync(L.T("CloseBusyTitle"), L.T("SettingsAdminBusy"), NotificationType.Warning);
                return;
            }

            InstallCoordinator.RestartElevated();
        }

        private static bool IsElevated()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        #endregion
    }
}
