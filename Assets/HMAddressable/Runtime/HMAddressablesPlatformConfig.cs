using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;

namespace HM
{
    /// <summary>
    /// 保存平台与资源配置的映射，供构建和运行时读取当前平台的配置。
    /// </summary>
    [CreateAssetMenu(fileName = "HMAddressablePlatformConfig", menuName = "HMAddressables/创建多平台配置表")]
    public class HMAddressablePlatformConfig : ScriptableObject
    {
        [SerializeField] [Tooltip("平台配置列表,按条目添加目标平台和对应的配置表")]
        private List<PlatformConfigEntry> _platformConfigs = new List<PlatformConfigEntry>();

        /// <summary>平台配置条目；构建中的映射修改应在更新分组前完成。</summary>
        public List<PlatformConfigEntry> PlatformConfigEntries => _platformConfigs;

        /// <summary>
        /// 读取当前平台的资源配置。编辑器中可赋值非空、已保存的配置资产，同步更新映射并标记待保存。
        /// 当前平台存在重复条目时拒绝赋值；Player 中此属性只读。
        /// </summary>
        public HMAddressablesConfig CurrentConfig
        {
            get
            {
                var platform = GetCurrentPlatform();
                foreach (var entry in _platformConfigs)
                {
                    if (entry.Config != null && entry.Platform == platform)
                        return entry.Config;
                }

                Debug.LogError(
                    $"HMAddressablePlatformConfig: 未找到平台 {platform} 对应的配置,请在配置表中添加该平台条目");
                return null;
            }
#if UNITY_EDITOR
            set
            {
                if (value == null)
                {
                    throw new ArgumentNullException(nameof(value), "当前平台的 HMAA 配置不能为空。");
                }

                if (!AssetDatabase.Contains(value))
                {
                    throw new ArgumentException("当前平台的 HMAA 配置必须是已保存的配置资产。", nameof(value));
                }

                if (_platformConfigs == null)
                {
                    throw new InvalidOperationException("平台配置列表丢失，请修复平台配置表。");
                }

                // 先检查所有条目，确认目标平台没有歧义，再更新或补充映射。
                var platform = GetCurrentPlatform();
                PlatformConfigEntry matchingEntry = null;
                foreach (var entry in _platformConfigs)
                {
                    if (entry == null)
                    {
                        throw new InvalidOperationException("平台配置列表包含空条目，请先修复平台配置表。");
                    }

                    if (entry.Platform != platform)
                    {
                        continue;
                    }

                    if (matchingEntry != null)
                    {
                        throw new InvalidOperationException($"平台 {platform} 存在多个配置条目，无法确定要替换的配置。");
                    }

                    matchingEntry = entry;
                }

                if (matchingEntry == null)
                {
                    _platformConfigs.Add(new PlatformConfigEntry
                    {
                        Platform = platform,
                        Config = value
                    });
                }
                else
                {
                    matchingEntry.Config = value;
                }

                EditorUtility.SetDirty(this);
            }
#endif
        }

        private static RuntimePlatform GetCurrentPlatform()
        {
#if UNITY_EDITOR
            switch (EditorUserBuildSettings.activeBuildTarget)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                    return RuntimePlatform.WindowsPlayer;
                case BuildTarget.StandaloneOSX:
                    return RuntimePlatform.OSXPlayer;
                case BuildTarget.StandaloneLinux64:
                    return RuntimePlatform.LinuxPlayer;
                case BuildTarget.Android:
                    return RuntimePlatform.Android;
                case BuildTarget.iOS:
                    return RuntimePlatform.IPhonePlayer;
                case BuildTarget.WebGL:
                    return RuntimePlatform.WebGLPlayer;
                default:
                    return Application.platform;
            }
#else
            return Application.platform;
#endif
        }
    }
}
