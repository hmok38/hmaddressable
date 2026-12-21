using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace HM.Editor
{
    /// <summary>一次热更内核对母包成员的 Label。只记录风险，不修复条目或改变原校验的中止条件。</summary>
    internal sealed class HMUpdateLabelDiagnostics
    {
        private readonly AddressableAssetSettings _settings;
        private readonly Dictionary<string, (string group, string folder, string label)> _members =
            new Dictionary<string, (string, string, string)>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _customOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _reported = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>使用原始 state 的组 GUID 和母包 Schema。迁入累计更新组的资源仍按原归属核对。</summary>
        internal HMUpdateLabelDiagnostics(AddressableAssetSettings settings, List<GroupInfo> groupInfos,
            AddressablesContentState motherState)
        {
            _settings = settings;
            var folders = groupInfos.ToDictionary(info => info.GroupName, info => info.Path, StringComparer.Ordinal);
            var groups = new Dictionary<string, (string name, HMLabelPackingSchema schema)>(StringComparer.Ordinal);
            var customLabels = new Dictionary<(string group, string guid), string>();
            foreach (var owners in settings.groups.Where(group => group != null && group.HasSchema<HMLabelPackingSchema>())
                         .GroupBy(group => group.Guid))
            {
                if (owners.Count() != 1)
                {
                    Debug.LogWarning($"[HMAA 热更 Label] 多个母包分片组共用 GUID {owners.Key}，无法确定资源归属，跳过该组的风险提示。");
                    continue;
                }
                var owner = owners.First();
                var packing = owner.GetSchema<HMLabelPackingSchema>();
                groups.Add(owners.Key, (owner.Name, packing));
                foreach (var item in packing.CustomEntries)
                {
                    customLabels[(owners.Key, item.Guid)] = item.Label;
                }
            }

            foreach (var cached in motherState.cachedInfos)
            {
                if (cached == null || string.IsNullOrEmpty(cached.groupGuid) ||
                    !groups.TryGetValue(cached.groupGuid, out var group))
                {
                    continue;
                }
                string guid = cached.asset.guid.ToString();
                folders.TryGetValue(group.name, out string folder);
                if (group.schema.UsedDirectoryLabel(guid))
                {
                    _members[guid] = (group.name, folder, folder);
                    continue;
                }
                if (!customLabels.TryGetValue((cached.groupGuid, guid), out string label) && group.schema.CustomEntries.Count == 0)
                {
                    label = ReadPreviousCustomLabel(cached.bundleFileId, group.name);
                }
                if (!string.IsNullOrEmpty(label))
                {
                    _members[guid] = (group.name, folder, label);
                    _customOwners[label] = guid;
                }
            }
        }

        /// <summary>同步前先检查全部资源，再检查回调改动。每个受影响的 GUID 在同一轮只报告一次。</summary>
        internal void ReportRisks()
        {
            if (_members.Count == 0)
            {
                return;
            }
            ReportConflictingOwners();
            var registered = new HashSet<string>(_settings.GetLabels(), StringComparer.Ordinal);
            foreach (var pair in _members)
            {
                if (_reported.Contains(pair.Key))
                {
                    continue;
                }
                string path = AssetDatabase.GUIDToAssetPath(pair.Key);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }
                var entry = _settings.FindAssetEntry(pair.Key);
                var original = pair.Value;
                string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
                string reason;
                if (original.folder == null)
                {
                    reason = $"母包组已不在当前目录配置中，文件现位于 {folder}。恢复原目录时请核对资源归属。";
                }
                else if (folder != original.folder)
                {
                    reason = $"文件已从母包目录 {original.folder} 移至 {folder}。迁回原目录时可能缺少原 Label。";
                }
                else if (entry == null)
                {
                    reason = "磁盘文件仍在，Addressables 条目已丢失。热更无法核对原归属。";
                }
                else if (entry.labels.Count != 1 || !entry.labels.Contains(original.label))
                {
                    reason = original.label == original.folder
                        ? "合包成员应只使用原目录 Label。若资源曾跨目录迁回，请检查是否还带有其他目录的 Label。原热更校验可能中止。"
                        : "自定义分片的独立 Label 已改变或附加了其他 Label，按原 Label 加载可能取错或漏掉资源。";
                }
                else if (!registered.Contains(original.label))
                {
                    reason = "原 Label 已从 Addressables 全局标签表移除，可能无法通过 Catalog 加载该资源。";
                }
                else
                {
                    continue;
                }
                Report(pair.Key, path, entry, reason);
            }
        }

        /// <summary>原资源的 Label 可能仍然正确，另一个普通或新增资源却占用了同一编号。</summary>
        private void ReportConflictingOwners()
        {
            if (_customOwners.Count == 0)
            {
                return;
            }
            foreach (var group in _settings.groups)
            {
                if (group == null || !group.HasSchema<BundledAssetGroupSchema>())
                {
                    continue;
                }
                foreach (var entry in group.entries)
                {
                    foreach (string label in entry.labels)
                    {
                        if (_customOwners.TryGetValue(label, out string owner) && owner != entry.guid)
                        {
                            string path = AssetDatabase.GUIDToAssetPath(owner);
                            Report(entry.guid, entry.AssetPath, entry,
                                $"占用了独立 Label [{label}]，母包持有者为 {(string.IsNullOrEmpty(path) ? "当前路径不可用" : path)}" +
                                $"（GUID {owner}）。按此 Label 加载可能返回错误或多余的资源。");
                        }
                    }
                }
            }
        }

        private void Report(string guid, string path, AddressableAssetEntry entry, string reason)
        {
            if (!_reported.Add(guid))
            {
                return;
            }
            string original = _members.TryGetValue(guid, out var member)
                ? $"母包组 {member.group}，母包要求唯一 Label [{member.label ?? "原目录已退出配置"}]。\n"
                : string.Empty;
            string actual = entry == null || entry.labels.Count == 0 ? "无" : string.Join(", ", entry.labels);
            Debug.LogError($"[HMAA 热更 Label 风险] {path}（GUID {guid}）\n{original}" +
                $"当前组 {entry?.parentGroup?.Name ?? "无条目"}，当前 Label [{actual}]。\n{reason}", entry?.parentGroup);
        }

        /// <summary>旧母包仅在包名完整保留原组名和独立编号时读取。纯哈希包名无法推断，不套用当前配置。</summary>
        private static string ReadPreviousCustomLabel(string bundleFileId, string groupName)
        {
            string file = HMAddressablesEditor.GetBundleFileName(bundleFileId);
            if (!file.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            string name = file.Substring(0, file.Length - ".bundle".Length);
            int hash = name.LastIndexOf('_');
            if (hash >= 0 && Guid.TryParseExact(name.Substring(hash + 1), "N", out _))
            {
                name = name.Substring(0, hash);
            }
            string group = groupName.Replace(" ", "");
            string prefix = group + "_assets_";
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                prefix = group + "_scenes_";
            }
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !HMGroupLabelIndex.TryGetPartGroup(name.Substring(prefix.Length), out string owner, out string id) ||
                id == null || !string.Equals(owner, group, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return groupName + HMGroupLabelIndex.PartSeparator + HMGroupLabelIndex.CUSTOM_PART_MARKER + id;
        }
    }
}
