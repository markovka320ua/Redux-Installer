using System.Text.Json;

namespace ReduxInstaller.Services
{
    public sealed class LibraryEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string? Version { get; set; }

        /// <summary>Where the archive came from (download link). Used to find it again.</summary>
        public string Source { get; set; } = "";

        public string FileName { get; set; } = "";
        public long Size { get; set; }
        public DateTime AddedUtc { get; set; }

        /// <summary>What is inside ("redux", "gunpack", "sounds"); null for archives kept by older versions.</summary>
        public List<string>? Contents { get; set; }
    }

    /// <summary>
    /// Downloaded archives kept on disk, so a Redux can be re-installed, repaired or swapped
    /// for another one without downloading it again.
    /// </summary>
    public sealed class LibraryService
    {
        private const string IndexName = "library.json";

        /// <summary>Copying to another drive must leave at least this much free space there.</summary>
        private const long FreeSpaceReserve = 2L * 1024 * 1024 * 1024;

        private readonly string? _folderOverride;
        private readonly object _gate = new();
        private List<LibraryEntry> _entries = new();
        private string? _loadedFrom;

        public static LibraryService Instance { get; } = new();

        public event EventHandler? Changed;

        private LibraryService()
        {
        }

        /// <summary>For tests: keep the library in the given folder.</summary>
        public LibraryService(string folder)
        {
            _folderOverride = folder;
        }

        public string Folder
            => _folderOverride ?? SettingsService.Instance.LibraryFolder ?? Path.Combine(AppPaths.DataDir, "Library");

        public bool IsEnabled => _folderOverride != null || SettingsService.Instance.KeepArchives;

        /// <summary>Entries whose archive is still on disk, newest first.</summary>
        public IReadOnlyList<LibraryEntry> Entries
        {
            get
            {
                lock (_gate)
                {
                    EnsureLoaded();
                    return _entries.Where(e => File.Exists(GetPath(e))).OrderByDescending(e => e.AddedUtc).ToList();
                }
            }
        }

        public long TotalBytes => Entries.Sum(e => e.Size);

        public string GetPath(LibraryEntry entry) => Path.Combine(Folder, entry.FileName);

        public LibraryEntry? Find(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return null;
            return Entries.FirstOrDefault(e => string.Equals(e.Source, source, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Moves a downloaded archive into the library. Returns null (and leaves the file alone)
        /// when the library drive is short on space or the move fails.
        /// </summary>
        public LibraryEntry? Add(
            string archivePath, string name, string? version, string source, string format, IReadOnlyList<string>? contents = null)
        {
            try
            {
                var folder = Folder;
                Directory.CreateDirectory(folder);

                var info = new FileInfo(archivePath);
                if (!info.Exists) return null;

                var sameDrive = string.Equals(
                    Path.GetPathRoot(Path.GetFullPath(archivePath)),
                    Path.GetPathRoot(Path.GetFullPath(folder)),
                    StringComparison.OrdinalIgnoreCase);

                if (!sameDrive)
                {
                    var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
                    if (free < info.Length + FreeSpaceReserve)
                    {
                        LoggingService.Instance.Info("Library: not enough free space to keep the archive");
                        return null;
                    }
                }

                var entry = new LibraryEntry
                {
                    Name = name,
                    Version = version,
                    Source = source,
                    Size = info.Length,
                    AddedUtc = DateTime.UtcNow,
                    Contents = contents?.ToList()
                };
                entry.FileName = BuildFileName(name, version, entry.Id, format);

                File.Move(archivePath, GetPath(entry), overwrite: true);

                lock (_gate)
                {
                    EnsureLoaded();

                    // One archive per source: a newer download replaces the older one.
                    foreach (var old in _entries.Where(e => string.Equals(e.Source, source, StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        TryDelete(GetPath(old));
                        _entries.Remove(old);
                    }

                    _entries.Add(entry);
                    Save();
                }

                LoggingService.Instance.Info($"Library: kept '{entry.FileName}' ({entry.Size} bytes)");
                Changed?.Invoke(this, EventArgs.Empty);
                return entry;
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Library: failed to keep the archive", ex);
                return null;
            }
        }

        public void Remove(LibraryEntry entry)
        {
            lock (_gate)
            {
                EnsureLoaded();
                TryDelete(GetPath(entry));
                _entries.RemoveAll(e => e.Id == entry.Id);
                Save();
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Deletes every kept archive. Returns the number of freed bytes.</summary>
        public long Clear()
        {
            long freed = 0;
            lock (_gate)
            {
                EnsureLoaded();
                foreach (var entry in _entries)
                {
                    var path = GetPath(entry);
                    try
                    {
                        if (!File.Exists(path)) continue;
                        var size = new FileInfo(path).Length;
                        File.Delete(path);
                        freed += size;
                    }
                    catch (Exception ex)
                    {
                        LoggingService.Instance.Warning($"Library: failed to delete {entry.FileName}", ex);
                    }
                }

                _entries = _entries.Where(e => File.Exists(GetPath(e))).ToList();
                Save();
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return freed;
        }

        private static string BuildFileName(string name, string? version, string id, string format)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var title = new string((name + (string.IsNullOrWhiteSpace(version) ? "" : " " + version))
                .Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (title.Length == 0) title = "Redux";
            if (title.Length > 60) title = title[..60].Trim();

            var extension = format.ToUpperInvariant() switch
            {
                "RAR" => ".rar",
                "7Z" or "7ZIP" or "SEVENZIP" => ".7z",
                _ => ".zip"
            };

            return $"{title} [{id[..8]}]{extension}";
        }

        private void EnsureLoaded()
        {
            var folder = Folder;
            if (string.Equals(_loadedFrom, folder, StringComparison.OrdinalIgnoreCase)) return;

            _loadedFrom = folder;
            _entries = new List<LibraryEntry>();
            try
            {
                var index = Path.Combine(folder, IndexName);
                if (File.Exists(index))
                {
                    _entries = JsonSerializer.Deserialize<List<LibraryEntry>>(File.ReadAllText(index)) ?? new();
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Library: failed to read the index", ex);
            }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(Path.Combine(Folder, IndexName),
                    JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Library: failed to save the index", ex);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Debug("Library: file is in use", ex);
            }
        }
    }
}
