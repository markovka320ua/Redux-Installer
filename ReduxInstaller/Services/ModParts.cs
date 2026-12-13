namespace ReduxInstaller.Services
{
    /// <summary>A group of files inside a mod archive that the user may leave out.</summary>
    public sealed class ModPart
    {
        public string Id { get; init; } = "";
        public int FileCount { get; set; }
        public long Bytes { get; set; }

        /// <summary>Localization keys: "Part_&lt;Id&gt;" and "Part_&lt;Id&gt;_Text".</summary>
        public string TitleKey => "Part_" + Id;
        public string TextKey => "Part_" + Id + "_Text";
    }

    /// <summary>
    /// Sorts the files of an install plan into parts (game files, sounds, ReShade/ENB, scripts, launch options),
    /// so a Redux can be installed without, say, its weapon sounds.
    /// </summary>
    public static class ModParts
    {
        public const string Core = "Core";
        public const string Sounds = "Sounds";
        public const string PostFx = "PostFx";
        public const string Scripts = "Scripts";
        public const string Launch = "Launch";

        /// <summary>The order the parts are shown in.</summary>
        private static readonly string[] Order = { Core, Sounds, PostFx, Scripts, Launch };

        private static readonly HashSet<string> PostFxRootFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "dxgi.dll", "d3d11.dll", "d3d9.dll", "d3dcompiler_46e.dll", "d3dcompiler_47.dll",
            "reshade.ini", "reshadepreset.ini", "defaultpreset.ini", "dxgi.ini", "d3d11.ini",
            "enbseries.ini", "enblocal.ini", "enbbloom.fx", "enbeffect.fx", "enbeffectprepass.fx",
            "enbadaptation.fx", "enblens.fx", "enbpalette.bmp", "enbhost.exe"
        };

        private static readonly HashSet<string> ScriptRootFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "dinput8.dll", "scripthookv.dll", "scripthookvdotnet.asi", "scripthookvdotnet2.dll",
            "scripthookvdotnet3.dll", "nativetrainer.asi"
        };

        /// <summary>The parts the given files (paths relative to the game folder) fall into, in display order.</summary>
        public static List<string> PartsOf(IEnumerable<string> relativePaths)
        {
            var found = new HashSet<string>(relativePaths.Select(Classify));
            return Order.Where(found.Contains).ToList();
        }

        /// <summary>The part a file (path relative to the game folder) belongs to.</summary>
        public static string Classify(string relativePath)
        {
            var path = relativePath.Replace('/', '\\').TrimStart('\\');
            var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) return Core;

            var first = segments[0];
            var name = segments[^1];

            if (segments.Length == 1)
            {
                if (string.Equals(name, "commandline.txt", StringComparison.OrdinalIgnoreCase)) return Launch;
                if (PostFxRootFiles.Contains(name)) return PostFx;
                if (name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) || ScriptRootFiles.Contains(name)) return Scripts;
                if (name.StartsWith("reshade", StringComparison.OrdinalIgnoreCase) || name.StartsWith("enb", StringComparison.OrdinalIgnoreCase)) return PostFx;
                return Core;
            }

            if (first.StartsWith("reshade", StringComparison.OrdinalIgnoreCase) || first.StartsWith("enb", StringComparison.OrdinalIgnoreCase)) return PostFx;
            if (string.Equals(first, "scripts", StringComparison.OrdinalIgnoreCase) || string.Equals(first, "plugins", StringComparison.OrdinalIgnoreCase)) return Scripts;

            // x64\audio\…, update\x64\audio\…, mods\x64\audio\…
            for (var i = 0; i < segments.Length - 1; i++)
            {
                if (string.Equals(segments[i], "audio", StringComparison.OrdinalIgnoreCase)) return Sounds;
            }

            return Core;
        }

        /// <summary>The parts present in the plan, in display order.</summary>
        public static List<ModPart> Describe(InstallPlan plan)
        {
            var parts = new Dictionary<string, ModPart>(StringComparer.Ordinal);
            foreach (var file in plan.Files)
            {
                var id = Classify(file.RelativePath);
                if (!parts.TryGetValue(id, out var part)) parts[id] = part = new ModPart { Id = id };
                part.FileCount++;
                part.Bytes += file.Size;
            }

            return Order.Where(parts.ContainsKey).Select(id => parts[id]).ToList();
        }

        /// <summary>The plan without the files of the parts that are not in <paramref name="keep"/>.</summary>
        public static InstallPlan Filter(InstallPlan plan, IReadOnlyCollection<string> keep)
        {
            var wanted = new HashSet<string>(keep, StringComparer.Ordinal);
            return plan.WithFiles(plan.Files.Where(f => wanted.Contains(Classify(f.RelativePath))).ToList());
        }
    }
}
