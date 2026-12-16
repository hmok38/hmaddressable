#if UNITY_EDITOR
using System;

namespace HM
{
    /// <summary>记录采集时一条成功的缓存记录，同地址的不同记录各自保留。</summary>
    public sealed class HMResourceSnapshotItem
    {
        /// <summary>本次播放内标识缓存记录的编号，记录移除后重载会取得新编号。</summary>
        public long LoadId { get; internal set; }

        /// <summary>缓存记录的主地址。</summary>
        public string Address { get; internal set; }

        /// <summary>采集时资源对象的名称。</summary>
        public string AssetName { get; internal set; }

        /// <summary>资源对象的实际类型全名。</summary>
        public string AssetType { get; internal set; }

        /// <summary>创建这条缓存记录时请求的类型全名。</summary>
        public string RequestType { get; internal set; }

        /// <summary>缓存键中的内部标识，编辑器直读资源时为资源路径。</summary>
        public string InternalId { get; internal set; }

        /// <summary>Unity 对象标识的文本，随 Unity 版本使用 InstanceID 或 EntityId。</summary>
        public string ObjectId { get; internal set; }

        /// <summary>管理器已知的资源组目录，未知时为空字符串。</summary>
        public string GroupFolder { get; internal set; }

        /// <summary>曾用于访问该记录的其他地址，不含主地址。</summary>
        public string[] Aliases { get; internal set; } = Array.Empty<string>();

        /// <summary>本次播放中记录过的来源在本份快照中的编号，不能据此推断引用数。</summary>
        public int[] SourceIds { get; internal set; } = Array.Empty<int>();
    }
}
#endif
