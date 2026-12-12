using System.Xml.Linq;

namespace ReduxInstaller.Services
{
    public enum FpsPreset
    {
        MaxFps,
        Balanced
    }

    /// <summary>One knob of the custom preset: a settings.xml element and the values it can take.</summary>
    public sealed class FpsOption
    {
        public string Key { get; init; } = "";

        /// <summary>Other elements that always get the same value (e.g. people and traffic variety).</summary>
        public string[] LinkedKeys { get; init; } = Array.Empty<string>();

        /// <summary>Localization key of the option name.</summary>
        public string LabelKey { get; init; } = "";

        /// <summary>Values written to settings.xml, from the fastest to the prettiest.</summary>
        public string[] Values { get; init; } = Array.Empty<string>();

        /// <summary>What the user sees for each value: a localization key ("Level…") or plain text ("×4", "50%").</summary>
        public string[] ValueLabels { get; init; } = Array.Empty<string>();
    }

    public sealed class FpsOptimizeResult
    {
        public int FilesChanged { get; set; }
        public int ValuesChanged { get; set; }
        public List<string> Files { get; } = new();
    }

    /// <summary>
    /// Applies graphics presets to GTA V's settings.xml (Documents\Rockstar Games\GTA V).
    /// The original file is saved next to it once and can be restored at any time.
    /// </summary>
    public sealed class FpsOptimizerService
    {
        private const string BackupSuffix = ".redux-original";

        public static FpsOptimizerService Instance { get; } = new();

        private readonly string? _documentsOverride;

        private FpsOptimizerService()
        {
        }

        /// <summary>For tests: use another folder instead of the user's Documents.</summary>
        public FpsOptimizerService(string documentsOverride)
        {
            _documentsOverride = documentsOverride;
        }

        private static readonly Dictionary<string, string> MaxFpsValues = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Tessellation"] = "0",
            ["PedLodBias"] = "0.000000",
            ["VehicleLodBias"] = "0.000000",
            ["ShadowQuality"] = "1",
            ["ReflectionQuality"] = "0",
            ["ReflectionMSAA"] = "0",
            ["SSAO"] = "0",
            ["AnisotropicFiltering"] = "0",
            ["MSAA"] = "0",
            ["MSAAFragments"] = "0",
            ["MSAAQuality"] = "0",
            ["TextureQuality"] = "1",
            ["ParticleQuality"] = "0",
            ["WaterQuality"] = "0",
            ["GrassQuality"] = "0",
            ["ShaderQuality"] = "0",
            ["Shadow_SoftShadows"] = "0",
            ["UltraShadows_Enabled"] = "false",
            ["Shadow_ParticleShadows"] = "false",
            ["Shadow_Distance"] = "1.000000",
            ["Shadow_LongShadows"] = "false",
            ["Reflection_MipBlur"] = "false",
            ["FXAA_Enabled"] = "true",
            ["TXAA_Enabled"] = "false",
            ["Lighting_FogVolumes"] = "false",
            ["Shader_SSA"] = "false",
            ["CityDensity"] = "0.000000",
            ["PedVarietyMultiplier"] = "0.000000",
            ["VehicleVarietyMultiplier"] = "0.000000",
            ["PostFX"] = "0",
            ["DoF"] = "false",
            ["HdStreamingInFlight"] = "false",
            ["MaxLodScale"] = "0.000000",
            ["MotionBlurStrength"] = "0.000000",
            ["VSync"] = "0"
        };

