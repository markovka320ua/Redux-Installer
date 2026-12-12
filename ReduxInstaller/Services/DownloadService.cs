using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReduxInstaller.Services
{
    public enum DownloadError
    {
        /// <summary>The link returned a web page instead of a file.</summary>
        NotAFile,

        /// <summary>Google Drive daily download quota for this file is exhausted.</summary>
        QuotaExceeded,

        /// <summary>Server answered with an HTTP error (404, 403, …).</summary>
        Http,

        /// <summary>Connection problems that did not recover after several retries.</summary>
        Network
    }

    public sealed class DownloadException : Exception
    {
        public DownloadError Error { get; }
        public HttpStatusCode? StatusCode { get; }

        public DownloadException(DownloadError error, string message, HttpStatusCode? statusCode = null, Exception? inner = null)
            : base(message, inner)
        {
            Error = error;
            StatusCode = statusCode;
        }
    }

    public sealed class DownloadProgressInfo
    {
        public long BytesReceived { get; init; }
        public long? TotalBytes { get; init; }
        public double SpeedBytesPerSecond { get; init; }
        public TimeSpan? TimeRemaining { get; init; }

        /// <summary>The connection dropped and the download is being resumed.</summary>
        public bool IsReconnecting { get; init; }

        public double Percent => TotalBytes is > 0 ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0, 100) : 0;
    }

    /// <summary>Cooperative pause switch for a running download.</summary>
    public sealed class PauseSwitch
    {
        private volatile bool _paused;

        public bool IsPaused
        {
            get => _paused;
            set => _paused = value;
        }

        public async Task WaitWhilePausedAsync(CancellationToken cancellationToken)
        {
            while (_paused)
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Resumable file downloader: survives connection drops (HTTP Range), supports pause,
    /// speed limit, and understands Google Drive / Dropbox / Yandex Disk share links.
    /// </summary>
    public sealed class DownloadService
    {
        private const int MaxAttemptsWithoutProgress = 6;
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(40);

        private readonly HttpClient _http;

        public static DownloadService Instance { get; } = new();

        private DownloadService()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(20),
                UseCookies = true,
                CookieContainer = new CookieContainer()
            };

            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
            _http.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        }

        public async Task<long> DownloadAsync(
            string url,
            string destinationPath,
            IProgress<DownloadProgressInfo>? progress,
            PauseSwitch? pause,
            Func<long>? speedLimitBytesPerSecond,
            CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            if (File.Exists(destinationPath)) File.Delete(destinationPath);

            var resolvedUrl = await ResolveUrlAsync(url, cancellationToken).ConfigureAwait(false);
            LoggingService.Instance.Info($"Download started: {Sanitize(resolvedUrl)}");

            long received = 0;
            long? total = null;
            string? validator = null;       // ETag / Last-Modified used with If-Range
            var failedAttempts = 0;
            var driveFormTried = false;
            var meter = new SpeedMeter();

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var receivedAtStart = received;

                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, resolvedUrl);
                    if (received > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(received, null);
                        if (validator != null) request.Headers.TryAddWithoutValidation("If-Range", validator);
                    }

                    using var response = await _http
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                        .ConfigureAwait(false);

                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && received > 0)
                    {
                        break; // we already have the whole file
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        var status = response.StatusCode;
                        if ((int)status >= 500 || status == HttpStatusCode.RequestTimeout || status == HttpStatusCode.TooManyRequests)
                        {
                            throw new HttpRequestException($"Server error {(int)status}", null, status);
                        }

                        throw new DownloadException(DownloadError.Http, $"HTTP {(int)status}", status);
                    }

                    var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                    if (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase))
                    {
                        // A page instead of a file: Google Drive "can't scan for viruses" interstitial, or simply a wrong link.
                        var html = await ReadSmallTextAsync(response, cancellationToken).ConfigureAwait(false);

                        if (html.Contains("quota", StringComparison.OrdinalIgnoreCase) &&
                            html.Contains("google", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new DownloadException(DownloadError.QuotaExceeded, "Google Drive download quota exceeded");
                        }

                        var confirmUrl = driveFormTried ? null : TryBuildDriveConfirmUrl(html);
                        if (confirmUrl != null)
                        {
                            driveFormTried = true;
                            resolvedUrl = confirmUrl;
                            continue;
                        }

                        throw new DownloadException(DownloadError.NotAFile, "The link leads to a web page, not to a file");
                    }

                    var resumed = response.StatusCode == HttpStatusCode.PartialContent && received > 0;
                    if (!resumed && received > 0)
                    {
                        // Server ignored the Range header (or the file changed): start over.
                        LoggingService.Instance.Info("Server does not support resume – restarting download");
                        received = 0;
                        meter.Reset();
                    }

                    if (resumed)
                    {
                        total = response.Content.Headers.ContentRange?.Length ?? total;
                    }
                    else
                    {
                        total = response.Content.Headers.ContentLength;
                        validator = response.Headers.ETag is { IsWeak: false } etag
                            ? etag.ToString()
                            : response.Content.Headers.LastModified?.ToString("R");
                    }

                    await using var network = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using var file = new FileStream(
                        destinationPath,
                        resumed ? FileMode.Append : FileMode.Create,
                        FileAccess.Write,
                        FileShare.Read,
                        1 << 17,
                        useAsync: true);

                    var buffer = new byte[1 << 17];
                    var lastReport = DateTime.MinValue;
                    var throttleWindowStart = DateTime.UtcNow;
                    long throttleWindowBytes = 0;

                    while (true)
                    {
                        if (pause is { IsPaused: true })
                        {
                            Report(progress, received, total, 0, false);
                            await pause.WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
                            meter.Reset();
                            throttleWindowStart = DateTime.UtcNow;
                            throttleWindowBytes = 0;
                        }

                        int read;
                        using (var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        {
                            stall.CancelAfter(StallTimeout);
                            try
                            {
                                read = await network.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                            {
                                throw new IOException("The connection stalled");
                            }
                        }

                        if (read == 0) break;

                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        received += read;
                        meter.Add(read);

                        var limit = speedLimitBytesPerSecond?.Invoke() ?? 0;
                        if (limit > 0)
                        {
                            throttleWindowBytes += read;
                            var elapsed = (DateTime.UtcNow - throttleWindowStart).TotalSeconds;
                            var expected = throttleWindowBytes / (double)limit;
                            if (expected > elapsed)
                            {
                                var delay = TimeSpan.FromSeconds(Math.Min(expected - elapsed, 2));
                                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                            }

                            if (elapsed > 5)
                            {
                                throttleWindowStart = DateTime.UtcNow;
                                throttleWindowBytes = 0;
                            }
                        }

                        var now = DateTime.UtcNow;
                        if ((now - lastReport).TotalMilliseconds >= 200)
                        {
                            lastReport = now;
                            Report(progress, received, total, meter.Speed, false);
                        }
                    }

                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);

                    if (total is > 0 && received < total.Value)
                    {
                        throw new IOException("The connection was closed before the download finished");
                    }

                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    TryDelete(destinationPath);
                    throw;
                }
                catch (DownloadException)
                {
                    TryDelete(destinationPath);
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
                {
                    // (an OperationCanceledException that reaches this point is a connect timeout, not a user cancel)
                    // Transient: retry and continue from where we stopped.
                    failedAttempts = received > receivedAtStart ? 1 : failedAttempts + 1;
                    if (failedAttempts > MaxAttemptsWithoutProgress)
                    {
                        TryDelete(destinationPath);
                        var status = (ex as HttpRequestException)?.StatusCode;
                        throw new DownloadException(DownloadError.Network, ex.Message, status, ex);
                    }

                    LoggingService.Instance.Warning(
                        $"Download interrupted at {received} bytes (attempt {failedAttempts}/{MaxAttemptsWithoutProgress}): {ex.Message}");

                    Report(progress, received, total, 0, true);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * failedAttempts, 12)), cancellationToken).ConfigureAwait(false);
                    meter.Reset();
                }
            }

            Report(progress, received, total ?? received, 0, false);
            LoggingService.Instance.Info($"Download completed: {received} bytes");
            return received;
        }

        private static void Report(IProgress<DownloadProgressInfo>? progress, long received, long? total, double speed, bool reconnecting)
        {
            if (progress == null) return;

            TimeSpan? eta = null;
            if (total is > 0 && speed > 1)
            {
                var seconds = (total.Value - received) / speed;
                if (seconds is >= 0 and < 86400 * 7) eta = TimeSpan.FromSeconds(seconds);
            }

            progress.Report(new DownloadProgressInfo
            {
                BytesReceived = received,
                TotalBytes = total,
                SpeedBytesPerSecond = speed,
                TimeRemaining = eta,
                IsReconnecting = reconnecting
            });
        }

        #region Link resolving

        /// <summary>Turns popular "share" links into direct download links.</summary>
        public async Task<string> ResolveUrlAsync(string url, CancellationToken cancellationToken)
        {
            url = url.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;

            var host = uri.Host.ToLowerInvariant();

            var driveId = TryGetGoogleDriveId(uri);
            if (driveId != null)
            {
                return $"https://drive.usercontent.google.com/download?id={Uri.EscapeDataString(driveId)}&export=download&confirm=t";
            }

            if (host.EndsWith("dropbox.com"))
            {
                var query = uri.Query.TrimStart('?')
                    .Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Where(p => !p.StartsWith("dl=", StringComparison.OrdinalIgnoreCase))
                    .Append("dl=1");
                return new UriBuilder(uri) { Query = string.Join("&", query) }.Uri.ToString();
            }

            if (host.StartsWith("disk.yandex.") || host == "yadi.sk")
            {
                try
                {
                    var api = "https://cloud-api.yandex.net/v1/disk/public/resources/download?public_key=" + Uri.EscapeDataString(url);
                    using var response = await _http.GetAsync(api, cancellationToken).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                        if (doc.RootElement.TryGetProperty("href", out var href) && href.GetString() is { Length: > 0 } direct)
                        {
                            return direct;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoggingService.Instance.Warning("Failed to resolve Yandex Disk link", ex);
                }
            }

            return url;
        }

        public static string? TryGetGoogleDriveId(Uri uri)
        {
            var host = uri.Host.ToLowerInvariant();
            if (host != "drive.google.com" && host != "drive.usercontent.google.com" && host != "docs.google.com")
            {
                return null;
            }

            var match = Regex.Match(uri.AbsolutePath, @"/file/d/([A-Za-z0-9_-]{10,})");
            if (match.Success) return match.Groups[1].Value;

            match = Regex.Match(uri.Query, @"[?&]id=([A-Za-z0-9_-]{10,})");
            return match.Success ? match.Groups[1].Value : null;
        }

        /// <summary>Google Drive shows a confirmation form for big files; replay it as a GET request.</summary>
        public static string? TryBuildDriveConfirmUrl(string html)
        {
            var form = Regex.Match(html, @"<form[^>]*id=""download-form""[^>]*action=""([^""]+)""", RegexOptions.IgnoreCase);
            if (!form.Success)
            {
                form = Regex.Match(html, @"<form[^>]*action=""([^""]*drive\.usercontent\.google\.com[^""]*)""", RegexOptions.IgnoreCase);
            }

            if (!form.Success) return null;

            var action = WebUtility.HtmlDecode(form.Groups[1].Value);
            var parameters = new List<string>();
            foreach (Match input in Regex.Matches(html, @"<input[^>]*type=""hidden""[^>]*>", RegexOptions.IgnoreCase))
            {
                var name = Regex.Match(input.Value, @"name=""([^""]+)""");
                var value = Regex.Match(input.Value, @"value=""([^""]*)""");
                if (name.Success)
                {
                    parameters.Add(
                        $"{Uri.EscapeDataString(WebUtility.HtmlDecode(name.Groups[1].Value))}={Uri.EscapeDataString(WebUtility.HtmlDecode(value.Groups[1].Value))}");
                }
            }

            if (parameters.Count == 0) return null;
            return action + (action.Contains('?') ? "&" : "?") + string.Join("&", parameters);
        }

        #endregion

        private static async Task<string> ReadSmallTextAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[256 * 1024];
            var total = 0;
            int read;
            while (total < buffer.Length &&
                   (read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
            }

            return System.Text.Encoding.UTF8.GetString(buffer, 0, total);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // best effort
            }
        }

        private static string Sanitize(string url)
        {
            try
            {
                var uri = new Uri(url);
                return $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}";
            }
            catch
            {
                return "invalid_url";
            }
        }

        /// <summary>Sliding-window speed measurement (smooth, reacts within a few seconds).</summary>
        private sealed class SpeedMeter
        {
            private readonly Queue<(DateTime Time, long Bytes)> _samples = new();
            private long _windowBytes;

            public double Speed { get; private set; }

            public void Add(long bytes)
            {
                var now = DateTime.UtcNow;
                _samples.Enqueue((now, bytes));
                _windowBytes += bytes;

                while (_samples.Count > 1 && (now - _samples.Peek().Time).TotalSeconds > 4)
                {
                    _windowBytes -= _samples.Dequeue().Bytes;
                }

                var span = (now - _samples.Peek().Time).TotalSeconds;
                if (span >= 0.4)
                {
                    Speed = _windowBytes / span;
                }
            }

            public void Reset()
            {
                _samples.Clear();
                _windowBytes = 0;
                Speed = 0;
            }
        }
    }
}
