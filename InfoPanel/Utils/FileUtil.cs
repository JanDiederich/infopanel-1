using InfoPanel.Models;
using InfoPanel.Views.Components;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace InfoPanel.Utils
{
    class FileUtil
    {
        public static string GetBundledPluginFolder()
        {
            return Path.Combine("plugins");
        }

        public static string GetExternalPluginFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "InfoPanel", "plugins");
        }

        public static string GetPluginStateFile()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfoPanel", "plugins.bin");
        }

        public static string GetRelativeAssetPath(Profile profile, string fileName)
        {
            return GetRelativeAssetPath(profile.Guid, fileName);
        }

        public static string GetRelativeAssetPath(Guid profileGuid, string fileName)
        {
            return GetRelativeAssetPath(profileGuid.ToString(), fileName);
        }

        public static string GetRelativeAssetPath(string profileGuid, string fileName)
        {
            return Path.Combine(
                           Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                           "InfoPanel", "assets", profileGuid, fileName);
        }

        public static string GetAssetPath(Profile profile)
        {
            return GetAssetPath(profile.Guid);
        }

        public static string GetAssetPath(Guid profileGuid)
        {
            return GetAssetPath(profileGuid.ToString());
        }
        public static string GetAssetPath(string profileGuid)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfoPanel", "assets", profileGuid);
        }
        public static string GetAssetDirectory()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InfoPanel", "assets");
        }

        /// <summary>
        /// Reduces an untrusted asset path to a valid filename, rejecting names that cannot safely identify one file.
        /// </summary>
        /// <remarks>Disallowed characters: <code>:, \, /</code></remarks>
        /// <param name="fileName">The untrusted filename.</param>
        /// <param name="safeFileName">The resulting safe filename.</param>
        /// <returns>True if the filename is safe.</returns>
        public static bool TryGetSafeAssetFileName(string? fileName, out string safeFileName)
        {
            safeFileName = string.Empty;
            if (string.IsNullOrWhiteSpace(fileName))
                return false;

            var name = Path.GetFileName(fileName.Replace('/', '\\'));
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains(':') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;

            safeFileName = name;
            return true;
        }

        /// <summary>
        /// Resolves an asset filename and verifies the resulting path remains inside its base directory.
        /// </summary>
        public static bool TryResolveAssetPath(string baseDirectory, string fileName, out string fullPath)
        {
            fullPath = string.Empty;
            if (!TryGetSafeAssetFileName(fileName, out var safeFileName))
                return false;

            try
            {
                var fullBasePath = Path.GetFullPath(baseDirectory);
                var candidatePath = Path.GetFullPath(Path.Combine(fullBasePath, safeFileName));
                var basePathPrefix = Path.EndsInDirectorySeparator(fullBasePath)
                    ? fullBasePath
                    : fullBasePath + Path.DirectorySeparatorChar;

                if (!candidatePath.StartsWith(basePathPrefix, StringComparison.OrdinalIgnoreCase))
                    return false;

                fullPath = candidatePath;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return false;
            }
        }

        public static async Task<bool> SaveAsset(Profile profile, string fileName, byte[] data)
        {
            var assetPath = GetAssetPath(profile);
            // Validate and contain the untrusted filename before creating directories or writing any bytes.
            if (!TryResolveAssetPath(assetPath, fileName, out var filePath))
                return false;

            try
            {
                // Create the asset directory only after the destination has been validated.
                Directory.CreateDirectory(assetPath);
                await File.WriteAllBytesAsync(filePath, data);
            }
            catch
            {
                return false;
            }

            return true;
        }

        public static async Task CleanupAssets()
        {
            await Task.Run(async () =>
            {
                //load from file as there may be unsaved changes
                if (ConfigModel.LoadProfilesFromFile() is List<Profile> profiles)
                {
                    try
                    {
                        var assetDirectory = GetAssetDirectory();

                        if (!Directory.Exists(assetDirectory))
                        {
                            return;
                        }

                        var assetFolders = Directory.GetDirectories(assetDirectory).ToList();

                        foreach (var profile in profiles)
                        {
                            var assetFolder = GetAssetPath(profile);
                            assetFolders.Remove(assetFolder);

                            if (Directory.Exists(assetFolder))
                            {
                                var assetFiles = Directory.GetFiles(assetFolder).ToList();

                                var displayItems = await SharedModel.LoadDisplayItemsAsync(profile);

                                //load from file as there may be unsaved changes
                                foreach (var item in displayItems)
                                {
                                    FilterAssetFiles(item, assetFiles);
                                }

                                //clean up removed files
                                foreach (var assetFile in assetFiles)
                                {
                                    try
                                    {
                                        File.Delete(assetFile);
                                    }
                                    catch { }
                                }
                            }
                        }

                        //clean up removed profiles
                        foreach (var assetFolder in assetFolders)
                        {
                            try
                            {
                                Directory.Delete(assetFolder, true);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            });
        }

        private static void FilterAssetFiles(DisplayItem item, List<string> assetFiles)
        {
            if (item is GroupDisplayItem groupDisplayItem)
            {
                foreach (var child in groupDisplayItem.DisplayItemsCopy)
                {
                    FilterAssetFiles(child, assetFiles);
                }
            }
            else if (item is ImageDisplayItem imageDisplayItem)
            {
                if (imageDisplayItem.CalculatedPath != null)
                {
                    assetFiles.Remove(imageDisplayItem.CalculatedPath);
                }
            }
            else if (item is GaugeDisplayItem gaugeDisplayItem)
            {
                foreach (var image in gaugeDisplayItem.Images)
                {
                    if (image.CalculatedPath != null)
                    {
                        assetFiles.Remove(image.CalculatedPath);
                    }
                }
            }
        }
    }
}
