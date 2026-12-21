using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine.ResourceManagement.ResourceLocations;

namespace HM.Editor
{
    /// <summary>检查目录与分片 Label 的归属，为编辑器播放提供与构建设置一致的目录成员。</summary>
    internal static class HMGroupLabelsEditor
    {
        private static HashSet<string> _editorLabels;

        [InitializeOnLoadMethod]
        private static void RegisterEditorLookup()
        {
            HMAddressableManager.HasEditorSettings = () => AddressableAssetSettingsDefaultObject.Settings != null;
            HMAddressableManager.GetEditorGroupFiles = folder => AssetDatabase.IsValidFolder(folder)
                ? Directory.EnumerateFiles(folder).Select(file => file.Replace('\\', '/'))
                    .Where(HMAddressablesEditor.IsPackableAssetPath).ToList()
                : new List<string>();
            HMGroupLabelIndex.IncludeEditorLabelLocation = IncludeEditorLabelLocation;
            HMGroupLabelIndex.GetEditorPartGroups = () => AddressableAssetSettingsDefaultObject.Settings?.groups
                .Where(group => group != null && group.HasSchema<HMLabelPackingSchema>())
                .Select(group => group.Name).ToHashSet();
            AddressableAssetSettings.OnModificationGlobal += OnSettingsChanged;
        }

