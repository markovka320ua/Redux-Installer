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
            AutoUpdateToggle.IsChecked = _settings.AutoUpdate;
            AutoUpdateToggle.IsEnabled = _settings.CheckUpdatesOnStart;
            KeepArchivesToggle.IsChecked = _settings.KeepArchives;
            TrayToggle.IsChecked = _settings.MinimizeToTray;

            var elevated = IsElevated();
            AdminText.Text = L.T(elevated ? "SettingsAdminOn" : "SettingsAdminText");
            AdminButton.IsEnabled = !elevated;

            Loaded += (_, _) =>
            {
                AppState.Instance.Changed += OnStateChanged;
                LibraryService.Instance.Changed += OnLibraryChanged;
                RenderGame();
                RenderLibrary();
            };
            Unloaded += (_, _) =>
            {
                AppState.Instance.Changed -= OnStateChanged;
                LibraryService.Instance.Changed -= OnLibraryChanged;
            };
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
            PathChipText.Text = state.IsGameFound ? GameFolderActions.DescribeShort(path!) : L.T("TileGameMissing");

            RenderFolders(path);
        }

        /// <summary>Known copies of the game: click to switch, cross to forget.</summary>
        private void RenderFolders(string? active)
        {
            var folders = _settings.GetGameFolders();
            FoldersPanel.Visibility = folders.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            FoldersList.Children.Clear();
            if (folders.Count <= 1) return;

            foreach (var folder in folders)
            {
                var isActive = string.Equals(folder, active, StringComparison.OrdinalIgnoreCase);

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var dot = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(isActive ? 5.5 : 1.5),
                    VerticalAlignment = VerticalAlignment.Center
                };
                dot.SetResourceReference(Border.BorderBrushProperty, isActive ? "AccentBrush" : "StrokeStrongBrush");
                grid.Children.Add(dot);

                var texts = new StackPanel { Margin = new Thickness(12, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(new TextBlock { Text = GameFolderActions.DescribeShort(folder), FontSize = 13, FontWeight = FontWeights.SemiBold });
                texts.Children.Add(new TextBlock
                {
                    Text = folder,
                    Style = Ui.Res<Style>("Caption"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    Margin = new Thickness(0, 1, 0, 0)
                });
                Grid.SetColumn(texts, 1);
                grid.Children.Add(texts);

                if (!isActive)
                {
                    var forget = new Button
                    {
                        Style = Ui.Res<Style>("BtnIcon"),
                        Width = 30,
                        Height = 30,
                        Background = Brushes.Transparent,
                        ToolTip = L.T("SettingsFolderForget")
                    };
                    Ui.SetIcon(forget, Ui.Res<Geometry>("IconClose"));
                    Ui.SetIconSize(forget, 10);
                    forget.Click += (_, e) =>
                    {
                        e.Handled = true;
                        _settings.RemoveGameFolder(folder);
                        RenderGame();
                    };
                    Grid.SetColumn(forget, 2);
                    grid.Children.Add(forget);
                }

                var row = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(13, 10, 8, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Child = grid
                };
                row.SetResourceReference(Border.BackgroundProperty, isActive ? "AccentSofterBrush" : "FillSubtleBrush");
                row.SetResourceReference(Border.BorderBrushProperty, isActive ? "AccentBorderBrush" : "StrokeBrush");
                row.MouseLeftButtonUp += async (_, _) =>
                {
                    if (!isActive) await GameFolderActions.SwitchAsync(folder);
                };

                FoldersList.Children.Add(row);
            }
        }

        #region Library

        private void OnLibraryChanged(object? sender, EventArgs e) => Dispatcher.Invoke(RenderLibrary);

        private void RenderLibrary()
        {
            var library = LibraryService.Instance;
            var entries = library.Entries;
            LibraryText.Text = entries.Count == 0
                ? library.Folder
                : $"{L.F("SettingsLibrarySize", entries.Count, Fmt.Bytes(entries.Sum(e => e.Size)))}  ·  {library.Folder}";
            LibraryText.ToolTip = library.Folder;
            LibraryClearButton.IsEnabled = entries.Count > 0;
        }

        private void KeepArchivesToggle_Click(object sender, RoutedEventArgs e) => _settings.KeepArchives = KeepArchivesToggle.IsChecked == true;

        private void LibraryFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = L.T("SettingsLibraryFolder") };
            var current = LibraryService.Instance.Folder;
            if (Directory.Exists(current)) dialog.InitialDirectory = current;
            if (dialog.ShowDialog() != true) return;

            _settings.LibraryFolder = dialog.FolderName;
            RenderLibrary();
            NotificationService.Instance.ShowInfo(L.T("SettingsLibraryMovedTitle"), L.T("SettingsLibraryMovedText"));
        }

        private async void LibraryClear_Click(object sender, RoutedEventArgs e)
        {
            var library = LibraryService.Instance;
            var confirmed = await NotificationService.Instance.ConfirmAsync(
                L.T("LibraryClearTitle"),
                L.F("LibraryClearMessage", library.Entries.Count, Fmt.Bytes(library.TotalBytes)),
                L.T("SettingsLibraryClear"),
                danger: true);
            if (!confirmed) return;

            var freed = await Task.Run(() => library.Clear());
            NotificationService.Instance.ShowSuccess(L.T("SettingsCacheDone"), L.F("SettingsCacheFreed", Fmt.Bytes(freed)));
        }

        #endregion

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

        private void UpdatesToggle_Click(object sender, RoutedEventArgs e)
        {
            _settings.CheckUpdatesOnStart = UpdatesToggle.IsChecked == true;
            AutoUpdateToggle.IsEnabled = _settings.CheckUpdatesOnStart;
        }

        private void AutoUpdateToggle_Click(object sender, RoutedEventArgs e) => _settings.AutoUpdate = AutoUpdateToggle.IsChecked == true;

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
