namespace ReduxInstaller.Services
{
    /// <summary>
    /// Snapshot of "what is on disk right now": game folder, free space, installed Redux and its health.
    /// Views re-render when <see cref="Changed"/> fires.
    /// </summary>
    public sealed class AppState
    {
        private readonly GtaVService _gta = new();
        private int _refreshVersion;

        public static AppState Instance { get; } = new();

        public event EventHandler? Changed;

        public string? GtaPath { get; private set; }
        public bool IsGameFound { get; private set; }
        public GamePlatform Platform { get; private set; }
        public bool IsEnhanced { get; private set; }

        /// <summary>"GTA V" or "GTA V Enhanced".</summary>
        public string GameName => IsEnhanced ? "GTA V Enhanced" : "GTA V";
        public long FreeBytes { get; private set; }
        public long TotalBytes { get; private set; }

        public InstallManifest? Manifest { get; private set; }
        public InstallHealth? Health { get; private set; }
        public long BackupBytes { get; private set; }

        public bool IsReduxInstalled => Manifest != null;

        private AppState()
        {
        }

        public async Task RefreshAsync()
        {
            var version = Interlocked.Increment(ref _refreshVersion);
            var path = SettingsService.Instance.GetGtaVPath();

            var snapshot = await Task.Run(() =>
            {
                var found = _gta.IsValidGtaVInstallation(path);
                var manifest = found ? ModInstallService.Instance.LoadManifest(path) : null;

                return new
                {
                    Found = found,
                    Platform = found ? _gta.DetectPlatform(path) : GamePlatform.Unknown,
                    Enhanced = found && _gta.IsEnhanced(path),
                    Free = found ? _gta.GetAvailableDiskSpace(path!) : 0,
                    Total = found ? _gta.GetTotalDiskSpace(path!) : 0,
                    Manifest = manifest,
                    Health = manifest != null ? ModInstallService.Instance.GetHealth(path!, manifest) : null,
                    Backup = manifest != null ? ModInstallService.Instance.GetBackupSize(path!) : 0
                };
            });

            if (version != _refreshVersion) return; // a newer refresh is on its way

            GtaPath = path;
            IsGameFound = snapshot.Found;
            Platform = snapshot.Platform;
            IsEnhanced = snapshot.Enhanced;
            FreeBytes = snapshot.Free;
            TotalBytes = snapshot.Total;
            Manifest = snapshot.Manifest;
            Health = snapshot.Health;
            BackupBytes = snapshot.Backup;

            Changed?.Invoke(this, EventArgs.Empty);
        }

        public string PlatformName => Platform switch
        {
            GamePlatform.Steam => "Steam",
            GamePlatform.Epic => "Epic Games",
            GamePlatform.Rockstar => "Rockstar Games",
            _ => "GTA V"
        };
    }
}
