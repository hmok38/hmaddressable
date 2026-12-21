using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace HM.Editor
{
    /// <summary>保存母包分片的平台、目录成员、独立和共享 Label，供热更核对已发布的归属。</summary>
    public sealed class HMLabelPackingSchema : AddressableAssetGroupSchema
    {
        /// <summary>文件移动或条目迁入更新组后，仍可按资源 GUID 查到母包 Label。</summary>
        [Serializable]
        internal struct LabelEntry
        {
            [SerializeField] internal string Guid;
            [SerializeField] internal string Label;
        }

        [SerializeField, HideInInspector]
        private BuildTarget _buildTarget;

        [SerializeField, HideInInspector]
        private LabelEntry[] _sharedEntries = Array.Empty<LabelEntry>();

        // 仅供热更诊断。热更不会用这份记录改写当前条目。
        [SerializeField, HideInInspector]
        private LabelEntry[] _customEntries = Array.Empty<LabelEntry>();

        // 旧母包没有这份记录，热更时仍要求原有分片 Label。
        [SerializeField, HideInInspector]
        private string[] _directoryLabelGuids = Array.Empty<string>();

        internal BuildTarget BuildTarget => _buildTarget;
        internal IReadOnlyList<LabelEntry> CustomEntries => _customEntries ?? Array.Empty<LabelEntry>();

        internal void RecordPacking(BuildTarget target, List<AddressableAssetEntry> shared, string directoryLabel = null)
        {
            _buildTarget = target;
            _sharedEntries = RecordLabels(shared);
            string prefix = Group.Name + HMGroupLabelIndex.PartSeparator + HMGroupLabelIndex.CUSTOM_PART_MARKER;
            _customEntries = RecordLabels(Group.entries.Where(entry => entry.labels.Count == 1 &&
                entry.labels.Single().StartsWith(prefix, StringComparison.Ordinal)));
            _directoryLabelGuids = directoryLabel == null ? Array.Empty<string>() : Group.entries
                .Where(entry => entry.labels.Contains(directoryLabel))
                .Select(entry => entry.guid).OrderBy(guid => guid, StringComparer.Ordinal).ToArray();
            SetDirty(true);
        }

        private static LabelEntry[] RecordLabels(IEnumerable<AddressableAssetEntry> entries)
        {
            return entries.OrderBy(entry => entry.guid, StringComparer.Ordinal)
                .Select(entry => new LabelEntry { Guid = entry.guid, Label = entry.labels.Single() }).ToArray();
        }

        /// <summary>只根据母包整理时保存的成员识别目录 Label，避免后续勾选状态影响热更。</summary>
        internal bool UsedDirectoryLabel(string guid)
        {
            return _directoryLabelGuids != null &&
                   Array.BinarySearch(_directoryLabelGuids, guid, StringComparer.Ordinal) >= 0;
        }

        /// <summary>索引各母包组记录的共享条目；旧版本 Schema 没有共享记录。</summary>
        internal static Dictionary<string, (AddressableAssetGroup group, string label)> GetSharedEntries(
            AddressableAssetSettings settings)
        {
            var entries = new Dictionary<string, (AddressableAssetGroup, string)>();
            foreach (var group in settings.groups)
            {
                var schema = group.GetSchema<HMLabelPackingSchema>();
                if (schema == null)
                {
                    continue;
                }
                foreach (var record in schema._sharedEntries ?? Array.Empty<LabelEntry>())
                {
                    entries.Add(record.Guid, (group, record.Label));
                }
            }
            return entries;
        }
    }
}
