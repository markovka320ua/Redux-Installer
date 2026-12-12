using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ReduxInstaller.Services;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Controls
{
    /// <summary>The big progress card: ring, steps, speed and the result of the operation.</summary>
    public partial class OperationPanel : UserControl
    {
        private static readonly string[] StepKeys = { "StepDownload", "StepCheck", "StepInstall", "StepDone" };

        private readonly InstallCoordinator _coordinator = InstallCoordinator.Instance;
        private readonly Border[] _circles = new Border[4];
        private readonly TextBlock[] _numbers = new TextBlock[4];
        private readonly System.Windows.Shapes.Path[] _checks = new System.Windows.Shapes.Path[4];
        private readonly TextBlock[] _labels = new TextBlock[4];
        private readonly Border[] _lines = new Border[3];
        private OperationStage _lastStage = OperationStage.Idle;

        public OperationPanel()
        {
            InitializeComponent();
            BuildStepper();

            Loaded += (_, _) =>
            {
                _coordinator.PropertyChanged += OnChanged;
                Render();
            };
            Unloaded += (_, _) => _coordinator.PropertyChanged -= OnChanged;
        }

        private void BuildStepper()
        {
            for (var i = 0; i < 4; i++)
            {
                var number = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var check = new System.Windows.Shapes.Path
                {
                    Data = Ui.Res<Geometry>("IconCheck"),
                    Fill = Brushes.White,
                    Stretch = Stretch.Uniform,
                    Width = 11,
                    Height = 11,
                    Visibility = Visibility.Collapsed
                };
                var inner = new Grid();
                inner.Children.Add(number);
                inner.Children.Add(check);

                var circle = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = inner };
                var label = new TextBlock
                {
                    Text = L.T(StepKeys[i]),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };

                _circles[i] = circle;
                _numbers[i] = number;
                _checks[i] = check;
                _labels[i] = label;

                Stepper.Children.Add(circle);
                Stepper.Children.Add(label);

                if (i < 3)
                {
                    var line = new Border
                    {
                        Width = 22,
                        Height = 2,
                        CornerRadius = new CornerRadius(1),
                        Margin = new Thickness(10, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    _lines[i] = line;
                    Stepper.Children.Add(line);
                }
            }
        }

        private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

        private void Render()
        {
            var c = _coordinator;
            var stage = c.Stage;

            ModNameText.Text = c.ModName.ToUpperInvariant();

            var removing = stage == OperationStage.Removing;
            Stepper.Visibility = removing || stage == OperationStage.Failed ? Visibility.Collapsed : Visibility.Visible;
            Stats.Visibility = c.ShowTransferStats ? Visibility.Visible : Visibility.Collapsed;
            SpeedText.Text = c.SpeedText;
            EtaText.Text = c.EtaText;

            PlayButton.Visibility = Vis(stage == OperationStage.Completed);
            DoneButton.Visibility = Vis(c.HasResult);
            DoneButton.Content = L.T(stage == OperationStage.Completed ? "ActionDone" : "ActionClose");
            LogsButton.Visibility = Vis(stage == OperationStage.Failed);
            PauseButton.Visibility = Vis(c.CanPause);
            CancelButton.Visibility = Vis(c.CanCancel);
            PauseButton.Content = L.T(c.IsPaused ? "ActionResume" : "ActionPause");
            Ui.SetIcon(PauseButton, Ui.Res<Geometry>(c.IsPaused ? "IconPlay" : "IconPause"));
            Buttons.Visibility = Vis(c.HasResult || c.CanPause || c.CanCancel);

            switch (stage)
            {
                case OperationStage.Completed:
                    Ring.IsIndeterminate = false;
                    Ring.Value = 100;
                    Ring.IndicatorBrush = Ui.Res<Brush>("SuccessBrush");
                    ShowRingIcon("IconCheck", "SuccessBrush");
                    StatusText.Text = c.ResultTitle;
                    DetailText.Text = c.ResultMessage;
                    break;

                case OperationStage.Failed:
                    Ring.IsIndeterminate = false;
                    Ring.Value = 100;
                    Ring.IndicatorBrush = Ui.Res<Brush>("DangerSoftBrush");
                    ShowRingIcon("IconAlert", "DangerBrush");
                    StatusText.Text = c.ResultTitle;
                    DetailText.Text = c.ResultMessage;
                    break;

                default:
                    Ring.SetResourceReference(ProgressRing.IndicatorBrushProperty, "AccentGradient");
                    Ring.IsIndeterminate = c.IsIndeterminate;
                    Ring.Value = c.Percent;
                    RingIcon.Visibility = Visibility.Collapsed;
                    RingText.Visibility = Visibility.Visible;
                    PercentText.Text = c.IsIndeterminate ? "···" : $"{c.Percent:0}%";
                    RingCaption.Text = L.T(stage switch
                    {
                        OperationStage.Downloading => "StepDownload",
                        OperationStage.Analyzing => "StepCheck",
                        OperationStage.Removing => "StepRemove",
                        _ => "StepInstall"
                    });
                    StatusText.Text = c.StatusText;
                    DetailText.Text = c.DetailText;
                    break;
            }

            DetailText.Visibility = Vis(!string.IsNullOrWhiteSpace(DetailText.Text));
            UpdateStepper(stage == OperationStage.Completed ? 4 : c.StepIndex);

            if (stage != _lastStage)
            {
                if (stage is OperationStage.Completed or OperationStage.Failed) Motion.PopIn(RingIcon, 0.5, 420);
                _lastStage = stage;
            }
        }

        private void ShowRingIcon(string iconKey, string brushKey)
        {
            RingText.Visibility = Visibility.Collapsed;
            RingIcon.Data = Ui.Res<Geometry>(iconKey);
            RingIcon.Fill = Ui.Res<Brush>(brushKey);
            RingIcon.Visibility = Visibility.Visible;
        }

        private void UpdateStepper(int active)
        {
            var muted = Ui.Res<Brush>("TextMutedBrush");
            var text = Ui.Res<Brush>("TextBrush");
            var fill = Ui.Res<Brush>("FillBrush");

            for (var i = 0; i < 4; i++)
            {
                var done = i < active;
                var current = i == active;

                if (done || current) _circles[i].SetResourceReference(Border.BackgroundProperty, done ? "AccentBrush" : "AccentSoftBrush");
                else _circles[i].Background = fill;

                _checks[i].Visibility = Vis(done);
                _numbers[i].Visibility = Vis(!done);
                if (current) _numbers[i].SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
                else _numbers[i].Foreground = muted;
                _labels[i].Foreground = done || current ? text : muted;

                if (i < 3)
                {
                    if (done) _lines[i].SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                    else _lines[i].Background = fill;
                }
            }
        }

        private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        private void Pause_Click(object sender, RoutedEventArgs e) => _coordinator.TogglePause();

        private void Cancel_Click(object sender, RoutedEventArgs e) => _coordinator.Cancel();

        private void Done_Click(object sender, RoutedEventArgs e) => _coordinator.Dismiss();

        private void Logs_Click(object sender, RoutedEventArgs e) => LoggingService.Instance.OpenLogDirectory();

        private async void Play_Click(object sender, RoutedEventArgs e)
        {
            _coordinator.Dismiss();
            await GameFolderActions.LaunchGameAsync();
        }
    }
}
