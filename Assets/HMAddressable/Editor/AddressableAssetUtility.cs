
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.AddressableAssets;
using UnityEditor.Build.Utilities;
using UnityEditor.VersionControl;


namespace HM.Editor
{
    /// <summary>检查 Addressables 资源路径、打包规则和版本控制状态。</summary>
    internal static class AddressableAssetUtility
    {
        private static string isEditorFolder = $"{Path.DirectorySeparatorChar}Editor";
        private static string insideEditorFolder = $"{Path.DirectorySeparatorChar}Editor{Path.DirectorySeparatorChar}";
        static HashSet<string> excludedExtensions = new HashSet<string>(new string[] { ".cs", ".js", ".boo", ".exe", ".dll", ".meta", ".preset", ".asmdef" });

        /// <summary>完整匹配已统一使用正斜杠的路径。星号可匹配同一层内的零个或多个字符。</summary>
        internal static bool MatchesAssetPathPattern(this string path, string pattern)
        {
            int pathIndex = 0;
            int patternIndex = 0;
            int star = -1;
            int starEnd = 0;
            while (pathIndex < path.Length)
            {
                // 星号先匹配空串。后续字符不匹配时，只延长当前层最后一个星号的匹配范围。
                if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
                {
                    star = patternIndex++;
                    starEnd = pathIndex;
                }
                else if (patternIndex < pattern.Length &&
                         char.ToUpperInvariant(path[pathIndex]) == char.ToUpperInvariant(pattern[patternIndex]))
                {
                    if (path[pathIndex] == '/')
                    {
                        star = -1;
                    }
                    pathIndex++;
                    patternIndex++;
                }
                else if (star >= 0 && path[pathIndex] != '/')
                {
                    pathIndex = ++starEnd;
                    patternIndex = star + 1;
                }
                else
                {
                    return false;
                }
            }
            while (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                patternIndex++;
            }
            return patternIndex == pattern.Length;
        }

        internal static bool IsVCAssetOpenForEdit(string path)
        {
            AssetList VCAssets = GetVCAssets(path);
            foreach (Asset vcAsset in VCAssets)
            {
                if (vcAsset.path == path)
                    return Provider.IsOpenForEdit(vcAsset);
            }

            return false;
        }

        internal static AssetList GetVCAssets(string path)
        {
            UnityEditor.VersionControl.Task op = Provider.Status(path);
            op.Wait();
            return op.assetList;
        }
        internal static bool IsPathValidForEntry(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            path = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

            if (!path.StartsWith("Assets", StringComparison.Ordinal) && !IsPathValidPackageAsset(path))
                return false;

            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext))
            {
                // is folder
                if (path == "Assets")
                    return false;
                if (path.EndsWith(isEditorFolder, StringComparison.Ordinal) || path.Contains(insideEditorFolder))
                    return false;
                if (path == CommonStrings.UnityEditorResourcePath ||
                    path == CommonStrings.UnityDefaultResourcePath ||
                    path == CommonStrings.UnityBuiltInExtraPath)
                    return false;
            }
            else
            {
                // asset type
                if (path.Contains(insideEditorFolder))
                    return false;
                if (excludedExtensions.Contains(ext))
                    return false;
            }

            var settings = AddressableAssetSettingsDefaultObject.SettingsExists ? AddressableAssetSettingsDefaultObject.Settings : null;
            if (settings != null && path.StartsWith(settings.ConfigFolder, StringComparison.Ordinal))
                return false;

            return true;
        }
        internal static bool IsPathValidPackageAsset(string path)
        {
            string[] splitPath = path.ToLower().Split(Path.DirectorySeparatorChar);

            if (splitPath.Length < 3)
                return false;
            if (splitPath[0] != "packages")
                return false;
            if (splitPath[2] == "package.json")
                return false;
            return true;
        }
    }
}
