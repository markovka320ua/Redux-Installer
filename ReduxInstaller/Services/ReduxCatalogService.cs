using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ReduxInstaller.Models;

namespace ReduxInstaller.Services
{
    public enum CatalogSource
    {
        Online,
        Cache,
        BuiltIn
    }

    /// <summary>
    /// Redux catalog: GitHub (always fresh) → last downloaded copy → the copy built into the exe.
    /// The app therefore always has something to show, even offline.
    /// </summary>
    public sealed class ReduxCatalogService
    {
        private const string CatalogUrl = "https://raw.githubusercontent.com/markovka320ua/Redux-Installer/main/redux_mods.json";
        private const string EmbeddedCatalog = "ReduxInstaller.redux_mods.json";

#if DEBUG
        /// <summary>Debug builds: REDUX_INSTALLER_CATALOG_URL points the app at a catalog that is not published yet.</summary>
        private static string CatalogAddress => Environment.GetEnvironmentVariable("REDUX_INSTALLER_CATALOG_URL") is { Length: > 0 } custom ? custom : CatalogUrl;
#else
        private static string CatalogAddress => CatalogUrl;
#endif

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        private readonly HttpClient _http;
        private List<ReduxModItem> _mods = new();

        public static ReduxCatalogService Instance { get; } = new();

        public CatalogSource Source { get; private set; } = CatalogSource.BuiltIn;

        private static string CacheFile => Path.Combine(AppPaths.Cache, "redux_mods.json");
        private static string ThumbFolder => Path.Combine(AppPaths.Cache, "thumbs");

        private ReduxCatalogService()
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ReduxInstaller/4.4");
        }

