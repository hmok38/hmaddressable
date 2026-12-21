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
                    Debug.LogWarning($"[HMAA 热更 Label] 发现多个资源组使用了同一个 GUID。\n" +
                        $"涉及的资源组为 {string.Join("、", owners.Select(group => group.Name))}，GUID 为 {owners.Key}。\n" +
                        "无法判断资源原来属于哪个组，已跳过这些组的 Label 风险检查。请对照母包的分组文件核对 GUID。");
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
                if (original.folder == null)
                {
                    Report(pair.Key, path, entry, "发现母包中的资源目录已不在当前打包配置中。",
                        $"文件现在位于 {folder}。热更时无法从当前配置确认它原来所属的目录。\n" +
                        "请对照母包的目录列表，检查当前平台的打包配置是否遗漏了该目录。");
                }
                else if (folder != original.folder)
                {
                    Report(pair.Key, path, entry, "发现资源已移出母包中的原目录。",
                        $"母包目录为 {original.folder}，当前目录为 {folder}。\n" +
                        "如果以后把文件移回原目录，保留其他目录的 Label 可能导致热更失败。移回时请同时核对 Label。");
                }
                else if (entry == null)
                {
                    Report(pair.Key, path, entry, "发现母包资源在 Addressables 中的条目丢失了。",
                        "文件仍在原目录，但热更时查不到它的分组和 Label。\n" +
                        "请在 Addressables Groups 中对照母包或上次热更保存的分组，检查该条目是否被删除。");
                }
                else if (entry.labels.Count != 1 || !entry.labels.Contains(original.label))
                {
                    bool directory = original.label == original.folder;
                    string kind = directory ? "目录 Label" : "独立 Label";
                    string problem = entry.labels.Count switch
                    {
                        0 => $"发现资源缺少母包分配的{kind}。",
                        1 => $"发现资源的{kind} 与母包不一致。",
                        _ => "发现资源设置了多个 Label，母包中只有一个。"
                    };
                    string impact = directory
                        ? "热更可能会在校验目录 Label 时中止。如果文件曾移回原目录，请检查是否还保留着其他目录的 Label。"
                        : "热更后，使用母包中的独立 Label 可能找不到这个资源。";
                    Report(pair.Key, path, entry, problem,
                        $"{impact}\n请在 Addressables Groups 中确认该资源只使用母包分配的{kind}。");
                }
                else if (!registered.Contains(original.label))
                {
                    Report(pair.Key, path, entry, "发现母包使用的 Label 已从全局标签列表中删除。",
                        "资源上仍有这个 Label，但热更后可能无法通过它加载资源。\n" +
                        "请在 Addressables 的 Labels 列表中检查该 Label 是否已注册。");
                }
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
                            ReportConflict(entry, label, owner);
                        }
                    }
                }
            }
        }

        /// <summary>只有两个资源各自使用了对方的唯一独立 Label，才提示编号互换。</summary>
        private void ReportConflict(AddressableAssetEntry entry, string label, string owner)
        {
            string ownerPath = AssetDatabase.GUIDToAssetPath(owner);
            string other = string.IsNullOrEmpty(ownerPath) ? "另一个资源" : $"“{Path.GetFileName(ownerPath)}”";
            var otherEntry = _settings.FindAssetEntry(owner);
            bool swapped = entry.labels.Count == 1 && otherEntry != null && otherEntry.labels.Count == 1 &&
                _members.TryGetValue(entry.guid, out var member) && member.label != null &&
                _customOwners.TryGetValue(member.label, out string originalOwner) && originalOwner == entry.guid &&
                otherEntry.labels.Contains(member.label);
            string problem = swapped ? "发现两个资源的独立 Label 被调换了。" : "发现资源占用了其他资源的独立 Label。";
            string current = $"“{Path.GetFileName(entry.AssetPath)}”";
            string detail = swapped
                ? $"按母包中的 Label 加载{current}时，可能会加载到{other}。"
                : $"母包将 {label} 分配给了{other}。现在用这个 Label 加载时，可能会加载到{current}。";
            detail += "\n请在 Addressables Groups 中核对这两个资源，确认它们各自的 Label 与母包一致。";
            Report(entry.guid, entry.AssetPath, entry, problem, detail,
                $"\n关联资源路径  {(string.IsNullOrEmpty(ownerPath) ? "未找到" : ownerPath)}\n关联资源 GUID  {owner}");
        }

        private void Report(string guid, string path, AddressableAssetEntry entry, string problem, string detail,
            string related = "")
        {
            if (!_reported.Add(guid))
            {
                return;
            }
            bool known = _members.TryGetValue(guid, out var member);
            string original = known ? $"母包 Label  {member.label ?? "原目录不在当前配置中，无法确定"}\n" : string.Empty;
            string actual = entry == null ? "找不到资源条目" : entry.labels.Count == 0 ? "未设置" : string.Join("、", entry.labels);
            string originalGroup = known ? $"母包资源组  {member.group}\n" : string.Empty;
            Debug.LogError($"[HMAA 热更 Label 风险] {problem}\n资源路径  {path}\n" +
                $"{original}当前 Label  {actual}\n\n{detail}\n\n" +
                $"{originalGroup}当前资源组  {entry?.parentGroup?.Name ?? "未找到"}\n资源 GUID  {guid}{related}", entry?.parentGroup);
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
