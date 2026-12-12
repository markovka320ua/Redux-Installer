using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ReduxInstaller.Utilities
{
    /// <summary>Attached properties used by the control templates (icon inside a button, placeholder, …).</summary>
    public static class Ui
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
            "Icon", typeof(Geometry), typeof(Ui), new PropertyMetadata(null));

        public static Geometry? GetIcon(DependencyObject obj) => (Geometry?)obj.GetValue(IconProperty);
        public static void SetIcon(DependencyObject obj, Geometry? value) => obj.SetValue(IconProperty, value);

        public static readonly DependencyProperty IconSizeProperty = DependencyProperty.RegisterAttached(
            "IconSize", typeof(double), typeof(Ui), new PropertyMetadata(16d));

        public static double GetIconSize(DependencyObject obj) => (double)obj.GetValue(IconSizeProperty);
        public static void SetIconSize(DependencyObject obj, double value) => obj.SetValue(IconSizeProperty, value);

        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
            "Placeholder", typeof(string), typeof(Ui), new PropertyMetadata(""));

        public static string GetPlaceholder(DependencyObject obj) => (string)obj.GetValue(PlaceholderProperty);
        public static void SetPlaceholder(DependencyObject obj, string value) => obj.SetValue(PlaceholderProperty, value);

        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
            "CornerRadius", typeof(CornerRadius), typeof(Ui), new PropertyMetadata(new CornerRadius(10)));

        public static CornerRadius GetCornerRadius(DependencyObject obj) => (CornerRadius)obj.GetValue(CornerRadiusProperty);
        public static void SetCornerRadius(DependencyObject obj, CornerRadius value) => obj.SetValue(CornerRadiusProperty, value);

        /// <summary>Small red dot on a navigation item (e.g. "update available").</summary>
        public static readonly DependencyProperty BadgeProperty = DependencyProperty.RegisterAttached(
            "Badge", typeof(bool), typeof(Ui), new PropertyMetadata(false));

        public static bool GetBadge(DependencyObject obj) => (bool)obj.GetValue(BadgeProperty);
        public static void SetBadge(DependencyObject obj, bool value) => obj.SetValue(BadgeProperty, value);

        /// <summary>Clips the element to a rounded rectangle (WPF borders do not clip their children to the corners).</summary>
        public static readonly DependencyProperty ClipRadiusProperty = DependencyProperty.RegisterAttached(
            "ClipRadius", typeof(double), typeof(Ui), new PropertyMetadata(0d, OnClipRadiusChanged));

        public static double GetClipRadius(DependencyObject obj) => (double)obj.GetValue(ClipRadiusProperty);
        public static void SetClipRadius(DependencyObject obj, double value) => obj.SetValue(ClipRadiusProperty, value);

        private static void OnClipRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element) return;
            element.SizeChanged -= UpdateClip;
            if ((double)e.NewValue > 0)
            {
                element.SizeChanged += UpdateClip;
                UpdateClip(element, null);
            }
            else
            {
                element.Clip = null;
            }
        }

        private static void UpdateClip(object sender, SizeChangedEventArgs? e)
        {
            var element = (FrameworkElement)sender;
            var radius = GetClipRadius(element);
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return;

            var clip = new RectangleGeometry(new Rect(0, 0, element.ActualWidth, element.ActualHeight), radius, radius);
            clip.Freeze();
            element.Clip = clip;
        }

        public static T Res<T>(string key) where T : class
            => (Application.Current.TryFindResource(key) as T)!;
    }

    /// <summary>Tiny animation helpers so that views do not repeat storyboard boilerplate.</summary>
    public static class Motion
    {
        private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };

        public static void FadeIn(UIElement element, double durationMs = 220, double from = 0)
        {
            element.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = EaseOut });
        }

        public static void FadeOut(UIElement element, double durationMs, Action? completed = null)
        {
            var animation = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = EaseOut };
            if (completed != null) animation.Completed += (_, _) => completed();
            element.BeginAnimation(UIElement.OpacityProperty, animation);
        }

        /// <summary>Fade + slide up; the element ends at its natural position.</summary>
        public static void SlideIn(UIElement element, double offsetY = 14, double durationMs = 280, double offsetX = 0, double delayMs = 0)
        {
            var transform = new TranslateTransform(offsetX, offsetY);
            element.RenderTransform = transform;
            var duration = TimeSpan.FromMilliseconds(durationMs);
            var begin = TimeSpan.FromMilliseconds(delayMs);

            if (delayMs > 0) element.Opacity = 0;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOut, BeginTime = begin });
            if (offsetY != 0) transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offsetY, 0, duration) { EasingFunction = EaseOut, BeginTime = begin });
            if (offsetX != 0) transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offsetX, 0, duration) { EasingFunction = EaseOut, BeginTime = begin });
        }

        public static void PopIn(FrameworkElement element, double fromScale = 0.94, double durationMs = 240)
        {
            var transform = new ScaleTransform(fromScale, fromScale);
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = transform;
            var duration = TimeSpan.FromMilliseconds(durationMs);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs * 0.7)));
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1, duration) { EasingFunction = ease });
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1, duration) { EasingFunction = ease });
        }
    }

    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var flag = value is true;
            if (Invert) flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
