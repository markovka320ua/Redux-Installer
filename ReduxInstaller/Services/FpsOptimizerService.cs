using System.Xml.Linq;

namespace ReduxInstaller.Services
{
    public enum FpsPreset
    {
        MaxFps,
        Balanced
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

        public FpsOptimizeResult Apply(FpsPreset preset)
        {
            var values = preset == FpsPreset.MaxFps ? MaxFpsValues : BalancedValues;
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

            LoggingService.Instance.Info($"FPS preset {preset}: {result.ValuesChanged} values in {result.FilesChanged} file(s)");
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
