using System.ComponentModel;
using System.Runtime.CompilerServices;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Services
{
    public enum QueueState
    {
        Waiting,
        Downloading,
        Done,
        Failed
    }

    /// <summary>One archive waiting to be (or being) downloaded into the library.</summary>
    public sealed class QueueItem : INotifyPropertyChanged
    {
        private QueueState _state = QueueState.Waiting;
        private double _percent;
        private bool _isIndeterminate = true;
        private string _statusText = "";

        public string Name { get; init; } = "";
        public string? Version { get; init; }
        public string Url { get; init; } = "";

        internal CancellationTokenSource Cancellation { get; } = new();

        public QueueState State
        {
            get => _state;
            internal set
            {
                if (_state == value) return;
                _state = value;
                Raise();
                Raise(nameof(IsActive));
                Raise(nameof(IsFinished));
            }
        }

        public bool IsActive => State == QueueState.Downloading;
        public bool IsFinished => State is QueueState.Done or QueueState.Failed;

        public double Percent { get => _percent; internal set => Set(ref _percent, value); }
        public bool IsIndeterminate { get => _isIndeterminate; internal set => Set(ref _isIndeterminate, value); }
        public string StatusText { get => _statusText; internal set => Set(ref _statusText, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            Raise(name);
        }

        private void Raise([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public enum EnqueueResult
    {
        Added,
        AlreadyQueued,
        AlreadyInLibrary,
        LibraryDisabled,
        NoLink
    }

    /// <summary>
    /// Downloads several archives into the library one after another, without installing them.
    /// Lives on the UI thread: call it from there.
    /// </summary>
    public sealed class DownloadQueueService
    {
        private const string TempFolderName = "_queue";

        private readonly List<QueueItem> _items = new();
        private readonly LibraryService _library;
        private readonly Func<string, string, IProgress<DownloadProgressInfo>, CancellationToken, Task> _download;
        private readonly Func<string, string> _text;
        private bool _running;

#if !ENGINE_TESTS
        public static DownloadQueueService Instance { get; } = new(
            LibraryService.Instance,
            (url, file, progress, token) => DownloadService.Instance.DownloadAsync(
                url, file, progress, null, () => SettingsService.Instance.GetSpeedLimit(), token),
            L.T);
#endif

        /// <summary>The list changed (an item was added, removed, started or finished).</summary>
        public event EventHandler? Changed;

        /// <summary>For tests: any library and any way of fetching a file.</summary>
        public DownloadQueueService(
            LibraryService library,
            Func<string, string, IProgress<DownloadProgressInfo>, CancellationToken, Task> download,
            Func<string, string>? text = null)
        {
            _text = text ?? (key => key);
            _library = library;
            _download = download;
        }

        public IReadOnlyList<QueueItem> Items => _items.ToList();

        public int PendingCount => _items.Count(i => !i.IsFinished);

        /// <summary>Completes when the queue has nothing left to download.</summary>
        public Task Idle { get; private set; } = Task.CompletedTask;

        public EnqueueResult Enqueue(string name, string? version, string? url)
        {
            url = (url ?? "").Trim();
            if (url.Length == 0) return EnqueueResult.NoLink;
            if (!_library.IsEnabled) return EnqueueResult.LibraryDisabled;
            if (_library.Find(url) != null) return EnqueueResult.AlreadyInLibrary;

            if (_items.Any(i => !i.IsFinished && string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase)))
            {
                return EnqueueResult.AlreadyQueued;
            }

            // A second try replaces the earlier failed (or finished) row of the same archive.
            _items.RemoveAll(i => i.IsFinished && string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase));

            _items.Add(new QueueItem { Name = name, Version = version, Url = url, StatusText = _text("QueueWaiting") });
            Changed?.Invoke(this, EventArgs.Empty);

            if (!_running) Idle = RunAsync();
            return EnqueueResult.Added;
        }

        /// <summary>Takes a waiting item out of the queue, stops the one being downloaded, or hides a finished one.</summary>
        public void Remove(QueueItem item)
        {
            if (!_items.Contains(item)) return;

            if (item.State == QueueState.Downloading)
            {
                item.Cancellation.Cancel(); // the loop drops it
                return;
            }

            _items.Remove(item);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void ClearFinished()
        {
            if (_items.RemoveAll(i => i.IsFinished) > 0) Changed?.Invoke(this, EventArgs.Empty);
        }

        private async Task RunAsync()
        {
            _running = true;
            try
            {
                CleanTempFolder();

                while (_items.FirstOrDefault(i => i.State == QueueState.Waiting) is { } item)
                {
                    await DownloadOneAsync(item);
                }
            }
            finally
            {
                _running = false;
                RemoveTempFolder();
            }
        }

        private async Task DownloadOneAsync(QueueItem item)
        {
            item.State = QueueState.Downloading;
            item.IsIndeterminate = true;
            item.StatusText = _text("StageConnecting");
            Changed?.Invoke(this, EventArgs.Empty);

            string? temp = null;
            try
            {
                var folder = Path.Combine(_library.Folder, TempFolderName);
                Directory.CreateDirectory(folder);
                temp = Path.Combine(folder, $"{Guid.NewGuid():N}.download");

                var progress = new Progress<DownloadProgressInfo>(info =>
                {
                    if (item.State != QueueState.Downloading) return;

                    item.IsIndeterminate = info.TotalBytes is not > 0;
                    item.Percent = info.Percent;

                    var size = info.TotalBytes is > 0
                        ? $"{Fmt.Bytes(info.BytesReceived)} / {Fmt.Bytes(info.TotalBytes.Value)}"
                        : Fmt.Bytes(info.BytesReceived);
                    item.StatusText = info.IsReconnecting
                        ? _text("StageReconnecting")
                        : info.SpeedBytesPerSecond > 0 ? $"{size}  ·  {Fmt.Speed(info.SpeedBytesPerSecond)}" : size;
                });

                var token = item.Cancellation.Token;
                await _download(item.Url, temp, progress, token);

                item.IsIndeterminate = true;
                item.StatusText = _text("StageSavingArchive");

                // Opening it proves this really is an archive (and tells us which kind).
                var file = temp;
                var (format, contents) = await Task.Run(() =>
                {
                    using var archive = ArchiveFile.Open(file);
                    var paths = archive.Entries.Select(e => e.Path).ToList();
                    var root = ModLayout.DetectRoot(paths);
                    var relative = paths.Select(p => ModLayout.MapToRelativePath(p, root.Prefix, out _, root.Target)).Where(p => p != null).Select(p => p!);
                    return (archive.Format, ModParts.Tags(relative));
                }, token);

                var entry = await Task.Run(
                    () => _library.Add(file, item.Name, item.Version, item.Url, format, contents), CancellationToken.None);
                if (entry == null) throw new IOException("The archive could not be moved into the library");

                item.IsIndeterminate = false;
                item.Percent = 100;
                item.StatusText = $"{_text("QueueDone")}  ·  {Fmt.Bytes(entry.Size)}";
                item.State = QueueState.Done;
                LoggingService.Instance.Info($"Queue: '{item.Name}' is in the library");
            }
            catch (OperationCanceledException)
            {
                _items.Remove(item);
                LoggingService.Instance.Info($"Queue: '{item.Name}' was cancelled");
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error($"Queue: failed to download '{item.Name}'", ex);
                item.IsIndeterminate = false;
                item.Percent = 0;
                item.StatusText = ex is ArchiveException ? _text("ErrorArchiveNotArchive") : _text("QueueFailed");
                item.State = QueueState.Failed;
            }
            finally
            {
                TryDelete(temp);
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Unfinished downloads of an earlier run are useless: remove them.</summary>
        private void CleanTempFolder()
        {
            try
            {
                var folder = Path.Combine(_library.Folder, TempFolderName);
                if (!Directory.Exists(folder)) return;
                foreach (var file in Directory.EnumerateFiles(folder, "*.download")) TryDelete(file);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Queue: failed to clean the temp folder", ex);
            }
        }

        private void RemoveTempFolder()
        {
            try
            {
                var folder = Path.Combine(_library.Folder, TempFolderName);
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch
            {
                // An empty folder left behind is harmless.
            }
        }

        private static void TryDelete(string? path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // Best effort: the next run cleans the folder again.
            }
        }
    }
}