        private static void OnSettingsChanged(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
        {
            _editorLabels = null;
            if (EditorApplication.isPlaying && settings.ActivePlayModeDataBuilder is BuildScriptFastMode)
            {
                // Use Asset Database 会就地更新同一个 Locator，下一次查询需要重新读取新分片。
                HMAddressableManager.InvalidateEditorGroupLabels();
            }
        }

        private static bool IncludeEditorLabelLocation(string label, IResourceLocation location)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null || !(settings.ActivePlayModeDataBuilder is BuildScriptFastMode) ||
                !(location.InternalId.StartsWith("Assets/", StringComparison.Ordinal) ||
                  location.InternalId.StartsWith("Packages/", StringComparison.Ordinal)))
            {
                return true;
            }
            // Use Asset Database 会列出未参与构建的条目，过滤它们以匹配 Player 中发布的 Label。
            var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(location.InternalId), true);
            if (entry == null || entry.address != location.PrimaryKey)
            {
                return true;
            }
            var schema = entry.parentGroup.GetSchema<BundledAssetGroupSchema>();
            if (schema == null)
            {
                return true;
            }
            // 编辑器 Locator 同时返回匹配 Address 的条目。模拟 Player 导出设置时只保留实际携带该 Label 的条目。
            if (_editorLabels == null)
            {
                _editorLabels = new HashSet<string>(settings.GetLabels(), StringComparer.Ordinal);
            }
            return schema.IncludeInBuild && schema.IncludeLabelsInCatalog && _editorLabels.Contains(label) &&
                (entry.labels.Contains(label) || (entry.IsSubAsset && entry.ParentEntry?.labels.Contains(label) == true));
        }

        internal static void ValidateLabels(AddressableAssetSettings settings, List<GroupInfo> groupInfos, bool updating)
        {
            var folders = new HashSet<string>(groupInfos.Select(info => info.Path), StringComparer.Ordinal);
            var partOwners = groupInfos.Where(info => updating
                    ? info.Group != null && info.Group.HasSchema<HMLabelPackingSchema>()
                    : info.BundleMode == BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel)
                .ToDictionary(info => info.GroupName, info => info.Path, StringComparer.Ordinal);
            var sharedEntries = HMLabelPackingSchema.GetSharedEntries(settings);
            // Unity 只导出全局标签表仍然登记的 Label。删除全局 Label 后，条目的 labels 可能暂时保留旧值。
            var registered = new HashSet<string>(settings.GetLabels(), StringComparer.Ordinal);
            if (!updating)
            {
                // 分组后回调可能移动或删除条目。逐个检查本次命中的 GUID，不能只遍历仍在组里的条目。
                foreach (var info in groupInfos.Where(item => item.CustomPartLabels.Count > 0))
                {
                    var schema = info.Group == null ? null : info.Group.GetSchema<BundledAssetGroupSchema>();
                    if (schema == null || !schema.IncludeInBuild || !schema.IncludeLabelsInCatalog ||
                        schema.BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel ||
                        !info.Group.HasSchema<HMLabelPackingSchema>())
                    {
                        throw new InvalidOperationException($"组 {info.GroupName} 未保留自定义分散打包所需的分片或 Label 导出设置。");
                    }
                    foreach (var pair in info.CustomPartLabels)
                    {
                        var entry = settings.FindAssetEntry(pair.Key);
                        string label = pair.Value;
                        if (entry == null || entry.parentGroup != info.Group || entry.labels.Count != 1 ||
                            !entry.labels.Contains(label) || !registered.Contains(label))
                        {
                            throw new InvalidOperationException(
                                $"资源 {pair.Key} 必须留在组 {info.GroupName} 并仅使用独立 Label {label}。");
                        }
                    }
                    if (info.MergeRemainingAssets)
                    {
                        ValidateMergedEntries(settings, info, registered);
                    }
                }
            }
            var labels = new HashSet<string>(StringComparer.Ordinal);
            var otherKeys = new List<(string key, AddressableAssetEntry entry)>();
            foreach (var group in settings.groups)
            {
                var schema = group == null ? null : group.GetSchema<BundledAssetGroupSchema>();
                if (schema == null || !schema.IncludeInBuild)
                {
                    continue;
                }
                bool publishedPartGroup = updating && group.HasSchema<HMLabelPackingSchema>();
                foreach (var entry in group.entries)
                {
                    string folder = Path.GetDirectoryName(entry.AssetPath)?.Replace('\\', '/');
                    bool member = folders.Contains(folder) && !HMAddressablesEditor.IsDuplicateGroup(group) &&
                        (group.Name == folder.Replace('/', '-') || HMAddressablesEditor.IsContentUpdateGroup(group));
                    bool sharedMember = sharedEntries.TryGetValue(entry.guid, out var shared);
                    if (sharedMember)
                    {
                        // 共享资源按发布组归属，允许源文件在其他目录、条目已迁入累计更新组。
                        if (!partOwners.TryGetValue(shared.group.Name, out folder) ||
                            (group != shared.group && !HMAddressablesEditor.IsContentUpdateGroup(group)) ||
                            entry.labels.Count != 1 || !entry.labels.Contains(shared.label))
                        {
                            throw new InvalidOperationException($"共享依赖 {entry.AssetPath} 的组或 Label 与母包记录 {shared.label} 不一致。");
                        }
                        member = true;
                    }
                    if (schema.IncludeAddressInCatalog && !string.IsNullOrEmpty(entry.address) &&
                        !(schema.IncludeLabelsInCatalog && registered.Contains(entry.address) && entry.labels.Contains(entry.address)))
                    {
                        if (GetOwner(entry.address, folders, partOwners, out _) != null)
                        {
                            throw new InvalidOperationException($"资源 {entry.AssetPath} 的 Address 占用了目录或分片 Label：{entry.address}。请修改 Address。");
                        }
                        otherKeys.Add((entry.address, entry));
                    }
                    if (schema.IncludeGUIDInCatalog && registered.Contains(entry.guid) &&
                        !(schema.IncludeLabelsInCatalog && entry.labels.Contains(entry.guid)))
                    {
                        otherKeys.Add((entry.guid, entry));
                    }
                    bool hasMemberLabel = false;
                    if (schema.IncludeLabelsInCatalog)
                    {
                        foreach (string label in entry.labels)
                        {
                            if (!registered.Contains(label))
                            {
                                continue;
                            }
                            bool firstUse = labels.Add(label);
                            string owner = GetOwner(label, folders, partOwners, out string customId);
                            if (owner == null)
                            {
                                continue;
                            }
                            if (!member || owner != folder)
                            {
                                throw new InvalidOperationException($"组 {group.Name} 中的资源 {entry.AssetPath} 使用了目录 {owner} 的 Label：{label}。请检查资源归属和 Label。");
                            }
                            // 旧标签还可以核对 GUID。新旧独立标签都只能属于一个资源，包括已迁入更新组的条目。
                            if (customId != null && (!firstUse || entry.labels.Count != 1))
                            {
                                throw new InvalidOperationException(
                                    $"资源 {entry.AssetPath} 的独立 Label {label} 不能与其他资源共用，也不能附加其他 Label。");
                            }
                            if (customId?.Length == HMGroupLabelIndex.LEGACY_CUSTOM_GUID_LENGTH &&
                                customId != entry.guid)
                            {
                                throw new InvalidOperationException(
                                    $"资源 {entry.AssetPath} 的旧版独立 Label {label} 与自身 GUID 不一致。");
                            }
                            hasMemberLabel = true;
                        }
                    }
                    // 母包中仍留在分片组的条目若附带其他 Label，原生打包器会按标签组合拆出额外 Bundle。
                    if (publishedPartGroup && entry.labels.Count > 1)
                    {
                        throw new InvalidOperationException($"母包分片组 {group.Name} 的资源 {entry.AssetPath} 带有多个 Label，请恢复原分片设置后再热更。");
                    }
                    if (member && !hasMemberLabel)
                    {
                        throw new InvalidOperationException($"组 {group.Name} 中的资源 {entry.AssetPath} 缺少可导出的目录或分片 Label。请检查 Label 和 Include Labels in Catalog 设置。");
                    }
                }
            }

            // 原生 Catalog 的 Address、GUID 和 Label 共用同一键空间，不能让查询额外命中其他资源。
            foreach (var item in otherKeys)
            {
                if (labels.Contains(item.key))
                {
                    throw new InvalidOperationException($"资源 {item.entry.AssetPath} 的 Address 或 GUID 与已发布的 Label 同名：{item.key}。请修改冲突的 Address 或 Label。");
                }
            }
        }

        /// <summary>按母包扫描到的直属文件检查合包结果，防止旧分片或回调附加的 Label 把剩余资源再次拆开。</summary>
        private static void ValidateMergedEntries(AddressableAssetSettings settings, GroupInfo info,
            HashSet<string> registered)
        {
            var packing = info.Group.GetSchema<HMLabelPackingSchema>();
            foreach (string path in info.allAssetsInFolder)
            {
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (info.CustomPartLabels.ContainsKey(guid))
                {
                    continue;
                }
                var entry = settings.FindAssetEntry(guid);
                if (entry == null || entry.parentGroup != info.Group || entry.labels.Count != 1 ||
                    !entry.labels.Contains(info.Path) || !registered.Contains(info.Path) || !packing.UsedDirectoryLabel(guid))
                {
                    throw new InvalidOperationException(
                        $"目录 {info.Path} 未勾选“自动按大小打包”。资源 {path} 必须留在组 {info.GroupName} 并仅使用原目录 Label {info.Path}。");
                }
            }
        }

        private static string GetOwner(string key, HashSet<string> folders, Dictionary<string, string> partOwners,
            out string customId)
        {
            if (folders.Contains(key))
            {
                customId = null;
                return key;
            }
            return HMGroupLabelIndex.TryGetPartGroup(key, out var groupName, out customId) &&
                partOwners.TryGetValue(groupName, out var folder)
                ? folder : null;
        }
    }
}
