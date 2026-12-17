using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    public partial class ManageView : UserControl
    {
        private readonly InstallCoordinator _coordinator = InstallCoordinator.Instance;

        public ManageView()
        {
            InitializeComponent();

            Loaded += async (_, _) =>
            {
                AppState.Instance.Changed += OnStateChanged;
                _coordinator.PropertyChanged += OnCoordinatorChanged;
                Render();
                await AppState.Instance.RefreshAsync(); // health is cheap: always show fresh data on this page
            };
            Unloaded += (_, _) =>
            {
                AppState.Instance.Changed -= OnStateChanged;
                _coordinator.PropertyChanged -= OnCoordinatorChanged;
            };
        }

        private bool _repairRequested;

        private void OnStateChanged(object? sender, EventArgs e) => Render();

        private void OnCoordinatorChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(InstallCoordinator.Stage)) return;

            if (_repairRequested && _coordinator.IsBusy)
            {
                // The repair really started: its progress card lives on the Install page.
                _repairRequested = false;
                Nav.Go(PageId.Install);
                return;
            }

            Render();
        }

        private void Render()
        {
            var state = AppState.Instance;
            var manifest = state.Manifest;
            var removing = _coordinator.Stage == OperationStage.Removing;

            Operation.Visibility = Vis(removing);
            InstalledPanel.Visibility = Vis(manifest != null && !removing);
            EmptyCard.Visibility = Vis(manifest == null && !removing);
            RemoveButton.IsEnabled = !_coordinator.IsBusy;
            PartsButton.IsEnabled = !_coordinator.IsBusy;

            if (manifest != null)
            {
                var package = manifest.LatestPackage;
                var mixed = manifest.PackageNames.Count > 1;
                PackageName.Text = manifest.DisplayName;

                var meta = new List<string>();
                if (!mixed && !string.IsNullOrWhiteSpace(package?.Version)) meta.Add(package!.Version!);
                if (package != null) meta.Add(L.F("ManageInstalledOn", package.InstalledAtUtc.ToLocalTime().ToString("g")));
                if (state.IsGameFound) meta.Add(state.PlatformName);
                PackageMeta.Text = string.Join("  ·  ", meta);

                StatReplaced.Text = manifest.ReplacedCount.ToString("N0");
                StatAdded.Text = manifest.AddedCount.ToString("N0");
                StatSize.Text = Fmt.Bytes(manifest.TotalBytes);
                StatBackup.Text = Fmt.Bytes(state.BackupBytes);

                var parts = ModParts.PartsOf(manifest.Files.Select(f => f.Path));
                if (mixed)
                {
                    // Mixed install: say which mod every part comes from.
                    PartsText.Text = string.Join("  ·  ", manifest.Files
                        .GroupBy(manifest.OwnerOf, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Key.Length > 0)
                        .Select(g => L.F("PartsCardOwner", g.Key, string.Join(", ", ModParts.PartsOf(g.Select(f => f.Path)).Select(id => L.T("Part_" + id))))));
                }
                else
                {
                    PartsText.Text = L.F("PartsCardText", string.Join(", ", parts.Select(id => L.T("Part_" + id))));
                }

                RenderHealth(state.Health);
                RenderLayers(manifest);
            }

            RenderHistory();
        }

        private void RenderHealth(InstallHealth? health)
        {
            string icon, brush, soft, title, text;

            if (health == null || health.IsHealthy)
            {
                (icon, brush, soft) = ("IconCheckCircle", "SuccessBrush", "SuccessSoftBrush");
                title = L.T("HealthOkTitle");
                text = L.F("HealthOkText", health?.Total ?? 0);
            }
            else if (health.Missing > 0)
            {
                (icon, brush, soft) = ("IconAlert", "DangerBrush", "DangerSoftBrush");
                title = L.T("HealthMissingTitle");
                text = L.F("HealthMissingText", health.Missing, health.Changed);
            }
            else
            {
                (icon, brush, soft) = ("IconAlert", "WarningBrush", "WarningSoftBrush");
                title = L.T("HealthChangedTitle");
                text = L.F("HealthChangedText", health.Changed);
            }

            HealthIcon.Data = Ui.Res<Geometry>(icon);
            HealthIcon.Fill = Ui.Res<Brush>(brush);
            HealthTile.Background = Ui.Res<Brush>(soft);
            HealthTitle.Text = title;
            HealthText.Text = text;

            // Something is missing or was overwritten (usually by a game update): offer to put it back.
            var damaged = health != null && !health.IsHealthy;
            RepairButton.Visibility = Vis(damaged);
            RepairButton.IsEnabled = !_coordinator.IsBusy;
            if (damaged) HealthText.Text += " " + L.T("HealthRepairHint");
        }

        private void RenderLayers(InstallManifest manifest)
        {
            LayersCard.Visibility = Vis(manifest.Packages.Count > 1);
            LayersList.Children.Clear();
            if (manifest.Packages.Count <= 1) return;

            // With owners on record the row shows what the mod has in the game now: another mod
            // may have replaced some of its parts since it was installed.
            var tracked = manifest.Files.All(f => f.Owner != null);

            for (var i = manifest.Packages.Count - 1; i >= 0; i--)
            {
                var package = manifest.Packages[i];
                var title = string.IsNullOrWhiteSpace(package.Version) ? package.Name : $"{package.Name}  ·  {package.Version}";
                var own = manifest.Files.Where(f => string.Equals(f.Owner, package.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                var files = tracked ? own.Count : package.FileCount;
                var bytes = tracked ? own.Sum(f => f.Size) : package.TotalBytes;
                var sub = $"{package.InstalledAtUtc.ToLocalTime():g}  ·  {L.F("FilesCount", files)}  ·  {Fmt.Bytes(bytes)}";
                LayersList.Children.Add(CreateRow("IconLayers", "AccentTextBrush", "AccentSoftBrush", title, sub));
            }
        }

        private void RenderHistory()
        {
            var entries = HistoryService.Instance.Entries;
            HistoryList.Children.Clear();
            HistoryEmpty.Visibility = Vis(entries.Count == 0);
            ClearHistoryButton.Visibility = Vis(entries.Count > 0);

            foreach (var entry in entries.Take(30))
            {
                var installed = entry.Action == HistoryEntry.Installed;
                var repaired = entry.Action == HistoryEntry.Repaired;
                var name = string.IsNullOrWhiteSpace(entry.Version) ? entry.Name : $"{entry.Name} {entry.Version}";
                var parts = entry.Action == HistoryEntry.PartsChanged;
                var title = L.F(parts ? "HistoryParts" : repaired ? "HistoryRepaired" : installed ? "HistoryInstalled" : "HistoryRemoved", name);
                var sub = $"{entry.TimeUtc.ToLocalTime():g}  ·  {L.F("FilesCount", entry.Files)}  ·  {Fmt.Bytes(entry.Bytes)}";

                HistoryList.Children.Add(
                    parts ? CreateRow("IconTune", "AccentTextBrush", "AccentSoftBrush", title, sub)
                    : repaired ? CreateRow("IconWrench", "SuccessBrush", "SuccessSoftBrush", title, sub)
                    : installed ? CreateRow("IconDownload", "AccentTextBrush", "AccentSoftBrush", title, sub)
                    : CreateRow("IconTrash", "DangerBrush", "DangerSoftBrush", title, sub));
            }
        }

        private static FrameworkElement CreateRow(string iconKey, string brushKey, string softKey, string title, string sub)
        {
            var icon = new System.Windows.Shapes.Path
            {
                Data = Ui.Res<Geometry>(iconKey),
                Stretch = Stretch.Uniform,
                Width = 15,
                Height = 15
            };
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brushKey);

            var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(11), Child = icon };
            tile.SetResourceReference(Border.BackgroundProperty, softKey);

            var text = new StackPanel { Margin = new Thickness(13, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            text.Children.Add(new TextBlock
            {
                Text = sub,
                Style = Ui.Res<Style>("Caption"),
                Margin = new Thickness(0, 2, 0, 0)
            });

            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(tile);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            return row;
        }

        private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        private void OpenCatalog_Click(object sender, RoutedEventArgs e) => Nav.Go(PageId.Install, InstallTab.Catalog);

        private void OpenFolder_Click(object sender, RoutedEventArgs e) => GameFolderActions.OpenFolder(AppState.Instance.GtaPath);

        private async void Play_Click(object sender, RoutedEventArgs e) => await GameFolderActions.LaunchGameAsync();

        private async void Remove_Click(object sender, RoutedEventArgs e) => await _coordinator.RemoveAsync();

        private async void Parts_Click(object sender, RoutedEventArgs e)
        {
            _repairRequested = true; // same as a repair: once it really starts, its progress is on the Install page
            try
            {
                await _coordinator.ChangePartsAsync();
            }
            finally
            {
                _repairRequested = false;
            }
        }

        private async void Repair_Click(object sender, RoutedEventArgs e)
        {
            _repairRequested = true;
            try
            {
                await _coordinator.RepairAsync();
            }
            finally
            {
                _repairRequested = false;
            }
        }

        private async void Recheck_Click(object sender, RoutedEventArgs e)
        {
            RecheckButton.IsEnabled = false;
            try
            {
                await AppState.Instance.RefreshAsync();
                NotificationService.Instance.ShowInfo(L.T("HealthRechecked"));
            }
            finally
            {
                RecheckButton.IsEnabled = true;
            }
        }

        private async void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            var confirmed = await NotificationService.Instance.ConfirmAsync(
                L.T("HistoryClearTitle"), L.T("HistoryClearMessage"), L.T("HistoryClear"), danger: true);
            if (!confirmed) return;

            HistoryService.Instance.Clear();
            RenderHistory();
        }
    }
}