        public async Task<IReadOnlyList<ReduxModItem>> GetModsAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && _mods.Count > 0) return _mods;

            try
            {
                var url = $"{CatalogAddress}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                var json = await _http.GetStringAsync(url);
                var mods = Parse(json);
                if (mods.Count > 0)
                {
                    TryWriteCache(json);
                    Source = CatalogSource.Online;
                    return _mods = Track(mods);
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Catalog: GitHub is not reachable, using a local copy", ex);
            }

            var cached = TryReadCache();
            if (cached.Count > 0)
            {
                Source = CatalogSource.Cache;
                return _mods = Track(cached);
            }

            Source = CatalogSource.BuiltIn;
            return _mods = Track(ReadEmbedded());
        }

        #region "New in the catalog"

        /// <summary>Raised when <see cref="HasUnseen"/> changes (drives the dot in the sidebar).</summary>
        public event EventHandler? UnseenChanged;

        /// <summary>The catalog has entries the user has not looked at yet.</summary>
        public bool HasUnseen { get; private set; }

        public IReadOnlyList<ReduxModItem> NewMods => _mods.Where(m => m.IsNew).ToList();

        /// <summary>Flags the entries that were not in the catalog the last time the user opened it.</summary>
        private List<ReduxModItem> Track(List<ReduxModItem> mods)
        {
            try
            {
                var settings = SettingsService.Instance.Settings;
                if (!settings.SeenModsInitialized)
                {
                    // First start: everything is "known", otherwise the whole catalog would be marked as new.
                    settings.SeenMods = mods.Select(m => m.Key).ToList();
                    settings.SeenModsInitialized = true;
                    SettingsService.Instance.SaveSettings();
                }
                else
                {
                    var seen = new HashSet<string>(settings.SeenMods, StringComparer.OrdinalIgnoreCase);
                    foreach (var mod in mods) mod.IsNew = !seen.Contains(mod.Key);
                }

                ApplyLibrary(mods);

                SetUnseen(mods.Any(m => m.IsNew));
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Catalog: failed to track new entries", ex);
            }

            return mods;
        }

        /// <summary>The user is looking at the catalog: remember everything in it.</summary>
        public void MarkAllSeen()
        {
            if (_mods.Count == 0) return;

            var settings = SettingsService.Instance.Settings;
            var seen = new HashSet<string>(settings.SeenMods, StringComparer.OrdinalIgnoreCase);
            var before = seen.Count;
            foreach (var mod in _mods) seen.Add(mod.Key);

            if (seen.Count != before)
            {
                settings.SeenMods = seen.ToList();
                SettingsService.Instance.SaveSettings();
            }

            SetUnseen(false);
        }

        public void RefreshDownloadedFlags() => ApplyLibrary(_mods);

        /// <summary>Marks what is already downloaded; an archive that was read locally also tells what is inside.</summary>
        private static void ApplyLibrary(IEnumerable<ReduxModItem> mods)
        {
            var library = LibraryService.Instance;
            foreach (var mod in mods)
            {
                var entry = library.Find(mod.DownloadUrl);
                mod.IsDownloaded = entry != null;
                if (!mod.HasContents && entry?.Contents is { Count: > 0 } contents) mod.Contents = contents.ToList();
            }
        }

        private void SetUnseen(bool value)
        {
            if (HasUnseen == value) return;
            HasUnseen = value;
            UnseenChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        private static List<ReduxModItem> Parse(string json)
        {
            var mods = JsonSerializer.Deserialize<List<ReduxModItem>>(json, JsonOptions) ?? new();
            return mods.Where(m => !string.IsNullOrWhiteSpace(m.Title)).ToList();
        }

        private static void TryWriteCache(string json)
        {
            try
            {
                File.WriteAllText(CacheFile, json);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Catalog: failed to save the cache", ex);
            }
        }

        private static List<ReduxModItem> TryReadCache()
        {
            try
            {
                return File.Exists(CacheFile) ? Parse(File.ReadAllText(CacheFile)) : new();
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Catalog: the cache is unreadable", ex);
                return new();
            }
        }

        private static List<ReduxModItem> ReadEmbedded()
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedCatalog);
                if (stream == null) return new();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return Parse(reader.ReadToEnd());
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Catalog: the built-in copy is unreadable", ex);
                return new();
            }
        }

        #region Thumbnails

        /// <summary>Loads the cover (disk cache first) and assigns it to <see cref="ReduxModItem.Thumbnail"/>.</summary>
        public async Task LoadThumbnailAsync(ReduxModItem mod)
        {
            if (mod.Thumbnail != null) return;

            foreach (var url in GetThumbnailCandidates(mod))
            {
                var image = await TryLoadImageAsync(url);
                if (image != null)
                {
                    mod.Thumbnail = image;
                    return;
                }
            }
        }

        /// <summary>
        /// Preferred cover URLs. For YouTube previews the full-size frame goes first, because
        /// the links copied from YouTube Studio are tiny and expire.
        /// </summary>
        public static IReadOnlyList<string> GetThumbnailCandidates(ReduxModItem mod)
        {
            var list = new List<string>();
            var videoId = TryGetYouTubeId(mod.VideoUrl);
            var imageIsYouTube = mod.ImageUrl.Contains("ytimg.com", StringComparison.OrdinalIgnoreCase);

            if (imageIsYouTube)
            {
                var match = Regex.Match(mod.ImageUrl, @"/vi(?:_webp)?/([A-Za-z0-9_-]{6,})/");
                if (match.Success) videoId ??= match.Groups[1].Value;
            }

            if (videoId != null && (imageIsYouTube || string.IsNullOrWhiteSpace(mod.ImageUrl)))
            {
                list.Add($"https://i.ytimg.com/vi/{videoId}/maxresdefault.jpg");
            }

            if (!string.IsNullOrWhiteSpace(mod.ImageUrl)) list.Add(mod.ImageUrl);

            if (videoId != null)
            {
                list.Add($"https://i.ytimg.com/vi/{videoId}/maxresdefault.jpg");
                list.Add($"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg");
            }

            return list.Distinct().ToList();
        }

        public static string? TryGetYouTubeId(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            var match = Regex.Match(url, @"(?:youtu\.be/|[?&]v=|/embed/|/shorts/)([A-Za-z0-9_-]{6,})");
            return match.Success ? match.Groups[1].Value : null;
        }

        private async Task<ImageSource?> TryLoadImageAsync(string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    return null;
                }

                Directory.CreateDirectory(ThumbFolder);
                var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)));
                var file = Path.Combine(ThumbFolder, hash + ".img");

                byte[] bytes;
                if (File.Exists(file))
                {
                    bytes = await File.ReadAllBytesAsync(file);
                }
                else
                {
                    using var response = await _http.GetAsync(uri);
                    if (!response.IsSuccessStatusCode) return null;
                    bytes = await response.Content.ReadAsByteArrayAsync();
                    if (bytes.Length < 512) return null;
                }

                var image = await Task.Run(() => Decode(bytes));
                if (image == null)
                {
                    TryDelete(file);
                    return null;
                }

                if (!File.Exists(file))
                {
                    try { await File.WriteAllBytesAsync(file, bytes); }
                    catch { /* the cache is optional */ }
                }

                return image;
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug($"Thumbnail failed: {url}", ex);
                return null;
            }
        }

        private static ImageSource? Decode(byte[] bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 1280;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch { /* ignore */ }
        }

        /// <summary>Removes the downloaded catalog and covers. Returns the number of freed bytes.</summary>
        public long ClearCache()
        {
            long freed = 0;
            try
            {
                foreach (var file in Directory.EnumerateFiles(AppPaths.Cache, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var size = new FileInfo(file).Length;
                        File.Delete(file);
                        freed += size;
                    }
                    catch { /* in use */ }
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to clear the cache", ex);
            }

            _mods = new();
            return freed;
        }

        #endregion
    }
}
