using UnityEditor.Build;

namespace HM.Editor
{
    /// <summary>在分组整理成功后、原生资源构建开始前执行发布检查。同阶段按 callbackOrder 从小到大执行。</summary>
    public interface IHMAddressablesBeforeBuildAssets : IOrderedCallback
    {
        /// <summary>检查构建条件，此时不再切换配置或改变资源依赖和打包模式。</summary>
        /// <param name="context">本次分组或构建操作的上下文。</param>
        void OnBeforeBuildAssets(HMAddressablesBuildContext context);
    }
}
