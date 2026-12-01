using System;
using System.Collections.Concurrent;
using System.IO;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KakiEQ_WinUI.Helpers
{
    /// <summary>
    /// Resolves bundled app assets (logos, emblems, particle overlays) reliably across both
    /// MSIX packaged builds and standalone unpackaged .exe installs by preferring physical disk paths
    /// under AppContext.BaseDirectory\Assets before falling back to ms-appx:///.
    /// </summary>
    public static class AssetHelper
    {
        private static readonly string AssetsFolder = Path.Combine(AppContext.BaseDirectory, "Assets");
        private static readonly ConcurrentDictionary<string, BitmapImage> BitmapCache = new(StringComparer.OrdinalIgnoreCase);

        public static string NormalizeAssetFileName(string assetPathOrName)
        {
            if (string.IsNullOrWhiteSpace(assetPathOrName))
                return string.Empty;

            string trimmed = assetPathOrName.Trim();
            const string msAppxPrefix = "ms-appx:///Assets/";
            if (trimmed.StartsWith(msAppxPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed.Substring(msAppxPrefix.Length).Replace('/', Path.DirectorySeparatorChar);
            }

            if (trimmed.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Assets\\", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed.Substring(7).Replace('/', Path.DirectorySeparatorChar);
            }

            return trimmed.Replace('/', Path.DirectorySeparatorChar);
        }

        public static string GetAssetDiskPath(string assetPathOrName)
        {
            string relative = NormalizeAssetFileName(assetPathOrName);
            return Path.Combine(AssetsFolder, relative);
        }

        public static Uri GetAssetUri(string assetPathOrName)
        {
            string diskPath = GetAssetDiskPath(assetPathOrName);
            if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
            {
                return new Uri(Path.GetFullPath(diskPath));
            }

            string normalized = NormalizeAssetFileName(assetPathOrName).Replace(Path.DirectorySeparatorChar, '/');
            return new Uri($"ms-appx:///Assets/{normalized}");
        }

        public static string GetAssetUriString(string assetPathOrName)
        {
            string diskPath = GetAssetDiskPath(assetPathOrName);
            if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath))
            {
                return new Uri(Path.GetFullPath(diskPath)).AbsoluteUri;
            }

            string normalized = NormalizeAssetFileName(assetPathOrName).Replace(Path.DirectorySeparatorChar, '/');
            return $"ms-appx:///Assets/{normalized}";
        }

        public static ImageSource? GetBitmap(string assetPathOrName)
        {
            if (string.IsNullOrWhiteSpace(assetPathOrName))
                return null;

            string key = NormalizeAssetFileName(assetPathOrName);
            if (BitmapCache.TryGetValue(key, out var cached))
                return cached;

            try
            {
                var uri = GetAssetUri(key);
                var bmp = new BitmapImage
                {
                    CreateOptions = BitmapCreateOptions.None,
                    UriSource = uri
                };
                BitmapCache[key] = bmp;
                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }
}
