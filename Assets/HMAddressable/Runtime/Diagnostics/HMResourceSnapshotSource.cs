#if UNITY_EDITOR
namespace HM
{
    /// <summary>保存加载时记录的一处调用来源，同一份快照中的多条资源可以共用它。</summary>
    public sealed class HMResourceSnapshotSource
    {
        /// <summary>本份快照内从 1 开始的来源编号。</summary>
        public int SourceId { get; internal set; }

        /// <summary>加载时传入的业务标签，未指定时为空字符串。</summary>
        public string Tag { get; internal set; }

        /// <summary>直接发起加载的调用位置。</summary>
        public string Caller { get; internal set; }

        /// <summary>调用链中符合编辑器源码范围的业务接口，未识别时为空字符串。</summary>
        public string InterfaceMethod { get; internal set; }

        /// <summary>发起加载时记录的完整可见调用链。</summary>
        public string CallChain { get; internal set; }
    }
}
#endif
