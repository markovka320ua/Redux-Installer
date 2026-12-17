using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;
using ReduxInstaller.Views;

namespace ReduxInstaller
{
    public partial class MainWindow : Window
    {
        private readonly InstallCoordinator _coordinator = InstallCoordinator.Instance;
        private readonly Queue<DialogRequest> _dialogQueue = new();
        private readonly DispatcherTimer _dropHideTimer;

        private DialogRequest? _activeDialog;
        private PageId _currentPage = PageId.Home;
        private bool _closeConfirmed;
        private System.Windows.Forms.NotifyIcon? _tray;

        public MainWindow()
        {
            InitializeComponent();

            VersionText.Text = "v" + UpdateService.Instance.GetCurrentVersion();

#if DEBUG
            if (ShotMode)
            {
                // Screenshot runs must not get in the way: off-screen, no focus, no taskbar button.
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -30000;
                Top = -30000;
                ShowActivated = false;
                ShowInTaskbar = false;
            }
#endif

            _dropHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            _dropHideTimer.Tick += (_, _) =>
            {
                _dropHideTimer.Stop();
                DropOverlay.Visibility = Visibility.Collapsed;
            };

            NotificationService.Instance.ToastRequested += ShowToast;
            NotificationService.Instance.DialogRequested += EnqueueDialog;
            Nav.Requested += (page, argument) => Navigate(page, argument);
            AppState.Instance.Changed += (_, _) => UpdateSidebar();
            _coordinator.PropertyChanged += Coordinator_PropertyChanged;
            _coordinator.InstallCompleted += (_, _) => OnInstallCompleted();
            LocalizationService.Instance.LanguageChanged += (_, _) =>
            {
                Navigate(_currentPage, null, force: true);
                UpdateSidebar();
            };
            UpdateService.Instance.UpdateStateChanged += (_, _) =>
                Ui.SetBadge(NavAbout, UpdateService.Instance.LastResult?.HasUpdate == true);
            SettingsService.Instance.SettingsChanged += (_, _) => UpdateTray();
            ReduxCatalogService.Instance.UnseenChanged += (_, _) =>
                Dispatcher.BeginInvoke(() => Ui.SetBadge(NavInstall, ReduxCatalogService.Instance.HasUnseen));

            SourceInitialized += (_, _) => ApplyWindowAttributes();
            StateChanged += (_, _) => OnWindowStateChanged();
            SizeChanged += (_, _) => FitDialogOptions();
            Loaded += OnLoaded;
            Closing += OnClosing;
            Closed += (_, _) => DisposeTray();
            PreviewKeyDown += OnPreviewKeyDown;

            DragEnter += OnDragOver;
            DragOver += OnDragOver;
            DragLeave += (_, _) => _dropHideTimer.Start();
            Drop += OnDrop;

            Navigate(PageId.Home, null, force: true);
            UpdateSidebar();
            ShowOnboardingIfNeeded();
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            UpdateTray();

            try
            {
                // First run (or the game moved): look for GTA V without asking.
                var gta = new GtaVService();
                if (!ShotMode && !_onboardingActive && !gta.IsValidGtaVInstallation(SettingsService.Instance.GetGtaVPath()))
                {
                    await GameFolderActions.AutoDetectAsync(quietWhenMissing: true);
                }

                await AppState.Instance.RefreshAsync();

                if (SettingsService.Instance.CheckUpdatesOnStart && !ShotMode)
                {
                    var update = await UpdateService.Instance.CheckForUpdatesAsync();
                    if (update.HasUpdate)
                    {
                        if (SettingsService.Instance.AutoUpdate && UpdateService.Instance.CanSelfUpdate)
                        {
                            _ = StageUpdateAsync(update);
                        }
                        else
                        {
                            NotificationService.Instance.ShowInfo(L.F("UpdateAvailableToast", update.LatestVersion), L.T("UpdateAvailableToastHint"));
                        }
                    }
                }

                if (!ShotMode) _ = AnnounceNewModsAsync();
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Startup tasks failed", ex);
            }

#if DEBUG
            var shots = Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOTS");
            if (!string.IsNullOrWhiteSpace(shots)) await RunShotScriptAsync(shots);
#endif
        }

        private static bool ShotMode => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOTS"));

        #region Startup extras

        /// <summary>Downloads the new version in the background; it is swapped in on the next start.</summary>
        private static async Task StageUpdateAsync(UpdateCheckResult update)
        {
            var staged = await UpdateService.Instance.StageUpdateAsync(update);
            if (staged)
            {
                NotificationService.Instance.ShowSuccess(L.F("UpdateStagedToast", update.LatestVersion), L.T("UpdateStagedToastHint"));
            }
            else
            {
                NotificationService.Instance.ShowInfo(L.F("UpdateAvailableToast", update.LatestVersion), L.T("UpdateAvailableToastHint"));
            }
        }

        /// <summary>Loads the catalog quietly and tells the user when something new has appeared in it.</summary>
        private async Task AnnounceNewModsAsync()
        {
            try
            {
                var catalog = ReduxCatalogService.Instance;
                await catalog.GetModsAsync();

                var fresh = catalog.NewMods;
                if (fresh.Count == 0 || _currentPage == PageId.Install) return;

                var names = string.Join(", ", fresh.Take(3).Select(m => m.Title));
                if (fresh.Count > 3) names += "…";
                NotificationService.Instance.ShowInfo(L.F("CatalogNewToast", fresh.Count), names);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Failed to check the catalog for new entries", ex);
            }
        }

        private bool _onboardingActive;

