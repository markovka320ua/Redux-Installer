using System.Globalization;

namespace ReduxInstaller.Utilities
{
    /// <summary>Human readable sizes, speeds and durations.</summary>
    public static class Fmt
    {
        private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

        public static string Bytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            var order = 0;
            double size = bytes;
            while (size >= 1024 && order < Units.Length - 1)
            {
                order++;
                size /= 1024;
            }

            var format = order >= 3 ? "0.##" : order == 2 ? "0.#" : "0";
            return $"{size.ToString(format, CultureInfo.InvariantCulture)} {Units[order]}";
        }

        public static string Speed(double bytesPerSecond)
            => bytesPerSecond <= 0 ? "—" : $"{Bytes((long)bytesPerSecond)}/s";

        public static string Duration(TimeSpan? time)
        {
            if (time is not { } t || t.TotalSeconds <= 0) return "—";
            if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
            if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds:00}s";
            return $"{Math.Max(1, t.Seconds)}s";
        }
    }
}