        private static readonly Dictionary<string, string> BalancedValues = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Tessellation"] = "1",
            ["ShadowQuality"] = "2",
            ["ReflectionQuality"] = "1",
            ["ReflectionMSAA"] = "0",
            ["SSAO"] = "1",
            ["AnisotropicFiltering"] = "8",
            ["MSAA"] = "0",
            ["MSAAFragments"] = "0",
            ["MSAAQuality"] = "0",
            ["TextureQuality"] = "2",
            ["ParticleQuality"] = "1",
            ["WaterQuality"] = "1",
            ["GrassQuality"] = "1",
            ["ShaderQuality"] = "1",
            ["Shadow_SoftShadows"] = "2",
            ["UltraShadows_Enabled"] = "false",
            ["Shadow_ParticleShadows"] = "true",
            ["Shadow_Distance"] = "1.000000",
            ["Shadow_LongShadows"] = "false",
            ["Reflection_MipBlur"] = "true",
            ["FXAA_Enabled"] = "true",
            ["TXAA_Enabled"] = "false",
            ["Lighting_FogVolumes"] = "true",
            ["Shader_SSA"] = "true",
            ["CityDensity"] = "0.500000",
            ["PedVarietyMultiplier"] = "0.500000",
            ["VehicleVarietyMultiplier"] = "0.500000",
            ["PostFX"] = "1",
            ["DoF"] = "false",
            ["HdStreamingInFlight"] = "false",
            ["MaxLodScale"] = "0.000000",
            ["MotionBlurStrength"] = "0.000000",
            ["VSync"] = "0"
        };

        private static readonly string[] Quality3 = { "LevelNormal", "LevelHigh", "LevelVeryHigh" };
        private static readonly string[] Quality4 = { "LevelNormal", "LevelHigh", "LevelVeryHigh", "LevelUltra" };
        private static readonly string[] Fractions = { "0.000000", "0.250000", "0.500000", "0.750000", "1.000000" };
        private static readonly string[] Percents = { "0%", "25%", "50%", "75%", "100%" };

        /// <summary>The knobs of the custom preset, in the order they are shown.</summary>
        public static IReadOnlyList<FpsOption> CustomOptions { get; } = new[]
        {
            new FpsOption { Key = "TextureQuality", LabelKey = "FpsTextures", Values = new[] { "0", "1", "2" }, ValueLabels = Quality3 },
            new FpsOption { Key = "ShaderQuality", LabelKey = "FpsShaders", Values = new[] { "0", "1", "2" }, ValueLabels = Quality3 },
            new FpsOption { Key = "ShadowQuality", LabelKey = "FpsShadows", Values = new[] { "1", "2", "3" }, ValueLabels = Quality3 },
            new FpsOption { Key = "ReflectionQuality", LabelKey = "FpsReflections", Values = new[] { "0", "1", "2", "3" }, ValueLabels = Quality4 },
            new FpsOption { Key = "WaterQuality", LabelKey = "FpsWater", Values = new[] { "0", "1", "2" }, ValueLabels = Quality3 },
            new FpsOption { Key = "GrassQuality", LabelKey = "FpsGrass", Values = new[] { "0", "1", "2", "3" }, ValueLabels = Quality4 },
            new FpsOption { Key = "ParticleQuality", LabelKey = "FpsParticles", Values = new[] { "0", "1", "2" }, ValueLabels = Quality3 },
            new FpsOption { Key = "PostFX", LabelKey = "FpsPostFx", Values = new[] { "0", "1", "2", "3" }, ValueLabels = Quality4 },
            new FpsOption
            {
                Key = "Tessellation", LabelKey = "FpsTessellation", Values = new[] { "0", "1", "2", "3" },
                ValueLabels = new[] { "LevelOff", "LevelNormal", "LevelHigh", "LevelVeryHigh" }
            },
            new FpsOption
            {
                Key = "MSAA", LabelKey = "FpsMsaa", Values = new[] { "0", "2", "4", "8" },
                ValueLabels = new[] { "LevelOff", "×2", "×4", "×8" }
            },
            new FpsOption
            {
                Key = "FXAA_Enabled", LabelKey = "FpsFxaa", Values = new[] { "false", "true" },
                ValueLabels = new[] { "LevelOff", "LevelOn" }
            },
            new FpsOption
            {
                Key = "AnisotropicFiltering", LabelKey = "FpsAnisotropic", Values = new[] { "0", "2", "4", "8", "16" },
                ValueLabels = new[] { "LevelOff", "×2", "×4", "×8", "×16" }
            },
            new FpsOption
            {
                Key = "CityDensity", LinkedKeys = new[] { "PedVarietyMultiplier", "VehicleVarietyMultiplier" },
                LabelKey = "FpsDensity", Values = Fractions, ValueLabels = Percents
            },
            new FpsOption { Key = "LodScale", LabelKey = "FpsDistance", Values = Fractions, ValueLabels = Percents }
        };

        public static IReadOnlyDictionary<string, string> GetPresetValues(FpsPreset preset)
            => preset == FpsPreset.MaxFps ? MaxFpsValues : BalancedValues;

        /// <summary>Expands the chosen option values (option key → value) to every element they control.</summary>
        public static Dictionary<string, string> ExpandCustom(IReadOnlyDictionary<string, string> chosen)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in CustomOptions)
            {
                if (!chosen.TryGetValue(option.Key, out var value) || !option.Values.Contains(value)) continue;
                values[option.Key] = value;
                foreach (var linked in option.LinkedKeys) values[linked] = value;
            }

            if (values.TryGetValue("MSAA", out var msaa) && msaa == "0")
            {
                values["MSAAFragments"] = "0";
                values["MSAAQuality"] = "0";
            }

            return values;
        }

        /// <summary>Current values of the custom-preset options, read from the game's settings file.</summary>
        public Dictionary<string, string> ReadCurrent()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var file = FindSettingsFiles().FirstOrDefault();
            if (file == null) return result;

            try
            {
                var wanted = new HashSet<string>(CustomOptions.Select(o => o.Key), StringComparer.OrdinalIgnoreCase);
                foreach (var element in XDocument.Load(file).Descendants())
                {
                    var name = element.Name.LocalName;
                    var value = element.Attribute("value")?.Value;
                    if (value != null && wanted.Contains(name) && !result.ContainsKey(name)) result[name] = value;
                }
            }
            catch (Exception ex)
            {
                LoggingService.Instance.Warning("Failed to read settings.xml", ex);
            }

            return result;
        }

        /// <summary>Index of the option value closest to <paramref name="value"/> (numbers are compared numerically).</summary>
        public static int IndexOfValue(FpsOption option, string? value, int fallback)
        {
            if (value == null) return fallback;

            var exact = Array.FindIndex(option.Values, v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
            if (exact >= 0) return exact;

            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (!double.TryParse(value, System.Globalization.NumberStyles.Float, culture, out var number)) return fallback;

            var best = fallback;
            var bestDistance = double.MaxValue;
            for (var i = 0; i < option.Values.Length; i++)
            {
                if (!double.TryParse(option.Values[i], System.Globalization.NumberStyles.Float, culture, out var candidate)) continue;
                var distance = Math.Abs(candidate - number);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            return best;
        }

        /// <summary>settings.xml files of the installed GTA V editions (Legacy and Enhanced).</summary>
        public List<string> FindSettingsFiles()
        {
            var documents = _documentsOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var candidates = new[]
            {
                Path.Combine(documents, "Rockstar Games", "GTA V", "settings.xml"),
                Path.Combine(documents, "Rockstar Games", "GTAV Enhanced", "settings.xml")
            };

            return candidates.Where(File.Exists).ToList();
        }

        public bool HasBackup() => FindSettingsFiles().Any(f => File.Exists(f + BackupSuffix));

        public FpsOptimizeResult Apply(FpsPreset preset) => Apply(GetPresetValues(preset), preset.ToString());

        /// <summary>Applies the user's own preset (see <see cref="ExpandCustom"/>).</summary>
        public FpsOptimizeResult ApplyCustom(IReadOnlyDictionary<string, string> chosen) => Apply(ExpandCustom(chosen), "Custom");

        private FpsOptimizeResult Apply(IReadOnlyDictionary<string, string> values, string label)
        {
            var result = new FpsOptimizeResult();

            foreach (var file in FindSettingsFiles())
            {
                var document = XDocument.Load(file, LoadOptions.PreserveWhitespace);
                var changed = 0;

                foreach (var element in document.Descendants())
                {
                    if (!values.TryGetValue(element.Name.LocalName, out var newValue)) continue;

                    var attribute = element.Attribute("value");
                    if (attribute == null || attribute.Value == newValue) continue;

                    attribute.Value = newValue;
                    changed++;
                }

                if (changed == 0) continue;

                // Keep the very first original: applying presets twice must not overwrite it.
                var backup = file + BackupSuffix;
                if (!File.Exists(backup))
                {
                    File.Copy(file, backup);
                }

                var attributes = File.GetAttributes(file);
                var wasReadOnly = (attributes & FileAttributes.ReadOnly) != 0;
                if (wasReadOnly) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);

                document.Save(file, SaveOptions.DisableFormatting);

                if (wasReadOnly) File.SetAttributes(file, attributes);

                result.FilesChanged++;
                result.ValuesChanged += changed;
                result.Files.Add(file);
            }

            LoggingService.Instance.Info($"FPS preset {label}: {result.ValuesChanged} values in {result.FilesChanged} file(s)");
            return result;
        }

        /// <summary>Puts the saved original settings back. Returns the number of restored files.</summary>
        public int Restore()
        {
            var restored = 0;
            foreach (var file in FindSettingsFiles())
            {
                var backup = file + BackupSuffix;
                if (!File.Exists(backup)) continue;

                var attributes = File.GetAttributes(file);
                var wasReadOnly = (attributes & FileAttributes.ReadOnly) != 0;
                if (wasReadOnly) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);

                File.Copy(backup, file, overwrite: true);
                File.Delete(backup);

                if (wasReadOnly) File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
                restored++;
            }

            LoggingService.Instance.Info($"FPS settings restored: {restored} file(s)");
            return restored;
        }
    }
}
