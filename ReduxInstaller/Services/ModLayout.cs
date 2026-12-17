using System.Text.RegularExpressions;

namespace ReduxInstaller.Services
{
    /// <summary>
    /// Works out which folder inside an archive corresponds to the GTA V root,
    /// so "Redux v2/Redux/update/update.rpf" lands in "&lt;GTA V&gt;/update/update.rpf".
    /// </summary>
    public static class ModLayout
    {
        private static readonly HashSet<string> StrongMarkers = new(StringComparer.OrdinalIgnoreCase)
        {
            "update", "x64", "common.rpf", "mods"
        };

        private static readonly HashSet<string> WeakMarkers = new(StringComparer.OrdinalIgnoreCase)
        {
            "scripts", "plugins", "enbseries", "reshade-shaders", "d3d11.dll", "dxgi.dll", "dinput8.dll",
            "enbseries.ini", "enblocal.ini", "reshade.ini", "scripthookv.dll", "commandline.txt",
            "bink2w64.dll", "d3dcompiler_46e.dll", "openiv.asi", "version.txt"
        };

        private static readonly Regex PackedRpf = new(@"^x64[a-z]\.rpf$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>dlc.rpf, dlc1.rpf… – the archive of a DLC pack ("update\x64\dlcpacks\&lt;pack&gt;\dlc.rpf").</summary>
        private static readonly Regex DlcArchive = new(@"^dlc\d*\.rpf$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> JunkNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".ds_store", "thumbs.db", "desktop.ini"
        };

        private static readonly HashSet<string> ProtectedRootFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "gta5.exe", "gta5_enhanced.exe", "playgtav.exe", "gtavlauncher.exe"
        };

        private static readonly HashSet<string> RootDocExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".url", ".lnk", ".html", ".htm", ".pdf", ".doc", ".docx", ".rtf",
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".mp4", ".nfo", ".md"
        };

        private static readonly HashSet<string> RootDocWhitelist = new(StringComparer.OrdinalIgnoreCase)
        {
            "commandline.txt", "version.txt"
        };

        public sealed class RootDetection
        {
            /// <summary>Best root prefix ("" or "folder/sub"), without a trailing slash.</summary>
            public string Prefix { get; init; } = "";

            /// <summary>
            /// Where the root goes inside the game folder ("" = the game folder itself). Set for archives packed
            /// without the full path, e.g. a gun pack that is just "mpairraces/dlc.rpf" → "update\x64\dlcpacks".
            /// </summary>
            public string Target { get; init; } = "";

            /// <summary>True when the archive contains recognizable GTA V folders/files.</summary>
            public bool LooksLikeGtaMod { get; init; }

            /// <summary>More than one equally good root (e.g. "Low/" and "High/" editions).</summary>
            public IReadOnlyList<string> Variants { get; init; } = Array.Empty<string>();
        }

        public static RootDetection DetectRoot(IEnumerable<string> filePaths)
        {
            var paths = filePaths.Where(p => !IsJunk(p)).ToList();
            if (paths.Count == 0) return new RootDetection();

            // prefix -> distinct immediate children
            var children = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var prefix = "";
                for (var i = 0; i < segments.Length; i++)
                {
                    if (!children.TryGetValue(prefix, out var set))
                    {
                        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        children[prefix] = set;
                    }

                    set.Add(segments[i]);
                    prefix = prefix.Length == 0 ? segments[i] : prefix + "/" + segments[i];
                }
            }

            var scored = children
                .Select(kv => new { Prefix = kv.Key, Score = Score(kv.Value), Depth = Depth(kv.Key) })
                .Where(x => x.Score > 0)
                .ToList();

            if (scored.Count == 0)
            {
                return DetectShorthand(paths, children)
                       ?? new RootDetection { Prefix = SingleTopFolder(paths), LooksLikeGtaMod = false };
            }

