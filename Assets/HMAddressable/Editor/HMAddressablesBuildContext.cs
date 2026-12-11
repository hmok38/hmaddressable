using System;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;

namespace HM.Editor
{
    /// <summary>描述一次分组或资源构建操作，并允许在分组前切换当前平台的配置。</summary>
    public sealed class HMAddressablesBuildContext
    {
        /// <summary>本次操作开始时的 Unity 构建目标，操作期间不能切换。</summary>
        public BuildTarget BuildTarget { get; }

        /// <summary>本次是否整理或构建热更资源。</summary>
        public bool IsContentUpdate { get; }

        /// <summary>本次是否使用测试环境的资源地址与 Profile。</summary>
        public bool IsTest { get; }

        /// <summary>当前平台配置资产。映射修改应在更新分组前完成。</summary>
        public HMAddressablePlatformConfig PlatformConfig { get; }

        /// <summary>
        /// 获取当前平台的配置；仅在更新分组前允许赋值，同步更新平台表并标记待保存。
        /// 赋值必须使用非空且已保存的配置资产；尚未配置当前平台时读取可能返回空。
        /// </summary>
        public HMAddressablesConfig Config
        {
            get => PlatformConfig.CurrentConfig;
            set
            {
                if (!CanChangeConfig)
                {
                    throw new InvalidOperationException("只能在更新分组前回调中切换 HMAA 配置。");
                }

                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget)
                {
                    throw new InvalidOperationException("HMAA 操作期间不能切换 Unity 构建目标。");
                }

                // 平台表负责校验并更新映射，后续读取直接使用该映射，不保留旧配置副本。
                PlatformConfig.CurrentConfig = value;
            }
        }

        /// <summary>当前 Addressables 设置；首次母包初始化之前可能为空。</summary>
        public AddressableAssetSettings Settings => AddressableAssetSettingsDefaultObject.Settings;

        /// <summary>由操作入口控制配置切换时段，离开前置回调时关闭。</summary>
        internal bool CanChangeConfig { get; set; }

        internal HMAddressablesBuildContext(HMAddressablePlatformConfig platformConfig, BuildTarget buildTarget,
            bool isContentUpdate, bool isTest)
        {
            PlatformConfig = platformConfig;
            BuildTarget = buildTarget;
            IsContentUpdate = isContentUpdate;
            IsTest = isTest;
        }
    }
}