        /// <summary>The first-run wizard: only for a fresh setup where the game folder is not known yet.</summary>
        private void ShowOnboardingIfNeeded()
        {
            var settings = SettingsService.Instance;
            if (settings.OnboardingDone) return;

            var forced = (Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOT_SCRIPT") ?? "").Contains("onboarding");
            if (ShotMode && !forced) return;

            if (!forced && new GtaVService().IsValidGtaVInstallation(settings.GetGtaVPath()))
            {
                settings.OnboardingDone = true; // an existing setup: nothing to ask
                return;
            }

            var view = new OnboardingView();
            view.Finished += finished =>
            {
                _onboardingActive = false;
                UpdateSidebar();
                if (finished) Navigate(PageId.Install);
                Motion.FadeOut(OnboardingLayer, 220, () =>
                {
                    OnboardingLayer.Content = null;
                    OnboardingLayer.Visibility = Visibility.Collapsed;
                });
            };

            _onboardingActive = true;
            OnboardingLayer.Content = view;
            OnboardingLayer.Visibility = Visibility.Visible;
        }

        #endregion

        #region Navigation

        private void Nav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string tag } && Enum.TryParse<PageId>(tag, out var page))
            {
                Navigate(page);
            }
        }

        public void Navigate(PageId page, object? argument = null, bool force = false)
        {
            if (!force && page == _currentPage && argument == null) return;

            // The Install page can switch tabs without being re-created.
            if (!force && page == _currentPage && PageHost.Content is InstallView current && argument is InstallTab tab)
            {
                current.SelectTab(tab);
                return;
            }

            _currentPage = page;

            FrameworkElement view = page switch
            {
                PageId.Install => new InstallView(argument is InstallTab t ? t : InstallTab.Catalog),
                PageId.Manage => new ManageView(),
                PageId.Optimizer => new OptimizerView(),
                PageId.Settings => new SettingsView(),
                PageId.About => new AboutView(),
                _ => new HomeView()
            };

            PageHost.Content = view;
            Motion.SlideIn(view, 12, 260);

            var button = page switch
            {
                PageId.Install => NavInstall,
                PageId.Manage => NavManage,
                PageId.Optimizer => NavOptimizer,
                PageId.Settings => NavSettings,
                PageId.About => NavAbout,
                _ => NavHome
            };
            if (button.IsChecked != true) button.IsChecked = true;
        }

        #endregion

        #region Sidebar status

        private void Coordinator_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateSidebar();

        private void UpdateSidebar()
        {
            var state = AppState.Instance;

            if (_coordinator.IsBusy)
            {
                GameCard.Visibility = Visibility.Collapsed;
                OpCard.Visibility = Visibility.Visible;
                OpTitle.Text = _coordinator.ModName;
                OpStatus.Text = _coordinator.StatusText;
                OpBar.IsIndeterminate = _coordinator.IsIndeterminate;
                OpBar.Value = _coordinator.Percent;
                OpPercent.Text = _coordinator.IsIndeterminate ? "" : $"{_coordinator.Percent:0}%";
                TaskbarItemInfo ??= new TaskbarItemInfo();
                TaskbarItemInfo.ProgressState = _coordinator.IsIndeterminate
                    ? TaskbarItemProgressState.Indeterminate
                    : _coordinator.IsPaused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
                TaskbarItemInfo.ProgressValue = _coordinator.Percent / 100.0;
                return;
            }

            if (TaskbarItemInfo != null) TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
            OpCard.Visibility = Visibility.Collapsed;
            GameCard.Visibility = Visibility.Visible;

            GameSwitchIcon.Visibility = SettingsService.Instance.GetGameFolders().Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            var brush = Ui.Res<Brush>(state.IsGameFound ? "SuccessBrush" : "WarningBrush");
            GameDot.Fill = brush;
            GameDotGlow.Fill = brush;

            if (state.IsGameFound)
            {
                GameTitle.Text = state.Platform == GamePlatform.Unknown ? state.GameName : $"{state.GameName} · {state.PlatformName}";
                GameSub.Text = state.IsReduxInstalled
                    ? L.F("SidebarReduxInstalled", state.Manifest?.DisplayName ?? "Redux")
                    : L.T("SidebarReduxNone");
            }
            else
            {
                GameTitle.Text = L.T("SidebarGameMissing");
                GameSub.Text = L.T("SidebarGameMissingHint");
            }
        }

        private async void GameCard_Click(object sender, MouseButtonEventArgs e)
        {
            // Several copies of the game (Legacy + Enhanced): the card is a quick switcher.
            if (SettingsService.Instance.GetGameFolders().Count > 1)
            {
                await GameFolderActions.ChooseGameAsync();
                return;
            }

            Navigate(AppState.Instance.IsGameFound ? PageId.Manage : PageId.Settings);
        }

        private void OpCard_Click(object sender, MouseButtonEventArgs e)
            => Navigate(_coordinator.Stage == OperationStage.Removing ? PageId.Manage : PageId.Install);

        private void OnInstallCompleted()
        {
            if (IsVisible && WindowState != WindowState.Minimized) return;
            _tray?.ShowBalloonTip(4000, "Redux Installer", _coordinator.ResultTitle, System.Windows.Forms.ToolTipIcon.Info);
            FlashWindow(new WindowInteropHelper(this).Handle, true);
        }

        #endregion

        #region Dialogs

        private void EnqueueDialog(DialogRequest request)
        {
            _dialogQueue.Enqueue(request);
            if (_activeDialog == null) ShowNextDialog();
        }

        private void ShowNextDialog()
        {
            if (_dialogQueue.Count == 0)
            {
                _activeDialog = null;
                Motion.FadeOut(DialogLayer, 140, () =>
                {
                    if (_activeDialog == null) DialogLayer.Visibility = Visibility.Collapsed;
                });
                return;
            }

            var request = _dialogQueue.Dequeue();
            _activeDialog = request;

            var (icon, brush, soft) = request.Type switch
            {
                NotificationType.Success => ("IconCheckCircle", "SuccessBrush", "SuccessSoftBrush"),
                NotificationType.Error => ("IconAlertCircle", "DangerBrush", "DangerSoftBrush"),
                NotificationType.Warning => ("IconAlert", "WarningBrush", "WarningSoftBrush"),
                _ => ("IconInfo", "AccentTextBrush", "AccentSoftBrush")
            };

            DialogIcon.Data = Ui.Res<Geometry>(request.Icon ?? icon);
            DialogIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
            DialogIconHost.SetResourceReference(Border.BackgroundProperty, soft);
            DialogTitle.Text = request.Title;
            DialogMessage.Text = request.Message;
            DialogMessage.Visibility = string.IsNullOrWhiteSpace(request.Message) ? Visibility.Collapsed : Visibility.Visible;

            DialogOptions.Children.Clear();
            DialogPrimary.IsEnabled = true;
            if (request.Checks is { Count: > 0 } checks)
            {
                // A list of switches: the primary button needs at least one of them on.
                foreach (var check in checks)
                {
                    var text = new StackPanel { Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
                    var title = new TextBlock { Style = Ui.Res<Style>("H3"), FontSize = 14 };
                    title.Inlines.Add(new System.Windows.Documents.Run(check.Title));
                    if (check.Note.Length > 0)
                    {
                        title.Inlines.Add(new System.Windows.Documents.Run("\u00A0\u00A0\u00A0" + check.Note)
                        {
                            FontSize = 12,
                            FontWeight = FontWeights.Normal,
                            Foreground = Ui.Res<Brush>("TextMutedBrush")
                        });
                    }
                    text.Children.Add(title);
                    text.Children.Add(new TextBlock
                    {
                        Text = check.Detail, Style = Ui.Res<Style>("Caption"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0),
                        Foreground = Ui.Res<Brush>("TextSecondaryBrush")
                    });

                    var toggle = new CheckBox { Style = Ui.Res<Style>("Toggle"), IsChecked = check.IsChecked, VerticalAlignment = VerticalAlignment.Center };

                    // The icon of the part (graphics, GunPack, sounds…), when the check has one.
                    Border? tile = null;
                    if (check.Icon.Length > 0 && Application.Current.TryFindResource(check.Icon) is Geometry glyph)
                    {
                        var shape = new System.Windows.Shapes.Path
                        {
                            Data = glyph, Stretch = Stretch.Uniform, Width = 18, Height = 18,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                        };
                        shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentTextBrush");
                        tile = new Border
                        {
                            Width = 40, Height = 40, CornerRadius = new CornerRadius(12),
                            Margin = new Thickness(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center, Child = shape
                        };
                        tile.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                    }

                    // A switched-off row steps back, so what is going to be installed reads at a glance.
                    void Reflect(bool animate)
                    {
                        Dim(text, check.IsChecked ? 1 : 0.65, animate);
                        if (tile != null) Dim(tile, check.IsChecked ? 1 : 0.4, animate);
                    }

                    void Flip(bool on)
                    {
                        check.IsChecked = on;
                        DialogPrimary.IsEnabled = checks.Any(c => c.IsChecked);
                        Reflect(animate: true);
                    }

                    toggle.Click += (_, _) => Flip(toggle.IsChecked == true);
                    System.Windows.Automation.AutomationProperties.SetName(toggle, check.Title);
                    System.Windows.Automation.AutomationProperties.SetHelpText(toggle, check.Detail);

                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    if (tile != null) row.Children.Add(tile);
                    Grid.SetColumn(text, 1);
                    row.Children.Add(text);
                    Grid.SetColumn(toggle, 2);
                    row.Children.Add(toggle);

                    var card = new Border
                    {
                        Background = Ui.Res<Brush>("FillSubtleBrush"),
                        BorderBrush = Ui.Res<Brush>("StrokeBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(13),
                        Padding = new Thickness(tile != null ? 12 : 15, 11, 13, 11),
                        Margin = new Thickness(0, 0, 0, 8),
                        Cursor = Cursors.Hand,
                        Child = row
                    };

                    // The whole row works as the switch, not only the small toggle: a press and a release on the
                    // same row flip it. (The toggle handles its own clicks: they never reach these handlers.)
                    var pressed = false;
                    card.MouseEnter += (_, _) => card.Background = Ui.Res<Brush>("FillBrush");
                    card.MouseLeave += (_, _) =>
                    {
                        pressed = false;
                        card.Background = Ui.Res<Brush>("FillSubtleBrush");
                    };
                    card.MouseLeftButtonDown += (_, _) => pressed = true;
                    card.MouseLeftButtonUp += (_, _) =>
                    {
                        if (!pressed || toggle.IsMouseOver) return;
                        pressed = false;
                        toggle.IsChecked = toggle.IsChecked != true;
                        Flip(toggle.IsChecked == true);
                    };

                    Reflect(animate: false);
                    DialogOptions.Children.Add(card);
                }

                if (DialogOptions.Children.Count > 0 && DialogOptions.Children[DialogOptions.Children.Count - 1] is Border lastRow)
                {
                    lastRow.Margin = new Thickness(0);
                }

                FitDialogOptions();
                DialogOptionsScroll.Visibility = Visibility.Visible;
                DialogPrimary.Visibility = Visibility.Visible;
                DialogPrimary.Content = request.PrimaryText;
                DialogPrimary.Style = Ui.Res<Style>("BtnPrimary");
                DialogPrimary.IsEnabled = checks.Any(c => c.IsChecked);
                DialogSecondary.Visibility = request.SecondaryText != null ? Visibility.Visible : Visibility.Collapsed;
                DialogSecondary.Content = request.SecondaryText;
                DialogSecondary.Tag = DialogChoice.Dismissed;
            }
            else if (request.Options is { Count: > 0 } options)
            {
                DialogOptionsScroll.MaxHeight = 260;
                // A list of choices: every option is a button, the only footer button cancels.
                for (var i = 0; i < options.Count; i++)
                {
                    var index = i;
                    var option = new Button
                    {
                        Style = Ui.Res<Style>("BtnSecondary"),
                        Height = 46,
                        Margin = new Thickness(0, 0, 0, 8),
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Content = new TextBlock { Text = options[i], TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 },
                        ToolTip = options[i]
                    };
                    Ui.SetIcon(option, Ui.Res<Geometry>("IconFolder"));
                    option.Click += (_, _) => CompleteDialog(DialogChoice.Primary, index);
                    DialogOptions.Children.Add(option);
                }

                DialogOptionsScroll.Visibility = Visibility.Visible;
                DialogPrimary.Visibility = Visibility.Collapsed;
                DialogSecondary.Visibility = Visibility.Visible;
                DialogSecondary.Content = request.PrimaryText;
                DialogSecondary.Tag = DialogChoice.Dismissed;
            }
            else
            {
                DialogOptionsScroll.Visibility = Visibility.Collapsed;
                DialogPrimary.Visibility = Visibility.Visible;
                DialogPrimary.Content = request.PrimaryText;
                DialogPrimary.Style = Ui.Res<Style>(request.IsDanger ? "BtnDanger" : "BtnPrimary");
                DialogSecondary.Visibility = request.SecondaryText != null ? Visibility.Visible : Visibility.Collapsed;
                DialogSecondary.Content = request.SecondaryText;
                DialogSecondary.Tag = DialogChoice.Secondary;
            }

            DialogLayer.Visibility = Visibility.Visible;
            Motion.FadeIn(DialogLayer, 160);
            Motion.PopIn(DialogCard);
            DialogPrimary.Focus();
        }

        /// <summary>
        /// The list of switches is as tall as the window allows: all six parts fit in a window of the default
        /// size, a smaller window scrolls. Called again when the window is resized with the dialog open.
        /// </summary>
        private void FitDialogOptions()
        {
            if (_activeDialog?.Checks is { Count: > 0 }) DialogOptionsScroll.MaxHeight = Math.Clamp(ActualHeight - 340, 220, 520);
        }

        /// <summary>Sets the opacity of a dialog row part, with a short fade when the user flips the switch.</summary>
        private static void Dim(UIElement element, double opacity, bool animate)
        {
            if (animate)
            {
                element.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(150)));
                return;
            }

            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = opacity;
        }

        private void CompleteDialog(DialogChoice choice, int optionIndex = -1)
        {
            var dialog = _activeDialog;
            if (dialog == null) return;

            _activeDialog = null;
            dialog.Complete(choice, optionIndex);
            ShowNextDialog();
        }

        private void DialogPrimary_Click(object sender, RoutedEventArgs e) => CompleteDialog(DialogChoice.Primary);

        private void DialogSecondary_Click(object sender, RoutedEventArgs e)
            => CompleteDialog(DialogSecondary.Tag is DialogChoice choice ? choice : DialogChoice.Secondary);

        private void DialogDismiss_Click(object sender, RoutedEventArgs e) => CompleteDialog(DialogChoice.Dismissed);

        private void DialogScrim_Click(object sender, MouseButtonEventArgs e) => CompleteDialog(DialogChoice.Dismissed);

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_activeDialog == null) return;

            if (e.Key == Key.Escape)
            {
                CompleteDialog(DialogChoice.Dismissed);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && _activeDialog.Options == null && !_activeDialog.IsDanger && DialogPrimary.IsEnabled)
            {
                CompleteDialog(DialogChoice.Primary);
                e.Handled = true;
            }
        }

        #endregion

        #region Toasts

        private void ShowToast(ToastMessage toast)
        {
            var (icon, brush, soft) = toast.Type switch
            {
                NotificationType.Success => ("IconCheckCircle", "SuccessBrush", "SuccessSoftBrush"),
                NotificationType.Error => ("IconAlertCircle", "DangerBrush", "DangerSoftBrush"),
                NotificationType.Warning => ("IconAlert", "WarningBrush", "WarningSoftBrush"),
                _ => ("IconInfo", "InfoBrush", "InfoSoftBrush")
            };

            var iconPath = new System.Windows.Shapes.Path
            {
                Data = Ui.Res<Geometry>(icon),
                Fill = Ui.Res<Brush>(brush),
                Stretch = Stretch.Uniform,
                Width = 17,
                Height = 17
            };

            var iconHost = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(11),
                Background = Ui.Res<Brush>(soft),
                VerticalAlignment = VerticalAlignment.Top,
                Child = iconPath
            };

            var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = toast.Title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Foreground = Ui.Res<Brush>("TextBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            if (toast.HasMessage)
            {
                text.Children.Add(new TextBlock
                {
                    Text = toast.Message,
                    FontSize = 12.5,
                    Foreground = Ui.Res<Brush>("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0),
                    MaxHeight = 90,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.Children.Add(iconHost);
            Grid.SetColumn(text, 1);
            layout.Children.Add(text);

            var card = new Border
            {
                Background = Ui.Res<Brush>("Surface2Brush"),
                BorderBrush = Ui.Res<Brush>("StrokeStrongBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 13, 16, 13),
                Margin = new Thickness(0, 10, 0, 0),
                Cursor = Cursors.Hand,
                Child = layout,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 28,
                    ShadowDepth = 8,
                    Direction = 270,
                    Opacity = 0.45,
                    Color = Colors.Black
                }
            };

            while (ToastHost.Children.Count >= 4) ToastHost.Children.RemoveAt(0);
            ToastHost.Children.Add(card);
            Motion.SlideIn(card, 0, 300, offsetX: 40);

            var lifetime = toast.Type is NotificationType.Error or NotificationType.Warning ? 7.5 : 4.5;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(lifetime) };

            void Dismiss()
            {
                timer.Stop();
                if (!ToastHost.Children.Contains(card)) return;
                Motion.FadeOut(card, 220, () => ToastHost.Children.Remove(card));
            }

            timer.Tick += (_, _) => Dismiss();
            card.MouseLeftButtonUp += (_, _) => Dismiss();
            card.MouseEnter += (_, _) => timer.Stop();
            card.MouseLeave += (_, _) => timer.Start();
            timer.Start();
        }

        #endregion

        #region Drag & drop

        private static string? GetDroppedArchive(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return null;
            return files.FirstOrDefault(f => File.Exists(f) && GameFolderActions.IsSupportedArchive(f));
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            var canDrop = !_coordinator.IsBusy && _activeDialog == null && !_onboardingActive && GetDroppedArchive(e) != null;
            e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;

            if (!canDrop) return;

            _dropHideTimer.Stop();
            if (DropOverlay.Visibility != Visibility.Visible)
            {
                DropOverlay.Visibility = Visibility.Visible;
                Motion.FadeIn(DropOverlay, 140);
            }
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            _dropHideTimer.Stop();
            DropOverlay.Visibility = Visibility.Collapsed;

            var file = GetDroppedArchive(e);
            if (file == null || _coordinator.IsBusy || _onboardingActive) return;

            e.Handled = true;
            Activate();
            Navigate(PageId.Install, InstallTab.File);
            _ = _coordinator.InstallFromFileAsync(file);
        }

        #endregion

        #region Window chrome

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnWindowStateChanged()
        {
            if (WindowState == WindowState.Maximized)
            {
                // A maximized borderless window sticks out of the screen by the size of the resize frame.
                var frame = SystemParameters.WindowResizeBorderThickness;
                Root.Margin = new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4);
                Ui.SetIcon(MaximizeButton, Geometry.Parse("M2.5,2.5 V0.5 H9.5 V7.5 H7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z"));
            }
            else
            {
                Root.Margin = new Thickness(0);
                Ui.SetIcon(MaximizeButton, Geometry.Parse("M0.5,0.5 H9.5 V9.5 H0.5 Z"));
            }

            if (WindowState == WindowState.Minimized && _tray != null)
            {
                Hide();
            }
        }

        private async void OnClosing(object? sender, CancelEventArgs e)
        {
            if (_closeConfirmed || !_coordinator.IsBusy) return;

            e.Cancel = true;
            var close = await NotificationService.Instance.ConfirmAsync(
                L.T("CloseBusyTitle"), L.T("CloseBusyMessage"), L.T("CloseBusyConfirm"), danger: true);
            if (!close) return;

            _coordinator.Cancel();
            for (var i = 0; i < 300 && _coordinator.IsBusy; i++) await Task.Delay(100);

            _closeConfirmed = true;
            Close();
        }

        private void ApplyWindowAttributes()
        {
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                var dark = 1;
                DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
                var round = 2;
                DwmSetWindowAttribute(handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
                var border = 0x00241A1A; // COLORREF (BGR): a dark frame that matches the background
                DwmSetWindowAttribute(handle, 34 /* DWMWA_BORDER_COLOR */, ref border, sizeof(int));
            }
            catch
            {
                // Older Windows: the attributes simply do not exist.
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern bool FlashWindow(IntPtr hwnd, bool invert);

        #endregion

        #region Tray

        private void UpdateTray()
        {
            if (SettingsService.Instance.MinimizeToTray)
            {
                if (_tray != null) return;

                try
                {
                    var tray = new System.Windows.Forms.NotifyIcon { Text = "Redux Installer", Visible = true };

                    var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/Icons/app.ico"))?.Stream;
                    if (iconStream != null)
                    {
                        using (iconStream) tray.Icon = new System.Drawing.Icon(iconStream, new System.Drawing.Size(32, 32));
                    }

                    var menu = new System.Windows.Forms.ContextMenuStrip();
                    menu.Items.Add(L.T("TrayOpen"), null, (_, _) => RestoreFromTray());
                    menu.Items.Add(L.T("TrayExit"), null, (_, _) => Close());
                    tray.ContextMenuStrip = menu;
                    tray.MouseClick += (_, args) =>
                    {
                        if (args.Button == System.Windows.Forms.MouseButtons.Left) RestoreFromTray();
                    };
                    tray.BalloonTipClicked += (_, _) => RestoreFromTray();

                    _tray = tray;
                }
                catch (Exception ex)
                {
                    LoggingService.Instance.Warning("Failed to create the tray icon", ex);
                }
            }
            else
            {
                DisposeTray();
                if (!IsVisible) RestoreFromTray();
            }
        }

        private void RestoreFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private void DisposeTray()
        {
            if (_tray == null) return;
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        #endregion

#if DEBUG
        #region Self-screenshots (debug builds only)

        /// <summary>
        /// REDUX_INSTALLER_SHOTS=&lt;folder&gt;: walks through the pages, saves a PNG of each and exits.
        /// Used to review the UI without touching the mouse.
        /// </summary>
        private async Task RunShotScriptAsync(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var script = Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOT_SCRIPT") ?? "pages";
                await Task.Delay(1200);

                async Task Shot(string name, int delayMs = 700)
                {
                    await Task.Delay(delayMs);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    SaveShot(Path.Combine(folder, name + ".png"));
                }

                if (script.Contains("onboarding") && OnboardingLayer.Content is OnboardingView wizard)
                {
                    await Shot("50-onboarding-1", 2500);
                    wizard.ShowStep(1);
                    await Shot("51-onboarding-2", 900);
                    wizard.ShowStep(2);
                    await Shot("52-onboarding-3", 900);
                    wizard.ShowStep(2);
                    wizard.FinishForTest();
                    await Shot("53-after-onboarding", 2800);
                }

                if (script.Contains("features"))
                {
                    Navigate(PageId.Install, InstallTab.Library);
                    await Shot("60-library", 1200);
                    Navigate(PageId.Install, InstallTab.Catalog);
                    await Task.Delay(2600);
                    (PageHost.Content as InstallView)?.SearchForTest("nat");
                    await Shot("61-catalog-search", 900);
                    Navigate(PageId.Optimizer);
                    (PageHost.Content as OptimizerView)?.OpenCustomForTest();
                    await Shot("62-optimizer-custom", 1500);
                    Navigate(PageId.Settings);
                    await Shot("63-settings", 900);
                    Navigate(PageId.Manage);
                    await Shot("64-manage", 900);
                }

                if (script.Contains("pages"))
                {
                    await Shot("01-home");
                    Navigate(PageId.Install);
                    await Shot("02-install-catalog", 2600);
                    Navigate(PageId.Install, InstallTab.Link);
                    await Shot("03-install-link");
                    Navigate(PageId.Install, InstallTab.File);
                    await Shot("04-install-file");
                    Navigate(PageId.Manage);
                    await Shot("05-manage");
                    Navigate(PageId.Optimizer);
                    await Shot("06-optimizer");
                    Navigate(PageId.Settings);
                    await Shot("07-settings");
                    Navigate(PageId.About);
                    await Shot("08-about");
                }

                var archive = Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOT_ARCHIVE");
                var sandbox = Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOT_GTA");
                var inSandbox = !string.IsNullOrEmpty(sandbox) && string.Equals(sandbox, SettingsService.Instance.GetGtaVPath(), StringComparison.OrdinalIgnoreCase);

                // Set to flip the switches of the next "parts" dialog in a specific way.
                Action<IReadOnlyList<DialogCheck>>? tweakChecks = null;

                // Set to answer the dialogs that are neither switches nor handled by default (null = default).
                Func<DialogRequest, (DialogChoice Choice, int Index)?>? respond = null;

                // Never hang on a dialog nobody can click: screenshot it and dismiss.
                async Task Settle(Task operation, string name)
                {
                    for (var i = 0; i < 600 && !operation.IsCompleted; i++)
                    {
                        await Task.Delay(100);
                        if (_activeDialog == null) continue;
                        await Shot(name + "-dialog", 400);
                        if (_activeDialog != null && respond?.Invoke(_activeDialog) is { } answer)
                        {
                            CompleteDialog(answer.Choice, answer.Index);
                            continue;
                        }

                        if (_activeDialog?.Checks is { Count: > 1 } toTweak && tweakChecks != null)
                        {
                            tweakChecks(toTweak);
                        }
                        else if (_activeDialog?.Checks is { Count: > 1 } && script.Contains("parts") &&
                                 DialogOptions.Children.Count > 1 && DialogOptions.Children[1] is Border secondRow)
                        {
                            // Leave the second part out, to exercise a partial install: by a click on its row,
                            // the way a user does it.
                            foreach (var routed in new[] { MouseLeftButtonDownEvent, MouseLeftButtonUpEvent })
                            {
                                secondRow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = routed });
                            }

                            await Shot(name + "-dialog-off", 400);
                        }
                        CompleteDialog(_activeDialog?.Checks != null ? DialogChoice.Primary : DialogChoice.Dismissed);
                    }
                }

                if (script.Contains("detail"))
                {
                    Navigate(PageId.Install, InstallTab.Catalog);
                    await Task.Delay(2600);
                    (PageHost.Content as InstallView)?.OpenFirstDetails();
                    await Shot("09-mod-details", 900);
                }

                if (script.Contains("install") && inSandbox && !string.IsNullOrEmpty(archive))
                {
                    Navigate(PageId.Install, InstallTab.File);
                    var task = _coordinator.InstallFromFileAsync(archive);
                    await Shot("10-install-progress-a", 40);
                    await Shot("10-install-progress-b", 90);
                    await Settle(task, "10-install");
                    await Shot("11-install-done", 900);
                    _coordinator.Dismiss();
                    Navigate(PageId.Home);
                    await Shot("12-home-installed");
                    Navigate(PageId.Manage);
                    await Shot("13-manage-installed");
                    if (script.Contains("parts"))
                    {
                        File.WriteAllLines(Path.Combine(folder, "installed-files.txt"), ModInstallService.Instance.LoadManifest(sandbox)!.Files.Select(f => f.Action + " " + f.Path));
                    }

                    NotificationService.Instance.ShowSuccess("Redux Markovka320", L.T("InstallDoneTitle"));
                    NotificationService.Instance.ShowWarning(L.T("GameRunningTitle"), L.T("GameRunningMessage"));
                    var remove = _coordinator.RemoveAsync();
                    await Shot("14-remove-dialog", 900);
                    CompleteDialog(DialogChoice.Primary);
                    await Settle(remove, "14-remove");
                    await Shot("15-manage-removed", 900);
                }

                if (script.Contains("repair") && inSandbox && LibraryService.Instance.Entries.FirstOrDefault() is { } cachedArchive)
                {
                    Navigate(PageId.Install, InstallTab.Library);
                    await Settle(_coordinator.InstallFromLibraryAsync(cachedArchive), "70-library-install");
                    await Shot("70-library-install-done", 900);
                    _coordinator.Dismiss();

                    // Simulate a game update: one mod file is overwritten, another one disappears.
                    var installed = ModInstallService.Instance.LoadManifest(sandbox)!.Files;
                    File.WriteAllText(Path.Combine(sandbox!, installed[0].Path), "overwritten by a game update");
                    File.Delete(Path.Combine(sandbox!, installed[^1].Path));
                    await AppState.Instance.RefreshAsync();
                    Navigate(PageId.Manage);
                    await Shot("71-manage-damaged", 1200);

                    Navigate(PageId.Install, InstallTab.Library);
                    await Settle(_coordinator.RepairAsync(), "72-repair");
                    await Shot("72-repair-done", 900);
                    _coordinator.Dismiss();
                    Navigate(PageId.Manage);
                    await Shot("73-manage-repaired", 1200);

                    var removal = _coordinator.RemoveAsync();
                    await Task.Delay(900);
                    CompleteDialog(DialogChoice.Primary);
                    await Settle(removal, "74-remove");
                    await Shot("74-removed", 900);
                    _coordinator.Dismiss();
                }

                if (script.Contains("changeparts") && inSandbox && LibraryService.Instance.Entries.FirstOrDefault() is { } partsArchive)
                {
                    void Dump(string name) => File.WriteAllLines(
                        Path.Combine(folder, name),
                        (ModInstallService.Instance.LoadManifest(sandbox)?.Files ?? new()).Select(f => f.Action + " " + f.Path).OrderBy(l => l));

                    Navigate(PageId.Install, InstallTab.Library);
                    await Settle(_coordinator.InstallFromLibraryAsync(partsArchive), "80-install"); // "parts": the second part is left out
                    _coordinator.Dismiss();
                    Dump("80-files.txt");
                    Navigate(PageId.Manage);
                    await Shot("81-manage-parts", 1200);

                    // Add the part that was left out, take the third one out.
                    tweakChecks = checks =>
                    {
                        checks[1].IsChecked = true;
                        checks[2].IsChecked = false;
                    };
                    await Settle(_coordinator.ChangePartsAsync(), "82-change");
                    tweakChecks = null;
                    await Shot("82-change-done", 900);
                    Dump("82-files.txt");
                    _coordinator.Dismiss();
                    Navigate(PageId.Manage);
                    await Shot("83-manage-after", 1200);

                    // Nothing switched: must be a no-op.
                    tweakChecks = _ => { };
                    await Settle(_coordinator.ChangePartsAsync(), "84-nochange");
                    tweakChecks = null;
                    Dump("84-files.txt");
                    _coordinator.Dismiss();

                    var removal = _coordinator.RemoveAsync();
                    await Task.Delay(900);
                    CompleteDialog(DialogChoice.Primary);
                    await Settle(removal, "85-remove");
                    Dump("85-files.txt");
                    _coordinator.Dismiss();
                }

                if (script.Contains("mix") && inSandbox && LibraryService.Instance.Entries.Count >= 2)
                {
                    var entries = LibraryService.Instance.Entries;
                    var first = entries.First(e => e.Name.Contains("Alpha"));
                    var second = entries.First(e => e.Name.Contains("Beta"));
                    var log = new List<string>();

                    void Dump(string name)
                    {
                        var manifest = ModInstallService.Instance.LoadManifest(sandbox);
                        File.WriteAllLines(Path.Combine(folder, name), new[] { "packages: " + string.Join(", ", manifest?.Packages.Select(p => p.Name) ?? Array.Empty<string>()) }
                            .Concat((manifest?.Files ?? new()).Select(f => $"{f.Owner,-12} {f.Action,-8} {f.Path}").OrderBy(l => l)));
                    }

                    respond = dialog =>
                    {
                        log.Add($"dialog: {dialog.Title} | {dialog.Message} | [{dialog.PrimaryText}] [{dialog.SecondaryText}] options={dialog.Options?.Count ?? 0} checks={dialog.Checks?.Count ?? 0}");
                        if (dialog.Checks != null) return null;                                   // the switches: default handling
                        if (dialog.Options is { Count: > 0 }) return (DialogChoice.Primary, 0);    // "which mod": the newest one
                        return (DialogChoice.Primary, -1);                                        // the recommended button
                    };

                    Navigate(PageId.Install, InstallTab.Library);
                    await Shot("100-library", 900);
                    await Settle(_coordinator.InstallFromLibraryAsync(first), "101-alpha");
                    _coordinator.Dismiss();
                    Dump("101-files.txt");

                    // The second mod: only its gun pack.
                    tweakChecks = checks =>
                    {
                        foreach (var check in checks) check.IsChecked = check.Title == L.T("Part_Gunpack");
                    };
                    await Settle(_coordinator.InstallFromLibraryAsync(second), "102-beta-gunpack");
                    tweakChecks = null;
                    await Shot("102-beta-done", 900);
                    _coordinator.Dismiss();
                    Dump("102-files.txt");
                    Navigate(PageId.Manage);
                    await Shot("103-manage-mixed", 1200);

                    // Change parts of the newest mod: add its Redux as well.
                    tweakChecks = checks => checks[0].IsChecked = true;
                    await Settle(_coordinator.ChangePartsAsync(), "104-change");
                    tweakChecks = null;
                    _coordinator.Dismiss();
                    Dump("104-files.txt");
                    Navigate(PageId.Manage);
                    await Shot("105-manage-after", 1200);

                    // The first mod again, in full: everything is covered, so it simply replaces what is there.
                    await Settle(_coordinator.InstallFromLibraryAsync(first), "106-alpha-again");
                    _coordinator.Dismiss();
                    Dump("106-files.txt");

                    var removal = _coordinator.RemoveAsync();
                    await Settle(removal, "107-remove");
                    Dump("107-files.txt");
                    _coordinator.Dismiss();
                    respond = null;
                    File.WriteAllLines(Path.Combine(folder, "100-dialogs.txt"), log);
                }

                // A pure gun pack (packed as bare pack folders) on top of a full mod.
                if (script.Contains("gunonly") && inSandbox && LibraryService.Instance.Entries.Count >= 2)
                {
                    var entries = LibraryService.Instance.Entries;
                    var log = new List<string>();

                    void Dump(string name)
                    {
                        var manifest = ModInstallService.Instance.LoadManifest(sandbox);
                        File.WriteAllLines(Path.Combine(folder, name), new[] { "packages: " + string.Join(", ", manifest?.Packages.Select(p => p.Name) ?? Array.Empty<string>()) }
                            .Concat((manifest?.Files ?? new()).Select(f => $"{f.Owner,-12} {f.Action,-8} {f.Path}").OrderBy(l => l)));
                    }

                    respond = dialog =>
                    {
                        log.Add($"dialog: {dialog.Title} | {dialog.Message} | [{dialog.PrimaryText}] [{dialog.SecondaryText}] checks={dialog.Checks?.Count ?? 0}");
                        return dialog.Checks != null ? null : (DialogChoice.Primary, -1);
                    };

                    Navigate(PageId.Install, InstallTab.Library);
                    await Shot("120-library", 900);
                    await Settle(_coordinator.InstallFromLibraryAsync(entries.First(e => e.Name.Contains("Alpha"))), "121-alpha");
                    _coordinator.Dismiss();
                    await Settle(_coordinator.InstallFromLibraryAsync(entries.First(e => e.Name.Contains("Guns"))), "122-guns");
                    await Shot("122-guns-done", 900);
                    _coordinator.Dismiss();
                    Dump("122-files.txt");
                    Navigate(PageId.Manage);
                    await Shot("123-manage", 1200);
                    Navigate(PageId.Home);
                    await Shot("123-home", 900);
                    await Settle(_coordinator.RemoveAsync(), "124-remove");
                    Dump("124-files.txt");
                    _coordinator.Dismiss();
                    respond = null;
                    File.WriteAllLines(Path.Combine(folder, "120-dialogs.txt"), log);

                    Navigate(PageId.Install, InstallTab.Catalog);
                    await Shot("125-catalog", 3000);
                    (PageHost.Content as InstallView)?.FilterContentForTest(3);
                    await Shot("126-catalog-gunpack-only", 900);
                    (PageHost.Content as InstallView)?.FilterContentForTest(0);
                }

                if (script.Contains("contents"))
                {
                    Navigate(PageId.Install, InstallTab.Catalog);
                    await Shot("110-catalog-contents", 3000);
                    (PageHost.Content as InstallView)?.FilterContentForTest(1);
                    await Shot("111-catalog-with-gunpack", 900);
                    (PageHost.Content as InstallView)?.FilterContentForTest(2);
                    await Shot("112-catalog-without-gunpack", 900);
                    (PageHost.Content as InstallView)?.FilterContentForTest(0);
                    (PageHost.Content as InstallView)?.OpenFirstDetails();
                    await Shot("113-details", 900);
                }

                var queueSpec = Environment.GetEnvironmentVariable("REDUX_INSTALLER_SHOT_QUEUE");
                if (script.Contains("queue") && !string.IsNullOrEmpty(queueSpec))
                {
                    Navigate(PageId.Install, InstallTab.Library);
                    var queue = DownloadQueueService.Instance;
                    var results = new List<string>();
                    foreach (var spec in queueSpec.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var pair = spec.Split('|');
                        results.Add(pair[0] + ": " + queue.Enqueue(pair[0], "1.0", pair[1]));
                    }
                    results.Add("again: " + queue.Enqueue("again", null, queueSpec.Split(';')[0].Split('|')[1]));

                    await Shot("90-queue-running", 1300);
                    await Task.WhenAny(queue.Idle, Task.Delay(60000));
                    await Shot("91-queue-done", 900);
                    results.AddRange(queue.Items.Select(i => $"{i.Name} -> {i.State} ({i.StatusText})"));
                    results.AddRange(LibraryService.Instance.Entries.Select(e => "library: " + e.Name + " " + e.Size));
                    File.WriteAllLines(Path.Combine(folder, "90-queue.txt"), results);
                    queue.ClearFinished();
                    await Shot("92-queue-cleared", 700);
                }

                if (script.Contains("themes"))
                {
                    Navigate(PageId.Home);
                    foreach (var theme in ThemeService.Themes)
                    {
                        ThemeService.Apply(theme.Id);
                        await Shot("20-theme-" + theme.Id, 500);
                    }
                    ThemeService.Apply(SettingsService.Instance.GetAccentTheme());
                }

                if (script.Contains("lang"))
                {
                    foreach (var code in new[] { "en-US", "ru-RU" })
                    {
                        LocalizationService.Instance.SetLanguage(code);
                        Navigate(PageId.Home);
                        await Shot($"30-{code}-home");
                        Navigate(PageId.Settings);
                        await Shot($"31-{code}-settings");
                        Navigate(PageId.Optimizer);
                        await Shot($"32-{code}-optimizer");
                    }
                    LocalizationService.Instance.SetLanguage("uk-UA");
                }

                if (script.Contains("narrow"))
                {
                    Width = MinWidth;
                    Height = MinHeight;
                    Navigate(PageId.Home);
                    await Shot("40-narrow-home");
                    Navigate(PageId.Install, InstallTab.Catalog);
                    await Shot("41-narrow-catalog", 2600);
                    Navigate(PageId.Manage);
                    await Shot("42-narrow-manage");
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Shot script failed", ex);
            }
            finally
            {
                _closeConfirmed = true;
                Close();
            }
        }

        private void SaveShot(string path)
        {
            const double scale = 1.25;
            var width = (int)(Root.ActualWidth * scale);
            var height = (int)(Root.ActualHeight * scale);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(Root);

            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }

        #endregion
#endif
    }
}