            var bestScore = scored.Max(x => x.Score);
            var best = scored.Where(x => x.Score == bestScore).ToList();
            var minDepth = best.Min(x => x.Depth);
            var top = best.Where(x => x.Depth == minDepth)
                .Select(x => x.Prefix)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new RootDetection
            {
                Prefix = top[0],
                LooksLikeGtaMod = true,
                Variants = top.Count > 1 ? top : Array.Empty<string>()
            };
        }

        /// <summary>
        /// Gun packs and sound packs are often packed without the path from the game folder:
        /// "dlcpacks/…", bare pack folders ("mpairraces/dlc.rpf"), "audio/sfx/…" or just "sfx/…".
        /// </summary>
        private static RootDetection? DetectShorthand(List<string> paths, Dictionary<string, HashSet<string>> children)
        {
            string? Shallowest(IEnumerable<string> prefixes) => prefixes
                .OrderBy(Depth).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Cast<string?>().FirstOrDefault();

            // The folder has to hold game archives (*.rpf): an album with an "audio" folder is not a sound pack.
            bool HoldsArchives(string folder) => paths.Any(p =>
                p.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase));

            string? WithChild(string name) => Shallowest(children
                .Where(kv => kv.Value.Contains(name) && HoldsArchives(kv.Key.Length == 0 ? name : kv.Key + "/" + name))
                .Select(kv => kv.Key));

            if (WithChild("dlcpacks") is { } aboveDlcPacks)
            {
                return new RootDetection { Prefix = aboveDlcPacks, Target = "update\\x64", LooksLikeGtaMod = true };
            }

            // <root>/<pack>/dlc.rpf
            var packRoots = new List<string>();
            foreach (var path in paths)
            {
                var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length >= 2 && DlcArchive.IsMatch(segments[^1])) packRoots.Add(string.Join('/', segments[..^2]));
            }

            if (Shallowest(packRoots) is { } abovePacks)
            {
                return new RootDetection { Prefix = abovePacks, Target = "update\\x64\\dlcpacks", LooksLikeGtaMod = true };
            }

            if (WithChild("audio") is { } aboveAudio)
            {
                return new RootDetection { Prefix = aboveAudio, Target = "x64", LooksLikeGtaMod = true };
            }

            if (WithChild("sfx") is { } aboveSfx)
            {
                return new RootDetection { Prefix = aboveSfx, Target = "x64\\audio", LooksLikeGtaMod = true };
            }

            return null;
        }

        /// <summary>
        /// Maps an archive entry to a path relative to the GTA V folder, or null when the entry must be skipped.
        /// </summary>
        /// <param name="target">Folder inside the game folder the root goes to (<see cref="RootDetection.Target"/>).</param>
        public static string? MapToRelativePath(string entryPath, string rootPrefix, out bool wasProtected, string target = "")
        {
            wasProtected = false;
            if (IsJunk(entryPath)) return null;

            string remainder;
            if (string.IsNullOrEmpty(rootPrefix))
            {
                remainder = entryPath;
            }
            else if (entryPath.StartsWith(rootPrefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                remainder = entryPath.Substring(rootPrefix.Length + 1);
            }
            else
            {
                return null; // outside of the mod root (readme next to the folder, other edition, …)
            }

            var segments = remainder.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) return null;

            foreach (var segment in segments)
            {
                // Zip Slip / invalid names
                if (segment == "." || segment == ".." || segment.Contains(':') ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    segment.EndsWith(' ') || segment.EndsWith('.'))
                {
                    return null;
                }
            }

            if (segments.Length == 1)
            {
                var name = segments[0];
                if (ProtectedRootFiles.Contains(name))
                {
                    wasProtected = true;
                    return null;
                }

                if (RootDocExtensions.Contains(Path.GetExtension(name)) && !RootDocWhitelist.Contains(name))
                {
                    return null;
                }
            }

            var relative = string.Join('\\', segments);
            if (target.Length == 0) return relative;

            // A shorthand archive can hold a gun pack and sounds side by side: each known folder has its own place.
            var place = segments.Length == 1 ? target
                : string.Equals(segments[0], "dlcpacks", StringComparison.OrdinalIgnoreCase) ? "update\\x64"
                : string.Equals(segments[0], "audio", StringComparison.OrdinalIgnoreCase) ? "x64"
                : string.Equals(segments[0], "sfx", StringComparison.OrdinalIgnoreCase) ? "x64\\audio"
                : target;
            return place + "\\" + relative;
        }

        private static int Score(HashSet<string> names)
        {
            var score = 0;
            foreach (var name in names)
            {
                if (StrongMarkers.Contains(name) || PackedRpf.IsMatch(name)) score += 3;
                else if (WeakMarkers.Contains(name)) score += 1;
            }

            return score;
        }

        private static int Depth(string prefix) => prefix.Length == 0 ? 0 : prefix.Count(c => c == '/') + 1;

        private static string SingleTopFolder(List<string> paths)
        {
            string? top = null;
            foreach (var path in paths)
            {
                var slash = path.IndexOf('/');
                if (slash <= 0) return ""; // a file directly at the archive root
                var first = path.Substring(0, slash);
                if (top == null) top = first;
                else if (!string.Equals(top, first, StringComparison.OrdinalIgnoreCase)) return "";
            }

            return top ?? "";
        }

        private static bool IsJunk(string path)
        {
            if (path.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/__MACOSX/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var slash = path.LastIndexOf('/');
            var name = slash >= 0 ? path.Substring(slash + 1) : path;
            return name.Length == 0 || JunkNames.Contains(name);
        }
    }
}
