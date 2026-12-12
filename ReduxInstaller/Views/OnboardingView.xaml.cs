using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Views
{
    /// <summary>
    /// First-run wizard: language → game folder → accent colour.
    /// Covers the whole window; <see cref="Finished"/> tells the shell to remove it.
    /// </summary>
    public partial class OnboardingView : UserControl
    {
        private const int StepCount = 3;

        private readonly SettingsService _settings = SettingsService.Instance;
        private readonly GtaVService _gta = new();

        private int _step;
        private bool _searching;

        /// <summary>The argument is true when the user went through to the end (false: "Skip").</summary>
        public event Action<bool>? Finished;

        public OnboardingView()
        {
            InitializeComponent();
            BuildLanguages();
            BuildSwatches();
            ShowStep(0, animate: false);

            Loaded += async (_, _) =>
            {
                LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
                Motion.PopIn(CardHost, 0.96, 320);
                await SearchAsync(); // ready by the time the user reaches step 2
            };
            Unloaded += (_, _) => LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            ShowStep(_step, animate: false);
            RenderGame();
            foreach (var swatch in Swatches.Children.OfType<RadioButton>()) swatch.ToolTip = L.T("Theme_" + swatch.Tag);
        }

        #region Steps

        internal void ShowStep(int step, bool animate = true)
        {
            _step = Math.Clamp(step, 0, StepCount - 1);

            var panels = new FrameworkElement[] { StepLanguage, StepGame, StepLook };
            for (var i = 0; i < panels.Length; i++) panels[i].Visibility = i == _step ? Visibility.Visible : Visibility.Collapsed;
            if (animate) Motion.SlideIn(panels[_step], 0, 260, offsetX: 26);

            for (var i = 0; i < Dots.Children.Count; i++)
            {
                if (Dots.Children[i] is not Border dot) continue;
                if (i <= _step) dot.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
                else dot.Background = Ui.Res<Brush>("FillBrush");
            }

            StepText.Text = L.F("OnboardStep", _step + 1, StepCount);
            BackButton.Visibility = _step > 0 ? Visibility.Visible : Visibility.Hidden;

            var last = _step == StepCount - 1;
            SkipButton.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
            NextButton.Content = L.T(last ? "OnboardFinish" : "OnboardNext");
            Ui.SetIcon(NextButton, Ui.Res<Geometry>(last ? "IconCheck" : "IconArrowRight"));

            if (last) BuildTips();
        }

        private void Back_Click(object sender, RoutedEventArgs e) => ShowStep(_step - 1);

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            if (_step < StepCount - 1) ShowStep(_step + 1);
            else Complete(true);
        }

        private void Skip_Click(object sender, RoutedEventArgs e) => Complete(false);

        internal void FinishForTest() => Complete(true);

        private void Complete(bool finished)
        {
            _settings.OnboardingDone = true;
            Finished?.Invoke(finished);
        }

        #endregion

        #region 1. Language

        private void BuildLanguages()
        {
            var current = LocalizationService.Instance.CurrentLanguage;
            foreach (var (code, name) in LocalizationService.Languages)
            {
                var item = new RadioButton
                {
                    Style = Ui.Res<Style>("SegmentItem"),
                    GroupName = "OnboardLanguage",
                    Content = name,
                    Height = 38,
                    Padding = new Thickness(20, 0, 20, 0),
                    IsChecked = code == current
                };
                item.Click += (_, _) =>
                {
                    if (LocalizationService.Instance.CurrentLanguage == code) return;
                    _settings.SetLanguage(code);
                    LocalizationService.Instance.SetLanguage(code);
                };
                Languages.Children.Add(item);
            }
        }

        #endregion

        #region 2. Game folder

        private async Task SearchAsync()
        {
            if (_searching) return;

            _searching = true;
            RenderGame();
            try
            {
                var found = await Task.Run(_gta.FindInstallations);
                if (found.Count > 0)
                {
                    _settings.AddGameFolders(found);
                    if (!_gta.IsValidGtaVInstallation(_settings.GetGtaVPath()))
                    {
                        _settings.SetGtaVPath(found[0]);
                        await AppState.Instance.RefreshAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Onboarding: the game search failed", ex);
            }
            finally
            {
                _searching = false;
                RenderGame();
            }
        }

        private void RenderGame()
        {
            SearchAgainButton.IsEnabled = !_searching;

            var current = _settings.GetGtaVPath();
            var folders = _settings.GetGameFolders().Where(_gta.IsValidGtaVInstallation).ToList();
            if (_gta.IsValidGtaVInstallation(current) && !folders.Contains(current!, StringComparer.OrdinalIgnoreCase))
            {
                folders.Insert(0, current!);
            }

            GameSearching.Visibility = _searching ? Visibility.Visible : Visibility.Collapsed;
            GameMissing.Visibility = !_searching && folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            GameFoundScroll.Visibility = !_searching && folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            GameList.Children.Clear();
            if (_searching) return;

            foreach (var folder in folders)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = GameFolderActions.DescribeShort(folder), FontSize = 13.5 });
                text.Children.Add(new TextBlock
                {
                    Text = folder,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Normal,
                    Opacity = 0.72,
                    MaxWidth = 470,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1, 0, 0)
                });

                var row = new RadioButton
                {
                    Style = Ui.Res<Style>("NavItem"),
                    GroupName = "OnboardGame",
                    Content = text,
                    ToolTip = folder,
                    IsChecked = string.Equals(folder, current, StringComparison.OrdinalIgnoreCase)
                };
                Ui.SetIcon(row, Ui.Res<Geometry>("IconGamepad"));
                row.Click += async (_, _) =>
                {
                    if (string.Equals(_settings.GetGtaVPath(), folder, StringComparison.OrdinalIgnoreCase)) return;
                    _settings.SetGtaVPath(folder);
                    await AppState.Instance.RefreshAsync();
                };
                GameList.Children.Add(row);
            }
        }

        private async void Browse_Click(object sender, RoutedEventArgs e)
        {
            if (await GameFolderActions.BrowseAsync()) RenderGame();
        }

        private async void SearchAgain_Click(object sender, RoutedEventArgs e) => await SearchAsync();

        #endregion

        #region 3. Colour

        private void BuildSwatches()
        {
            var current = _settings.GetAccentTheme();
            foreach (var theme in ThemeService.Themes)
            {
                var swatch = new RadioButton
                {
                    Style = Ui.Res<Style>("Swatch"),
                    GroupName = "OnboardAccent",
                    Width = 46,
                    Height = 46,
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

        private void BuildTips()
        {
            Tips.Children.Clear();
            foreach (var (icon, key) in new[] { ("IconGrid", "OnboardTipCatalog"), ("IconShield", "OnboardTipBackup"), ("IconBolt", "OnboardTipFps") })
            {
                var path = new System.Windows.Shapes.Path
                {
                    Data = Ui.Res<Geometry>(icon),
                    Stretch = Stretch.Uniform,
                    Width = 16,
                    Height = 16,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 12, 0)
                };
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentTextBrush");

                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
                DockPanel.SetDock(path, Dock.Left);
                row.Children.Add(path);
                row.Children.Add(new TextBlock { Text = L.T(key), Style = Ui.Res<Style>("Body"), FontSize = 13 });
                Tips.Children.Add(row);
            }
        }

        #endregion
    }
}
