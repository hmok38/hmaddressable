using UnityEditor.Build;

namespace HM.Editor
{
    /// <summary>在选择具体配置和扫描目录前准备配置与资源。同阶段按 callbackOrder 从小到大执行。</summary>
    public interface IHMAddressablesBeforeUpdateGroups : IOrderedCallback
    {
        /// <summary>切换当前平台的配置，或准备本次需要的资源。</summary>
        /// <param name="context">本次分组或构建操作的上下文。</param>
        void OnBeforeUpdateGroups(HMAddressablesBuildContext context);
    }
}
