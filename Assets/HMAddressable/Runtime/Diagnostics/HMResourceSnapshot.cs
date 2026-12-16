#if UNITY_EDITOR
using System;
using System.Globalization;

namespace HM
{
    /// <summary>保存一次采集的播放信息、普通资源和来源表，所有数组均独立于管理器。</summary>
    public sealed class HMResourceSnapshot
    {
        private const int MAX_FILE_NAME_CHARS = 64;

        /// <summary>快照 JSON 的格式版本。</summary>
        public int SchemaVersion => 1;

        /// <summary>本次进入播放模式的会话标识，也是快照子目录名。</summary>
        public string SessionId { get; internal set; }

        /// <summary>本次播放中从 1 开始的采集序号，包括只采集不保存的调用。</summary>
        public long Sequence { get; internal set; }

        /// <summary>调用方传入的原名，留空时由活动场景名和采集时间生成。</summary>
        public string SnapshotName { get; internal set; }

        /// <summary>项目的产品名称。</summary>
        public string ProjectName { get; internal set; }

        /// <summary>项目设置中的游戏版本。</summary>
        public string GameVersion { get; internal set; }

        /// <summary>当前 HMAA 包的版本，缺少包信息时为空字符串。</summary>
        public string HMAAVersion { get; internal set; }

        /// <summary>带本地时区偏移的 ISO 8601 采集时间。</summary>
        public string CaptureTime { get; internal set; }

        /// <summary>当前帧距开始播放的秒数，不受 timeScale 影响。</summary>
        public double RunTime { get; internal set; }

        /// <summary>采集时的 Unity 帧号。</summary>
        public int FrameCount { get; internal set; }

        /// <summary>已加载成功且资源对象仍有效的缓存记录数。</summary>
        public int LoadedCount => Resources.Length;

        /// <summary>普通资源缓存中尚未完成的记录数，不含单独的地址解析请求。</summary>
        public int LoadingCount { get; internal set; }

        /// <summary>按地址、请求类型和缓存记录编号排序的完整已加载资源清单。</summary>
        public HMResourceSnapshotItem[] Resources { get; internal set; } = Array.Empty<HMResourceSnapshotItem>();

        /// <summary>本次采集独立去重的来源表，供各资源的 SourceIds 查询。</summary>
        public HMResourceSnapshotSource[] SourceTable { get; internal set; } = Array.Empty<HMResourceSnapshotSource>();

        internal string GetFileName()
        {
            // 只缩短文件名中的名称，保留 JSON 原名。截断时避免拆开一对 UTF-16 代理字符。
            int length = Math.Min(SnapshotName.Length, MAX_FILE_NAME_CHARS);
            if (length > 0 && char.IsHighSurrogate(SnapshotName[length - 1]))
            {
                length--;
            }

            // 各平台统一替换控制字符、路径分隔符和 Windows 禁用字符。固定序号前缀避开保留设备名。
            var name = SnapshotName.ToCharArray(0, length);
            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsControl(name[i]) || "<>:\"/\\|?*".IndexOf(name[i]) >= 0)
                {
                    name[i] = '_';
                }
            }

            return Sequence.ToString("D3", CultureInfo.InvariantCulture) + "_" + new string(name) + ".json";
        }
    }
}
#endif
