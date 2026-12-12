namespace ReduxInstaller.Services
{
    public sealed class CacheScanResult
    {
        public long Bytes { get; set; }
        public int Files { get; set; }
        public List<string> Folders { get; } = new();
    }

    public sealed class CacheCleanResult
    {
        public long FreedBytes { get; set; }
        public int Deleted { get; set; }

        /// <summary>Files that are in use right now (a game or the driver holds them).</summary>
        public int Skipped { get; set; }
    }

    /// <summary>
    /// Clears the shader caches of the graphics drivers (DirectX, NVIDIA, AMD, Intel). After a graphics mod or
    /// a settings change stale shaders are a common reason for stutter; the driver rebuilds them on the next start.
    /// Only the contents of these well-known cache folders are deleted – nothing from the game itself.
    /// </summary>
    public sealed class GameCacheService
    {
        private static readonly string[] RelativeFolders =
        {
            "D3DSCache",
            @"NVIDIA\DXCache",
            @"NVIDIA\GLCache",
            @"AMD\DxCache",
            @"AMD\DxcCache",
            @"AMD\VkCache",
            @"Intel\ShaderCache"
        };

        private readonly string _root;

        public static GameCacheService Instance { get; } = new();

        private GameCacheService()
        {
            _root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        /// <summary>For tests: look for the cache folders under another root.</summary>
        public GameCacheService(string localAppDataOverride)
        {
            _root = localAppDataOverride;
        }

        private IEnumerable<string> ExistingFolders()
        {
            if (string.IsNullOrWhiteSpace(_root)) yield break;

            foreach (var relative in RelativeFolders)
            {
                var folder = Path.Combine(_root, relative);
                if (Directory.Exists(folder)) yield return folder;
            }
        }

        public CacheScanResult Scan()
        {
            var result = new CacheScanResult();
            foreach (var folder in ExistingFolders())
            {
                long bytes = 0;
                var files = 0;
                foreach (var file in EnumerateFiles(folder))
                {
                    try
                    {
                        bytes += new FileInfo(file).Length;
                        files++;
                    }
                    catch
                    {
                        // vanished or locked – not counted
                    }
                }

                if (files == 0) continue;
                result.Bytes += bytes;
                result.Files += files;
                result.Folders.Add(folder);
            }

            return result;
        }

        public CacheCleanResult Clean()
        {
            var result = new CacheCleanResult();
            foreach (var folder in ExistingFolders())
            {
                foreach (var file in EnumerateFiles(folder))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        var size = info.Length;
                        if (info.IsReadOnly) info.IsReadOnly = false;
                        info.Delete();
                        result.FreedBytes += size;
                        result.Deleted++;
                    }
                    catch
                    {
                        result.Skipped++;
                    }
                }
            }

            LoggingService.Instance.Info($"Shader cache cleaned: {result.Deleted} files, {result.FreedBytes} bytes, {result.Skipped} in use");
            return result;
        }

        private static IEnumerable<string> EnumerateFiles(string folder)
        {
            try
            {
                return Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }).ToList();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }
    }
}
