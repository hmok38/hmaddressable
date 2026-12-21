using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;

namespace HM.Editor
{
    /// <summary>为母包分配独立分片，再按目录设置处理剩余资源和组内共享依赖。</summary>
    internal sealed class HMLabelPacking
    {
        private readonly HMAssetSizeEstimator _estimator;
        private readonly Dictionary<string, long> _sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly GroupInfo _info;
        private readonly long _limit;

        internal HMLabelPacking(GroupInfo info, int sizeK)
        {
            _info = info;
            if (info.AutoPackBySize)
            {
                _limit = sizeK * 1024L;
                _estimator = new HMAssetSizeEstimator(info.Group.GetSchema<BundledAssetGroupSchema>().Compression);
            }
        }

        /// <summary>先分配自定义独立 Label。只有勾选自动按大小打包的目录才对剩余资源和共享依赖估算大小。</summary>
        internal void AssignLabels(IEnumerable<AddressableAssetEntry> entries,
            Dictionary<string, List<string>> dependencies, bool shared)
        {
            string prefix = _info.GroupName + HMGroupLabelIndex.PartSeparator;
            if (shared)
            {
                prefix += "s";
            }
            else if (_info.CustomPartLabels.Count > 0)
            {
                foreach (var entry in entries)
                {
                    if (_info.CustomPartLabels.TryGetValue(entry.guid, out string customLabel))
                    {
                        SetOnlyLabel(entry, customLabel);
                    }
                }
                entries = entries.Where(entry => !_info.CustomPartLabels.ContainsKey(entry.guid));
            }

            // 关闭自动按大小打包后，直属资源恢复原目录 Label，跨包共享依赖仍单独合包。
            if (!_info.AutoPackBySize)
            {
                string mergedLabel = shared ? prefix + "1" : _info.Path;
                foreach (var entry in entries)
                {
                    SetOnlyLabel(entry, mergedLabel);
                }
                return;
            }

            long used = 0;
            int sequence = 1;
            bool hasEntry = false;
            var included = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries.OrderBy(item => Path.GetFileName(item.AssetPath), StringComparer.Ordinal)
                         .ThenBy(item => item.AssetPath, StringComparer.Ordinal))
            {
                long ownSize = GetSize(entry.AssetPath);
                long fullSize = ownSize;
                long addedSize = ownSize;
                // 每个条目的依赖路径已去重；同一片只收取首次出现的依赖，换片后重新计入。
                if (dependencies.TryGetValue(entry.guid, out var paths))
                {
                    foreach (string path in paths)
                    {
                        long bytes = GetSize(path);
                        fullSize += bytes;
                        if (!included.Contains(path))
                        {
                            addedSize += bytes;
                        }
                    }
                }
                if (hasEntry && addedSize > _limit - used)
                {
                    sequence++;
                    used = 0;
                    included.Clear();
                    addedSize = fullSize;
                }
                if (paths != null)
                {
                    included.UnionWith(paths);
                }
                SetOnlyLabel(entry, prefix + sequence.ToString(CultureInfo.InvariantCulture));
                used += addedSize;
                hasEntry = true;
            }
        }

        /// <summary>原生打包器按完整 Label 组合分包，重新整理后每个分片条目只保留本次生成的 Label。</summary>
        private static void SetOnlyLabel(AddressableAssetEntry entry, string label)
        {
            foreach (string previous in entry.labels.Where(value => value != label).ToArray())
            {
                entry.SetLabel(previous, false);
            }
            entry.SetLabel(label, true, true);
        }

        private long GetSize(string path)
        {
            if (!_sizes.TryGetValue(path, out long bytes))
            {
                bytes = _estimator.Estimate(path, AssetDatabase.AssetPathToGUID(path));
                _sizes.Add(path, bytes);
            }
            return bytes;
        }
    }
}
