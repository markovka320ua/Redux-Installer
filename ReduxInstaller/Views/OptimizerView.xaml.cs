using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    public partial class OptimizerView : UserControl
    {
        private readonly FpsOptimizerService _optimizer = FpsOptimizerService.Instance;

        public OptimizerView()
        {
            InitializeComponent();
            Loaded += (_, _) => Render();
        }

        private void Render()
        {
            var files = _optimizer.FindSettingsFiles();
            var found = files.Count > 0;
            var hasBackup = found && _optimizer.HasBackup();

            StatusIcon.Data = Ui.Res<Geometry>(found ? "IconCheckCircle" : "IconAlert");
            StatusIcon.Fill = Ui.Res<Brush>(found ? "SuccessBrush" : "WarningBrush");
            StatusTile.Background = Ui.Res<Brush>(found ? "SuccessSoftBrush" : "WarningSoftBrush");
            StatusTitle.Text = L.T(found ? "OptimizerFoundTitle" : "OptimizerMissingTitle");
            StatusText.Text = found ? string.Join("   ·   ", files.Select(Shorten)) : L.T("OptimizerMissingText");

            MaxButton.IsEnabled = found;
            BalancedButton.IsEnabled = found;
            RestoreButton.IsEnabled = hasBackup;
            RestoreText.Text = L.T(hasBackup ? "RestoreSettingsReady" : "RestoreSettingsNone");
        }

        /// <summary>…\Documents\Rockstar Games\GTA V\settings.xml → Rockstar Games\GTA V\settings.xml</summary>
        private static string Shorten(string path)
        {
            var parts = path.Split(Path.DirectorySeparatorChar);
            return parts.Length <= 3 ? path : string.Join(Path.DirectorySeparatorChar, parts[^3..]);
        }

        private async void ApplyMax_Click(object sender, RoutedEventArgs e) => await ApplyAsync(FpsPreset.MaxFps, "PresetMaxTitle");

        private async void ApplyBalanced_Click(object sender, RoutedEventArgs e) => await ApplyAsync(FpsPreset.Balanced, "PresetBalancedTitle");

        private async Task ApplyAsync(FpsPreset preset, string nameKey)
        {
            if (new GtaVService().IsGameRunning())
            {
                await NotificationService.Instance.AlertAsync(L.T("GameRunningTitle"), L.T("GameRunningMessage"), NotificationType.Warning);
                return;
            }

            SetBusy(true);
            try
            {
                var result = await Task.Run(() => _optimizer.Apply(preset));
                if (result.FilesChanged == 0)
                {
                    NotificationService.Instance.ShowInfo(L.T("PresetNothingTitle"), L.T("PresetNothingText"));
                }
                else
                {
                    NotificationService.Instance.ShowSuccess(
                        L.F("PresetAppliedTitle", L.T(nameKey)),
                        L.F("PresetAppliedText", result.ValuesChanged));
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to apply the preset", ex);
                NotificationService.Instance.ShowError(L.T("PresetFailedTitle"), ex.Message);
            }
            finally
            {
                SetBusy(false);
                Render();
            }
        }

        private async void Restore_Click(object sender, RoutedEventArgs e)
        {
            if (new GtaVService().IsGameRunning())
            {
                await NotificationService.Instance.AlertAsync(L.T("GameRunningTitle"), L.T("GameRunningMessage"), NotificationType.Warning);
                return;
            }

            SetBusy(true);
            try
            {
                var restored = await Task.Run(() => _optimizer.Restore());
                if (restored > 0) NotificationService.Instance.ShowSuccess(L.T("RestoreSettingsDone"));
                else NotificationService.Instance.ShowInfo(L.T("RestoreSettingsNone"));
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to restore the settings", ex);
                NotificationService.Instance.ShowError(L.T("PresetFailedTitle"), ex.Message);
            }
            finally
            {
                SetBusy(false);
                Render();
            }
        }

        private void SetBusy(bool busy)
        {
            MaxButton.IsEnabled = !busy;
            BalancedButton.IsEnabled = !busy;
            RestoreButton.IsEnabled = !busy;
        }
    }
}
