using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ReduxInstaller.Models;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    public partial class InstallView : UserControl
    {
        private readonly InstallCoordinator _coordinator = InstallCoordinator.Instance;
        private IReadOnlyList<ReduxModItem> _mods = Array.Empty<ReduxModItem>();
        private ReduxModItem? _detail;
        private InstallTab _tab;
        private bool _operationShown;

        public InstallView(InstallTab tab = InstallTab.Catalog)
        {
            InitializeComponent();
            _tab = tab;
            CatalogList.Tag = 1;

            Loaded += async (_, _) =>
            {
                _coordinator.PropertyChanged += OnCoordinatorChanged;
                AppState.Instance.Changed += OnStateChanged;
                SelectTab(_tab);
                UpdateMode(animate: false);
                await LoadCatalogAsync(false);
            };
            Unloaded += (_, _) =>
            {
                _coordinator.PropertyChanged -= OnCoordinatorChanged;
                AppState.Instance.Changed -= OnStateChanged;
            };
            SizeChanged += (_, _) => UpdateColumns();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && DetailLayer.Visibility == Visibility.Visible)
                {
                    CloseDetails();
                    e.Handled = true;
                }
            };
        }

        #region Tabs / mode

        public void SelectTab(InstallTab tab)
        {
            _tab = tab;
            var button = tab switch
            {
                InstallTab.Link => TabLink,
                InstallTab.File => TabFile,
                _ => TabCatalog
            };
            if (button.IsChecked != true) button.IsChecked = true;

            CatalogPanel.Visibility = Vis(tab == InstallTab.Catalog);
            LinkPanel.Visibility = Vis(tab == InstallTab.Link);
            FilePanel.Visibility = Vis(tab == InstallTab.File);

            FrameworkElement shown = tab switch
            {
                InstallTab.Link => LinkPanel,
                InstallTab.File => FilePanel,
                _ => CatalogPanel
            };
            Motion.SlideIn(shown, 8, 220);

            if (tab == InstallTab.Link) UrlBox.Focus();
        }

        private void Tab_Click(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, TabLink)) SelectTab(InstallTab.Link);
            else if (ReferenceEquals(sender, TabFile)) SelectTab(InstallTab.File);
            else SelectTab(InstallTab.Catalog);
        }

        private void OnCoordinatorChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(InstallCoordinator.Stage)) UpdateMode(animate: true);
        }

        private void OnStateChanged(object? sender, EventArgs e) => MarkInstalled();

        /// <summary>While something is being installed (or its result is shown) the progress card replaces the tabs.</summary>
        private void UpdateMode(bool animate)
        {
            var show = _coordinator.HasResult || (_coordinator.IsBusy && _coordinator.Stage != OperationStage.Removing);
            if (show == _operationShown && animate) return;
            _operationShown = show;

            Operation.Visibility = Vis(show);
            TabContent.Visibility = Vis(!show);
            TabsHost.IsEnabled = !show;
            TabsHost.Opacity = show ? 0.45 : 1;

            if (show)
            {
                CloseDetails();
                Scroller.ScrollToTop();
                if (animate) Motion.SlideIn(Operation, 10, 260);
            }
            else if (animate)
            {
                Motion.SlideIn(TabContent, 10, 240);
            }
        }

        #endregion

        #region Catalog

        private async Task LoadCatalogAsync(bool force)
        {
            RefreshButton.IsEnabled = false;
            CatalogEmpty.Visibility = Visibility.Collapsed;
            if (_mods.Count == 0) CatalogLoading.Visibility = Visibility.Visible;

            try
            {
                var service = ReduxCatalogService.Instance;
                _mods = await service.GetModsAsync(force);

                CatalogList.ItemTemplate = (DataTemplate)Resources[_mods.Count == 1 ? "ModFeatured" : "ModCard"];
                CatalogList.ItemsSource = _mods;
                UpdateColumns();
                MarkInstalled();

                CatalogEmpty.Visibility = Vis(_mods.Count == 0);
                var (brush, key) = service.Source switch
                {
                    CatalogSource.Online => ("SuccessBrush", "CatalogOnline"),
                    CatalogSource.Cache => ("WarningBrush", "CatalogCached"),
                    _ => ("WarningBrush", "CatalogBuiltIn")
                };
                CatalogDot.Fill = Ui.Res<Brush>(brush);
                CatalogStatus.Text = L.F(key, _mods.Count);

                foreach (var mod in _mods) _ = service.LoadThumbnailAsync(mod);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to load the catalog", ex);
                CatalogEmpty.Visibility = Visibility.Visible;
            }
            finally
            {
                CatalogLoading.Visibility = Visibility.Collapsed;
                RefreshButton.IsEnabled = true;
            }
        }

        private void UpdateColumns()
        {
            if (_mods.Count <= 1)
            {
                CatalogList.Tag = 1;
                return;
            }

            var width = Math.Max(0, ActualWidth - 72);
            CatalogList.Tag = Math.Clamp((int)(width / 310), 1, 3);
        }

        private void MarkInstalled()
        {
            var installed = AppState.Instance.Manifest?.LatestPackage?.Name;
            foreach (var mod in _mods)
            {
                mod.IsInstalled = installed != null && string.Equals(installed, mod.Title, StringComparison.OrdinalIgnoreCase);
            }
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadCatalogAsync(true);

        private async void InstallMod_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ReduxModItem mod) await _coordinator.InstallFromCatalogAsync(mod);
        }

        private void Details_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ReduxModItem mod) OpenDetails(mod);
        }

        private void Card_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ReduxModItem mod) OpenDetails(mod);
        }

        #endregion

        #region Details overlay

        /// <summary>Opens the details of the first catalog entry (used by the debug screenshot script).</summary>
        internal void OpenFirstDetails()
        {
            if (_mods.Count > 0) OpenDetails(_mods[0]);
        }

        private void OpenDetails(ReduxModItem mod)
        {
            _detail = mod;
            DetailTitle.Text = mod.Title;
            DetailDescription.Text = string.IsNullOrWhiteSpace(mod.FullDescription) ? mod.ShortDescription : mod.FullDescription;
            DetailImage.Source = mod.Thumbnail;
            DetailVideoButton.Visibility = Vis(mod.HasVideo);

            DetailChips.Children.Clear();
            AddChip("IconInfo", mod.Version);
            AddChip("IconHeart", mod.Author);
            AddChip("IconDisk", mod.Size);
            AddChip("IconHistory", mod.Date);

            DetailLayer.Visibility = Visibility.Visible;
            Motion.FadeIn(DetailLayer, 160);
            Motion.PopIn(DetailCard, 0.96, 260);
        }

        private void AddChip(string iconKey, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Ui.Res<Geometry>(iconKey),
                Style = Ui.Res<Style>("IconPath"),
                Width = 12,
                Height = 12
            });
            content.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 0, 0, 0) });

            DetailChips.Children.Add(new Border
            {
                Style = Ui.Res<Style>("Chip"),
                Margin = new Thickness(0, 0, 8, 6),
                Child = content
            });
        }

        private void CloseDetails()
        {
            if (DetailLayer.Visibility != Visibility.Visible) return;
            _detail = null;
            Motion.FadeOut(DetailLayer, 140, () =>
            {
                if (_detail == null) DetailLayer.Visibility = Visibility.Collapsed;
            });
        }

        private void DetailScrim_Click(object sender, MouseButtonEventArgs e) => CloseDetails();

        private void DetailClose_Click(object sender, RoutedEventArgs e) => CloseDetails();

        private void DetailVideo_Click(object sender, RoutedEventArgs e) => GameFolderActions.OpenUrl(_detail?.VideoUrl);

        private async void DetailInstall_Click(object sender, RoutedEventArgs e)
        {
            var mod = _detail;
            if (mod == null) return;
            CloseDetails();
            await _coordinator.InstallFromCatalogAsync(mod);
        }

        #endregion

        #region Link / file

        private void Paste_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText()) UrlBox.Text = Clipboard.GetText().Trim();
            }
            catch
            {
                // The clipboard is locked by another app.
            }

            UrlBox.Focus();
            UrlBox.CaretIndex = UrlBox.Text.Length;
        }

        private async void InstallUrl_Click(object sender, RoutedEventArgs e) => await StartUrlInstallAsync();

        private async void UrlBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await StartUrlInstallAsync();
        }

        private async Task StartUrlInstallAsync()
        {
            var url = UrlBox.Text;
            await _coordinator.InstallFromUrlAsync(url);
            if (_coordinator.IsBusy || _coordinator.HasResult) UrlBox.Clear();
        }

        private async void PickFile_Click(object sender, RoutedEventArgs e)
        {
            var file = GameFolderActions.PickArchive();
            if (file != null) await _coordinator.InstallFromFileAsync(file);
        }

        #endregion

        private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
