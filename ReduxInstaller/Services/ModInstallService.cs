using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReduxInstaller.Services
{
    #region Models

    public sealed class PlannedFile
    {
        public string EntryPath { get; init; } = "";
        public string RelativePath { get; init; } = "";
        public long Size { get; init; }
        public bool Exists { get; init; }
    }

    public sealed class InstallPlan
    {
        public string ArchivePath { get; init; } = "";
        public string Format { get; init; } = "";
        public string RootPrefix { get; init; } = "";
        public bool LooksLikeGtaMod { get; init; }
        public IReadOnlyList<string> Variants { get; init; } = Array.Empty<string>();
        public List<PlannedFile> Files { get; init; } = new();
        public long TotalBytes { get; init; }
        public int ReplaceCount { get; init; }
        public int NewCount { get; init; }
        public int SkippedCount { get; init; }
        public int ProtectedCount { get; init; }

        /// <summary>The same plan narrowed down to the given files (counters are recalculated).</summary>
        public InstallPlan WithFiles(List<PlannedFile> files) => new()
        {
            ArchivePath = ArchivePath,
            Format = Format,
            RootPrefix = RootPrefix,
            LooksLikeGtaMod = LooksLikeGtaMod,
            Variants = Variants,
            Files = files,
            TotalBytes = files.Sum(f => f.Size),
            ReplaceCount = files.Count(f => f.Exists),
            NewCount = files.Count(f => !f.Exists),
            SkippedCount = SkippedCount + (Files.Count - files.Count),
            ProtectedCount = ProtectedCount
        };
    }

    public sealed class ManifestFile
    {
        public string Path { get; set; } = "";

        /// <summary>"added" – the file did not exist before; "replaced" – the original is kept in the backup folder.</summary>
        public string Action { get; set; } = ManifestActions.Added;

        public long Size { get; set; }
        public long LastWriteUtcTicks { get; set; }

        /// <summary>Name of the package this file came from (null in manifests written before 4.4).</summary>
        public string? Owner { get; set; }
    }

    public static class ManifestActions
    {
        public const string Added = "added";
        public const string Replaced = "replaced";
    }

    public sealed class InstalledPackage
    {
        public string Name { get; set; } = "";
        public string? Version { get; set; }
        public string? Source { get; set; }
        public DateTime InstalledAtUtc { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
    }

    public sealed class InstallManifest
    {
        public int Schema { get; set; } = 1;
        public string? AppVersion { get; set; }
        public List<InstalledPackage> Packages { get; set; } = new();
        public List<ManifestFile> Files { get; set; } = new();

        [JsonIgnore]
        public InstalledPackage? LatestPackage => Packages.Count > 0 ? Packages[^1] : null;

        /// <summary>The package a file came from; files of older manifests belong to the latest package.</summary>
        public string OwnerOf(ManifestFile file) => file.Owner ?? LatestPackage?.Name ?? "";

        /// <summary>
        /// Writes the owner into the files that have none (a manifest written before 4.4): they belong to the mod
        /// that was installed last. Has to happen before another package is added, or they would pass to that one.
        /// </summary>
        public void AdoptLegacyFiles()
        {
            var owner = LatestPackage?.Name;
            if (string.IsNullOrEmpty(owner)) return;
            foreach (var file in Files) file.Owner ??= owner;
        }

        /// <summary>Names of the installed mods, without repeats.</summary>
        [JsonIgnore]
        public IReadOnlyList<string> PackageNames => Packages
            .Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>What is installed, in one line: "Redux Alpha + Guns Only" when the parts come from two mods.</summary>
        [JsonIgnore]
        public string DisplayName => PackageNames is { Count: > 0 } names ? string.Join(" + ", names) : "Redux";

        /// <summary>Forgets the packages that no longer have a single file installed.</summary>
        public void PrunePackages()
        {
            if (Files.Count == 0 || Files.Any(f => f.Owner == null)) return;

            var owners = new HashSet<string>(Files.Select(f => f.Owner!), StringComparer.OrdinalIgnoreCase);
            if (!Packages.Any(p => owners.Contains(p.Name))) return; // names do not line up: leave it alone
            Packages.RemoveAll(p => !owners.Contains(p.Name));
        }

        [JsonIgnore]
        public int ReplacedCount => Files.Count(f => f.Action == ManifestActions.Replaced);

        [JsonIgnore]
        public int AddedCount => Files.Count(f => f.Action == ManifestActions.Added);

        [JsonIgnore]
        public long TotalBytes => Files.Sum(f => f.Size);
    }

    public enum InstallStage
    {
        Installing,
        RollingBack,
        Removing
    }

    public sealed class InstallProgress
    {
        public InstallStage Stage { get; init; }
        public long BytesDone { get; init; }
        public long BytesTotal { get; init; }
        public int FilesDone { get; init; }
        public int FilesTotal { get; init; }
        public string? CurrentFile { get; init; }

        public double Percent => BytesTotal > 0
            ? Math.Clamp(BytesDone * 100.0 / BytesTotal, 0, 100)
            : FilesTotal > 0 ? Math.Clamp(FilesDone * 100.0 / FilesTotal, 0, 100) : 0;
    }

    public sealed class UninstallResult
    {
        public int Restored { get; set; }
        public int Removed { get; set; }

        /// <summary>Files changed after installation that were deliberately left as they are.</summary>
        public int KeptChanged { get; set; }

        public int Failed { get; set; }
    }

    public sealed class InstallHealth
    {
        public int Total { get; set; }
        public int Intact { get; set; }

        /// <summary>Present but different from what was installed (game update, manual edits).</summary>
        public int Changed { get; set; }

        public int Missing { get; set; }

        public bool IsHealthy => Changed == 0 && Missing == 0;
    }

    public enum InstallError
    {
        GameFolderMissing,
        NoWriteAccess,
        NothingToInstall,
        NotInstalled
    }

    public sealed class InstallException : Exception
    {
        public InstallError Error { get; }

        public InstallException(InstallError error, string message, Exception? inner = null) : base(message, inner)
        {
            Error = error;
        }
    }

    #endregion

    /// <summary>
    /// Transactional mod installer.
    /// <para>
    /// Before a game file is overwritten, the original is moved into
    /// <c>&lt;GTA V&gt;\_ReduxInstaller\backup</c> (same disk, so it is instant and costs no extra space).
    /// Every change is written to <c>manifest.json</c>, which makes it possible to remove
    /// the mod completely and put the original files back.
    /// </para>
    /// </summary>
    public sealed class ModInstallService
    {
        public const string StateFolderName = "_ReduxInstaller";
        private const string TempSuffix = ".rdxtmp";
        private static readonly TimeSpan TimestampTolerance = TimeSpan.FromSeconds(2);

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static ModInstallService Instance { get; } = new();

        private ModInstallService()
        {
        }

        public static string GetStateFolder(string gtaPath) => Path.Combine(gtaPath, StateFolderName);
        public static string GetBackupFolder(string gtaPath) => Path.Combine(gtaPath, StateFolderName, "backup");
        private static string GetManifestPath(string gtaPath) => Path.Combine(gtaPath, StateFolderName, "manifest.json");

        #region Manifest

        public InstallManifest? LoadManifest(string? gtaPath)
        {
            if (string.IsNullOrEmpty(gtaPath)) return null;

            try
            {
                var path = GetManifestPath(gtaPath);
                if (!File.Exists(path)) return null;

                var manifest = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(path));
                return manifest is { Files.Count: > 0 } ? manifest : null;
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to read install manifest", ex);
                return null;
            }
        }

        private static void SaveManifest(string gtaPath, InstallManifest manifest)
        {
            var path = GetManifestPath(gtaPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(manifest, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }

        #endregion

        #region Analysis

        /// <summary>Reads the archive and decides what goes where. Nothing is written to disk.</summary>
        public InstallPlan Analyze(string archivePath, string gtaPath, string? forcedRootPrefix = null)
        {
            using var archive = ArchiveFile.Open(archivePath);

            var detection = ModLayout.DetectRoot(archive.Entries.Select(e => e.Path));
            var prefix = forcedRootPrefix ?? detection.Prefix;
            var rootTarget = string.Equals(prefix, detection.Prefix, StringComparison.OrdinalIgnoreCase) ? detection.Target : "";
            var gtaRoot = Path.GetFullPath(gtaPath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

            var files = new List<PlannedFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skipped = 0;
            var protectedCount = 0;

            foreach (var entry in archive.Entries)
            {
                var relative = ModLayout.MapToRelativePath(entry.Path, prefix, out var wasProtected, rootTarget);
                if (wasProtected) protectedCount++;

                if (relative == null)
                {
                    skipped++;
                    continue;
                }

                // Never touch our own state folder and never leave the game folder.
                if (relative.StartsWith(StateFolderName + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    continue;
                }

                string target;
                try
                {
                    target = Path.GetFullPath(Path.Combine(gtaPath, relative));
                }
                catch
                {
                    skipped++;
                    continue;
                }

                if (!target.StartsWith(gtaRoot, StringComparison.OrdinalIgnoreCase) || !seen.Add(relative))
                {
                    skipped++;
                    continue;
                }

                files.Add(new PlannedFile
                {
                    EntryPath = entry.Path,
                    RelativePath = relative,
                    Size = entry.Size,
                    Exists = File.Exists(target)
                });
            }

            return new InstallPlan
            {
                ArchivePath = archivePath,
                Format = archive.Format,
                RootPrefix = prefix,
                LooksLikeGtaMod = detection.LooksLikeGtaMod,
                Variants = forcedRootPrefix == null ? detection.Variants : Array.Empty<string>(),
                Files = files,
                TotalBytes = files.Sum(f => f.Size),
                ReplaceCount = files.Count(f => f.Exists),
                NewCount = files.Count(f => !f.Exists),
                SkippedCount = skipped,
                ProtectedCount = protectedCount
            };
        }

        #endregion

        #region Install

        public InstallManifest Install(
            InstallPlan plan,
            string gtaPath,
            InstalledPackage package,
            IProgress<InstallProgress>? progress,
            CancellationToken cancellationToken,
            bool repair = false)
        {
            if (!Directory.Exists(gtaPath))
            {
                throw new InstallException(InstallError.GameFolderMissing, $"Game folder not found: {gtaPath}");
            }

            if (plan.Files.Count == 0)
            {
                throw new InstallException(InstallError.NothingToInstall, "The archive has no files to install");
            }

            var backupRoot = GetBackupFolder(gtaPath);
            try
            {
                Directory.CreateDirectory(backupRoot);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                throw new InstallException(InstallError.NoWriteAccess, "No write access to the game folder", ex);
            }

            var manifest = LoadManifest(gtaPath) ?? new InstallManifest();
            manifest.AdoptLegacyFiles();
            var known = manifest.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

            var planned = plan.Files.ToDictionary(f => f.EntryPath, StringComparer.Ordinal);
            var wanted = new HashSet<string>(planned.Keys, StringComparer.Ordinal);

            var sessionNew = new List<ManifestFile>();   // entries created by this run (can be rolled back)
            var takenOver = 0;                           // files of an installed mod overwritten by this run
            long bytesDone = 0;
            var filesDone = 0;
            var lastReport = DateTime.MinValue;
            var lastSave = DateTime.UtcNow;
            var buffer = new byte[1024 * 1024];
            string? currentTemp = null;

            void Report(string? currentFile, bool force = false)
            {
                var now = DateTime.UtcNow;
                if (!force && (now - lastReport).TotalMilliseconds < 80) return;
                lastReport = now;
                progress?.Report(new InstallProgress
                {
                    Stage = InstallStage.Installing,
                    BytesDone = bytesDone,
                    BytesTotal = plan.TotalBytes,
                    FilesDone = filesDone,
                    FilesTotal = plan.Files.Count,
                    CurrentFile = currentFile
                });
            }

            LoggingService.Instance.Info(
                $"Installing '{package.Name}' ({plan.Format}, root '{plan.RootPrefix}'): {plan.Files.Count} files, " +
                $"{plan.ReplaceCount} replace / {plan.NewCount} new");

            try
            {
                using var archive = ArchiveFile.Open(plan.ArchivePath);

                archive.ExtractFiles(wanted, (entry, stream) =>
                {
                    if (!planned.TryGetValue(entry.Path, out var file)) return;

                    var target = Path.Combine(gtaPath, file.RelativePath);
                    var temp = target + TempSuffix;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    currentTemp = temp;
                    cancellationToken.ThrowIfCancellationRequested();
                    Report(file.RelativePath, force: true);
                    using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                    {
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            bytesDone += read;
                            Report(file.RelativePath);
                        }
                    }

                    if (known.TryGetValue(file.RelativePath, out var existing))
                    {
                        // Already ours (re-install / second mod over the first): the original is safe in the backup.
                        if (File.Exists(target) && !IsIntact(existing, target))
                        {
                            // The game replaced this file after the installation (an update): its new version
                            // is the original worth keeping, the one saved earlier is stale.
                            var backup = Path.Combine(backupRoot, file.RelativePath);
                            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                            ClearReadOnly(target);
                            File.Move(target, backup, overwrite: true);
                            existing.Action = ManifestActions.Replaced;
                        }

                        ReplaceFile(temp, target);
                        Stamp(existing, target);
                        existing.Owner = package.Name;
                        takenOver++;
                    }
                    else
                    {
                        var record = new ManifestFile { Path = file.RelativePath, Owner = package.Name };
                        if (File.Exists(target))
                        {
                            var backup = Path.Combine(backupRoot, file.RelativePath);
                            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                            ClearReadOnly(target);
                            File.Move(target, backup, overwrite: true);
                            record.Action = ManifestActions.Replaced;
                        }
                        else
                        {
                            record.Action = ManifestActions.Added;
                        }

                        // Register before the final move, so a failure right here is still rolled back.
                        manifest.Files.Add(record);
                        known[record.Path] = record;
                        sessionNew.Add(record);

                        File.Move(temp, target, overwrite: true);
                        Stamp(record, target);
                    }

                    currentTemp = null;
                    filesDone++;

                    // Keep the manifest on disk reasonably fresh: a crash or power loss can still be undone.
                    if ((DateTime.UtcNow - lastSave).TotalSeconds >= 3)
                    {
                        SaveManifest(gtaPath, manifest);
                        lastSave = DateTime.UtcNow;
                    }
                }, cancellationToken);

                package.InstalledAtUtc = DateTime.UtcNow;
                package.FileCount = filesDone;
                package.TotalBytes = bytesDone;
                if (!repair)
                {
                    // Installing the same mod again replaces its earlier entry.
                    manifest.Packages.RemoveAll(p => string.Equals(p.Name, package.Name, StringComparison.OrdinalIgnoreCase));
                    manifest.Packages.Add(package);
                }

                manifest.PrunePackages();
                manifest.AppVersion = typeof(ModInstallService).Assembly.GetName().Version?.ToString(3);
                SaveManifest(gtaPath, manifest);

                Report(null, force: true);
                LoggingService.Instance.Info($"Install finished: {filesDone} files, {bytesDone} bytes");
                return manifest;
            }
            catch (Exception ex)
            {
                var cancelled = ex is OperationCanceledException;
                LoggingService.Instance.Warning(
                    cancelled ? "Install cancelled – rolling back" : "Install failed – rolling back", cancelled ? null : ex);

                TryDelete(currentTemp);
                if (!repair && takenOver > 0)
                {
                    // Files of the mod underneath already hold the new content and cannot be put back:
                    // record the new mod, so they have an owner that can be repaired, changed or removed.
                    package.InstalledAtUtc = DateTime.UtcNow;
                    package.FileCount = takenOver;
                    manifest.Packages.RemoveAll(p => string.Equals(p.Name, package.Name, StringComparison.OrdinalIgnoreCase));
                    manifest.Packages.Add(package);
                }

                Rollback(gtaPath, manifest, sessionNew, progress);
                throw;
            }
        }

        /// <summary>
        /// Narrows a plan down to the files of the installed mod that are missing or were changed
        /// (typically by a game update), so "repair" only rewrites what is actually broken.
        /// </summary>
        /// <param name="owner">When given, only the files that came from this package are considered.</param>
        public InstallPlan FilterForRepair(InstallPlan plan, string gtaPath, string? owner = null)
        {
            var manifest = LoadManifest(gtaPath)
                           ?? throw new InstallException(InstallError.NotInstalled, "Nothing is installed");
            var known = manifest.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

            var damaged = plan.Files.Where(file =>
            {
                if (!known.TryGetValue(file.RelativePath, out var record)) return false;
                if (owner != null && !string.Equals(manifest.OwnerOf(record), owner, StringComparison.OrdinalIgnoreCase)) return false;
                var target = Path.Combine(gtaPath, file.RelativePath);
                return !File.Exists(target) || !IsIntact(record, target);
            }).ToList();

            return new InstallPlan
            {
                ArchivePath = plan.ArchivePath,
                Format = plan.Format,
                RootPrefix = plan.RootPrefix,
                LooksLikeGtaMod = plan.LooksLikeGtaMod,
                Variants = plan.Variants,
                Files = damaged,
                TotalBytes = damaged.Sum(f => f.Size),
                ReplaceCount = damaged.Count,
                NewCount = 0,
                SkippedCount = plan.SkippedCount,
                ProtectedCount = plan.ProtectedCount
            };
        }

        /// <summary>The package whose files are damaged (missing or changed), or null when everything is intact.</summary>
        public string? FindDamagedOwner(string gtaPath)
        {
            var manifest = LoadManifest(gtaPath);
            if (manifest == null) return null;

            foreach (var record in manifest.Files)
            {
                var target = Path.Combine(gtaPath, record.Path);
                if (!File.Exists(target) || !IsIntact(record, target)) return manifest.OwnerOf(record);
            }

            return null;
        }

        private void Rollback(string gtaPath, InstallManifest manifest, List<ManifestFile> sessionNew, IProgress<InstallProgress>? progress)
        {
            var backupRoot = GetBackupFolder(gtaPath);
            var done = 0;

            foreach (var record in Enumerable.Reverse(sessionNew))
            {
                try
                {
                    var target = Path.Combine(gtaPath, record.Path);
                    TryDelete(target + TempSuffix);

                    if (record.Action == ManifestActions.Replaced)
                    {
                        var backup = Path.Combine(backupRoot, record.Path);
                        if (File.Exists(backup))
                        {
                            ClearReadOnly(target);
                            File.Move(backup, target, overwrite: true);
                        }
                    }
                    else if (File.Exists(target))
                    {
                        ClearReadOnly(target);
                        File.Delete(target);
                        RemoveEmptyParents(gtaPath, target);
                    }

                    manifest.Files.Remove(record);
                }
                catch (Exception ex)
                {
                    // Leave the record in the manifest so "Remove Redux" can finish the job later.
                    LoggingService.Instance.Error($"Rollback failed for {record.Path}", ex);
                }

                done++;
                progress?.Report(new InstallProgress
                {
                    Stage = InstallStage.RollingBack,
                    FilesDone = done,
                    FilesTotal = sessionNew.Count,
                    CurrentFile = record.Path
                });
            }

            try
            {
                if (manifest.Files.Count == 0)
                {
                    DeleteStateFolder(gtaPath);
                }
                else
                {
                    SaveManifest(gtaPath, manifest);
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to finalize rollback", ex);
            }
        }

        #endregion

        #region Uninstall

        /// <summary>
        /// Removes everything the installer added and puts the original files back.
        /// </summary>
        /// <param name="restoreChangedFiles">
        /// Files that were modified after installation (typically by a game update):
        /// false keeps their current version, true overwrites them with the saved originals.
        /// </param>
        /// <param name="only">
        /// When given, only the matching files are reverted and the rest of the mod stays installed
        /// (used to take a single part of a mod out).
        /// </param>
        public UninstallResult Uninstall(
            string gtaPath, bool restoreChangedFiles, IProgress<InstallProgress>? progress, Func<ManifestFile, bool>? only = null)
        {
            var manifest = LoadManifest(gtaPath)
                           ?? throw new InstallException(InstallError.NotInstalled, "Nothing is installed");

            var backupRoot = GetBackupFolder(gtaPath);
            var result = new UninstallResult();
            var remaining = new List<ManifestFile>();
            var done = 0;
            var total = only == null ? manifest.Files.Count : manifest.Files.Count(only);

            LoggingService.Instance.Info(
                $"Removing {(only == null ? "mod" : "part of the mod")}: {total} of {manifest.Files.Count} tracked files (restoreChanged={restoreChangedFiles})");

            foreach (var record in manifest.Files)
            {
                if (only != null && !only(record))
                {
                    remaining.Add(record);
                    continue;
                }

                try
                {
                    var target = Path.Combine(gtaPath, record.Path);
                    var backup = Path.Combine(backupRoot, record.Path);
                    var exists = File.Exists(target);
                    var intact = exists && IsIntact(record, target);

                    if (record.Action == ManifestActions.Added)
                    {
                        if (!exists)
                        {
                            result.Removed++;
                        }
                        else if (intact || restoreChangedFiles)
                        {
                            ClearReadOnly(target);
                            File.Delete(target);
                            RemoveEmptyParents(gtaPath, target);
                            result.Removed++;
                        }
                        else
                        {
                            result.KeptChanged++;
                        }
                    }
                    else
                    {
                        if (!File.Exists(backup))
                        {
                            // Nothing to restore from; the launcher's "verify files" will repair it.
                            LoggingService.Instance.Warning($"Backup missing for {record.Path}");
                            result.Failed++;
                        }
                        else if (!exists || intact || restoreChangedFiles)
                        {
                            if (exists) ClearReadOnly(target);
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            File.Move(backup, target, overwrite: true);
                            result.Restored++;
                        }
                        else
                        {
                            // The game (or the user) replaced this file after installation: the saved original is stale.
                            File.Delete(backup);
                            result.KeptChanged++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggingService.Instance.Error($"Failed to revert {record.Path}", ex);
                    remaining.Add(record);
                    result.Failed++;
                }

                done++;
                if (done % 5 == 0 || done == total)
                {
                    progress?.Report(new InstallProgress
                    {
                        Stage = InstallStage.Removing,
                        FilesDone = done,
                        FilesTotal = total,
                        CurrentFile = record.Path
                    });
                }
            }

            try
            {
                if (remaining.Count == 0)
                {
                    DeleteStateFolder(gtaPath);
                }
                else
                {
                    // Keep track of what could not be reverted (file in use, …) so the user can retry.
                    manifest.Files = remaining;
                    manifest.PrunePackages();
                    SaveManifest(gtaPath, manifest);
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Failed to clean up state folder", ex);
            }

            LoggingService.Instance.Info(
                $"Removal finished: restored {result.Restored}, removed {result.Removed}, kept {result.KeptChanged}, failed {result.Failed}");
            return result;
        }

        #endregion

        #region Status

        public InstallHealth GetHealth(string gtaPath, InstallManifest manifest)
        {
            var health = new InstallHealth { Total = manifest.Files.Count };

            foreach (var record in manifest.Files)
            {
                try
                {
                    var target = Path.Combine(gtaPath, record.Path);
                    if (!File.Exists(target)) health.Missing++;
                    else if (IsIntact(record, target)) health.Intact++;
                    else health.Changed++;
                }
                catch
                {
                    health.Missing++;
                }
            }

            return health;
        }

        public long GetBackupSize(string gtaPath)
        {
            try
            {
                var backup = GetBackupFolder(gtaPath);
                if (!Directory.Exists(backup)) return 0;

                return new DirectoryInfo(backup)
                    .EnumerateFiles("*", SearchOption.AllDirectories)
                    .Sum(f => f.Length);
            }
            catch
            {
                return 0;
            }
        }

        #endregion

        #region Helpers

        private static bool IsIntact(ManifestFile record, string target)
        {
            var info = new FileInfo(target);
            if (info.Length != record.Size) return false;

            var diff = info.LastWriteTimeUtc - new DateTime(record.LastWriteUtcTicks, DateTimeKind.Utc);
            return diff.Duration() <= TimestampTolerance;
        }

        private static void Stamp(ManifestFile record, string target)
        {
            var info = new FileInfo(target);
            record.Size = info.Length;
            record.LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
        }

        private static void ReplaceFile(string source, string target)
        {
            ClearReadOnly(target);
            File.Move(source, target, overwrite: true);
        }

        private static void ClearReadOnly(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }
            }
            catch
            {
                // the following file operation will report the real problem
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
                // best effort
            }
        }

        /// <summary>Deletes now-empty folders that only existed because of the mod.</summary>
        private static void RemoveEmptyParents(string gtaPath, string filePath)
        {
            try
            {
                var root = Path.GetFullPath(gtaPath).TrimEnd('\\', '/');
                var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));

                while (!string.IsNullOrEmpty(dir) &&
                       dir.Length > root.Length &&
                       dir.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                       Directory.Exists(dir) &&
                       !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch
            {
                // best effort
            }
        }

        private static void DeleteStateFolder(string gtaPath)
        {
            var state = GetStateFolder(gtaPath);
            if (!Directory.Exists(state)) return;

            // Only remove the backup tree when it holds no files any more – never throw originals away.
            var backup = GetBackupFolder(gtaPath);
            if (Directory.Exists(backup) &&
                Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Any())
            {
                File.Delete(GetManifestPath(gtaPath));
                return;
            }

            Directory.Delete(state, recursive: true);
        }

        #endregion
    }
}
