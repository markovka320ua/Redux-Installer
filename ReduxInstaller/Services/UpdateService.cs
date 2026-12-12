using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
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
            return version != null ? $"{version.Major}.{version.Minor}.{version.Build}" : "4.0.0";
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
                if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
                Directory.CreateDirectory(workDir);

                var downloaded = Path.Combine(workDir, Path.GetFileName(update.AssetName));
                await DownloadAsync(update.DownloadUrl, downloaded, progress, cancellationToken);

                string newExe;
                if (downloaded.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    newExe = Path.Combine(workDir, ExeName);
                    using var zip = ZipFile.OpenRead(downloaded);
                    var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, ExeName, StringComparison.OrdinalIgnoreCase));
                    if (entry == null) return false;
                    entry.ExtractToFile(newExe, true);
                }
                else
                {
                    newExe = downloaded;
                }

                if (new FileInfo(newExe).Length < 1024 * 1024) return false; // obviously not our exe

                // A running exe cannot be overwritten, but it can be renamed.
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
