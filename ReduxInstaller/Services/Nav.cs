using Microsoft.Win32;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Services
{
    public enum PageId
    {
        Home,
        Install,
        Manage,
        Optimizer,
        Settings,
        About
    }

    public enum InstallTab
    {
        Catalog,
        Link,
        File,
        Library
    }

    /// <summary>Lets any view ask the shell to switch pages without knowing about the window.</summary>
    public static class Nav
    {
        public static event Action<PageId, object?>? Requested;

        public static void Go(PageId page, object? argument = null) => Requested?.Invoke(page, argument);
    }

    /// <summary>"Find GTA V" / "choose the folder" / "pick an archive" — shared by several pages.</summary>
    public static class GameFolderActions
    {
        public const string ArchiveExtensions = ".zip;.rar;.7z";

        public static bool IsSupportedArchive(string path)
        {
            var extension = Path.GetExtension(path);
            return ArchiveExtensions.Split(';').Any(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Searches for the game. Shows a picker when several installations are found.</summary>
        public static async Task<bool> AutoDetectAsync(bool quietWhenMissing = false)
        {
            var gta = new GtaVService();
            var found = await Task.Run(gta.FindInstallations);

            if (found.Count == 0)
            {
                if (!quietWhenMissing)
                {
                    NotificationService.Instance.ShowWarning(L.T("DetectNotFoundTitle"), L.T("DetectNotFoundMessage"));
                }
                return false;
            }

            // Remember every copy that was found: switching between them later is one click.
            SettingsService.Instance.AddGameFolders(found);

            var path = found[0];
            if (found.Count > 1)
            {
                var index = await NotificationService.Instance.ChooseAsync(
                    L.T("DetectManyTitle"), L.T("DetectManyMessage"), found.Select(Describe).ToList());
                if (index < 0) return false;
                path = found[index];
            }

            SettingsService.Instance.SetGtaVPath(path);
            await AppState.Instance.RefreshAsync();
            NotificationService.Instance.ShowSuccess(L.T("DetectFoundTitle"), path);
            return true;
        }

        /// <summary>"GTA V Enhanced · Steam — D:\Games\…" for lists of game folders.</summary>
        public static string Describe(string path) => $"{DescribeShort(path)}  —  {path}";

        public static string DescribeShort(string path)
        {
            var gta = new GtaVService();
            var edition = gta.IsEnhanced(path) ? "GTA V Enhanced" : "GTA V Legacy";
            var platform = gta.DetectPlatform(path) switch
            {
                GamePlatform.Steam => "Steam",
                GamePlatform.Epic => "Epic Games",
                GamePlatform.Rockstar => "Rockstar Games",
                _ => null
            };

            return platform == null ? edition : $"{edition} · {platform}";
        }

        /// <summary>Makes another known game folder the active one.</summary>
        public static async Task<bool> SwitchAsync(string path)
        {
            if (InstallCoordinator.Instance.IsBusy)
            {
                NotificationService.Instance.ShowWarning(L.T("SwitchBusyTitle"), L.T("SwitchBusyMessage"));
                return false;
            }

            if (!new GtaVService().IsValidGtaVInstallation(path))
            {
                NotificationService.Instance.ShowError(L.T("BrowseInvalidTitle"), L.T("SwitchMissingMessage"));
                return false;
            }

            if (string.Equals(SettingsService.Instance.GetGtaVPath(), path, StringComparison.OrdinalIgnoreCase)) return true;

            SettingsService.Instance.SetGtaVPath(path);
            await AppState.Instance.RefreshAsync();
            NotificationService.Instance.ShowSuccess(L.T("SwitchDoneTitle"), Describe(path));
            return true;
        }

        /// <summary>Shows the list of known game folders and switches to the chosen one.</summary>
        public static async Task<bool> ChooseGameAsync()
        {
            var folders = SettingsService.Instance.GetGameFolders();
            if (folders.Count < 2) return false;

            var index = await NotificationService.Instance.ChooseAsync(
                L.T("SwitchTitle"), L.T("SwitchMessage"), folders.Select(Describe).ToList());
            return index >= 0 && await SwitchAsync(folders[index]);
        }

        public static async Task<bool> BrowseAsync()
        {
            var dialog = new OpenFolderDialog { Title = L.T("BrowseGameTitle") };
            var current = SettingsService.Instance.GetGtaVPath();
            if (!string.IsNullOrEmpty(current) && Directory.Exists(current)) dialog.InitialDirectory = current;

            if (dialog.ShowDialog() != true) return false;

            var gta = new GtaVService();
            if (!gta.IsValidGtaVInstallation(dialog.FolderName))
            {
                NotificationService.Instance.ShowError(L.T("BrowseInvalidTitle"), L.T("BrowseInvalidMessage"));
                return false;
            }

            SettingsService.Instance.SetGtaVPath(dialog.FolderName);
            await AppState.Instance.RefreshAsync();
            NotificationService.Instance.ShowSuccess(L.T("DetectFoundTitle"), dialog.FolderName);
            return true;
        }

        public static string? PickArchive()
        {
            var dialog = new OpenFileDialog
            {
                Title = L.T("PickArchiveTitle"),
                Filter = $"{L.T("PickArchiveFilter")} (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z|*.*|*.*",
                CheckFileExists = true
            };

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public static void OpenFolder(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to open the folder", ex);
            }
        }

        public static void OpenUrl(string? url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to open the link", ex);
            }
        }

        public static async Task LaunchGameAsync()
        {
            var path = SettingsService.Instance.GetGtaVPath();
            var gta = new GtaVService();
            if (!gta.IsValidGtaVInstallation(path))
            {
                NotificationService.Instance.ShowError(L.T("ErrorGtaVNotFound"), L.T("ErrorGtaVNotFoundHint"));
                return;
            }

            var started = await Task.Run(() => gta.Launch(path!));
            if (started) NotificationService.Instance.ShowSuccess(L.T("LaunchStartedTitle"), L.T("LaunchStartedMessage"));
            else NotificationService.Instance.ShowError(L.T("LaunchFailedTitle"), L.T("LaunchFailedMessage"));
        }
    }
}
