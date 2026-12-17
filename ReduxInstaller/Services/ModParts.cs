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

        /// <summary>Resource key of the icon shown next to the part in the "what to install" dialog.</summary>
        public string IconKey => Id switch
        {
            ModParts.Gunpack => "IconTarget",
            ModParts.Sounds => "IconVolume",
            ModParts.PostFx => "IconPalette",
            ModParts.Scripts => "IconCode",
            ModParts.Launch => "IconPlay",
            _ => "IconSparkle"
        };
    }

    /// <summary>
    /// Sorts the files of an install plan into parts (game files, sounds, ReShade/ENB, scripts, launch options),
    /// so a Redux can be installed without, say, its weapon sounds.
    /// </summary>
    public static class ModParts
    {
        public const string Core = "Core";
        public const string Gunpack = "Gunpack";
        public const string Sounds = "Sounds";
        public const string PostFx = "PostFx";
        public const string Scripts = "Scripts";
        public const string Launch = "Launch";

        /// <summary>The order the parts are shown in.</summary>
        private static readonly string[] Order = { Core, Gunpack, Sounds, PostFx, Scripts, Launch };

        /// <summary>What an archive contains, as written in the catalog ("contents") and kept for library archives.</summary>
        public const string TagRedux = "redux";
        public const string TagGunpack = "gunpack";
        public const string TagSounds = "sounds";

        /// <summary>
        /// The content tags of a set of files (paths relative to the game folder): the Redux itself (game
        /// archives outside the weapon and audio folders), a gun pack, sounds.
        /// </summary>
        public static List<string> Tags(IEnumerable<string> relativePaths)
        {
            bool redux = false, gunpack = false, sounds = false;
            foreach (var path in relativePaths)
            {
                switch (Classify(path))
                {
                    case Gunpack: gunpack = true; break;
                    case Sounds: sounds = true; break;
                    case Core when path.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase): redux = true; break;
                }
            }

            var tags = new List<string>();
            if (redux) tags.Add(TagRedux);
            if (gunpack) tags.Add(TagGunpack);
            if (sounds) tags.Add(TagSounds);
            return tags;
        }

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

        /// <summary>
        /// Like <see cref="PartsOf"/>, but the Redux itself counts only when a game archive (*.rpf) comes with it:
        /// a stray picture or text file next to a gun pack must not pass for a whole Redux.
        /// </summary>
        public static List<string> PartsThatCount(IEnumerable<string> relativePaths)
        {
            var paths = relativePaths.ToList();
            var parts = PartsOf(paths);
            if (!paths.Any(p => Classify(p) == Core && p.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase))) parts.Remove(Core);
            return parts;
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

            // update\x64\dlcpacks\<pack>\dlc.rpf: where Redux builds keep their weapon models (the "gun pack").
            for (var i = 0; i < segments.Length - 1; i++)
            {
                if (string.Equals(segments[i], "dlcpacks", StringComparison.OrdinalIgnoreCase)) return Gunpack;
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
