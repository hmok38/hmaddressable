using UnityEditor.AddressableAssets.Build;
using UnityEditor.Build;

namespace HM.Editor
{
    /// <summary>在资源构建及插件检查通过后处理构建产物。同阶段按 callbackOrder 从小到大执行。</summary>
    public interface IHMAddressablesAfterBuildAssets : IOrderedCallback
    {
        /// <summary>检查或整理构建产物；失败或取消的构建不会调用此方法。</summary>
        /// <param name="context">本次分组或构建操作的上下文。</param>
        /// <param name="result">已通过检查的构建结果，供读取产物信息。</param>
        void OnAfterBuildAssets(HMAddressablesBuildContext context, AddressablesPlayerBuildResult result);
    }
}
