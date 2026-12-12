using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReduxInstaller.Services
{
    public class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public GitHubAsset[]? Assets { get; set; }
    }

    public class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        /// <summary>"sha256:…" — GitHub publishes it for every release asset.</summary>
        [JsonPropertyName("digest")]
        public string? Digest { get; set; }
    }

    public sealed class UpdateCheckResult
    {
        public bool HasUpdate { get; set; }
        public bool Failed { get; set; }
        public string CurrentVersion { get; set; } = "";
        public string? LatestVersion { get; set; }
        public string? DownloadUrl { get; set; }
        public string? AssetName { get; set; }
        public long AssetSize { get; set; }
        public string? AssetDigest { get; set; }
        public string? ReleasePageUrl { get; set; }
        public string? Notes { get; set; }
    }

    /// <summary>
    /// Checks GitHub releases and updates the portable exe in place:
    /// the running exe is renamed to *.old, the new one takes its name and is started.
    /// </summary>
    public sealed class UpdateService
    {
        public const string RepositoryUrl = "https://github.com/markovka320ua/Redux-Installer";
        private const string LatestReleaseApi = "https://api.github.com/repos/markovka320ua/Redux-Installer/releases/latest";
        private const string ExeName = "ReduxInstaller.exe";
        private const string OldSuffix = ".old";

        private readonly HttpClient _http;

        public static UpdateService Instance { get; } = new();

        /// <summary>Result of the last successful check (used for the badge in the sidebar).</summary>
        public UpdateCheckResult? LastResult { get; private set; }

        public event EventHandler? UpdateStateChanged;

        private UpdateService()
        {
            _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ReduxInstaller", GetCurrentVersion()));
        }

        public string GetCurrentVersion()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version != null ? $"{version.Major}.{version.Minor}.{version.Build}" : "4.2.0";
        }

        public async Task<UpdateCheckResult> CheckForUpdatesAsync()
        {
            var result = new UpdateCheckResult { CurrentVersion = GetCurrentVersion() };

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var response = await _http.GetAsync(LatestReleaseApi, cts.Token);

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // No releases published yet.
                    result.LatestVersion = result.CurrentVersion;
                    return Remember(result);
                }

                response.EnsureSuccessStatusCode();
                var release = JsonSerializer.Deserialize<GitHubRelease>(await response.Content.ReadAsStringAsync(cts.Token));
                if (release?.TagName == null)
                {
                    result.Failed = true;
                    return result;
                }

                var latest = release.TagName.TrimStart('v', 'V');
                result.LatestVersion = latest;
                result.ReleasePageUrl = release.HtmlUrl;
                result.Notes = release.Body;
                result.HasUpdate = Version.TryParse(Pad(latest), out var latestVersion)
                                   && Version.TryParse(Pad(result.CurrentVersion), out var currentVersion)
                                   && latestVersion > currentVersion;

                if (result.HasUpdate && release.Assets != null)
                {
                    // Prefer the Windows zip, then any zip, then a bare exe.
                    var asset = release.Assets.FirstOrDefault(a => IsZip(a) && (a.Name ?? "").Contains("win", StringComparison.OrdinalIgnoreCase))
                                ?? release.Assets.FirstOrDefault(IsZip)
                                ?? release.Assets.FirstOrDefault(a => (a.Name ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

                    if (asset?.BrowserDownloadUrl != null)
                    {
                        result.DownloadUrl = asset.BrowserDownloadUrl;
                        result.AssetName = asset.Name;
                        result.AssetSize = asset.Size;
                        result.AssetDigest = asset.Digest;
                    }
                }

                LoggingService.Instance.Info($"Update check: current {result.CurrentVersion}, latest {result.LatestVersion}");
                return Remember(result);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Update check failed", ex);
                result.Failed = true;
                return result;
            }
        }

        private UpdateCheckResult Remember(UpdateCheckResult result)
        {
            LastResult = result;
            UpdateStateChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }

        private static bool IsZip(GitHubAsset asset) => (asset.Name ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        private static string Pad(string version)
        {
            // "4.1" → "4.1.0" so that System.Version compares it correctly.
            var core = version.Split('-', '+')[0];
            return core.Count(c => c == '.') switch
            {
                0 => core + ".0.0",
                1 => core + ".0",
                _ => core
            };
        }

        /// <summary>
        /// True when this process is the published single-file exe that can replace itself
        /// (false for "dotnet run" and for development builds, which sit next to ReduxInstaller.dll).
        /// </summary>
        public bool CanSelfUpdate
        {
            get
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
                if (!string.Equals(Path.GetFileName(exe), ExeName, StringComparison.OrdinalIgnoreCase)) return false;
                return !File.Exists(Path.ChangeExtension(exe, ".dll"));
            }
        }

        /// <summary>
        /// Downloads the release and swaps the running exe. Returns false when the update could not be applied
        /// (the caller then opens the release page instead).
        /// </summary>
        public async Task<bool> DownloadAndApplyAsync(UpdateCheckResult update, IProgress<double>? progress, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(update.DownloadUrl) || string.IsNullOrEmpty(update.AssetName)) return false;

            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe)) return false;
            if (!string.Equals(Path.GetFileName(currentExe), ExeName, StringComparison.OrdinalIgnoreCase)) return false; // e.g. "dotnet run"

            var workDir = Path.Combine(AppPaths.Temp, "update");
            try
            {
                // Already downloaded in the background: nothing to wait for.
                var newExe = GetStagedExe(update.LatestVersion);
                if (newExe == null)
                {
                    if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
                    Directory.CreateDirectory(workDir);
                    newExe = await FetchExeAsync(update, workDir, progress, cancellationToken);
                    if (newExe == null) return false;
                }

                SwapAndRestart(currentExe, newExe);
                System.Windows.Application.Current.Shutdown();
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to apply the update", ex);
                return false;
            }
        }

        /// <summary>Downloads the release asset into <paramref name="workDir"/> and returns the path of the new exe (null: not usable).</summary>
        private async Task<string?> FetchExeAsync(UpdateCheckResult update, string workDir, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var downloaded = Path.Combine(workDir, Path.GetFileName(update.AssetName!));
            await DownloadAsync(update.DownloadUrl!, downloaded, progress, cancellationToken);

            if (!await MatchesDigestAsync(downloaded, update.AssetDigest, cancellationToken))
            {
                LoggingService.Instance.Error($"Update: the checksum of {update.AssetName} does not match the release");
                File.Delete(downloaded);
                return null;
            }

            string newExe;
            if (downloaded.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                newExe = Path.Combine(workDir, ExeName);
                using (var zip = ZipFile.OpenRead(downloaded))
                {
                    var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, ExeName, StringComparison.OrdinalIgnoreCase));
                    if (entry == null) return null;
                    entry.ExtractToFile(newExe, true);
                }

                File.Delete(downloaded);
            }
            else
            {
                newExe = downloaded;
            }

            return new FileInfo(newExe).Length < 1024 * 1024 ? null : newExe; // smaller than that is obviously not our exe
        }

        /// <summary>GitHub's "sha256:…" digest of the asset. No digest in the response: nothing to compare with.</summary>
        private static async Task<bool> MatchesDigestAsync(string file, string? digest, CancellationToken cancellationToken)
        {
            const string prefix = "sha256:";
            if (string.IsNullOrWhiteSpace(digest) || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;

            await using var stream = File.OpenRead(file);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            return string.Equals(hash, digest[prefix.Length..].Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A running exe cannot be overwritten, but it can be renamed: the new one takes its name and is started.</summary>
        private static void SwapAndRestart(string currentExe, string newExe)
        {
            var oldExe = currentExe + OldSuffix;
            if (File.Exists(oldExe)) File.Delete(oldExe);
            File.Move(currentExe, oldExe);

            try
            {
                File.Copy(newExe, currentExe, true);
            }
            catch
            {
                File.Move(oldExe, currentExe); // put everything back
                throw;
            }

            Process.Start(new ProcessStartInfo(currentExe) { UseShellExecute = true, Arguments = App.RestartArgument });
        }

        #region Silent update (download now, swap on the next start)

        private static string PendingDir => Path.Combine(AppPaths.Cache, "pending-update");
        private static string PendingVersionFile => Path.Combine(PendingDir, "version.txt");
        private static string PendingFailedFile => Path.Combine(PendingDir, "failed.txt");
        private static string PendingExe => Path.Combine(PendingDir, ExeName);

        /// <summary>Version of the update that is downloaded and waiting for the next start (null: none).</summary>
        public string? StagedVersion
        {
            get
            {
                try
                {
                    if (!File.Exists(PendingVersionFile) || !File.Exists(PendingExe)) return null;
                    var version = File.ReadAllText(PendingVersionFile).Trim();
                    return version.Length > 0 ? version : null;
                }
                catch
                {
                    return null;
                }
            }
        }

        private string? GetStagedExe(string? version)
            => version != null && string.Equals(StagedVersion, version, StringComparison.OrdinalIgnoreCase) ? PendingExe : null;

        /// <summary>
        /// Downloads the update in the background. Nothing is replaced while the app is running:
        /// the new exe waits in the cache and is swapped in by <see cref="TryApplyPendingOnStartup"/>.
        /// </summary>
        public async Task<bool> StageUpdateAsync(UpdateCheckResult update, CancellationToken cancellationToken = default)
        {
            if (!update.HasUpdate || string.IsNullOrEmpty(update.DownloadUrl) || string.IsNullOrEmpty(update.AssetName)) return false;
            if (string.IsNullOrEmpty(update.LatestVersion) || !CanSelfUpdate) return false;

            try
            {
                if (GetStagedExe(update.LatestVersion) != null) return true;

                // This version could not be applied last time (e.g. a read-only folder): do not download it on every start.
                if (File.Exists(PendingFailedFile) && File.ReadAllText(PendingFailedFile).Trim() == update.LatestVersion) return false;

                if (Directory.Exists(PendingDir)) Directory.Delete(PendingDir, true);
                Directory.CreateDirectory(PendingDir);

                var exe = await FetchExeAsync(update, PendingDir, null, cancellationToken);
                if (exe == null) return false;
                if (!string.Equals(exe, PendingExe, StringComparison.OrdinalIgnoreCase)) File.Move(exe, PendingExe, true);

                // Written last: its presence means the download is complete.
                await File.WriteAllTextAsync(PendingVersionFile, update.LatestVersion, cancellationToken);
                LoggingService.Instance.Info($"Update {update.LatestVersion} is downloaded and will be installed on the next start");
                return true;
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to download the update in the background", ex);
                return false;
            }
        }

        /// <summary>
        /// Called before the window is created. Returns true when the new version has been started
        /// and this process must exit.
        /// </summary>
        public bool TryApplyPendingOnStartup(bool isRestart)
        {
            try
            {
                var staged = StagedVersion;
                if (staged == null) return false;

                // After a restart the pending update has just been applied (or the new exe reports an
                // unexpected version): either way never try twice, that would be an endless loop.
                var newer = Version.TryParse(Pad(staged), out var stagedVersion)
                            && Version.TryParse(Pad(GetCurrentVersion()), out var currentVersion)
                            && stagedVersion > currentVersion;
                if (isRestart || !newer || !SettingsService.Instance.AutoUpdate)
                {
                    Directory.Delete(PendingDir, true);
                    return false;
                }

                var currentExe = Environment.ProcessPath;
                if (!CanSelfUpdate || string.IsNullOrEmpty(currentExe)) return false;

                try
                {
                    SwapAndRestart(currentExe, PendingExe);
                    LoggingService.Instance.Info($"Update {staged} installed, restarting");
                    return true;
                }
                catch (Exception ex)
                {
                    LoggingService.Instance.Warning($"Failed to install the downloaded update {staged}", ex);
                    File.Delete(PendingExe);
                    File.Delete(PendingVersionFile);
                    File.WriteAllText(PendingFailedFile, staged);
                    return false;
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Pending update check failed", ex);
                return false;
            }
        }

        #endregion

        private async Task DownloadAsync(string url, string destination, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? -1;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                done += read;
                if (total > 0) progress?.Report(done * 100.0 / total);
            }
        }

        /// <summary>Removes what the previous update left behind (called on startup).</summary>
        public void CleanupAfterUpdate()
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && File.Exists(exe + OldSuffix)) File.Delete(exe + OldSuffix);

                var workDir = Path.Combine(AppPaths.Temp, "update");
                if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Update leftovers are still in use", ex);
            }
        }
    }
}
