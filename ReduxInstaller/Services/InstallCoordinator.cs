using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using ReduxInstaller.Models;
using ReduxInstaller.Utilities;

namespace ReduxInstaller.Services
{
    public enum OperationStage
    {
        Idle,
        Downloading,
        Analyzing,
        Installing,
        Removing,
        Completed,
        Failed
    }

    /// <summary>
    /// Runs "download → check → back up → install" and "remove" as one operation and exposes its
    /// progress as bindable properties. It lives outside the views, so switching pages never loses progress.
    /// </summary>
    public sealed class InstallCoordinator : INotifyPropertyChanged
    {
        private const long DiskSpaceMargin = 200L * 1024 * 1024;

        private readonly GtaVService _gta = new();
        private CancellationTokenSource? _cts;
        private PauseSwitch? _pause;

        private OperationStage _stage = OperationStage.Idle;
        private string _modName = "";
        private double _percent;
        private bool _isIndeterminate;
        private string _statusText = "";
        private string _detailText = "";
        private string _speedText = "";
        private string _etaText = "";
        private bool _isPaused;
        private string _resultTitle = "";
        private string _resultMessage = "";

        public static InstallCoordinator Instance { get; } = new();

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Raised when an install finished successfully (used for the tray notification).</summary>
        public event EventHandler? InstallCompleted;

        private InstallCoordinator()
        {
        }

        #region Bindable state

        public OperationStage Stage
        {
            get => _stage;
            private set
            {
                if (_stage == value) return;
                _stage = value;
                Raise();
                Raise(nameof(IsBusy));
                Raise(nameof(IsIdle));
                Raise(nameof(IsCompleted));
                Raise(nameof(IsFailed));
                Raise(nameof(HasResult));
                Raise(nameof(CanPause));
                Raise(nameof(CanCancel));
                Raise(nameof(StepIndex));
                Raise(nameof(ShowTransferStats));
            }
        }

        public bool IsBusy => Stage is OperationStage.Downloading or OperationStage.Analyzing or OperationStage.Installing or OperationStage.Removing;
        public bool IsIdle => Stage == OperationStage.Idle;
        public bool IsCompleted => Stage == OperationStage.Completed;
        public bool IsFailed => Stage == OperationStage.Failed;
        public bool HasResult => Stage is OperationStage.Completed or OperationStage.Failed;
        public bool CanPause => Stage == OperationStage.Downloading;
        public bool CanCancel => Stage is OperationStage.Downloading or OperationStage.Analyzing or OperationStage.Installing;
        public bool ShowTransferStats => Stage == OperationStage.Downloading;

        /// <summary>0 = download, 1 = check, 2 = install, 3 = done.</summary>
        public int StepIndex => Stage switch
        {
            OperationStage.Downloading => 0,
            OperationStage.Analyzing => 1,
            OperationStage.Installing => 2,
            OperationStage.Completed => 3,
            _ => 0
        };

        public string ModName { get => _modName; private set => Set(ref _modName, value); }
        public double Percent { get => _percent; private set => Set(ref _percent, value); }
        public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }
        public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
        public string DetailText { get => _detailText; private set => Set(ref _detailText, value); }
        public string SpeedText { get => _speedText; private set => Set(ref _speedText, value); }
        public string EtaText { get => _etaText; private set => Set(ref _etaText, value); }
        public bool IsPaused { get => _isPaused; private set => Set(ref _isPaused, value); }
        public string ResultTitle { get => _resultTitle; private set => Set(ref _resultTitle, value); }
        public string ResultMessage { get => _resultMessage; private set => Set(ref _resultMessage, value); }

        #endregion

        #region Commands

        public Task InstallFromCatalogAsync(ReduxModItem mod)
        {
            if (string.IsNullOrWhiteSpace(mod.DownloadUrl))
            {
                NotificationService.Instance.ShowError(L.T("InstallFailedTitle"), L.T("ErrorNoDownloadUrl"));
                return Task.CompletedTask;
            }

            return RunInstallAsync(new InstallRequest { Name = mod.Title, Version = mod.Version, Source = mod.DownloadUrl, Url = mod.DownloadUrl });
        }

        public Task InstallFromUrlAsync(string url)
        {
            url = (url ?? "").Trim();
            if (url.Length == 0)
            {
                NotificationService.Instance.ShowWarning(L.T("ErrorUrlEmpty"));
                return Task.CompletedTask;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                NotificationService.Instance.ShowWarning(L.T("ErrorUrlInvalid"));
                return Task.CompletedTask;
            }

            return RunInstallAsync(new InstallRequest { Name = L.T("CustomModName"), Source = url, Url = url });
        }

        public Task InstallFromFileAsync(string path)
        {
            if (!File.Exists(path))
            {
                NotificationService.Instance.ShowError(L.T("InstallFailedTitle"), L.T("ErrorArchiveNotArchive"));
                return Task.CompletedTask;
            }

            return RunInstallAsync(new InstallRequest { Name = Path.GetFileNameWithoutExtension(path), Source = Path.GetFileName(path), LocalFile = path });
        }

