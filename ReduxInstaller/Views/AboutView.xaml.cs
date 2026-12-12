using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    public partial class AboutView : UserControl
    {
        private const string TelegramUrl = "https://t.me/markovka320";

        private readonly UpdateService _updates = UpdateService.Instance;
        private UpdateCheckResult? _result;
        private bool _working;

        public AboutView()
        {
            InitializeComponent();
            VersionText.Text = "v" + _updates.GetCurrentVersion();
            _result = _updates.LastResult;
            Render();
        }

        private void Render()
        {
            UpdateProgress.Visibility = Visibility.Collapsed;
            ReleaseButton.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = !_working;

            if (_result == null)
            {
                SetStatus("IconRefresh", "AccentTextBrush", "AccentSoftBrush", L.T("AboutUpdateIdleTitle"), L.T("AboutUpdateIdleText"));
                SetUpdateButton("BtnSecondary", "IconRefresh", L.T("AboutUpdateCheck"));
            }
            else if (_result.Failed)
            {
                SetStatus("IconAlert", "WarningBrush", "WarningSoftBrush", L.T("AboutUpdateFailedTitle"), L.T("AboutUpdateFailedText"));
                SetUpdateButton("BtnSecondary", "IconRefresh", L.T("AboutUpdateCheck"));
            }
            else if (_result.HasUpdate)
            {
                SetStatus("IconSparkle", "AccentTextBrush", "AccentSoftBrush",
                    L.F("AboutUpdateAvailableTitle", _result.LatestVersion),
                    _result.DownloadUrl != null && _result.AssetSize > 0
                        ? L.F("AboutUpdateAvailableText", Fmt.Bytes(_result.AssetSize))
                        : L.T("AboutUpdateManualText"));
                SetUpdateButton("BtnPrimary", "IconDownload", L.T("AboutUpdateInstall"));
                ReleaseButton.Visibility = _result.ReleasePageUrl != null ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                SetStatus("IconCheckCircle", "SuccessBrush", "SuccessSoftBrush", L.T("AboutUpdateLatestTitle"),
                    L.F("AboutUpdateLatestText", _result.CurrentVersion));
                SetUpdateButton("BtnSecondary", "IconRefresh", L.T("AboutUpdateCheck"));
            }
        }

        private void SetStatus(string iconKey, string brushKey, string softKey, string title, string text)
        {
            UpdateIcon.Data = Ui.Res<Geometry>(iconKey);
            UpdateIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brushKey);
            UpdateTile.SetResourceReference(Border.BackgroundProperty, softKey);
            UpdateTitle.Text = title;
            UpdateText.Text = text;
        }

        private void SetUpdateButton(string styleKey, string iconKey, string text)
        {
            UpdateButton.Style = Ui.Res<Style>(styleKey);
            UpdateButton.Content = text;
            Ui.SetIcon(UpdateButton, Ui.Res<Geometry>(iconKey));
        }

        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            if (_working) return;

            if (_result is { HasUpdate: true, Failed: false })
            {
                await InstallUpdateAsync(_result);
                return;
            }

            _working = true;
            UpdateButton.IsEnabled = false;
            UpdateTitle.Text = L.T("AboutUpdateChecking");
            UpdateText.Text = "";
            try
            {
                _result = await _updates.CheckForUpdatesAsync();
            }
            finally
            {
                _working = false;
                Render();
            }
        }

        private async Task InstallUpdateAsync(UpdateCheckResult update)
        {
            if (InstallCoordinator.Instance.IsBusy)
            {
                await NotificationService.Instance.AlertAsync(L.T("CloseBusyTitle"), L.T("SettingsAdminBusy"), NotificationType.Warning);
                return;
            }

            if (update.DownloadUrl == null)
            {
                GameFolderActions.OpenUrl(update.ReleasePageUrl ?? UpdateService.RepositoryUrl);
                return;
            }

            _working = true;
            UpdateButton.IsEnabled = false;
            UpdateProgress.Visibility = Visibility.Visible;
            UpdateProgress.Value = 0;
            UpdateTitle.Text = L.F("AboutUpdateDownloading", update.LatestVersion);
            UpdateText.Text = L.T("AboutUpdateDownloadingText");

            var applied = false;
            try
            {
                var progress = new Progress<double>(value => UpdateProgress.Value = value);
                applied = await _updates.DownloadAndApplyAsync(update, progress);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Update failed", ex);
            }

            if (applied) return; // the app is restarting

            _working = false;
            Render();
            NotificationService.Instance.ShowWarning(L.T("AboutUpdateApplyFailedTitle"), L.T("AboutUpdateApplyFailedText"));
            GameFolderActions.OpenUrl(update.ReleasePageUrl ?? UpdateService.RepositoryUrl);
        }

        private void Release_Click(object sender, RoutedEventArgs e)
            => GameFolderActions.OpenUrl(_result?.ReleasePageUrl ?? UpdateService.RepositoryUrl);

        private void Telegram_Click(object sender, RoutedEventArgs e) => GameFolderActions.OpenUrl(TelegramUrl);

        private void GitHub_Click(object sender, RoutedEventArgs e) => GameFolderActions.OpenUrl(UpdateService.RepositoryUrl);
    }
}
