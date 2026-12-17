using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    public partial class HomeView : UserControl
    {
        private enum HeroMode
        {
            GameMissing,
            Busy,
            Installed,
            Ready
        }

        private readonly InstallCoordinator _coordinator = InstallCoordinator.Instance;
        private HeroMode _mode;

        public HomeView()
        {
            InitializeComponent();

            Loaded += (_, _) =>
            {
                AppState.Instance.Changed += OnStateChanged;
                _coordinator.PropertyChanged += OnCoordinatorChanged;
                Render();
                Motion.PopIn(HeroLogo, 0.8, 520);
            };
            Unloaded += (_, _) =>
            {
                AppState.Instance.Changed -= OnStateChanged;
                _coordinator.PropertyChanged -= OnCoordinatorChanged;
            };
        }

        private void OnStateChanged(object? sender, EventArgs e) => Render();

        private void OnCoordinatorChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(InstallCoordinator.Stage) or nameof(InstallCoordinator.StatusText)) Render();
        }

        private void Render()
        {
            var state = AppState.Instance;
            var package = state.Manifest?.LatestPackage;

            _mode = !state.IsGameFound ? HeroMode.GameMissing
                : _coordinator.IsBusy ? HeroMode.Busy
                : state.IsReduxInstalled ? HeroMode.Installed
                : HeroMode.Ready;

            switch (_mode)
            {
                case HeroMode.GameMissing:
                    SetChip("WarningBrush", L.T("HeroMissingChip"));
                    HeroTitle.Text = L.T("HeroMissingTitle");
                    HeroText.Text = L.T("HeroMissingText");
                    SetButton(HeroPrimary, "IconSearch", L.T("ActionAutoDetect"));
                    SetButton(HeroSecondary, "IconFolder", L.T("ActionBrowse"));
                    break;

                case HeroMode.Busy:
                    SetChip("InfoBrush", L.T("HeroBusyChip"));
                    HeroTitle.Text = _coordinator.ModName;
                    HeroText.Text = _coordinator.StatusText;
                    SetButton(HeroPrimary, "IconArrowRight", L.T("HeroBusyButton"));
                    HeroSecondary.Visibility = Visibility.Collapsed;
                    break;

                case HeroMode.Installed:
                    SetChip("SuccessBrush", L.T("HeroInstalledChip"));
                    // Parts from several mods (Redux from one, GunPack from another): all of them are named,
                    // and there is no single version to show.
                    var mixed = (state.Manifest?.PackageNames.Count ?? 0) > 1;
                    HeroTitle.Text = state.Manifest?.DisplayName ?? "Redux";
                    var installedOn = (package?.InstalledAtUtc ?? DateTime.UtcNow).ToLocalTime().ToString("d");
                    var fileCount = state.Manifest?.Files.Count ?? 0;
                    HeroText.Text = mixed || string.IsNullOrWhiteSpace(package?.Version)
                        ? L.F("HeroInstalledTextNoVersion", installedOn, fileCount)
                        : L.F("HeroInstalledText", package!.Version, installedOn, fileCount);
                    SetButton(HeroPrimary, "IconPlay", L.T("ActionPlay"));
                    SetButton(HeroSecondary, "IconLayers", L.T("ActionManage"));
                    break;

                default:
                    SetChip("SuccessBrush", L.T("HeroReadyChip"));
                    HeroTitle.Text = L.T("HeroReadyTitle");
                    HeroText.Text = L.T("HeroReadyText");
                    SetButton(HeroPrimary, "IconSparkle", L.T("HeroReadyButton"));
                    SetButton(HeroSecondary, "IconFile", L.T("QuickFile"));
                    break;
            }

            // Tiles
            if (state.IsGameFound)
            {
                TileGameValue.Text = state.PlatformName;
                TileGameSub.Text = state.GtaPath ?? "";
                TileGameSub.ToolTip = state.GtaPath;
                TileDiskValue.Text = L.F("TileDiskFree", Fmt.Bytes(state.FreeBytes));
                TileDiskBar.Value = state.TotalBytes > 0 ? 100.0 * (state.TotalBytes - state.FreeBytes) / state.TotalBytes : 0;
                TileDiskBar.ToolTip = L.F("TileDiskTotal", Fmt.Bytes(state.TotalBytes));
            }
            else
            {
                TileGameValue.Text = L.T("TileGameMissing");
                TileGameSub.Text = L.T("TileGameMissingSub");
                TileGameSub.ToolTip = null;
                TileDiskValue.Text = "—";
                TileDiskBar.Value = 0;
            }

            if (state.IsReduxInstalled)
            {
                TileReduxValue.Text = state.Manifest?.DisplayName ?? "Redux";
                TileReduxSub.Text = state.Manifest!.PackageNames.Count > 1 || string.IsNullOrWhiteSpace(package?.Version)
                    ? L.F("FilesCount", state.Manifest!.Files.Count)
                    : $"{package!.Version} · {L.F("FilesCount", state.Manifest!.Files.Count)}";
                TileBackupValue.Text = L.F("TileBackupCount", state.Manifest.ReplacedCount);
                TileBackupSub.Text = Fmt.Bytes(state.BackupBytes);
            }
            else
            {
                TileReduxValue.Text = L.T("TileReduxNone");
                TileReduxSub.Text = L.T("TileReduxNoneSub");
                TileBackupValue.Text = L.T("TileBackupOn");
                TileBackupSub.Text = L.T("TileBackupOnSub");
            }
        }

        private void SetChip(string brushKey, string text)
        {
            HeroChipDot.Fill = Ui.Res<Brush>(brushKey);
            HeroChipText.Text = text;
        }

        private static void SetButton(Button button, string iconKey, string text)
        {
            button.Visibility = Visibility.Visible;
            button.Content = text;
            Ui.SetIcon(button, Ui.Res<Geometry>(iconKey));
        }

        private async void HeroPrimary_Click(object sender, RoutedEventArgs e)
        {
            switch (_mode)
            {
                case HeroMode.GameMissing:
                    HeroPrimary.IsEnabled = false;
                    try { await GameFolderActions.AutoDetectAsync(); }
                    finally { HeroPrimary.IsEnabled = true; }
                    break;
                case HeroMode.Busy:
                    Nav.Go(_coordinator.Stage == OperationStage.Removing ? PageId.Manage : PageId.Install);
                    break;
                case HeroMode.Installed:
                    await GameFolderActions.LaunchGameAsync();
                    break;
                default:
                    Nav.Go(PageId.Install, InstallTab.Catalog);
                    break;
            }
        }

        private async void HeroSecondary_Click(object sender, RoutedEventArgs e)
        {
            switch (_mode)
            {
                case HeroMode.GameMissing:
                    await GameFolderActions.BrowseAsync();
                    break;
                case HeroMode.Installed:
                    Nav.Go(PageId.Manage);
                    break;
                case HeroMode.Ready:
                    Nav.Go(PageId.Install, InstallTab.File);
                    break;
            }
        }

        private void Quick_Click(object sender, RoutedEventArgs e)
        {
            switch ((sender as Button)?.Tag as string)
            {
                case "catalog": Nav.Go(PageId.Install, InstallTab.Catalog); break;
                case "link": Nav.Go(PageId.Install, InstallTab.Link); break;
                case "file": Nav.Go(PageId.Install, InstallTab.File); break;
                case "optimizer": Nav.Go(PageId.Optimizer); break;
                case "folder":
                    if (AppState.Instance.IsGameFound) GameFolderActions.OpenFolder(AppState.Instance.GtaPath);
                    else Nav.Go(PageId.Settings);
                    break;
            }
        }
    }
}
