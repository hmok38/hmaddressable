using UnityEditor.Build;

namespace HM.Editor
{
    /// <summary>在分组整理完成后检查或调整结果，随后执行最终 Label 校验。同阶段按 callbackOrder 从小到大执行。</summary>
    public interface IHMAddressablesAfterUpdateGroups : IOrderedCallback
    {
        /// <summary>检查最终分组，或调整不需要重新分析依赖与分片的信息。</summary>
        /// <param name="context">本次分组或构建操作的上下文。</param>
        void OnAfterUpdateGroups(HMAddressablesBuildContext context);
    }
}