        /// <summary>Installs an archive that is already in the library (no download).</summary>
        public Task InstallFromLibraryAsync(LibraryEntry entry)
        {
            var path = LibraryService.Instance.GetPath(entry);
            if (!File.Exists(path))
            {
                NotificationService.Instance.ShowError(L.T("InstallFailedTitle"), L.T("LibraryFileMissing"));
                return Task.CompletedTask;
            }

            return RunInstallAsync(new InstallRequest { Name = entry.Name, Version = entry.Version, Source = entry.Source, LocalFile = path });
        }

        /// <summary>
        /// Puts back the mod files that a game update overwrote or removed. The archive comes from the
        /// library, from the original link, or – for a mod installed from a file – from the user.
        /// </summary>
        public Task RepairAsync() => RunOnInstalledAsync(changeParts: false);

        /// <summary>
        /// Lets the user switch parts of the installed mod (sounds, ReShade, scripts…) on or off
        /// without installing it again. Needs the archive, like a repair.
        /// </summary>
        public Task ChangePartsAsync() => RunOnInstalledAsync(changeParts: true);

        private async Task RunOnInstalledAsync(bool changeParts)
        {
            if (IsBusy) return;

            var gtaPath = SettingsService.Instance.GetGtaVPath();
            var manifest = ModInstallService.Instance.LoadManifest(gtaPath);
            var package = manifest?.LatestPackage;
            if (gtaPath == null || manifest == null || package == null)
            {
                NotificationService.Instance.ShowInfo(L.T("NothingInstalledTitle"));
                return;
            }

            if (changeParts)
            {
                // Parts taken from several mods (Redux from one, gun pack from another): which one to change?
                var candidates = Enumerable.Reverse(manifest.Packages).ToList();
                if (candidates.Count > 1)
                {
                    var index = await NotificationService.Instance.ChooseAsync(
                        L.T("ChoosePackageTitle"), L.T("ChoosePackageMessage"), candidates.Select(p => p.Name).ToList());
                    if (index < 0) return;
                    package = candidates[index];
                }
            }
            else
            {
                // Repair the mod whose files are actually damaged.
                var owner = await Task.Run(() => ModInstallService.Instance.FindDamagedOwner(gtaPath));
                package = manifest.Packages.LastOrDefault(p => string.Equals(p.Name, owner, StringComparison.OrdinalIgnoreCase)) ?? package;
            }

            var request = new InstallRequest
            {
                Name = package.Name,
                Version = package.Version,
                Source = package.Source ?? "",
                Repair = !changeParts,
                ChangeParts = changeParts
            };

            var cached = LibraryService.Instance.Find(package.Source);
            if (cached != null)
            {
                request.LocalFile = LibraryService.Instance.GetPath(cached);
            }
            else if (Uri.TryCreate(package.Source, UriKind.Absolute, out var uri) &&
                     (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                request.Url = package.Source;
            }
            else
            {
                await NotificationService.Instance.AlertAsync(
                    L.T("RepairPickTitle"), L.F(changeParts ? "PartsPickMessage" : "RepairPickMessage", package.Name));
                var file = GameFolderActions.PickArchive();
                if (file == null) return;
                request.LocalFile = file;
            }

            await RunInstallAsync(request);
        }

        public void TogglePause()
        {
            if (_pause == null || Stage != OperationStage.Downloading) return;

            _pause.IsPaused = !_pause.IsPaused;
            IsPaused = _pause.IsPaused;
            if (IsPaused)
            {
                StatusText = L.T("StagePaused");
                SpeedText = "—";
                EtaText = "—";
            }
            else
            {
                StatusText = L.T("StageDownloading");
            }
        }

        public void Cancel()
        {
            if (!CanCancel) return;
            StatusText = L.T("StageCancelling");
            _cts?.Cancel();
        }

        /// <summary>Hides the result card (after "Done" / "Close").</summary>
        public void Dismiss()
        {
            if (HasResult) Stage = OperationStage.Idle;
        }

        #endregion

        #region Install

        private sealed class InstallRequest
        {
            public string Name { get; init; } = "";
            public string? Version { get; init; }
            public string Source { get; init; } = "";
            public string? Url { get; set; }
            public string? LocalFile { get; set; }
            public bool Repair { get; init; }
            public bool ChangeParts { get; init; }
        }

        private async Task RunInstallAsync(InstallRequest request)
        {
            if (IsBusy) return;

            var name = request.Name;
            var version = request.Version;
            var source = request.Source;
            var repair = request.Repair;
            var changeParts = request.ChangeParts;

            var gtaPath = SettingsService.Instance.GetGtaVPath();
            if (!_gta.IsValidGtaVInstallation(gtaPath))
            {
                NotificationService.Instance.ShowError(L.T("ErrorGtaVNotFound"), L.T("ErrorGtaVNotFoundHint"));
                return;
            }

            if (!await EnsureGameClosedAndWritableAsync(gtaPath!)) return;

            // The package name is what ties files to their mod: two different mods must not share one.
            if (!repair && !changeParts) name = UniquePackageName(name, source, gtaPath!);

            // Whether the mod that is installed now is removed first is decided later, once it is
            // known which parts of the new archive the user wants.
            var replaceExisting = false;
            var addToExisting = false;

            if (IsBusy) return;

            _cts = new CancellationTokenSource();
            _pause = new PauseSwitch();
            var token = _cts.Token;
            string? downloadedFile = null;
            string? downloadFolder = null;
            string? archiveFormat = null;          // set once the archive has been read successfully
            List<string>? archiveContents = null;

            ModName = name;
            Percent = 0;
            IsPaused = false;
            DetailText = "";
            SpeedText = "—";
            EtaText = "—";
            ResultTitle = "";
            ResultMessage = "";

            try
            {
                async Task<string> DownloadArchiveAsync()
                {
                    Stage = OperationStage.Downloading;
                    IsIndeterminate = true;
                    StatusText = L.T("StageConnecting");

                    downloadFolder = ChooseDownloadFolder(gtaPath!);
                    downloadedFile = Path.Combine(downloadFolder, $"redux_{Guid.NewGuid():N}.download");

                    var downloadProgress = new Progress<DownloadProgressInfo>(OnDownloadProgress);
                    await DownloadService.Instance.DownloadAsync(
                        request.Url!, downloadedFile, downloadProgress, _pause,
                        () => SettingsService.Instance.GetSpeedLimit(), token);
                    return downloadedFile;
                }

                async Task<InstallPlan> AnalyzeAsync(string path)
                {
                    Stage = OperationStage.Analyzing;
                    IsIndeterminate = true;
                    StatusText = L.T("StageAnalyzing");
                    DetailText = "";
                    return await Task.Run(() => ModInstallService.Instance.Analyze(path, gtaPath!), token);
                }

                // An archive that was downloaded before is taken from the library.
                var library = LibraryService.Instance;
                var cached = request.LocalFile == null && library.IsEnabled ? library.Find(request.Url) : null;

                string archivePath;
                InstallPlan plan;
                if (cached != null)
                {
                    archivePath = library.GetPath(cached);
                    try
                    {
                        plan = await AnalyzeAsync(archivePath);
                    }
                    catch (ArchiveException ex)
                    {
                        // The kept copy is damaged: forget it and download a fresh one.
                        LoggingService.Instance.Warning("Library archive is unreadable, downloading again", ex);
                        library.Remove(cached);
                        archivePath = await DownloadArchiveAsync();
                        plan = await AnalyzeAsync(archivePath);
                    }
                }
                else
                {
                    archivePath = request.LocalFile ?? await DownloadArchiveAsync();
                    plan = await AnalyzeAsync(archivePath);
                }

                if (plan.Variants.Count > 1)
                {
                    var index = await NotificationService.Instance.ChooseAsync(
                        L.T("VariantsTitle"), L.T("VariantsMessage"),
                        plan.Variants.Select(v => v.Replace('/', '\\')).ToList());
                    if (index < 0) throw new OperationCanceledException();

                    var chosen = plan.Variants[index];
                    plan = await Task.Run(() => ModInstallService.Instance.Analyze(archivePath, gtaPath!, chosen), token);
                }

                if (plan.Files.Count == 0)
                {
                    throw new InstallException(InstallError.NothingToInstall, "No installable files");
                }

                archiveContents = ModParts.Tags(plan.Files.Select(f => f.RelativePath));
                var contents = archiveContents;

                async Task KeepArchiveAsync(string format)
                {
                    // Keep the downloaded archive: re-installing or repairing will not need the internet.
                    if (downloadedFile == null || request.Url == null || !library.IsEnabled || !File.Exists(downloadedFile)) return;

                    IsIndeterminate = true;
                    StatusText = L.T("StageSavingArchive");
                    DetailText = "";
                    var keep = downloadedFile;
                    await Task.Run(() => library.Add(keep, name, version, request.Url, format, contents), CancellationToken.None);
                }

                if (changeParts)
                {
                    await ApplyPartsChangeAsync(plan, gtaPath!, name, version, token, KeepArchiveAsync);
                    return;
                }

                if (!plan.LooksLikeGtaMod && !repair)
                {
                    var proceed = await NotificationService.Instance.ConfirmAsync(
                        L.T("NotModTitle"), L.F("NotModMessage", plan.Files.Count), L.T("InstallAnyway"));
                    if (!proceed) throw new OperationCanceledException();
                }

                // From here on a cancelled install still keeps the archive (an archive rejected above is not kept).
                archiveFormat = plan.Format;

                // Several kinds of content (sounds, ReShade, scripts…): let the user leave some of it out.
                List<string>? keptParts = null;
                var parts = repair ? new List<ModPart>() : ModParts.Describe(plan);
                if (parts.Count > 1)
                {
                    var checks = parts.Select(p => new DialogCheck
                    {
                        Title = L.T(p.TitleKey),
                        Detail = L.T(p.TextKey),
                        Icon = p.IconKey,
                        Note = Fmt.Bytes(p.Bytes)
                    }).ToList();

                    var confirmed = await NotificationService.Instance.ChooseManyAsync(
                        L.T("PartsTitle"), L.T("PartsMessage"), checks, L.T("ActionInstall"));
                    if (!confirmed) throw new OperationCanceledException();

                    if (checks.Any(c => !c.IsChecked))
                    {
                        keptParts = parts.Where((_, i) => checks[i].IsChecked).Select(p => p.Id).ToList();
                        plan = ModParts.Filter(plan, keptParts);
                        LoggingService.Instance.Info($"Parts chosen by the user: {string.Join(", ", keptParts)}");
                    }
                }

                // Something is installed already. The parts being installed now always replace the same parts of
                // the old mod; what is left to decide is the rest of it (e.g. its Redux when only a gun pack is added).
                var existing = repair ? null : ModInstallService.Instance.LoadManifest(gtaPath);
                if (existing != null)
                {
                    var selected = ModParts.PartsThatCount(plan.Files.Select(f => f.RelativePath));
                    var uncovered = existing.Files.Where(f => !selected.Contains(ModParts.Classify(f.Path))).ToList();
                    if (uncovered.Count == 0)
                    {
                        replaceExisting = true;
                    }
                    else
                    {
                        var owners = string.Join(", ", uncovered.Select(existing.OwnerOf).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
                        var keptIds = ModParts.PartsOf(uncovered.Select(f => f.Path));
                        var kept = string.Join(", ", keptIds.Select(id => L.T("Part_" + id)));

                        // Keeping is the likely wish when the new mod has no Redux of its own (a gun pack, sounds…)
                        // and when the user has just switched off a part the game already has ("this Redux, but
                        // with the GunPack that is there").
                        var keepByDefault = !selected.Contains(ModParts.Core) ||
                                            parts.Any(p => !selected.Contains(p.Id) && keptIds.Contains(p.Id));
                        var choice = await NotificationService.Instance.AskAsync(new DialogRequest
                        {
                            Type = NotificationType.Info,
                            Title = L.T("KeepOldTitle"),
                            Message = L.F("KeepOldMessage", owners.Length > 0 ? owners : "Redux", kept, name),
                            PrimaryText = L.T(keepByDefault ? "KeepOldKeep" : "KeepOldRemove"),
                            SecondaryText = L.T(keepByDefault ? "KeepOldRemove" : "KeepOldKeep")
                        });

                        if (choice == DialogChoice.Dismissed) throw new OperationCanceledException();
                        addToExisting = (choice == DialogChoice.Primary) == keepByDefault;
                        replaceExisting = !addToExisting;
                    }
                }

                var free = _gta.GetAvailableDiskSpace(gtaPath!);
                if (free > 0 && free < plan.TotalBytes + DiskSpaceMargin)
                {
                    Fail(L.T("ErrorDiskSpace"), L.F("ErrorDiskSpaceDetailed", Fmt.Bytes(plan.TotalBytes + DiskSpaceMargin), Fmt.Bytes(free)));
                    return;
                }

                if (repair)
                {
                    plan = await Task.Run(() => ModInstallService.Instance.FilterForRepair(plan, gtaPath!, name), token);
                    if (plan.Files.Count == 0)
                    {
                        Fail(L.T("RepairNothingTitle"), L.T("RepairNothingMessage"));
                        return;
                    }
                }

                token.ThrowIfCancellationRequested();

                if (replaceExisting)
                {
                    // The new archive is downloaded and verified: only now is it safe to remove the old mod.
                    StatusText = L.T("StageRemovingOld");
                    var rootPrefix = plan.RootPrefix;
                    await Task.Run(() => ModInstallService.Instance.Uninstall(gtaPath!, false, null), CancellationToken.None);
                    plan = await Task.Run(() => ModInstallService.Instance.Analyze(archivePath, gtaPath!, rootPrefix), CancellationToken.None);
                    if (keptParts != null) plan = ModParts.Filter(plan, keptParts);
                }

                // ---- install
                Stage = OperationStage.Installing;
                IsIndeterminate = false;
                Percent = 0;
                StatusText = L.T("StageInstalling");

                var package = new InstalledPackage { Name = name, Version = version, Source = source };
                var installProgress = new Progress<InstallProgress>(OnInstallProgress);

                var manifest = await Task.Run(
                    () => ModInstallService.Instance.Install(plan, gtaPath!, package, installProgress, token, repair),
                    CancellationToken.None);

                if (addToExisting)
                {
                    // The new parts are in place: take out what the old mod had in those same parts.
                    manifest = await Task.Run(() => RemoveLeftovers(gtaPath!, plan), CancellationToken.None) ?? manifest;
                }

                await KeepArchiveAsync(plan.Format);

                HistoryService.Instance.Add(new HistoryEntry
                {
                    Action = repair ? HistoryEntry.Repaired : HistoryEntry.Installed,
                    Name = name,
                    Version = version,
                    Files = package.FileCount,
                    Bytes = package.TotalBytes
                });

                await AppState.Instance.RefreshAsync();

                Percent = 100;
                ResultTitle = L.T(repair ? "RepairDoneTitle" : "InstallDoneTitle");
                ResultMessage = repair
                    ? L.F("RepairDoneMessage", package.FileCount)
                    : L.F("InstallDoneMessage", package.FileCount, Fmt.Bytes(package.TotalBytes), manifest.ReplacedCount);
                Stage = OperationStage.Completed;
                InstallCompleted?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException)
            {
                // The download itself went fine: keep the archive, so the next try does not start from zero.
                if (archiveFormat != null && downloadedFile != null && request.Url != null &&
                    LibraryService.Instance.IsEnabled && File.Exists(downloadedFile))
                {
                    var keep = downloadedFile;
                    var format = archiveFormat;
                    var kept = archiveContents;
                    await Task.Run(() => LibraryService.Instance.Add(keep, name, version, request.Url, format, kept), CancellationToken.None);
                }

                Stage = OperationStage.Idle;
                NotificationService.Instance.ShowInfo(L.T("InstallCancelledTitle"), L.T("InstallCancelledMessage"));
                await AppState.Instance.RefreshAsync();
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Install failed", ex);
                Fail(L.T("InstallFailedTitle"), Describe(ex));
                await AppState.Instance.RefreshAsync();
            }
            finally
            {
                IsIndeterminate = false;
                IsPaused = false;
                _pause = null;
                _cts?.Dispose();
                _cts = null;
                CleanupDownload(downloadedFile, downloadFolder, gtaPath!);
            }
        }

        /// <summary>
        /// "Change parts": shows which parts of the archive are installed, then installs the ones that were
        /// switched on and takes out the ones that were switched off (their original files come back).
        /// </summary>
        private async Task ApplyPartsChangeAsync(
            InstallPlan plan, string gtaPath, string name, string? version, CancellationToken token, Func<string, Task> keepArchiveAsync)
        {
            var manifest = ModInstallService.Instance.LoadManifest(gtaPath)
                           ?? throw new InstallException(InstallError.NotInstalled, "Nothing is installed");

            var parts = ModParts.Describe(plan);
            if (parts.Count <= 1 && manifest.PackageNames.Count > 1)
            {
                // A gun pack or sound pack added next to another mod: nothing to switch, but it can go as a whole.
                await keepArchiveAsync(plan.Format);
                var gone = await NotificationService.Instance.ConfirmAsync(
                    L.F("RemovePackageTitle", name), L.T("RemovePackageMessage"), L.T("KeepOldRemove"));
                if (!gone) throw new OperationCanceledException();

                Stage = OperationStage.Installing;
                IsIndeterminate = true;
                StatusText = L.T("StageRemovingParts");
                DetailText = "";
                var taken = await Task.Run(
                    () => ModInstallService.Instance.Uninstall(
                        gtaPath, false, null, f => string.Equals(manifest.OwnerOf(f), name, StringComparison.OrdinalIgnoreCase)),
                    CancellationToken.None);
                var count = taken.Restored + taken.Removed + taken.KeptChanged;

                HistoryService.Instance.Add(new HistoryEntry { Action = HistoryEntry.PartsChanged, Name = name, Version = version, Files = count });
                await AppState.Instance.RefreshAsync();

                Percent = 100;
                IsIndeterminate = false;
                ResultTitle = L.T("PartsDoneTitle");
                ResultMessage = L.F("PartsDoneMessage", 0, count);
                Stage = OperationStage.Completed;
                return;
            }

            if (parts.Count <= 1)
            {
                await keepArchiveAsync(plan.Format);
                Stage = OperationStage.Idle;
                await NotificationService.Instance.AlertAsync(L.T("PartsSingleTitle"), L.T("PartsSingleMessage"));
                return;
            }

            bool IsOurs(ManifestFile file) => string.Equals(manifest.OwnerOf(file), name, StringComparison.OrdinalIgnoreCase);
            var installed = new HashSet<string>(ModParts.PartsOf(manifest.Files.Where(IsOurs).Select(f => f.Path)));
            var checks = parts.Select(p => new DialogCheck
            {
                Title = L.T(p.TitleKey),
                Detail = L.T(p.TextKey),
                Icon = p.IconKey,
                Note = Fmt.Bytes(p.Bytes),
                IsChecked = installed.Contains(p.Id)
            }).ToList();

            var confirmed = await NotificationService.Instance.ChooseManyAsync(
                L.T("PartsChangeTitle"), L.T("PartsChangeMessage"), checks, L.T("PartsApply"));
            if (!confirmed) throw new OperationCanceledException();

            var toAdd = parts.Where((p, i) => checks[i].IsChecked && !installed.Contains(p.Id)).Select(p => p.Id).ToList();
            var toRemove = parts.Where((p, i) => !checks[i].IsChecked && installed.Contains(p.Id)).Select(p => p.Id).ToHashSet();

            if (toAdd.Count == 0 && toRemove.Count == 0)
            {
                await keepArchiveAsync(plan.Format);
                Stage = OperationStage.Idle;
                NotificationService.Instance.ShowInfo(L.T("PartsNoChange"));
                return;
            }

            LoggingService.Instance.Info(
                $"Changing parts of '{name}': add [{string.Join(", ", toAdd)}], remove [{string.Join(", ", toRemove)}]");

            var addedFiles = 0;
            long addedBytes = 0;
            if (toAdd.Count > 0)
            {
                var addPlan = ModParts.Filter(plan, toAdd);

                // Another mod has these parts now (its gun pack, its sounds…): they give way, so ask first.
                var displaced = manifest.Files.Where(f => !IsOurs(f) && toAdd.Contains(ModParts.Classify(f.Path))).ToList();
                if (displaced.Count > 0)
                {
                    var theirs = string.Join(", ", displaced.Select(manifest.OwnerOf).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
                    var what = string.Join(", ", ModParts.PartsOf(displaced.Select(f => f.Path)).Select(id => L.T("Part_" + id)));
                    var agreed = await NotificationService.Instance.ConfirmAsync(
                        L.T("PartsDisplaceTitle"), L.F("PartsDisplaceMessage", name, what, theirs), L.T("PartsApply"));
                    if (!agreed) throw new OperationCanceledException();
                }

                var free = _gta.GetAvailableDiskSpace(gtaPath);
                if (free > 0 && free < addPlan.TotalBytes + DiskSpaceMargin)
                {
                    Fail(L.T("ErrorDiskSpace"), L.F("ErrorDiskSpaceDetailed", Fmt.Bytes(addPlan.TotalBytes + DiskSpaceMargin), Fmt.Bytes(free)));
                    return;
                }

                token.ThrowIfCancellationRequested();
                Stage = OperationStage.Installing;
                IsIndeterminate = false;
                Percent = 0;
                StatusText = L.T("StageInstalling");

                // "repair" mode: the files join the installed mod, no new layer is recorded.
                var package = new InstalledPackage { Name = name, Version = version };
                var progress = new Progress<InstallProgress>(OnInstallProgress);
                await Task.Run(
                    () => ModInstallService.Instance.Install(addPlan, gtaPath, package, progress, token, repair: true),
                    CancellationToken.None);
                addedFiles = package.FileCount;
                addedBytes = package.TotalBytes;

                // The same parts of another mod (its gun pack, its sounds…) give way to the ones just added.
                await Task.Run(() => RemoveLeftovers(gtaPath, addPlan), CancellationToken.None);
            }

            var removedFiles = 0;
            if (toRemove.Count > 0)
            {
                Stage = OperationStage.Installing;
                IsIndeterminate = true;
                StatusText = L.T("StageRemovingParts");
                DetailText = "";

                var result = await Task.Run(
                    () => ModInstallService.Instance.Uninstall(
                        gtaPath, false, null, f => IsOurs(f) && toRemove.Contains(ModParts.Classify(f.Path))),
                    CancellationToken.None);
                removedFiles = result.Restored + result.Removed + result.KeptChanged;
            }

            await keepArchiveAsync(plan.Format);

            HistoryService.Instance.Add(new HistoryEntry
            {
                Action = HistoryEntry.PartsChanged,
                Name = name,
                Version = version,
                Files = addedFiles + removedFiles,
                Bytes = addedBytes
            });

            await AppState.Instance.RefreshAsync();

            Percent = 100;
            IsIndeterminate = false;
            ResultTitle = L.T("PartsDoneTitle");
            ResultMessage = L.F("PartsDoneMessage", addedFiles, removedFiles);
            Stage = OperationStage.Completed;
        }

        /// <summary>
        /// After parts were installed next to another mod: removes the files that mod had in those same parts
        /// and that the new archive did not overwrite, so two gun packs (or two Redux builds) never get mixed.
        /// </summary>
        private static InstallManifest? RemoveLeftovers(string gtaPath, InstallPlan installed)
        {
            var incoming = new HashSet<string>(installed.Files.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase);
            var parts = new HashSet<string>(ModParts.PartsThatCount(incoming));

            ModInstallService.Instance.Uninstall(
                gtaPath, false, null, f => parts.Contains(ModParts.Classify(f.Path)) && !incoming.Contains(f.Path));
            return ModInstallService.Instance.LoadManifest(gtaPath);
        }

        /// <summary>
        /// A name no other installed mod has. Two different mods called the same (every install from a pasted
        /// link, for one) would otherwise merge into a single package; the same mod again keeps its name.
        /// </summary>
        private static string UniquePackageName(string name, string source, string gtaPath)
        {
            var packages = ModInstallService.Instance.LoadManifest(gtaPath)?.Packages;
            if (packages == null) return name;

            static bool Same(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

            var again = packages.FirstOrDefault(p => Same(p.Source, source) &&
                (Same(p.Name, name) || p.Name.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase)));
            if (again != null) return again.Name;
            if (!packages.Any(p => Same(p.Name, name))) return name;

            for (var i = 2; ; i++)
            {
                var candidate = $"{name} ({i})";
                if (!packages.Any(p => Same(p.Name, candidate))) return candidate;
            }
        }

        private void OnDownloadProgress(DownloadProgressInfo info)
        {
            if (Stage != OperationStage.Downloading) return;

            IsIndeterminate = info.TotalBytes is not > 0;
            Percent = info.Percent;
            DetailText = info.TotalBytes is > 0
                ? $"{Fmt.Bytes(info.BytesReceived)} / {Fmt.Bytes(info.TotalBytes.Value)}"
                : Fmt.Bytes(info.BytesReceived);

            if (IsPaused)
            {
                StatusText = L.T("StagePaused");
                return;
            }

            if (info.IsReconnecting)
            {
                StatusText = L.T("StageReconnecting");
                SpeedText = "—";
                EtaText = "—";
                return;
            }

            StatusText = L.T("StageDownloading");
            SpeedText = Fmt.Speed(info.SpeedBytesPerSecond);
            EtaText = Fmt.Duration(info.TimeRemaining);
        }

        private void OnInstallProgress(InstallProgress info)
        {
            if (Stage != OperationStage.Installing) return;

            if (info.Stage == InstallStage.RollingBack)
            {
                IsIndeterminate = true;
                StatusText = L.T("StageRollingBack");
                DetailText = "";
                return;
            }

            Percent = info.Percent;
            DetailText = $"{L.F("FilesProgress", info.FilesDone, info.FilesTotal)}  ·  {Fmt.Bytes(info.BytesDone)} / {Fmt.Bytes(info.BytesTotal)}";
        }

        private void Fail(string title, string message)
        {
            ResultTitle = title;
            ResultMessage = message;
            Stage = OperationStage.Failed;
        }

        private static string Describe(Exception ex)
        {
            return ex switch
            {
                DownloadException { Error: DownloadError.NotAFile } => L.T("ErrorNotAFile"),
                DownloadException { Error: DownloadError.QuotaExceeded } => L.T("ErrorQuota"),
                DownloadException { Error: DownloadError.Http } d => L.F("ErrorHttp", (int?)d.StatusCode ?? 0),
                DownloadException => L.T("ErrorNetwork"),
                ArchiveException { Error: ArchiveError.NotAnArchive } => L.T("ErrorArchiveNotArchive"),
                ArchiveException { Error: ArchiveError.PasswordProtected } => L.T("ErrorArchivePassword"),
                ArchiveException { Error: ArchiveError.Empty } => L.T("ErrorNothingToInstall"),
                ArchiveException => L.T("ErrorArchiveCorrupted"),
                InstallException { Error: InstallError.NothingToInstall } => L.T("ErrorNothingToInstall"),
                InstallException { Error: InstallError.NoWriteAccess } => L.T("ErrorNoWriteAccess"),
                InstallException { Error: InstallError.GameFolderMissing } => L.T("ErrorGtaVNotFound"),
                UnauthorizedAccessException => L.T("ErrorNoWriteAccess"),
                IOException io when IsDiskFull(io) => L.T("ErrorDiskSpace"),
                IOException => L.T("ErrorFileInUse"),
                _ => $"{L.T("ErrorUnknown")} {ex.Message}"
            } + " " + L.T("ErrorRolledBackNote");
        }

        private static bool IsDiskFull(IOException ex)
        {
            const int ErrorDiskFull = 0x70;
            const int ErrorHandleDiskFull = 0x27;
            var code = ex.HResult & 0xFFFF;
            return code is ErrorDiskFull or ErrorHandleDiskFull;
        }

        /// <summary>Downloads go to the app data folder, or next to the game when the system drive is short on space.</summary>
        private string ChooseDownloadFolder(string gtaPath)
        {
            try
            {
                var temp = AppPaths.Temp;
                var tempRoot = Path.GetPathRoot(Path.GetFullPath(temp));
                var gameRoot = Path.GetPathRoot(Path.GetFullPath(gtaPath));

                if (!string.Equals(tempRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
                {
                    var tempFree = _gta.GetAvailableDiskSpace(temp);
                    var gameFree = _gta.GetAvailableDiskSpace(gtaPath);
                    if (tempFree < 8L * 1024 * 1024 * 1024 && gameFree > tempFree)
                    {
                        var folder = Path.Combine(ModInstallService.GetStateFolder(gtaPath), "tmp");
                        Directory.CreateDirectory(folder);
                        return folder;
                    }
                }

                return temp;
            }
            catch
            {
                return AppPaths.Temp;
            }
        }

        private static void CleanupDownload(string? file, string? folder, string gtaPath)
        {
            try
            {
                if (file != null && File.Exists(file)) File.Delete(file);

                var state = ModInstallService.GetStateFolder(gtaPath);
                if (folder != null && folder.StartsWith(state, StringComparison.OrdinalIgnoreCase))
                {
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                    if (Directory.Exists(state) && !Directory.EnumerateFileSystemEntries(state).Any()) Directory.Delete(state);
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to clean up the downloaded archive", ex);
            }
        }

        #endregion

        #region Remove

        public async Task RemoveAsync()
        {
            if (IsBusy) return;

            var gtaPath = SettingsService.Instance.GetGtaVPath();
            var manifest = ModInstallService.Instance.LoadManifest(gtaPath);
            if (gtaPath == null || manifest == null)
            {
                NotificationService.Instance.ShowInfo(L.T("NothingInstalledTitle"));
                await AppState.Instance.RefreshAsync();
                return;
            }

            if (!await EnsureGameClosedAndWritableAsync(gtaPath)) return;

            var health = await Task.Run(() => ModInstallService.Instance.GetHealth(gtaPath, manifest));
            var restoreChanged = false;

            if (health.Changed > 0)
            {
                var choice = await NotificationService.Instance.AskAsync(new DialogRequest
                {
                    Type = NotificationType.Warning,
                    Title = L.T("RemoveChangedTitle"),
                    Message = L.F("RemoveChangedMessage", health.Changed),
                    PrimaryText = L.T("RemoveKeepCurrent"),
                    SecondaryText = L.T("RemoveRestoreAnyway")
                });

                if (choice == DialogChoice.Dismissed) return;
                restoreChanged = choice == DialogChoice.Secondary;
            }
            else
            {
                var confirmed = await NotificationService.Instance.ConfirmAsync(
                    L.T("RemoveConfirmTitle"),
                    L.F("RemoveConfirmMessage", manifest.ReplacedCount, manifest.AddedCount),
                    L.T("RemoveButton"),
                    danger: true);
                if (!confirmed) return;
            }

            ModName = manifest.DisplayName;
            Percent = 0;
            IsIndeterminate = false;
            DetailText = "";
            StatusText = L.T("StageRemoving");
            Stage = OperationStage.Removing;

            try
            {
                var progress = new Progress<InstallProgress>(info =>
                {
                    Percent = info.Percent;
                    DetailText = L.F("FilesProgress", info.FilesDone, info.FilesTotal);
                });

                var result = await Task.Run(() => ModInstallService.Instance.Uninstall(gtaPath, restoreChanged, progress));

                HistoryService.Instance.Add(new HistoryEntry
                {
                    Action = HistoryEntry.Removed,
                    Name = ModName,
                    Version = manifest.PackageNames.Count == 1 ? manifest.LatestPackage?.Version : null,
                    Files = manifest.Files.Count,
                    Bytes = manifest.TotalBytes
                });

                Stage = OperationStage.Idle;
                await AppState.Instance.RefreshAsync();

                var message = L.F("RemoveDoneMessage", result.Restored, result.Removed);
                if (result.KeptChanged > 0) message += " " + L.F("RemoveKeptNote", result.KeptChanged);

                if (result.Failed > 0)
                {
                    NotificationService.Instance.ShowWarning(L.T("RemovePartialTitle"), message + " " + L.F("RemoveFailedNote", result.Failed));
                }
                else
                {
                    NotificationService.Instance.ShowSuccess(L.T("RemoveDoneTitle"), message);
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Error("Remove failed", ex);
                Stage = OperationStage.Idle;
                NotificationService.Instance.ShowError(L.T("RemoveFailedTitle"), ex.Message);
                await AppState.Instance.RefreshAsync();
            }
        }

        #endregion

        #region Preconditions

        private async Task<bool> EnsureGameClosedAndWritableAsync(string gtaPath)
        {
            if (_gta.IsGameRunning(gtaPath))
            {
                await NotificationService.Instance.AlertAsync(L.T("GameRunningTitle"), L.T("GameRunningMessage"), NotificationType.Warning);
                return false;
            }

            if (_gta.HasWriteAccess(gtaPath)) return true;

            var restart = await NotificationService.Instance.ConfirmAsync(
                L.T("NoAccessTitle"), L.T("NoAccessMessage"), L.T("RestartAsAdmin"));
            if (restart) RestartElevated();
            return false;
        }

        public static void RestartElevated()
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;

                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", Arguments = App.RestartArgument });
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                // The user declined the UAC prompt.
                LoggingService.Instance.Warning("Elevation was not granted", ex);
            }
        }

        #endregion

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            Raise(name);
        }

        private void Raise([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
