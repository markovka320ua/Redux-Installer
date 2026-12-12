using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ReduxInstaller.Services
{
    public enum GamePlatform
    {
        Unknown,
        Steam,
        Epic,
        Rockstar
    }

    public class GtaVService
    {
        private static readonly string[] GameExecutables =
        {
            "GTA5.exe",
            "GTA5_Enhanced.exe",
            "PlayGTAV.exe",
            "GTAVLauncher.exe"
        };

        private static readonly string[] GameProcessNames = { "GTA5", "GTA5_Enhanced", "GTA5_BE", "PlayGTAV" };

        private static readonly string[] FolderNames =
        {
            "Grand Theft Auto V",
            "Grand Theft Auto V Enhanced",
            "GTAV",
            "GTA V",
            "GTA5",
            "GTA 5"
        };

        private static readonly string[] DriveRelativeParents =
        {
            "",
            "Games",
            "Game",
            "Program Files\\Rockstar Games",
            "Program Files (x86)\\Rockstar Games",
            "Rockstar Games",
            "Program Files\\Epic Games",
            "Epic Games",
            "Program Files (x86)\\Steam\\steamapps\\common",
            "Steam\\steamapps\\common",
            "SteamLibrary\\steamapps\\common",
            "Games\\SteamLibrary\\steamapps\\common",
            "Games\\Steam\\steamapps\\common",
            "Games\\Epic Games",
            "Games\\Rockstar Games"
        };

        public bool IsValidGtaVInstallation(string? path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    return false;
                }

                return GameExecutables.Any(exe => File.Exists(Path.Combine(path, exe)));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>All GTA V folders found on this PC (registry, Steam libraries, Epic manifests, common folders).</summary>
        public List<string> FindInstallations()
        {
            var found = new List<string>();

            void Consider(string? candidate)
            {
                if (string.IsNullOrWhiteSpace(candidate)) return;
                try
                {
                    var full = Path.GetFullPath(candidate.Trim().Trim('"')).TrimEnd('\\', '/');
                    if (!IsValidGtaVInstallation(full)) return;
                    if (found.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase))) return;
                    found.Add(full);
                }
                catch
                {
                    // malformed path – ignore
                }
            }

            foreach (var path in FromRockstarRegistry()) Consider(path);
            foreach (var path in FromSteam()) Consider(path);
            foreach (var path in FromEpic()) Consider(path);
            foreach (var path in FromDriveScan()) Consider(path);

            LoggingService.Instance.Info($"GTA V detection finished: {found.Count} installation(s) found");
            return found;
        }

        public string? AutoDetectGtaV() => FindInstallations().FirstOrDefault();

        private static IEnumerable<string> FromRockstarRegistry()
        {
            var keys = new (string Key, string Value)[]
            {
                (@"SOFTWARE\WOW6432Node\Rockstar Games\Grand Theft Auto V", "InstallFolder"),
                (@"SOFTWARE\Rockstar Games\Grand Theft Auto V", "InstallFolder"),
                (@"SOFTWARE\WOW6432Node\Rockstar Games\GTAV", "InstallFolderSteam"),
                (@"SOFTWARE\WOW6432Node\Rockstar Games\GTAV", "InstallFolder"),
                (@"SOFTWARE\WOW6432Node\Rockstar Games\GTA V Enhanced", "InstallFolder"),
                (@"SOFTWARE\WOW6432Node\Rockstar Games\Grand Theft Auto V Enhanced", "InstallFolder")
            };

            foreach (var (keyPath, valueName) in keys)
            {
                var value = ReadRegistry(Registry.LocalMachine, keyPath, valueName);
                if (string.IsNullOrWhiteSpace(value)) continue;

                yield return value;

                // The Steam variant stores "...\Grand Theft Auto V\GTAV"
                var parent = Path.GetDirectoryName(value.TrimEnd('\\', '/'));
                if (!string.IsNullOrEmpty(parent)) yield return parent;
            }
        }

        private static IEnumerable<string> FromSteam()
        {
            var steamRoots = new List<string?>
            {
                ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                ReadRegistry(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath")
            };

            var libraries = new List<string>();
            foreach (var root in steamRoots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                var normalized = root.Replace('/', '\\');
                libraries.Add(normalized);

                foreach (var vdf in new[]
                         {
                             Path.Combine(normalized, "steamapps", "libraryfolders.vdf"),
                             Path.Combine(normalized, "config", "libraryfolders.vdf")
                         })
                {
                    string content;
                    try
                    {
                        if (!File.Exists(vdf)) continue;
                        content = File.ReadAllText(vdf);
                    }
                    catch
                    {
                        continue;
                    }

                    foreach (Match match in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        libraries.Add(match.Groups[1].Value.Replace("\\\\", "\\"));
                    }
                }
            }

            foreach (var library in libraries)
            {
                foreach (var folder in FolderNames)
                {
                    yield return Path.Combine(library, "steamapps", "common", folder);
                }
            }
        }

        private static IEnumerable<string> FromEpic()
        {
            var results = new List<string>();
            try
            {
                var manifests = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "Epic", "EpicGamesLauncher", "Data", "Manifests");

                if (Directory.Exists(manifests))
                {
                    foreach (var file in Directory.GetFiles(manifests, "*.item"))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(File.ReadAllText(file));
                            var root = doc.RootElement;
                            var name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                            var location = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null;
                            if (!string.IsNullOrEmpty(location) &&
                                name != null &&
                                name.Contains("Grand Theft Auto V", StringComparison.OrdinalIgnoreCase))
                            {
                                results.Add(location);
                            }
                        }
                        catch
                        {
                            // unreadable manifest – skip
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Epic manifest scan failed", ex);
            }

            return results;
        }

        private static IEnumerable<string> FromDriveScan()
        {
            DriveInfo[] drives;
            try
            {
                drives = DriveInfo.GetDrives();
            }
            catch
            {
                yield break;
            }

            foreach (var drive in drives)
            {
                bool usable;
                try
                {
                    usable = drive.DriveType == DriveType.Fixed && drive.IsReady;
                }
                catch
                {
                    usable = false;
                }

                if (!usable) continue;

                foreach (var parent in DriveRelativeParents)
                {
                    foreach (var folder in FolderNames)
                    {
                        yield return Path.Combine(drive.RootDirectory.FullName, parent, folder);
                    }
                }
            }
        }

        private static string? ReadRegistry(RegistryKey hive, string keyPath, string valueName)
        {
            try
            {
                using var key = hive.OpenSubKey(keyPath);
                return key?.GetValue(valueName) as string;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>GTA V Enhanced (2025) ships GTA5_Enhanced.exe; everything else is the classic "Legacy" edition.</summary>
        public bool IsEnhanced(string? path)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, "GTA5_Enhanced.exe"));
            }
            catch
            {
                return false;
            }
        }

        public GamePlatform DetectPlatform(string? path)
        {
            if (string.IsNullOrEmpty(path)) return GamePlatform.Unknown;

            try
            {
                if (path.Contains("steamapps", StringComparison.OrdinalIgnoreCase) ||
                    File.Exists(Path.Combine(path, "steam_api64.dll")))
                {
                    return GamePlatform.Steam;
                }

                if (Directory.Exists(Path.Combine(path, ".egstore")) ||
                    path.Contains("Epic Games", StringComparison.OrdinalIgnoreCase))
                {
                    return GamePlatform.Epic;
                }

                return IsValidGtaVInstallation(path) ? GamePlatform.Rockstar : GamePlatform.Unknown;
            }
            catch
            {
                return GamePlatform.Unknown;
            }
        }

        /// <summary>
        /// Is GTA V running? With <paramref name="gamePath"/> only a game started from that folder counts
        /// (people often keep Legacy and Enhanced side by side). When the location of a running game
        /// cannot be read, it is treated as "running" to stay on the safe side.
        /// </summary>
        public bool IsGameRunning(string? gamePath = null)
        {
            string? root = null;
            if (!string.IsNullOrWhiteSpace(gamePath))
            {
                try { root = Path.GetFullPath(gamePath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; }
                catch { root = null; }
            }

            try
            {
                foreach (var name in GameProcessNames)
                {
                    foreach (var process in Process.GetProcessesByName(name))
                    {
                        using (process)
                        {
                            if (root == null) return true;

                            var exe = TryGetProcessPath(process.Id);
                            if (string.IsNullOrEmpty(exe) || exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Process check failed", ex);
            }

            return false;
        }

        /// <summary>
        /// Full path of a process image. Uses the "limited information" right, which also works for
        /// anti-cheat protected games where <see cref="Process.MainModule"/> is denied.
        /// </summary>
        private static string? TryGetProcessPath(int processId)
        {
            const uint ProcessQueryLimitedInformation = 0x1000;
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero) return null;

            try
            {
                var buffer = new System.Text.StringBuilder(1024);
                var size = buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder name, ref int size);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        public bool HasWriteAccess(string path)
        {
            try
            {
                var testFile = Path.Combine(path, $".redux_write_test_{Guid.NewGuid():N}");
                File.WriteAllText(testFile, "test");
                File.Delete(testFile);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public long GetAvailableDiskSpace(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return string.IsNullOrEmpty(root) ? 0 : new DriveInfo(root).AvailableFreeSpace;
            }
            catch
            {
                return 0;
            }
        }

        public long GetTotalDiskSpace(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return string.IsNullOrEmpty(root) ? 0 : new DriveInfo(root).TotalSize;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>Starts the game the way its store expects (Steam URL, launcher stub, or the EXE).</summary>
        public bool Launch(string path)
        {
            try
            {
                var platform = DetectPlatform(path);
                if (platform == GamePlatform.Steam)
                {
                    var appId = File.Exists(Path.Combine(path, "GTA5_Enhanced.exe")) ? "3240220" : "271590";
                    Process.Start(new ProcessStartInfo($"steam://rungameid/{appId}") { UseShellExecute = true });
                    return true;
                }

                foreach (var exe in new[] { "PlayGTAV.exe", "GTAVLauncher.exe", "GTA5_Enhanced.exe", "GTA5.exe" })
                {
                    var full = Path.Combine(path, exe);
                    if (!File.Exists(full)) continue;

                    Process.Start(new ProcessStartInfo(full) { UseShellExecute = true, WorkingDirectory = path });
                    return true;
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to launch GTA V", ex);
            }

            return false;
        }
    }
}
