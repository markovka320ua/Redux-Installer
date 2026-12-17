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
        private IReadOnlyList<ReduxModItem> _shown = Array.Empty<ReduxModItem>();
        private string _search = "";
        private string? _author;
        private ContentFilter _content = ContentFilter.Any;

        private enum ContentFilter
        {
            Any,
            ReduxWithGunpack,
            ReduxOnly,
            GunpackOnly,
            SoundsOnly
        }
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
                LibraryService.Instance.Changed += OnLibraryChanged;
                DownloadQueueService.Instance.Changed += OnQueueChanged;
                SelectTab(_tab);
                UpdateMode(animate: false);
                await LoadCatalogAsync(false);
            };
            Unloaded += (_, _) =>
            {
                _coordinator.PropertyChanged -= OnCoordinatorChanged;
                AppState.Instance.Changed -= OnStateChanged;
                LibraryService.Instance.Changed -= OnLibraryChanged;
                DownloadQueueService.Instance.Changed -= OnQueueChanged;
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
                InstallTab.Library => TabLibrary,
                _ => TabCatalog
            };
            if (button.IsChecked != true) button.IsChecked = true;

            CatalogPanel.Visibility = Vis(tab == InstallTab.Catalog);
            LinkPanel.Visibility = Vis(tab == InstallTab.Link);
            FilePanel.Visibility = Vis(tab == InstallTab.File);
            LibraryPanel.Visibility = Vis(tab == InstallTab.Library);

            FrameworkElement shown = tab switch
            {
                InstallTab.Link => LinkPanel,
                InstallTab.File => FilePanel,
                InstallTab.Library => LibraryPanel,
                _ => CatalogPanel
            };
            Motion.SlideIn(shown, 8, 220);

            if (tab == InstallTab.Link) UrlBox.Focus();
            if (tab == InstallTab.Library) RenderLibrary();
            if (tab == InstallTab.Catalog && _mods.Count > 0) ReduxCatalogService.Instance.MarkAllSeen();
        }

        private void Tab_Click(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, TabLink)) SelectTab(InstallTab.Link);
            else if (ReferenceEquals(sender, TabFile)) SelectTab(InstallTab.File);
            else if (ReferenceEquals(sender, TabLibrary)) SelectTab(InstallTab.Library);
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

                UpdateContentLabels();
                BuildContentChips();
                BuildAuthorChips();
                ApplyFilter();
                MarkInstalled();
                if (_tab == InstallTab.Catalog) service.MarkAllSeen();

                CatalogEmpty.Visibility = Vis(_mods.Count == 0);
                CatalogTools.Visibility = Vis(_mods.Count > 1);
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

        #region Search / sort / authors

        /// <summary>Applies the search text, the author chip and the sort order to the catalog.</summary>
        private void ApplyFilter()
        {
            IEnumerable<ReduxModItem> query = _mods;

            if (_author != null)
            {
                query = query.Where(m => string.Equals(m.Author?.Trim(), _author, StringComparison.OrdinalIgnoreCase));
            }

            // Entries whose contents are unknown only show up without a content filter.
            query = _content switch
            {
                ContentFilter.ReduxWithGunpack => query.Where(m => m.HasTag(ModParts.TagRedux) && m.HasTag(ModParts.TagGunpack)),
                ContentFilter.ReduxOnly => query.Where(m => m.HasTag(ModParts.TagRedux) && !m.HasTag(ModParts.TagGunpack)),
                ContentFilter.GunpackOnly => query.Where(m => m.HasTag(ModParts.TagGunpack) && !m.HasTag(ModParts.TagRedux)),
                ContentFilter.SoundsOnly => query.Where(IsSoundPack),
                _ => query
            };

            var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0)
            {
                query = query.Where(m =>
                {
                    var text = $"{m.Title} {m.Author} {m.ShortDescription} {m.Version}";
                    return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
                });
            }

            if (SortName.IsChecked == true)
            {
                query = query.OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase);
            }
            else if (SortSize.IsChecked == true)
            {
                // Smallest first; entries without a size go last.
                query = query.OrderBy(m => m.SizeBytes == 0).ThenBy(m => m.SizeBytes);
            }

            _shown = query.ToList();

            CatalogList.ItemTemplate = (DataTemplate)Resources[_mods.Count == 1 ? "ModFeatured" : "ModCard"];
            CatalogList.ItemsSource = _shown;
            CatalogNoResults.Visibility = Vis(_mods.Count > 0 && _shown.Count == 0);
            UpdateColumns();
        }

        /// <summary>"Redux · Gun pack · Sounds" under every catalog entry whose contents are known.</summary>
        private void UpdateContentLabels()
        {
            foreach (var mod in _mods)
            {
                mod.ContentsLabel = DescribeContents(mod.Contents);

                // Not a full Redux: say on the cover what it is.
                mod.KindLabel = !mod.HasContents || mod.HasTag(ModParts.TagRedux) ? ""
                    : mod.HasTag(ModParts.TagGunpack) ? L.T("Tag_gunpack")
                    : IsSoundPack(mod) ? L.T("Tag_sounds")
                    : "";
            }
        }

        private static bool IsSoundPack(ReduxModItem mod)
            => mod.HasTag(ModParts.TagSounds) && !mod.HasTag(ModParts.TagRedux) && !mod.HasTag(ModParts.TagGunpack);

        private static string DescribeContents(IEnumerable<string>? tags)
        {
            if (tags == null) return "";
            var known = new[] { ModParts.TagRedux, ModParts.TagGunpack, ModParts.TagSounds };
            return string.Join("  ·  ", known.Where(k => tags.Contains(k, StringComparer.OrdinalIgnoreCase)).Select(k => L.T("Tag_" + k)));
        }

        private void BuildContentChips()
        {
            var known = _mods.Any(m => m.HasContents);
            if (!known) _content = ContentFilter.Any;

            ContentChips.Children.Clear();
            ContentChips.Visibility = Vis(known && _mods.Count > 1);
            if (!known) return;

            AddContentChip("ContentAny", ContentFilter.Any);
            AddContentChip("ContentReduxGunpack", ContentFilter.ReduxWithGunpack);
            AddContentChip("ContentReduxOnly", ContentFilter.ReduxOnly);
            if (_mods.Any(m => m.HasTag(ModParts.TagGunpack) && !m.HasTag(ModParts.TagRedux)) || _content == ContentFilter.GunpackOnly)
            {
                AddContentChip("ContentGunpackOnly", ContentFilter.GunpackOnly);
            }

            if (_mods.Any(IsSoundPack) || _content == ContentFilter.SoundsOnly) AddContentChip("ContentSoundsOnly", ContentFilter.SoundsOnly);
        }

        private void AddContentChip(string textKey, ContentFilter filter)
        {
            var chip = new RadioButton
            {
                Style = Ui.Res<Style>("SegmentItem"),
                GroupName = "CatalogContent",
                Content = L.T(textKey),
                Height = 32,
                FontSize = 12.5,
                Padding = new Thickness(13, 0, 13, 0),
                Margin = new Thickness(0, 0, 6, 6),
                IsChecked = _content == filter
            };
            chip.Click += (_, _) =>
            {
                _content = filter;
                ApplyFilter();
            };
            ContentChips.Children.Add(chip);
        }

        internal void FilterContentForTest(int filter)
        {
            _content = (ContentFilter)filter;
            BuildContentChips();
            ApplyFilter();
        }

        private void BuildAuthorChips()
        {
            var authors = _mods
                .Select(m => m.Author?.Trim())
                .Where(a => !string.IsNullOrEmpty(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (_author != null && !authors.Contains(_author, StringComparer.OrdinalIgnoreCase)) _author = null;

            AuthorChips.Children.Clear();
            AuthorChips.Visibility = Vis(authors.Count > 1);
            if (authors.Count <= 1) return;

            AddAuthorChip(L.T("CatalogAllAuthors"), null);
            foreach (var author in authors) AddAuthorChip(author!, author);
        }

        private void AddAuthorChip(string text, string? author)
        {
            var chip = new RadioButton
            {
                Style = Ui.Res<Style>("SegmentItem"),
                GroupName = "CatalogAuthor",
                Content = text,
                Height = 32,
                FontSize = 12.5,
                Padding = new Thickness(13, 0, 13, 0),
                Margin = new Thickness(0, 0, 6, 6),
                IsChecked = string.Equals(author, _author, StringComparison.OrdinalIgnoreCase)
            };
            chip.Click += (_, _) =>
            {
                _author = author;
                ApplyFilter();
            };
            AuthorChips.Children.Add(chip);
        }

        private void Search_Changed(object sender, TextChangedEventArgs e)
        {
            _search = SearchBox.Text.Trim();
            SearchClear.Visibility = Vis(SearchBox.Text.Length > 0);
            if (IsLoaded) ApplyFilter();
        }

        private void SearchClear_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Clear();
            SearchBox.Focus();
        }

        private void Sort_Click(object sender, RoutedEventArgs e) => ApplyFilter();

        private void ResetFilters_Click(object sender, RoutedEventArgs e)
        {
            _author = null;
            _content = ContentFilter.Any;
            BuildContentChips();
            SortDefault.IsChecked = true;
            SearchBox.Clear(); // re-filters through Search_Changed
            BuildAuthorChips();
            ApplyFilter();
        }

        #endregion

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
            // Several mods can be installed at once (Redux from one, gun pack from another).
            var installed = new HashSet<string>(
                AppState.Instance.Manifest?.Packages.Select(p => p.Name) ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var mod in _mods) mod.IsInstalled = installed.Contains(mod.Title);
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
        internal void SearchForTest(string text) => SearchBox.Text = text;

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
            DetailQueueButton.Visibility = Vis(!mod.IsDownloaded);

            DetailChips.Children.Clear();
            AddChip("IconInfo", mod.Version);
            AddChip("IconHeart", mod.Author);
            AddChip("IconDisk", mod.Size);
            AddChip("IconHistory", mod.Date);
            AddChip("IconTune", mod.ContentsLabel);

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

        #region Library

        private void OnLibraryChanged(object? sender, EventArgs e) => Dispatcher.Invoke(() =>
        {
            ReduxCatalogService.Instance.RefreshDownloadedFlags();
            UpdateContentLabels();
            BuildContentChips();
            if (_content != ContentFilter.Any) ApplyFilter(); // an archive that was just read may now match
            if (_tab == InstallTab.Library) RenderLibrary();
        });

        private void RenderLibrary()
        {
            var library = LibraryService.Instance;
            var entries = library.Entries;

            RenderQueue();
            LibraryEmpty.Visibility = Vis(entries.Count == 0 && DownloadQueueService.Instance.Items.Count == 0);
            LibraryCard.Visibility = Vis(entries.Count > 0);
            LibraryEmptyText.Text = L.T(library.IsEnabled ? "LibraryEmptyText" : "LibraryDisabledText");
            LibrarySummary.Text = L.F("LibrarySummary", entries.Count, Fmt.Bytes(entries.Sum(e => e.Size)));

            LibraryList.Children.Clear();
            for (var i = 0; i < entries.Count; i++)
            {
                if (i > 0) LibraryList.Children.Add(new Border { Style = Ui.Res<Style>("Divider"), Margin = new Thickness(0, 12, 0, 12) });
                LibraryList.Children.Add(CreateLibraryRow(entries[i]));
            }
        }

        private FrameworkElement CreateLibraryRow(LibraryEntry entry)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(new Border
            {
                Style = Ui.Res<Style>("IconTile"),
                Child = new System.Windows.Shapes.Path { Data = Ui.Res<Geometry>("IconArchive"), Style = Ui.Res<Style>("IconPath") }
            });

            var title = string.IsNullOrWhiteSpace(entry.Version) ? entry.Name : $"{entry.Name}  ·  {entry.Version}";
            var texts = new StackPanel { Margin = new Thickness(15, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = title, Style = Ui.Res<Style>("H3"), TextTrimming = TextTrimming.CharacterEllipsis });
            texts.Children.Add(new TextBlock
            {
                Text = string.Join("  ·  ", new[]
                {
                    Fmt.Bytes(entry.Size),
                    L.F("LibraryAddedOn", entry.AddedUtc.ToLocalTime().ToString("d")),
                    DescribeContents(entry.Contents)
                }.Where(t => t.Length > 0)),
                Style = Ui.Res<Style>("Caption"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var install = new Button { Style = Ui.Res<Style>("BtnPrimary"), Content = L.T("ActionInstall"), VerticalAlignment = VerticalAlignment.Center };
            Ui.SetIcon(install, Ui.Res<Geometry>("IconDownload"));
            install.Click += async (_, _) => await _coordinator.InstallFromLibraryAsync(entry);
            Grid.SetColumn(install, 2);
            grid.Children.Add(install);

            var delete = new Button
            {
                Style = Ui.Res<Style>("BtnIcon"),
                Width = 40,
                Height = 40,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = L.T("LibraryDelete")
            };
            Ui.SetIcon(delete, Ui.Res<Geometry>("IconTrash"));
            Ui.SetIconSize(delete, 15);
            delete.Click += async (_, _) =>
            {
                var confirmed = await NotificationService.Instance.ConfirmAsync(
                    L.T("LibraryDeleteTitle"), L.F("LibraryDeleteMessage", entry.Name, Fmt.Bytes(entry.Size)), L.T("LibraryDelete"), danger: true);
                if (confirmed) LibraryService.Instance.Remove(entry);
            };
            Grid.SetColumn(delete, 3);
            grid.Children.Add(delete);

            return grid;
        }

        private void LibraryOpen_Click(object sender, RoutedEventArgs e) => GameFolderActions.OpenFolder(LibraryService.Instance.Folder);

        #endregion

        #region Download queue

        private void QueueMod_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ReduxModItem mod) Enqueue(mod);
        }

        private void DetailQueue_Click(object sender, RoutedEventArgs e)
        {
            var mod = _detail;
            if (mod == null) return;
            CloseDetails();
            Enqueue(mod);
        }

        /// <summary>Puts the archive of a catalog mod into the download queue (library only, nothing is installed).</summary>
        private static void Enqueue(ReduxModItem mod)
        {
            var notify = NotificationService.Instance;
            switch (DownloadQueueService.Instance.Enqueue(mod.Title, mod.Version, mod.DownloadUrl))
            {
                case EnqueueResult.Added:
                    notify.ShowInfo(L.F("QueueAdded", mod.Title), L.T("QueueAddedHint"));
                    break;
                case EnqueueResult.AlreadyQueued:
                    notify.ShowInfo(L.F("QueueAlready", mod.Title));
                    break;
                case EnqueueResult.AlreadyInLibrary:
                    notify.ShowInfo(L.F("QueueInLibrary", mod.Title));
                    break;
                case EnqueueResult.LibraryDisabled:
                    notify.ShowWarning(L.T("QueueLibraryOff"), L.T("LibraryDisabledText"));
                    break;
                default:
                    notify.ShowError(L.T("InstallFailedTitle"), L.T("ErrorNoDownloadUrl"));
                    break;
            }
        }

        private void OnQueueChanged(object? sender, EventArgs e)
        {
            if (_tab == InstallTab.Library) RenderLibrary();
        }

        private void RenderQueue()
        {
            var queue = DownloadQueueService.Instance;
            var items = queue.Items;

            QueueCard.Visibility = Vis(items.Count > 0);
            var failed = items.Count(i => i.State == QueueState.Failed);
            QueueSummary.Text = queue.PendingCount > 0 ? L.F("QueueSummary", queue.PendingCount)
                : failed > 0 ? L.F("QueueSummaryFailed", failed)
                : L.T("QueueSummaryDone");
            QueueClearButton.Visibility = Vis(items.Any(i => i.IsFinished));

            QueueList.Children.Clear();
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0) QueueList.Children.Add(new Border { Style = Ui.Res<Style>("Divider"), Margin = new Thickness(0, 12, 0, 12) });
                QueueList.Children.Add(CreateQueueRow(items[i]));
            }
        }

        private static FrameworkElement CreateQueueRow(QueueItem item)
        {
            var grid = new Grid { DataContext = item };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var (iconKey, brushKey, softKey) = item.State switch
            {
                QueueState.Done => ("IconCheckCircle", "SuccessBrush", "SuccessSoftBrush"),
                QueueState.Failed => ("IconAlert", "DangerBrush", "DangerSoftBrush"),
                QueueState.Downloading => ("IconDownload", "AccentTextBrush", "AccentSoftBrush"),
                _ => ("IconHistory", "TextMutedBrush", "FillBrush")
            };
            var icon = new System.Windows.Shapes.Path { Data = Ui.Res<Geometry>(iconKey), Style = Ui.Res<Style>("IconPath") };
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brushKey);
            var tile = new Border { Style = Ui.Res<Style>("IconTile"), Child = icon, VerticalAlignment = VerticalAlignment.Center };
            tile.SetResourceReference(Border.BackgroundProperty, softKey);
            grid.Children.Add(tile);

            var title = string.IsNullOrWhiteSpace(item.Version) ? item.Name : $"{item.Name}  ·  {item.Version}";
            var texts = new StackPanel { Margin = new Thickness(15, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = title, Style = Ui.Res<Style>("H3"), TextTrimming = TextTrimming.CharacterEllipsis });

            var status = new TextBlock { Style = Ui.Res<Style>("Caption"), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            status.SetBinding(TextBlock.TextProperty,
                new System.Windows.Data.Binding(nameof(QueueItem.StatusText)) { Mode = System.Windows.Data.BindingMode.OneWay });
            texts.Children.Add(status);

            if (item.State == QueueState.Downloading)
            {
                var bar = new ProgressBar { Height = 5, Margin = new Thickness(0, 8, 0, 0) };
                // One-way: the item is read-only for the view (Value binds two-way by default).
                bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                    new System.Windows.Data.Binding(nameof(QueueItem.Percent)) { Mode = System.Windows.Data.BindingMode.OneWay });
                bar.SetBinding(ProgressBar.IsIndeterminateProperty,
                    new System.Windows.Data.Binding(nameof(QueueItem.IsIndeterminate)) { Mode = System.Windows.Data.BindingMode.OneWay });
                texts.Children.Add(bar);
            }

            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var remove = new Button
            {
                Style = Ui.Res<Style>("BtnIcon"),
                Width = 40,
                Height = 40,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = L.T(item.IsFinished ? "QueueHide" : "CommonCancel")
            };
            Ui.SetIcon(remove, Ui.Res<Geometry>("IconClose"));
            Ui.SetIconSize(remove, 13);
            remove.Click += (_, _) => DownloadQueueService.Instance.Remove(item);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);

            return grid;
        }

        private void QueueClear_Click(object sender, RoutedEventArgs e) => DownloadQueueService.Instance.ClearFinished();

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
