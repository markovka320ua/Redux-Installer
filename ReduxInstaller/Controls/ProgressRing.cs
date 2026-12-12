using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ReduxInstaller.Controls
{
    /// <summary>Circular progress with rounded caps, smooth value changes and an indeterminate (spinning) mode.</summary>
    public sealed class ProgressRing : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(ProgressRing), new PropertyMetadata(0d, OnValueChanged));

        public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
            nameof(Thickness), typeof(double), typeof(ProgressRing),
            new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
            nameof(TrackBrush), typeof(Brush), typeof(ProgressRing),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty IndicatorBrushProperty = DependencyProperty.Register(
            nameof(IndicatorBrush), typeof(Brush), typeof(ProgressRing),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
            nameof(IsIndeterminate), typeof(bool), typeof(ProgressRing), new PropertyMetadata(false, OnIndeterminateChanged));

        private static readonly DependencyProperty DisplayValueProperty = DependencyProperty.Register(
            "DisplayValue", typeof(double), typeof(ProgressRing),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly DependencyProperty AngleProperty = DependencyProperty.Register(
            "Angle", typeof(double), typeof(ProgressRing),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        public ProgressRing()
        {
            Loaded += (_, _) => UpdateSpin();
            Unloaded += (_, _) => BeginAnimation(AngleProperty, null);
        }

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double Thickness
        {
            get => (double)GetValue(ThicknessProperty);
            set => SetValue(ThicknessProperty, value);
        }

        public Brush? TrackBrush
        {
            get => (Brush?)GetValue(TrackBrushProperty);
            set => SetValue(TrackBrushProperty, value);
        }

        public Brush? IndicatorBrush
        {
            get => (Brush?)GetValue(IndicatorBrushProperty);
            set => SetValue(IndicatorBrushProperty, value);
        }

        public bool IsIndeterminate
        {
            get => (bool)GetValue(IsIndeterminateProperty);
            set => SetValue(IsIndeterminateProperty, value);
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var ring = (ProgressRing)d;
            var target = Math.Clamp((double)e.NewValue, 0, 100);
            var current = (double)ring.GetValue(DisplayValueProperty);

            // Going backwards (a new operation) should not animate.
            if (target < current || !ring.IsLoaded)
            {
                ring.BeginAnimation(DisplayValueProperty, null);
                ring.SetValue(DisplayValueProperty, target);
                return;
            }

            ring.BeginAnimation(DisplayValueProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private static void OnIndeterminateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((ProgressRing)d).UpdateSpin();
            ((ProgressRing)d).InvalidateVisual();
        }

        private void UpdateSpin()
        {
            if (IsIndeterminate && IsLoaded)
            {
                BeginAnimation(AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.15)) { RepeatBehavior = RepeatBehavior.Forever });
            }
            else
            {
                BeginAnimation(AngleProperty, null);
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;

            var thickness = Math.Min(Thickness, size / 2);
            var radius = (size - thickness) / 2;
            var center = new Point(ActualWidth / 2, ActualHeight / 2);

            if (TrackBrush != null)
            {
                dc.DrawEllipse(null, new Pen(TrackBrush, thickness), center, radius, radius);
            }

            if (IndicatorBrush == null) return;

            var pen = new Pen(IndicatorBrush, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };

            double start, sweep;
            if (IsIndeterminate)
            {
                start = (double)GetValue(AngleProperty);
                sweep = 80;
            }
            else
            {
                start = 0;
                sweep = (double)GetValue(DisplayValueProperty) / 100 * 360;
            }

            if (sweep <= 0.01) return;

            if (sweep >= 359.9)
            {
                dc.DrawEllipse(null, pen, center, radius, radius);
                return;
            }

            var from = PointAt(center, radius, start);
            var to = PointAt(center, radius, start + sweep);

            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(from, false, false);
                context.ArcTo(to, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true, false);
            }

            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        /// <summary>0° is 12 o'clock, clockwise.</summary>
        private static Point PointAt(Point center, double radius, double degrees)
        {
            var radians = (degrees - 90) * Math.PI / 180;
            return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
        }
    }
}
