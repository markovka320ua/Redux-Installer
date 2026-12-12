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

            return RunInstallAsync(mod.Title, mod.Version, mod.DownloadUrl, mod.DownloadUrl, localFile: null);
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

            return RunInstallAsync(L.T("CustomModName"), null, url, url, localFile: null);
        }

        public Task InstallFromFileAsync(string path)
        {
            if (!File.Exists(path))
            {
                NotificationService.Instance.ShowError(L.T("InstallFailedTitle"), L.T("ErrorArchiveNotArchive"));
                return Task.CompletedTask;
            }

            return RunInstallAsync(Path.GetFileNameWithoutExtension(path), null, Path.GetFileName(path), url: null, localFile: path);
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

        private async Task RunInstallAsync(string name, string? version, string source, string? url, string? localFile)
        {
            if (IsBusy) return;

            var gtaPath = SettingsService.Instance.GetGtaVPath();
            if (!_gta.IsValidGtaVInstallation(gtaPath))
            {
                NotificationService.Instance.ShowError(L.T("ErrorGtaVNotFound"), L.T("ErrorGtaVNotFoundHint"));
                return;
            }

            if (!await EnsureGameClosedAndWritableAsync(gtaPath!)) return;

            // Something is installed already: replace it cleanly or put the new mod on top?
            var replaceExisting = false;
            var existing = ModInstallService.Instance.LoadManifest(gtaPath);
            if (existing != null)
            {
                var choice = await NotificationService.Instance.AskAsync(new DialogRequest
                {
                    Type = NotificationType.Info,
                    Title = L.T("ReplaceTitle"),
                    Message = L.F("ReplaceMessage", existing.LatestPackage?.Name ?? "Redux", name),
                    PrimaryText = L.T("ReplaceClean"),
                    SecondaryText = L.T("ReplaceOnTop")
                });

                if (choice == DialogChoice.Dismissed) return;
                replaceExisting = choice == DialogChoice.Primary;
            }

            if (IsBusy) return;

            _cts = new CancellationTokenSource();
            _pause = new PauseSwitch();
            var token = _cts.Token;
            string? downloadedFile = null;
            string? downloadFolder = null;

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
                string archivePath;
                if (localFile != null)
                {
                    archivePath = localFile;
                }
                else
                {
                    Stage = OperationStage.Downloading;
                    IsIndeterminate = true;
                    StatusText = L.T("StageConnecting");

                    downloadFolder = ChooseDownloadFolder(gtaPath!);
                    downloadedFile = Path.Combine(downloadFolder, $"redux_{Guid.NewGuid():N}.download");
                    archivePath = downloadedFile;

                    var downloadProgress = new Progress<DownloadProgressInfo>(OnDownloadProgress);
                    await DownloadService.Instance.DownloadAsync(
                        url!, downloadedFile, downloadProgress, _pause,
                        () => SettingsService.Instance.GetSpeedLimit(), token);
                }

                // ---- check the archive
                Stage = OperationStage.Analyzing;
                IsIndeterminate = true;
                StatusText = L.T("StageAnalyzing");
                DetailText = "";

                var plan = await Task.Run(() => ModInstallService.Instance.Analyze(archivePath, gtaPath!), token);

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

                if (!plan.LooksLikeGtaMod)
                {
                    var proceed = await NotificationService.Instance.ConfirmAsync(
                        L.T("NotModTitle"), L.F("NotModMessage", plan.Files.Count), L.T("InstallAnyway"));
                    if (!proceed) throw new OperationCanceledException();
                }

                var free = _gta.GetAvailableDiskSpace(gtaPath!);
                if (free > 0 && free < plan.TotalBytes + DiskSpaceMargin)
                {
                    Fail(L.T("ErrorDiskSpace"), L.F("ErrorDiskSpaceDetailed", Fmt.Bytes(plan.TotalBytes + DiskSpaceMargin), Fmt.Bytes(free)));
                    return;
                }

                token.ThrowIfCancellationRequested();

                if (replaceExisting)
                {
                    // The new archive is downloaded and verified: only now is it safe to remove the old mod.
                    StatusText = L.T("StageRemovingOld");
                    var rootPrefix = plan.RootPrefix;
                    await Task.Run(() => ModInstallService.Instance.Uninstall(gtaPath!, false, null), CancellationToken.None);
                    plan = await Task.Run(() => ModInstallService.Instance.Analyze(archivePath, gtaPath!, rootPrefix), CancellationToken.None);
                }

                // ---- install
                Stage = OperationStage.Installing;
                IsIndeterminate = false;
                Percent = 0;
                StatusText = L.T("StageInstalling");

                var package = new InstalledPackage { Name = name, Version = version, Source = source };
                var installProgress = new Progress<InstallProgress>(OnInstallProgress);

                var manifest = await Task.Run(
                    () => ModInstallService.Instance.Install(plan, gtaPath!, package, installProgress, token),
                    CancellationToken.None);

                HistoryService.Instance.Add(new HistoryEntry
                {
                    Action = HistoryEntry.Installed,
                    Name = name,
                    Version = version,
                    Files = package.FileCount,
                    Bytes = package.TotalBytes
                });

                await AppState.Instance.RefreshAsync();

                Percent = 100;
                ResultTitle = L.T("InstallDoneTitle");
                ResultMessage = L.F("InstallDoneMessage", package.FileCount, Fmt.Bytes(package.TotalBytes), manifest.ReplacedCount);
                Stage = OperationStage.Completed;
                InstallCompleted?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException)
            {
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

            ModName = manifest.LatestPackage?.Name ?? "Redux";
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
                    Version = manifest.LatestPackage?.Version,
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
