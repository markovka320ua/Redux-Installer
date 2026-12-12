using System.Windows;
using System.Windows.Media;

namespace ReduxInstaller.Services
{
    public sealed record AccentTheme(string Id, Color Primary, Color Secondary)
    {
        public Brush Preview { get; } = CreateGradient(Primary, Secondary);

        internal static LinearGradientBrush CreateGradient(Color a, Color b)
        {
            var brush = new LinearGradientBrush(a, b, new Point(0, 0), new Point(1, 1));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Swaps the accent resources at application level. Every style refers to them
    /// through DynamicResource, so the whole UI recolors instantly.
    /// </summary>
    public static class ThemeService
    {
        public static IReadOnlyList<AccentTheme> Themes { get; } = new[]
        {
            new AccentTheme("pink", C("#E91E63"), C("#FF4D8D")),
            new AccentTheme("violet", C("#7C3AED"), C("#C084FC")),
            new AccentTheme("blue", C("#2563EB"), C("#38BDF8")),
            new AccentTheme("emerald", C("#059669"), C("#34D399")),
            new AccentTheme("orange", C("#EA580C"), C("#FBBF24")),
            new AccentTheme("red", C("#DC2626"), C("#FB7185"))
        };

        public static AccentTheme Current { get; private set; } = Themes[0];

        public static event EventHandler? ThemeChanged;

        public static void Apply(string? themeId)
        {
            var theme = Themes.FirstOrDefault(t => string.Equals(t.Id, themeId, StringComparison.OrdinalIgnoreCase)) ?? Themes[0];
            Current = theme;

            var app = Application.Current;
            if (app == null) return;

            var res = app.Resources;
            var p = theme.Primary;
            var s = theme.Secondary;

            res["AccentColor"] = p;
            res["AccentColor2"] = s;
            res["AccentBrush"] = Solid(p);
            res["AccentHoverBrush"] = Solid(s);
            res["AccentPressedBrush"] = Solid(Mix(p, Colors.Black, 0.22));
            res["AccentSoftBrush"] = Solid(WithAlpha(p, 0x33));
            res["AccentSofterBrush"] = Solid(WithAlpha(p, 0x18));
            res["AccentBorderBrush"] = Solid(WithAlpha(s, 0x66));
            res["AccentGradient"] = AccentTheme.CreateGradient(p, s);
            res["AccentTextBrush"] = Solid(Mix(s, Colors.White, 0.18));

            var horizontal = new LinearGradientBrush(p, s, new Point(0, 0.5), new Point(1, 0.5));
            horizontal.Freeze();
            res["AccentGradientH"] = horizontal;

            var hero = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            hero.GradientStops.Add(new GradientStop(WithAlpha(p, 0x70), 0));
            hero.GradientStops.Add(new GradientStop(WithAlpha(Mix(p, s, 0.5), 0x2E), 0.5));
            hero.GradientStops.Add(new GradientStop(WithAlpha(s, 0x10), 1));
            hero.Freeze();
            res["AccentHeroBrush"] = hero;

            var glow = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            glow.GradientStops.Add(new GradientStop(WithAlpha(p, 0x50), 0));
            glow.GradientStops.Add(new GradientStop(WithAlpha(p, 0x18), 0.55));
            glow.GradientStops.Add(new GradientStop(WithAlpha(p, 0x00), 1));
            glow.Freeze();
            res["AccentGlowBrush"] = glow;

            var glow2 = new RadialGradientBrush();
            glow2.GradientStops.Add(new GradientStop(WithAlpha(s, 0x38), 0));
            glow2.GradientStops.Add(new GradientStop(WithAlpha(s, 0x00), 1));
            glow2.Freeze();
            res["AccentGlowBrush2"] = glow2;

            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }

        private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        private static SolidColorBrush Solid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

        private static Color Mix(Color a, Color b, double amount)
        {
            byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
            return Color.FromRgb(Lerp(a.R, b.R), Lerp(a.G, b.G), Lerp(a.B, b.B));
        }
    }
}
