using System.Text.Json;

namespace ReduxInstaller.Services
{
    public sealed class HistoryEntry
    {
        public const string Installed = "install";
        public const string Removed = "remove";
        public const string Repaired = "repair";
        public const string PartsChanged = "parts";

        public DateTime TimeUtc { get; set; }
        public string Action { get; set; } = Installed;
        public string Name { get; set; } = "";
        public string? Version { get; set; }
        public int Files { get; set; }
        public long Bytes { get; set; }
    }

    /// <summary>What was installed / removed and when (kept in the app data folder).</summary>
    public sealed class HistoryService
    {
        private const int MaxEntries = 100;
        private readonly List<HistoryEntry> _entries;

        public static HistoryService Instance { get; } = new();

        public IReadOnlyList<HistoryEntry> Entries => _entries;

        private HistoryService()
        {
            _entries = Load();
        }

        public void Add(HistoryEntry entry)
        {
            entry.TimeUtc = DateTime.UtcNow;
            _entries.Insert(0, entry);
            if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            Save();
        }

        public void Clear()
        {
            _entries.Clear();
            Save();
        }

        private static List<HistoryEntry> Load()
        {
            try
            {
                if (File.Exists(AppPaths.HistoryFile))
                {
                    return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(AppPaths.HistoryFile)) ?? new();
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to read history", ex);
            }

            return new List<HistoryEntry>();
        }

        private void Save()
        {
            try
            {
                File.WriteAllText(AppPaths.HistoryFile, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to save history", ex);
            }
        }
    }
}
