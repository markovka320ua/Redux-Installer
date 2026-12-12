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

        private readonly Dictionary<string, Slider> _sliders = new(StringComparer.OrdinalIgnoreCase);

        public OptimizerView()
        {
            InitializeComponent();
            BuildCustomOptions();
            Loaded += async (_, _) =>
            {
                Render();
                await RenderCacheAsync();
            };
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
            CustomApplyButton.IsEnabled = found;
            CustomFromGameButton.IsEnabled = found;
        }

        #region Custom preset

        /// <summary>One slider per option; the starting point is the saved preset, then the game, then "Balanced".</summary>
        private void BuildCustomOptions()
        {
            var saved = SettingsService.Instance.CustomFpsPreset;
            var current = saved == null ? _optimizer.ReadCurrent() : null;
            var balanced = FpsOptimizerService.GetPresetValues(FpsPreset.Balanced);

            foreach (var option in FpsOptimizerService.CustomOptions)
            {
                balanced.TryGetValue(option.Key, out var balancedValue);
                var fallback = FpsOptimizerService.IndexOfValue(option, balancedValue, option.Values.Length / 2);

                string? start = null;
                if (saved != null) saved.TryGetValue(option.Key, out start);
                else current?.TryGetValue(option.Key, out start);

                var valueText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
                valueText.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");

                var slider = new Slider
                {
                    Style = Ui.Res<Style>("Slider"),
                    Minimum = 0,
                    Maximum = option.Values.Length - 1,
                    TickFrequency = 1,
                    IsSnapToTickEnabled = true,
                    SmallChange = 1,
                    LargeChange = 1,
                    Margin = new Thickness(0, 5, 0, 0)
                };
                slider.ValueChanged += (_, _) => valueText.Text = Describe(option, (int)slider.Value);
                slider.Value = FpsOptimizerService.IndexOfValue(option, start, fallback);
                valueText.Text = Describe(option, (int)slider.Value);
                _sliders[option.Key] = slider;

                var header = new Grid();
                header.Children.Add(new TextBlock { Text = L.T(option.LabelKey), FontSize = 13, FontWeight = FontWeights.SemiBold });
                header.Children.Add(valueText);

                var row = new StackPanel { Margin = new Thickness(12, 0, 12, 16) };
                row.Children.Add(header);
                row.Children.Add(slider);
                CustomOptions.Children.Add(row);
            }
        }

        private static string Describe(FpsOption option, int index)
        {
            var label = option.ValueLabels[Math.Clamp(index, 0, option.ValueLabels.Length - 1)];
            return label.StartsWith("Level", StringComparison.Ordinal) ? L.T(label) : label;
        }

        private Dictionary<string, string> ReadSliders()
        {
            var chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in FpsOptimizerService.CustomOptions)
            {
                var index = Math.Clamp((int)_sliders[option.Key].Value, 0, option.Values.Length - 1);
                chosen[option.Key] = option.Values[index];
            }

            return chosen;
        }

        private void SetSliders(IReadOnlyDictionary<string, string> values)
        {
            foreach (var option in FpsOptimizerService.CustomOptions)
            {
                var slider = _sliders[option.Key];
                values.TryGetValue(option.Key, out var value);
                slider.Value = FpsOptimizerService.IndexOfValue(option, value, (int)slider.Value);
            }
        }

        private void CustomToggle_Click(object sender, RoutedEventArgs e)
        {
            var open = CustomBody.Visibility != Visibility.Visible;
            CustomBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            CustomToggle.Content = L.T(open ? "CustomPresetClose" : "CustomPresetOpen");
            if (open) Motion.SlideIn(CustomBody, 8, 220);
        }

        internal void OpenCustomForTest()
        {
            if (CustomBody.Visibility != Visibility.Visible) CustomToggle_Click(this, new RoutedEventArgs());
            Dispatcher.BeginInvoke(() => CacheButton.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void CustomFromMax_Click(object sender, RoutedEventArgs e) => SetSliders(FpsOptimizerService.GetPresetValues(FpsPreset.MaxFps));

        private void CustomFromBalanced_Click(object sender, RoutedEventArgs e) => SetSliders(FpsOptimizerService.GetPresetValues(FpsPreset.Balanced));

        private void CustomFromGame_Click(object sender, RoutedEventArgs e)
        {
            var current = _optimizer.ReadCurrent();
            if (current.Count == 0)
            {
                NotificationService.Instance.ShowInfo(L.T("OptimizerMissingTitle"), L.T("OptimizerMissingText"));
                return;
            }

            SetSliders(current);
        }

        private async void CustomApply_Click(object sender, RoutedEventArgs e)
        {
            var chosen = ReadSliders();
            SettingsService.Instance.CustomFpsPreset = chosen;
            await ApplyAsync(() => _optimizer.ApplyCustom(chosen), "CustomPresetTitle");
        }

        #endregion

        #region Shader cache

        private async Task RenderCacheAsync()
        {
            try
            {
                var scan = await Task.Run(() => GameCacheService.Instance.Scan());
                CacheButton.IsEnabled = scan.Files > 0;
                CacheText.Text = scan.Files > 0 ? L.F("CacheFound", Fmt.Bytes(scan.Bytes)) : L.T("CacheEmpty");
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Shader cache scan failed", ex);
                CacheButton.IsEnabled = false;
                CacheText.Text = L.T("CacheEmpty");
            }
        }

        private async void CleanCache_Click(object sender, RoutedEventArgs e)
        {
            if (new GtaVService().IsGameRunning())
            {
                await NotificationService.Instance.AlertAsync(L.T("GameRunningTitle"), L.T("GameRunningMessage"), NotificationType.Warning);
                return;
            }

            var confirmed = await NotificationService.Instance.ConfirmAsync(
                L.T("CacheConfirmTitle"), L.T("CacheConfirmMessage"), L.T("CacheButton"), type: NotificationType.Info);
            if (!confirmed) return;

            CacheButton.IsEnabled = false;
            try
            {
                var result = await Task.Run(() => GameCacheService.Instance.Clean());
                var message = L.F("CacheDoneText", Fmt.Bytes(result.FreedBytes));
                if (result.Skipped > 0) message += " " + L.F("CacheSkippedNote", result.Skipped);
                NotificationService.Instance.ShowSuccess(L.T("CacheDoneTitle"), message);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to clean the shader cache", ex);
                NotificationService.Instance.ShowError(L.T("PresetFailedTitle"), ex.Message);
            }

            await RenderCacheAsync();
        }

        #endregion

        /// <summary>…\Documents\Rockstar Games\GTA V\settings.xml → Rockstar Games\GTA V\settings.xml</summary>
        private static string Shorten(string path)
        {
            var parts = path.Split(Path.DirectorySeparatorChar);
            return parts.Length <= 3 ? path : string.Join(Path.DirectorySeparatorChar, parts[^3..]);
        }

        private async void ApplyMax_Click(object sender, RoutedEventArgs e) => await ApplyAsync(() => _optimizer.Apply(FpsPreset.MaxFps), "PresetMaxTitle");

        private async void ApplyBalanced_Click(object sender, RoutedEventArgs e) => await ApplyAsync(() => _optimizer.Apply(FpsPreset.Balanced), "PresetBalancedTitle");

        private async Task ApplyAsync(Func<FpsOptimizeResult> apply, string nameKey)
        {
            if (new GtaVService().IsGameRunning())
            {
                await NotificationService.Instance.AlertAsync(L.T("GameRunningTitle"), L.T("GameRunningMessage"), NotificationType.Warning);
                return;
            }

            SetBusy(true);
            try
            {
                var result = await Task.Run(apply);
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
            CustomApplyButton.IsEnabled = !busy;
            RestoreButton.IsEnabled = !busy;
        }
    }
}
