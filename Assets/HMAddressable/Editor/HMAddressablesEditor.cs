using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HM.Editor.HMAddressable.Editor;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.Compilation;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Presets;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.ResourceManagement.Util;
using Object = UnityEngine.Object;

namespace HM.Editor
{
    /// <summary>编排资源分组、母包和热更资源构建，并在各阶段执行扩展回调。</summary>
    public class HMAddressablesEditor : MonoBehaviour
    {
        private static bool _isExecutingOperation;

        /// <summary>当前平台映射的资源配置，在分组前回调完成后参与校验和构建。</summary>
        public static HMAddressablesConfig ConfigHmAddressables
        {
            get
            {
                var platformConfig = PlatformConfig;
                return platformConfig == null ? null : platformConfig.CurrentConfig;
            }
        }

        /// <summary>记录各平台资源配置引用的平台配置资产。</summary>
        public static HMAddressablePlatformConfig PlatformConfig
        {
            get { return HMAddressableManager.HMAddressablePlatformConfig; }
        }

        //=============================public=============================================

        [UnityEditor.MenuItem(
            @"HMAA资源管理/*************************************HMAddresablesAsset资源管理插件<点我读说明>************************",
            false, 0)]
        public static void Readme0()
        {
            Debug.Log(@"HMAddresablesAsset资源管理插件,它是基于UnityAddressablesAssets系统做得自动化打包管理工具,
资源分组和打包基于文件夹目录进行分组,并在发布游戏包体时一次性打包进入APK包,后续热更时采用增量更新的方式进行热更新,
它具有高度自动化和热更新体量小的特点,使用它完全不用关心太多资源包知识和原理,只要管理好资源目录即可");
            Debug.Log(@"
 如果有报错,则请保证Addressables的版本号在1.19.17以上 V1.0 20230310 by HM
 依赖 newtonsoft.Json包(Unity2021后内置,2021前版本请在PackageManage的UnityRegistry中搜索)
 依赖 UniTask异步插件 请在PackageManage中点+号,选择git url
 输入: https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask 有时候会输入失败,多试几次
 实在不行就去 https://github.com/Cysharp/UniTask.git 下载unityPackage包");
        }

        [UnityEditor.MenuItem(
            @"HMAA资源管理/========================打包选项<点我读说明>==============================", false, 2)]
        public static void Readme2()
        {
            Debug.Log(@"使用方法:
1:发布新游戏版本时使用 <一键打出包资源(正式包)> 选项
2:发布热更包时使用 <一键打更新资源包(正式包)> 选项
");
        }

        [UnityEditor.MenuItem("HMAA资源管理/***选择并显示配置表***", false, 1)]
        public static void ShowAndSelectConfigMenuItem()
        {
            if (ConfigHmAddressables == null)
            {
                Selection.activeObject = PlatformConfig;
                EditorGUIUtility.PingObject(Selection.activeObject);
                EditorUtility.FocusProjectWindow();
                Debug.Log("已经选择并显示配置表");
            }
            else
            {
                Selection.activeObject = ConfigHmAddressables;
                EditorGUIUtility.PingObject(Selection.activeObject);
                EditorUtility.FocusProjectWindow();
                Debug.Log("已经选择并显示配置表");
            }
        }

        /// <summary>执行四个生命周期阶段，整理并构建正式母包资源。</summary>
        [UnityEditor.MenuItem("HMAA资源管理/****一键打出包资源(正式包)****", false, 3)]
        public static void BuildAddressablesAssetsMenuItem()
        {
            ExecuteOperation(isContentUpdate: false, isTest: false, buildAssets: true);
        }

        /// <summary>执行四个生命周期阶段，整理并构建正式热更资源。</summary>
        [UnityEditor.MenuItem("HMAA资源管理/****一键打更新资源包(正式包)****", false, 4)]
        public static void BuildUpdateMenuItem()
        {
            ExecuteOperation(isContentUpdate: true, isTest: false, buildAssets: true);
        }

        [UnityEditor.MenuItem(
            @"HMAA资源管理/========================不影响线上的热更测试<点我读说明>============================", false, 5)]
        public static void Readme4()
        {
            Debug.Log(@"配合 Gitflow 长期保留 debug 分支，测试热更流程如下：
1,从 develop 创建 debug/5.0.0，使用一键打出包资源(测试包)并打出测试游戏包。修复在 develop 完成，再同步业务修复到 debug。测试完毕后提交最终构建数据并保留该分支。
2,从 develop 创建 release/5.0.0，构建正式母包并保存各平台最终的分组、state 和产物。正式上线后打标签 5.0.0，测试母包标签为 5.0.0_debug，按团队 Gitflow 结束 release 分支并合回主线。
3,需要热更时，只把 develop 中本次需要的业务修改摘取到 debug/5.0.0。必须排除正式 AssetGroups、Schemas、Settings、DataBuilders、组模板、各平台 state 及其 .meta，默认排除 Assets/AddressableAssetsData/。不要整笔摘取正式构建提交，也不要把 release、master 或 hotfix 整支合并到 debug。业务资源自身的 .meta 要保留；Address、Labels 的业务修改应在 debug 自己的条目中落实。
4,保留 debug 自己的原测试母包 state、累计更新组、对应目标平台及测试 Catalog 地址，使用一键打更新资源包(测试包)。发布后用原测试母包客户端检查热更，测试完毕后保存本轮最终构建数据并打标签 5.0.1_debug。热更阶段不要重打母包或重新分析重复依赖。
5,直接从当时的 develop 创建 hotfix/5.0.1。该提交必须包含正式母包 state、累计正式更新组和 debug 已验证的全部业务内容，不能夹带未经测试的新内容。使用一键打更新资源包(正式包)，保存本轮最终构建数据，发布后打标签 5.0.1，按团队 Gitflow 结束 hotfix 分支并合回主线。
6,后续热更继续使用 debug/5.0.0，递增热更版本号。每轮只提交最终构建数据，持续保留对应平台的原母包 state。重发母包时丢弃旧 debug 分支，不要合并它，再从 develop 创建 debug/5.1.0。
还要审核 Addressables 目录外的平台配置，保留测试服务器地址和既定的 preset、Provider、ForceRemoteAssetsToLocal 等设置。各环境、各平台的构建数据与产物不能相互覆盖。完整规则见仓库 ReadMe/版本发布Git工作流.md。
");
        }

        /// <summary>执行四个生命周期阶段，整理并构建测试母包资源。</summary>
        [UnityEditor.MenuItem("HMAA资源管理/********一键打出包资源(测试包)********", false, 6)]
        public static void BuildAddressablesTestAssetsMenuItem()
        {
            ExecuteOperation(isContentUpdate: false, isTest: true, buildAssets: true);
        }

        /// <summary>执行四个生命周期阶段，整理并构建测试热更资源。</summary>
        [UnityEditor.MenuItem("HMAA资源管理/********一键打更新资源包(测试包)********", false, 7)]
        public static void BuildUpdateTestMenuItem()
        {
            ExecuteOperation(isContentUpdate: true, isTest: true, buildAssets: true);
        }

        [UnityEditor.MenuItem(@"HMAA资源管理/====================独立配置<不需要可以无视>==========================", false, 8)]
        public static void Readme3()
        {
        }

        [UnityEditor.MenuItem("HMAA资源管理/更新(创建)资源分组并处理重复依赖 <更新包阶段禁止使用> 不会修改旧组的加密设定", false, 9)]
        private static void BuildAddressablesSettingsMenuItem()
        {
            BuildAddressablesSettingsMenuItem(false);
        }

        /// <summary>执行分组前后回调并整理母包分组，保存配置，不构建资源。</summary>
        /// <param name="beTest">是否使用测试环境的资源地址与 Profile。</param>
        public static void BuildAddressablesSettingsMenuItem(bool beTest)
        {
            ExecuteOperation(isContentUpdate: false, isTest: beTest, buildAssets: false);
        }

        [UnityEditor.MenuItem("HMAA资源管理/检查资源升级并设置升级组 <发布阶段禁止使用> ", false, 10)]
        private static void CheckForContentUpdateRestructionsMenuItem()
        {
            CheckForContentUpdateRestructionsMenuItem(false);
        }

        /// <summary>执行分组前后回调并整理热更分组，保存配置，不构建资源。</summary>
        /// <param name="beTest">是否使用测试环境的资源地址与 Profile。</param>
        public static void CheckForContentUpdateRestructionsMenuItem(bool beTest)
        {
            ExecuteOperation(isContentUpdate: true, isTest: beTest, buildAssets: false);
        }

        [UnityEditor.MenuItem(
            "HMAA资源管理/========================以下为谨慎选项<除非发包,否则禁止使用>==============================", false, 11)]
        public static void Readme()
        {
        }


        [UnityEditor.MenuItem("HMAA资源管理/清理所有设置(谨慎):打包时会全部资源重新命名,之前发布的包体会更新不到资源", false, 12)]
        public static void CleanAddressablesSettingsMenuItem()
        {
            AssetDatabase.DeleteAsset(AddressableAssetSettingsDefaultObject.kDefaultConfigFolder);
            if (Directory.Exists("ServerData"))
            {
                Directory.Delete("ServerData", true);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            UnityEditor.EditorUtility.FocusProjectWindow();

            Debug.Log("清理所有设置 完毕!已经删除Assets-AddressableAssetsData文件夹");
        }

        [UnityEditor.MenuItem("HMAA资源管理/设置打包器_打安卓IOS前请调用", false, 13)]
        public static void Test()
        {
            SetDataBuilder();
        }

        /// <summary>
        /// 设置为正式包资源
        /// </summary>
        /// <param name="beTest"></param>
        public static void SetOnlineProfiles(bool beOnline)
        {
            //设置配置表选项
            SetProfiles();
            SetActiveProfiles(!beOnline);
        }

        //========================private Coder Review=========

        /// <summary>先允许回调切换配置，再整理分组、按需构建并保存，退出时解除重入保护。</summary>
        private static void ExecuteOperation(bool isContentUpdate, bool isTest, bool buildAssets)
        {
            if (_isExecutingOperation)
            {
                throw new InvalidOperationException("HMAA 分组或构建操作尚未结束，不能重复进入或从回调中再次调用。");
            }

            _isExecutingOperation = true;
            try
            {
                var platformConfig = PlatformConfig;
                if (platformConfig == null)
                {
                    throw new InvalidOperationException("HMAA 平台配置表不存在，无法执行分组或资源构建。");
                }

                var context = new HMAddressablesBuildContext(platformConfig,
                    EditorUserBuildSettings.activeBuildTarget, isContentUpdate, isTest);
                var callbacks = new HMAddressablesCallbackRunner();

                // 不提前读取 CurrentConfig 或扫描目录，先让项目选择本次渠道配置并准备资源。
                context.CanChangeConfig = true;
                try
                {
                    callbacks.Invoke<IHMAddressablesBeforeUpdateGroups>("更新分组前",
                        callback => callback.OnBeforeUpdateGroups(context));
                }
                finally
                {
                    context.CanChangeConfig = false;
                }

                if (isContentUpdate)
                {
                    var labelDiagnostics = UpdateAASetting(context, callbacks);
                    if (buildAssets)
                    {
                        BuildUpdateAsset(context, callbacks, labelDiagnostics);
                    }
                }
                else
                {
                    RefreshAASetting(context, callbacks);
                    if (buildAssets)
                    {
                        BuildAsset(context, callbacks);
                    }
                }
                if (!buildAssets)
                {
                    Debug.Log(isContentUpdate ? "HMAA 热更资源分组整理完成。" : "HMAA 母包资源分组整理完成。");
                }

                SaveAssetAndRefresh();
            }
            finally
            {
                _isExecutingOperation = false;
            }
        }

        /// <summary>
        /// 整理母包分组，在快照保护内执行分组后回调并校验最终 Label。
        /// </summary>
        private static void RefreshAASetting(HMAddressablesBuildContext context, HMAddressablesCallbackRunner callbacks)
        {
            var groupInfos = ValidateBuildInputs(false, context.IsTest, out _);
            if (!BuildUtility.CheckModifiedScenesAndAskToSave())
            {
                throw new OperationCanceledException("未保存场景或取消了保存，已停止母包资源整理和后续打包，未修改资源组。");
            }

            CheckAndCreateSetting();
            WithGroupSettingsSnapshot(settings =>
            {
                SetDataBuilder();
                SetProfiles();
                SetActiveProfiles(context.IsTest);
                SynchronizeGroupsAndDependencies(settings, groupInfos);
                callbacks.Invoke<IHMAddressablesAfterUpdateGroups>("更新分组后",
                    callback => callback.OnAfterUpdateGroups(context));
                HMGroupLabelsEditor.ValidateLabels(settings, groupInfos, false);
            });
        }

        /// <summary>
        /// 整理热更分组，在快照保护内执行分组后回调并校验最终 Label。
        /// </summary>
        private static HMUpdateLabelDiagnostics UpdateAASetting(HMAddressablesBuildContext context, HMAddressablesCallbackRunner callbacks)
        {
            var groupInfos = ValidateBuildInputs(true, context.IsTest, out var motherState);
            var motherMembers = motherState.cachedInfos.Where(info => info != null)
                .Select(info => (info.asset.guid.ToString(), info.groupGuid)).ToHashSet();
            var labelDiagnostics = new HMUpdateLabelDiagnostics(context.Settings, groupInfos, motherState);
            WithGroupSettingsSnapshot(settings =>
            {
                SetDataBuilder();
                SetProfiles();
                SetActiveProfiles(context.IsTest);
                CreateGroups(groupInfos, true);
                // 原同步流程遇到第一个无效条目就会抛出异常，先逐项列出本轮全部风险。
                labelDiagnostics.ReportRisks();
                SetAssetsToGroup(groupInfos, motherMembers);
                SetAllGroupSchema(groupInfos, true);
                CheckForContentUpdateRestructions();
                callbacks.Invoke<IHMAddressablesAfterUpdateGroups>("更新分组后",
                    callback => callback.OnAfterUpdateGroups(context));
                labelDiagnostics.ReportRisks();
                HMGroupLabelsEditor.ValidateLabels(settings, groupInfos, true);
            });
            return labelDiagnostics;
        }

        private static List<GroupInfo> ValidateBuildInputs(bool beUpdate, bool beTest, out AddressablesContentState state)
        {
            state = null;
            var config = ConfigHmAddressables;
            if (config == null || !config.CheckAllAssetsPathIsInList())
                throw new InvalidOperationException("HMAA 平台配置或资源目录无效，已停止打包，未修改资源组。");
            if (string.IsNullOrWhiteSpace(beTest ? config.TestRemoteLoadPath : config.RemoteLoadPath))
                throw new InvalidOperationException("当前构建环境的远程资源地址不能为空。");

            var groupInfos = GetGroupInfosByFolder(config);
            // 热更只读已发布的分片和原始 state，不应用为下一版母包填写的独立打包规则。
            if (!beUpdate)
            {
                ApplyCustomSeparateRules(config, groupInfos);
            }
            if (!groupInfos.Any(info => info.allAssetsInFolder.Count > 0))
            {
                throw new InvalidOperationException("配置目录中没有可打包的 Addressables 资源，已停止打包。");
            }
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var info in groupInfos)
            {
                if (info.GroupName.IndexOf("Content Update", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    info.GroupName.IndexOf("Duplicate Asset Isolation", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    info.GroupName.IndexOf("Built In Data", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidOperationException($"资源目录使用了保留组名：{info.Path}。请先调整目录配置。");
                if (names.TryGetValue(info.GroupName, out var otherPath))
                    throw new InvalidOperationException($"目录 {otherPath} 和 {info.Path} 生成了相同组名：{info.GroupName}。");
                names.Add(info.GroupName, info.Path);
            }

            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (beUpdate && settings == null)
                throw new InvalidOperationException("热更必须使用目标母包的 Addressables Settings，不能重新创建设置。");

            IDataBuilder builder = settings == null ? null : GetConfiguredDataBuilder(settings);
            ValidateSchemaProviders(null, builder);
            if (settings == null) return groupInfos;

            var profiles = settings.profileSettings;
            var defaultId = profiles.GetProfileId("Default");
            if (string.IsNullOrEmpty(defaultId))
                throw new InvalidOperationException("缺少 Addressables Default Profile，已停止打包。");
            foreach (var variable in new[] { AddressableAssetSettings.kLocalBuildPath,
                         AddressableAssetSettings.kLocalLoadPath, AddressableAssetSettings.kRemoteBuildPath,
                         AddressableAssetSettings.kRemoteLoadPath })
            {
                if (!profiles.GetVariableNames().Contains(variable))
                    throw new InvalidOperationException($"Addressables Profile 缺少变量：{variable}。");
            }

            var groupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in settings.groups)
            {
                if (group == null)
                    throw new InvalidOperationException("Addressables Groups 中存在丢失引用，请先恢复或移除该引用。");
                if (!groupNames.Add(group.Name))
                    throw new InvalidOperationException($"存在重复的 Addressables 组名：{group.Name}。");
                if (group.HasSchema<PlayerDataGroupSchema>()) continue;
                if (group.GetSchema<BundledAssetGroupSchema>() == null ||
                    group.GetSchema<ContentUpdateGroupSchema>() == null)
                    throw new InvalidOperationException($"资源组 {group.Name} 缺少打包或内容更新 Schema。");
                if (group.ReadOnly)
                    throw new InvalidOperationException($"资源组 {group.Name} 为只读，不能自动整理。");
                if (!Enum.IsDefined(typeof(BundledAssetGroupSchema.BundlePackingMode), group.GetSchema<BundledAssetGroupSchema>().BundleMode))
                    throw new InvalidOperationException($"资源组 {group.Name} 的 BundleMode 无效。");
                var published = group.GetSchema<HMLabelPackingSchema>();
                if (beUpdate && published != null && (published.BuildTarget != EditorUserBuildSettings.activeBuildTarget ||
                    group.GetSchema<BundledAssetGroupSchema>().BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel))
                {
                    throw new InvalidOperationException($"分片组 {group.Name} 的母包平台为 {published.BuildTarget}，请恢复当前平台母包的组和 Schema 后再热更。");
                }
                bool keepsSchema = beUpdate && !names.ContainsKey(group.Name) &&
                    !IsContentUpdateGroup(group) && !IsDuplicateGroup(group);
                ValidateSchemaProviders(group.GetSchema<BundledAssetGroupSchema>(), builder, !keepsSchema);
                if (beUpdate && !names.ContainsKey(group.Name) &&
                    group.entries.Any(entry => !string.IsNullOrEmpty(entry.AssetPath) &&
                        !groupInfos.Any(info => string.Equals(info.Path, Path.GetDirectoryName(entry.AssetPath)?.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))) &&
                    !IsContentUpdateGroup(group) && !IsDuplicateGroup(group))
                    throw new InvalidOperationException($"母包资源组 {group.Name} 不在当前目录配置中，请恢复配置，不能在热更时删除该组。");
            }

            foreach (var info in groupInfos)
            {
                var path = settings.GroupFolder + "/" + info.GroupName + ".asset";
                var existing = AssetDatabase.LoadMainAssetAtPath(path);
                var registered = settings.FindGroup(info.GroupName);
                if (existing != null && existing != registered)
                    throw new InvalidOperationException($"组资源路径被未登记或其他类型的资源占用：{path}。");
            }

            if (beUpdate)
            {
                // 读取序列化 GUID，避免 DefaultGroup 的 getter 自动挑选其他组。
                var defaultGuid = new SerializedObject(settings).FindProperty("m_DefaultGroup").stringValue;
                var defaultGroup = settings.groups.Find(group => group.Guid == defaultGuid);
                if (defaultGroup == null || defaultGroup.GetSchema<BundledAssetGroupSchema>() == null)
                    throw new InvalidOperationException("母包默认组丢失，请恢复原默认组及其 GUID 后再热更。");
                state = LoadContentStateForUpdate();
                var currentGroupGuids = new HashSet<string>(settings.groups.Select(group => group.Guid));
                var missingGroupGuids = state.cachedInfos.Where(info => info != null &&
                    !currentGroupGuids.Contains(info.groupGuid)).Select(info => info.groupGuid).Distinct().ToArray();
                if (missingGroupGuids.Length > 0)
                    throw new InvalidOperationException("母包状态引用的资源组已丢失，请恢复目标母包的组资源及 GUID：" + string.Join(", ", missingGroupGuids));
                if (!settings.BuildRemoteCatalog || string.IsNullOrEmpty(state.remoteCatalogLoadPath))
                    throw new InvalidOperationException("母包和当前设置都必须开启 Build Remote Catalog 才能热更。");
                var profileId = beTest ? profiles.GetProfileId("TestProfile") : defaultId;
                if (string.IsNullOrEmpty(profileId)) profileId = defaultId;
                var remoteLoadPath = beTest ? config.TestRemoteLoadPath : config.RemoteLoadPath;
                var catalogVariable = settings.RemoteCatalogLoadPath?.Id;
                var catalogPath = string.IsNullOrEmpty(catalogVariable) ||
                                  profiles.GetProfileDataById(catalogVariable)?.ProfileName == AddressableAssetSettings.kRemoteLoadPath
                    ? remoteLoadPath
                    : profiles.GetValueById(profileId, catalogVariable);
                catalogPath = UnityEngine.AddressableAssets.Initialization.AddressablesRuntimeProperties.EvaluateString(
                    catalogPath, '[', ']', variable =>
                    {
                        if (variable == AddressableAssetSettings.kRemoteLoadPath) return remoteLoadPath;
                        var value = profiles.GetValueByName(profileId, variable);
                        return string.IsNullOrEmpty(value) ? profiles.EvaluateString(profileId, "[" + variable + "]") : value;
                    });
                if (!string.Equals(state.remoteCatalogLoadPath, catalogPath, StringComparison.Ordinal))
                    throw new InvalidOperationException($"热更 Catalog 地址与母包不一致。母包：{state.remoteCatalogLoadPath}，当前：{catalogPath}。");
            }
            return groupInfos;
        }

        private static void ValidateSchemaProviders(BundledAssetGroupSchema source, IDataBuilder builder, bool applyPreset = true)
        {
            var schema = ScriptableObject.CreateInstance<BundledAssetGroupSchema>();
            try
            {
                if (source != null)
                {
                    using (var sourceObject = new SerializedObject(source))
                    using (var targetObject = new SerializedObject(schema))
                    {
                        targetObject.CopyFromSerializedProperty(sourceObject.FindProperty("m_AssetBundleProviderType"));
                        targetObject.CopyFromSerializedProperty(sourceObject.FindProperty("m_BundledAssetProviderType"));
                        targetObject.ApplyModifiedPropertiesWithoutUndo();
                    }
                }
                else
                {
                    schema.OnAfterDeserialize();
                }
                Debug.Assert(schema.Group == null, "Provider 校验不能绑定实际资源组。");
                if (applyPreset) ApplyBundledAssetGroupSchemaPreset(schema);
                else ResetSchemaProviderTypeCache(schema);
                if (source == null && !schema.IncludeLabelsInCatalog)
                {
                    throw new InvalidOperationException("按组和按 Label 加载需要导出 Label，请在平台 Preset 勾选 Include Labels in Catalog。");
                }
                var editorAssemblies = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Select(x => x.name);
                var playerAssemblies = CompilationPipeline.GetAssemblies(AssembliesType.Player).Select(x => x.name);
                var editorOnlyAssemblies = new HashSet<string>(editorAssemblies.Except(playerAssemblies));
                foreach (var provider in new[] { schema.BundledAssetProviderType.Value, schema.AssetBundleProviderType.Value })
                {
                    if (provider == null || !typeof(IResourceProvider).IsAssignableFrom(provider) ||
                        provider == typeof(AssetDatabaseProvider) || provider.IsAbstract || provider.ContainsGenericParameters ||
                        editorOnlyAssemblies.Contains(provider.Assembly.GetName().Name) ||
                        provider.Assembly.GetName().Name.StartsWith("UnityEditor", StringComparison.Ordinal))
                        throw new InvalidOperationException($"资源组 {source?.Group?.Name ?? "新建组"} 的 Provider 无效或仅编辑器可用：{provider}。请检查平台 preset。");
                    bool usesLegacyBuilder = builder is HMAACustomEncryptBuild;
#if !UNITY_2022_2_OR_NEWER
                    if (builder == null) usesLegacyBuilder = true;
#endif
                    if (typeof(HMAAEncrypt_AssetBundleProvider).IsAssignableFrom(provider) && !usesLegacyBuilder)
                        throw new InvalidOperationException($"Provider {provider.Name} 依赖旧加密打包数据，不能配合当前打包器使用。请在 preset 中改用兼容的 Provider。");
                }
            }
            finally
            {
                Object.DestroyImmediate(schema);
            }
        }

        private static string GetContentStatePath()
        {
            return Path.Combine(AddressableAssetSettingsDefaultObject.kDefaultConfigFolder,
                PlatformMappingService.GetPlatformPathSubFolder(), "addressables_content_state.bin");
        }

        private static AddressablesContentState LoadContentStateForUpdate()
        {
            var path = GetContentStatePath();
            if (!File.Exists(path))
                throw new FileNotFoundException("缺少目标母包的 Addressables Content State：" + path, path);
            var state = ContentUpdateScript.LoadContentState(path);
            if (state == null || state.cachedInfos == null || state.cachedBundles == null || string.IsNullOrEmpty(state.playerVersion))
                throw new InvalidDataException("Addressables Content State 无效，不能检查或构建热更：" + path);
            return state;
        }

        //-------------------------private------------------------------------------------
        /// <summary>
        /// 创建设置Addressables的设置文件
        /// </summary>
        private static void CheckAndCreateSetting()
        {
            if (AddressableAssetSettingsDefaultObject.Settings == null)
            {
                AddressableAssetSettingsDefaultObject.Settings = AddressableAssetSettings.Create(
                    AddressableAssetSettingsDefaultObject.kDefaultConfigFolder,
                    AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName, true, true);
                AddressableAssetSettingsDefaultObject.Settings.BuildRemoteCatalog = true;
                AddressableAssetSettingsDefaultObject.Settings.DisableCatalogUpdateOnStartup = true;
                AddressableAssetSettingsDefaultObject.Settings.MaxConcurrentWebRequests = 100;
                AddressableAssetSettingsDefaultObject.Settings.OverridePlayerVersion = string.Empty;
#if !UNITY_6000_0_OR_NEWER
                HMAACustomEncryptBuild builder = ScriptableObject.CreateInstance<HMAACustomEncryptBuild>();

                if (!AssetDatabase.IsValidFolder("Assets/AddressableAssetsData"))
                {
                    AssetDatabase.CreateFolder("Assets", "AddressableAssetsData");
                }

                if (!AssetDatabase.IsValidFolder("Assets/AddressableAssetsData/DataBuilders"))
                {
                    AssetDatabase.CreateFolder("Assets/AddressableAssetsData", "DataBuilders");
                }


                AssetDatabase.CreateAsset(builder, "Assets/AddressableAssetsData/DataBuilders/HMAAEncrypt.asset");
#endif
                AssetDatabase.SaveAssets();
#if !UNITY_6000_0_OR_NEWER

                // IDataBuilder builder
                //     = AssetDatabase.LoadAssetAtPath<ScriptableObject>(
                //             "Assets/AddressableAssetsData/DataBuilders/HMAAEncrypt.asset") as
                //         IDataBuilder;
                AddressableAssetSettingsDefaultObject.Settings.DataBuilders.Add(builder);
                UnityEditor.EditorUtility.SetDirty(builder);
#endif
                UnityEditor.EditorUtility.SetDirty(AddressableAssetSettingsDefaultObject.Settings);

                EditorUtility.FocusProjectWindow();
            }

            ConfigHmAddressables.CheckConfigTips();
        }

        public static void SetDataBuilder()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var builder = GetConfiguredDataBuilder(settings);
#if HMAA_HAS_VIRTUAL_BUILD
            // 旧版本在原索引替换了模拟构建器，恢复原生资产并保留用户选择的播放模式。
            int virtualIndex = settings.DataBuilders.FindIndex(item => item is HMGroupVirtualBuild);
            if (virtualIndex >= 0)
            {
                var original = AssetDatabase.LoadAssetAtPath<BuildScriptVirtualMode>(
                    settings.ConfigFolder + "/DataBuilders/BuildScriptVirtualMode.asset");
                if (original != null)
                {
                    settings.SetDataBuilderAtIndex(virtualIndex, original);
                }
            }
#endif
            settings.ActivePlayerDataBuilderIndex = settings.DataBuilders.IndexOf((ScriptableObject)builder);
            Debug.Log($"打包器选用:{builder.Name}");
        }

        private static IDataBuilder GetConfiguredDataBuilder(AddressableAssetSettings settings)
        {
            if (settings == null) throw new InvalidOperationException("Addressables Settings 不存在，不能选择打包器。");
#if UNITY_2022_2_OR_NEWER
            const string builderName = "BuildScriptPackedMode.asset";
#else
            const string builderName = "HMAAEncrypt.asset";
#endif
            var path = settings.ConfigFolder + "/DataBuilders/" + builderName;
            var builder = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path) as IDataBuilder;
            if (builder == null || !settings.DataBuilders.Contains((ScriptableObject)builder) ||
                !builder.CanBuildData<AddressablesPlayerBuildResult>())
                throw new InvalidOperationException("打包器不存在、未登记或不能构建资源包：" + path);
            return builder;
        }

        private static void SetUsePlayAssetDeliveryBundles(AddressablesPlayerBuildResult result)
        {
//             if (!ConfigHmAddressables.UseGooglePlayAssetDelivery) return;
// #if UNITY_ANDROID
//             Debug.Log(
//                 "重要提示:要使用谷歌资源分包 需要在打包或者导出安卓工程时在<BuildSettings>设置BuildAppBundle(GooglePlay) 或 Export for App Bundle");
// #endif
        }


        /// <summary>执行构建前回调，构建并检查母包结果，成功后调用产物处理回调。</summary>
        private static void BuildAsset(HMAddressablesBuildContext context, HMAddressablesCallbackRunner callbacks)
        {
            SetDataBuilder();
            callbacks.Invoke<IHMAddressablesBeforeBuildAssets>("打包资源前",
                callback => callback.OnBeforeBuildAssets(context));

            AddressableAssetSettings.BuildPlayerContent(out AddressablesPlayerBuildResult result);
            if (result == null)
            {
                throw new InvalidOperationException(
                    "Addressables 母包资源构建失败：BuildPlayerContent 未返回构建结果。");
            }

            if (!string.IsNullOrEmpty(result.Error))
            {
                throw new InvalidOperationException(
                    "Addressables 母包资源构建失败：" + result.Error);
            }

            SetUsePlayAssetDeliveryBundles(result);
            callbacks.Invoke<IHMAddressablesAfterBuildAssets>("打包资源后",
                callback => callback.OnAfterBuildAssets(context, result));
            Debug.Log("打出包资源完成");
        }

        /// <summary>执行构建前回调，构建热更并检查内置 Shader，全部通过后调用产物处理回调。</summary>
        private static void BuildUpdateAsset(HMAddressablesBuildContext context, HMAddressablesCallbackRunner callbacks,
            HMUpdateLabelDiagnostics labelDiagnostics)
        {
            var contentStateDataPath = GetContentStatePath();
            var cacheDataOld = LoadContentStateForUpdate();

            // 沿用母包 state；热更不重新分析重复依赖，避免改变已发布的分组。
            callbacks.Invoke<IHMAddressablesBeforeBuildAssets>("打包资源前",
                callback => callback.OnBeforeBuildAssets(context));
            labelDiagnostics.ReportRisks();
            AddressablesPlayerBuildResult result = ContentUpdateScript.BuildContentUpdate(
                AddressableAssetSettingsDefaultObject.Settings,
                contentStateDataPath);
            if (result == null)
            {
                throw new InvalidOperationException(
                    "Addressables 更新资源构建失败：BuildContentUpdate 未返回构建结果。" +
                    "请检查 Content State、Build Remote Catalog 和 Remote Catalog Load Path。所在路径：" +
                    contentStateDataPath);
            }

            if (!string.IsNullOrEmpty(result.Error))
            {
                throw new InvalidOperationException(
                    "Addressables 更新资源构建失败：" + result.Error);
            }


            if (!CheckBuildinShaderAsset(cacheDataOld, result))
            {
                throw new InvalidOperationException(
                    "Addressables 更新资源构建失败：Unity 内置 Shader Bundle 相比母包发生变化。" +
                    "请根据上一条错误日志修复，并恢复到打更新资源包之前再重新构建。");
            }

            callbacks.Invoke<IHMAddressablesAfterBuildAssets>("打包资源后",
                callback => callback.OnAfterBuildAssets(context, result));
            Debug.Log("更新资源包打包完成");
        }

        /// <summary>
        /// 检查内置shader资源是否通过(不允许变更)
        /// </summary>
        /// <param name="oldContent"></param>
        /// <param name="result"></param>
        /// <returns></returns>
        private static bool CheckBuildinShaderAsset(AddressablesContentState oldContent,
            AddressablesPlayerBuildResult result)
        {
            const string builtInShaderBundleMarker = "_unitybuiltinshaders";
            var oldBundles = oldContent.cachedBundles.Where(x =>
                IsBuiltInShaderBundle(x.bundleFileId, builtInShaderBundleMarker) ||
                IsBuiltInShaderBundle((x.data as AssetBundleRequestOptions)?.BundleName, builtInShaderBundleMarker)).ToList();
            var newBundles = result.AssetBundleBuildResults.Where(x =>
                IsBuiltInShaderBundle(x.InternalBundleName, builtInShaderBundleMarker)).ToList();
            if (oldBundles.Count == 0 && newBundles.Count == 0)
            {
                Debug.Log("更新资源检查通过：旧资源和新资源均未生成 Unity 内置 Shader Bundle。");
                return true;
            }

            if (oldBundles.Count == 1 && newBundles.Count == 1)
            {
                var oldBundle = oldBundles[0];
                var oldOptions = oldBundle.data as AssetBundleRequestOptions;
                var newBundle = newBundles[0];
                bool sameContent = false;
                if (!string.IsNullOrEmpty(oldOptions?.Hash))
                    sameContent = string.Equals(oldOptions.Hash, newBundle.Hash, StringComparison.OrdinalIgnoreCase);
                else if (oldOptions != null && oldOptions.Crc != 0)
                    sameContent = oldOptions.Crc == newBundle.Crc;
                else if (oldOptions != null && !string.IsNullOrEmpty(newBundle.Hash))
                    sameContent = GetBundleFileName(oldBundle.bundleFileId).IndexOf(newBundle.Hash, StringComparison.OrdinalIgnoreCase) >= 0;
                if (sameContent && string.Equals(oldOptions.BundleName, newBundle.InternalBundleName, StringComparison.Ordinal))
                {
                    Debug.Log($"更新资源检查通过：Unity 内置 Shader Bundle 内容未变：{newBundle.InternalBundleName}");
                    return true;
                }
            }

            Debug.LogError(
                "Unity 内置 Shader Bundle 的标识或内容发生变化，或母包未保留可比较的 Hash/CRC，不能确认热更兼容。" +
                "请恢复目标母包的默认组和 Shader 内容；确实需要变更时应重新发布母包。" +
                $" 旧 Bundle：{string.Join(", ", oldBundles.Select(x => x.bundleFileId))}；" +
                $"新 Bundle：{string.Join(", ", newBundles.Select(x => x.InternalBundleName + " / " + x.Hash))}");
            return false;
        }

        private static bool IsBuiltInShaderBundle(string internalId, string marker)
        {
            return !string.IsNullOrEmpty(internalId) &&
                   internalId.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string GetBundleFileName(string internalId)
        {
            string normalizedId = (internalId ?? string.Empty).Replace('\\', '/');
            int parameterIndex = normalizedId.IndexOfAny(new[] { '?', '#' });
            if (parameterIndex >= 0)
            {
                normalizedId = normalizedId.Substring(0, parameterIndex);
            }

            int slashIndex = normalizedId.LastIndexOf('/');
            return slashIndex >= 0
                ? normalizedId.Substring(slashIndex + 1)
                : normalizedId;
        }


        private static List<GroupInfo> GetGroupInfosByFolder(HMAddressablesConfig config)
        {
            var groupInfos = new List<GroupInfo>();
            foreach (var path in config.AAAssetsPath.Select(HMAddressablesConfig.NormalizeAssetFolder).OrderBy(x => x.Length))
            {
                GetAllSubFolderAndCreateGroupInfo(path, ref groupInfos, null, true);
            }
            var loadPaths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in config.LocalAseetsPaths) loadPaths.Add(HMAddressablesConfig.NormalizeAssetFolder(path), true);
            foreach (var path in config.RemoteAseetsPaths) loadPaths.Add(HMAddressablesConfig.NormalizeAssetFolder(path), false);
            foreach (var item in config.UnassignedAssetsPath)
            {
                loadPaths.Add(HMAddressablesConfig.NormalizeAssetFolder(item.GroupName),
                    item.BeLocal || (!item.BeRemote && config.UnassignedAssetsBeLocal));
            }
            var autoSizePaths = new HashSet<string>((config.LabelPackAssetsPaths ?? Array.Empty<string>())
                .Select(HMAddressablesConfig.NormalizeAssetFolder), StringComparer.OrdinalIgnoreCase);
            var separatePaths = new HashSet<string>(config.SeparatelyPackAssetsPaths
                .Select(HMAddressablesConfig.NormalizeAssetFolder), StringComparer.OrdinalIgnoreCase);
            foreach (var info in groupInfos)
            {
                var path = info.Path;
                // 两个开关都只匹配当前目录。下方查找父目录时只继承本地或远程设置。
                info.PackSeparately = separatePaths.Contains(path);
                info.AutoPackBySize = !info.PackSeparately && autoSizePaths.Contains(path);
                info.BeLocalGroup = config.UnassignedAssetsBeLocal;
                while (!string.IsNullOrEmpty(path))
                {
                    if (loadPaths.TryGetValue(path, out var beLocal))
                    {
                        info.BeLocalGroup = beLocal;
                        break;
                    }
                    int slash = path.LastIndexOf('/');
                    path = slash < 0 ? null : path.Substring(0, slash);
                }
            }
            return groupInfos;
        }

        /// <summary>逐组匹配母包的可打包文件并为命中项独立编号。普通目录的剩余条目仍合为一片。</summary>
        private static void ApplyCustomSeparateRules(HMAddressablesConfig config, List<GroupInfo> groupInfos)
        {
            var paths = config.CustomSeparatePackAssetsPaths;
            if (paths == null || paths.Length == 0)
            {
                return;
            }

            var rules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in paths)
            {
                string rule = HMAddressableManager.NormalizePath(value?.Trim());
                if (string.IsNullOrEmpty(rule) || !rule.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.LogWarning($"自定义分散打包规则应以 Assets/ 开头，已跳过：{value}", config);
                    continue;
                }
                rules.Add(rule);
            }
            if (rules.Count == 0)
            {
                return;
            }

            var patterns = rules.Where(rule => rule.Contains("*")).ToArray();
            var unmatched = new HashSet<string>(rules, StringComparer.OrdinalIgnoreCase);
            var matchedPaths = new List<string>();
            foreach (var info in groupInfos)
            {
                if (info.PackSeparately)
                {
                    continue;
                }

                matchedPaths.Clear();
                foreach (string path in info.allAssetsInFolder)
                {
                    // 记录每条规则是否生效。多条规则命中同一文件时只分配一个编号。
                    bool matched = rules.Contains(path);
                    if (matched)
                    {
                        unmatched.Remove(path);
                    }
                    foreach (string pattern in patterns)
                    {
                        if (path.MatchesAssetPathPattern(pattern))
                        {
                            matched = true;
                            unmatched.Remove(pattern);
                        }
                    }
                    if (matched)
                    {
                        matchedPaths.Add(path);
                    }
                }
                if (matchedPaths.Count == 0)
                {
                    continue;
                }

                // 同组直属文件的目录前缀相同，按路径排序即按文件名排序。每组独立从 c1 开始。
                matchedPaths.Sort(StringComparer.Ordinal);
                string prefix = info.GroupName + HMGroupLabelIndex.PartSeparator + HMGroupLabelIndex.CUSTOM_PART_MARKER;
                for (int i = 0; i < matchedPaths.Count; i++)
                {
                    string guid = AssetDatabase.AssetPathToGUID(matchedPaths[i]);
                    info.CustomPartLabels.Add(guid, prefix + (i + 1).ToString(CultureInfo.InvariantCulture));
                }
                string remaining = info.AutoPackBySize ? "自动按大小打包" : "使用原目录 Label 合包";
                int remainingCount = info.allAssetsInFolder.Count - matchedPaths.Count;
                Debug.Log($"母包配置 {AssetDatabase.GetAssetPath(config)}，目录 {info.Path}。" +
                    $"自定义分散打包命中 {matchedPaths.Count} 项，剩余 {remainingCount} 项{remaining}。", config);
            }
            foreach (string rule in unmatched)
            {
                Debug.LogWarning($"自定义分散打包规则未匹配到可用资源（已跳过分散目录）：{rule}", config);
            }
        }

        /// <summary>母包或热更整理失败时恢复原组、Schema、Label 表及当前 Profile，供修正配置后重试。</summary>
        private static void WithGroupSettingsSnapshot(Action<AddressableAssetSettings> synchronize)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            // 先保存内存中的配置修改，快照才能保留用户尚未落盘的 Address、Labels 和 Schema。
            AssetDatabase.SaveAssets();
            var settingsPath = AssetDatabase.GetAssetPath(settings);
            var groupFolder = settings.GroupFolder;
            var assetPaths = settings.groups
                .SelectMany(group => group.Schemas.Cast<Object>().Append(group))
                .Select(AssetDatabase.GetAssetPath).Append(settingsPath).Append(AssetDatabase.GetAssetPath(ConfigHmAddressables))
                .Distinct().ToArray();
            var files = Directory.GetFiles(groupFolder, "*", SearchOption.AllDirectories)
                .Concat(assetPaths.SelectMany(path => new[] { path, path + ".meta" }))
                .Select(path => path.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase);
            var snapshot = files.ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            try
            {
                synchronize(settings);
            }
            catch (Exception exception)
            {
                try
                {
                    RestoreGroupSettingsSnapshot(groupFolder, settingsPath, assetPaths, snapshot);
                }
                catch (Exception restoreException)
                {
                    throw new AggregateException("资源组整理失败，且原资源组配置未能完整恢复。请恢复构建前的 Addressables 配置后再重试。",
                        exception, restoreException);
                }
                throw;
            }
        }

        private static void RestoreGroupSettingsSnapshot(string groupFolder, string settingsPath,
            string[] assetPaths, Dictionary<string, byte[]> snapshot)
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                AssetDatabase.ReleaseCachedFileHandles();
                // 删除本次新增的文件，再连同 .meta 恢复原文件，保留组和 Schema 的 GUID。
                foreach (var path in Directory.GetFiles(groupFolder, "*", SearchOption.AllDirectories))
                {
                    if (!snapshot.ContainsKey(path.Replace('\\', '/'))) File.Delete(path);
                }
                foreach (var file in snapshot)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file.Key));
                    File.WriteAllBytes(file.Key, file.Value);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            var importOptions = ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport;
            AssetDatabase.Refresh(importOptions);
            // 强制重读原资产，避免后续保存把失败流程中的内存状态重新写回磁盘。
            foreach (var path in assetPaths)
            {
                if (path != settingsPath) AssetDatabase.ImportAsset(path, importOptions);
            }
            AssetDatabase.ImportAsset(settingsPath, importOptions);
        }

        private static void SynchronizeGroupsAndDependencies(AddressableAssetSettings settings, List<GroupInfo> groupInfos)
        {
            if (ConfigHmAddressables.ForceRemoteAssetsToLocal)
            {
                Debug.LogWarning("配置已开启强制本地：普通资源组和重复依赖组将使用本地路径，打包模式仍由各目录的配置决定。");
            }
            CreateGroups(groupInfos);
            // 全量整理先解除旧共享条目的显式归属，重新分析现在仍由哪些资源引用它们。
            var dependencyMetadata = new Dictionary<string, (string address, string[] labels, bool readOnly)>();
            foreach (var pair in HMLabelPackingSchema.GetSharedEntries(settings))
            {
                var entry = settings.FindAssetEntry(pair.Key);
                if (entry != null)
                {
                    dependencyMetadata[entry.guid] = (entry.address,
                        entry.labels.Where(label => label != pair.Value.label).ToArray(), entry.ReadOnly);
                }
            }
            SetAssetsToGroup(groupInfos);
            var obsoleteGroups = settings.groups.Where(group => group != null &&
                !group.HasSchema<PlayerDataGroupSchema>() && !groupInfos.Any(info => info.Group == group)).ToArray();
            foreach (var group in obsoleteGroups)
            {
                foreach (var entry in group.entries)
                {
                    var automaticLabel = FindAutomaticGroupLabel(entry);
                    if (!dependencyMetadata.ContainsKey(entry.guid))
                    {
                        dependencyMetadata.Add(entry.guid, (entry.address,
                            entry.labels.Where(label => label != automaticLabel).ToArray(), entry.ReadOnly));
                    }
                }
            }
            foreach (var group in obsoleteGroups) settings.RemoveGroup(group);
            SetAllGroupSchema(groupInfos);
            foreach (var info in groupInfos)
            {
                if (info.BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel &&
                    info.Group.HasSchema<HMLabelPackingSchema>())
                {
                    info.Group.RemoveSchema<HMLabelPackingSchema>();
                }
            }
            // 分析必须使用最终 Schema，否则修改分散开关后会沿用旧的依赖结果。
            var helper2 = new CalculateAddressHelper();
            helper2.CheckForDuplicateDependencies(AddressableAssetSettingsDefaultObject.Settings, groupInfos,
                out var newCreatGroups);
            var customOnlyGroups = groupInfos.Where(info => info.MergeRemainingAssets).ToDictionary(info => info.Group);
            foreach (var pair in HMLabelPackingSchema.GetSharedEntries(settings))
            {
                if (dependencyMetadata.TryGetValue(pair.Key, out var metadata))
                {
                    var entry = settings.FindAssetEntry(pair.Key);
                    // 原隔离组的依赖转为组内共享分片时，同样不能覆盖它原有的业务标签。
                    if (customOnlyGroups.TryGetValue(pair.Value.group, out var owner))
                    {
                        CheckCustomLabelConflict(owner, entry, metadata.labels);
                    }
                    entry.SetAddress(metadata.address);
                    entry.ReadOnly = metadata.readOnly;
                }
            }
            foreach (var group in newCreatGroups)
            {
                foreach (var entry in group.entries)
                {
                    if (!dependencyMetadata.TryGetValue(entry.guid, out var metadata)) continue;
                    entry.SetAddress(metadata.address);
                    foreach (var label in metadata.labels) entry.SetLabel(label, true, true);
                    entry.ReadOnly = metadata.readOnly;
                    Debug.Assert(entry.address == metadata.address && metadata.labels.All(entry.labels.Contains),
                        $"重复依赖条目 {entry.guid} 的 Address 或自定义 Labels 未恢复。");
                }
                SetGroupSchema(group, ConfigHmAddressables.ForceRemoteAssetsToLocal ||
                    !ConfigHmAddressables.DuplicateDependenciesGroupBeRemote, true,
                    BundledAssetGroupSchema.BundlePackingMode.PackTogether);
            }
            DeleteEmptyGroup();
            ClearGroupMissingReferences();
            ConfigHmAddressables.CanonicalizePlayerGroupPaths(customOnlyGroups.Values.Select(info => info.GroupName));
        }

        private static void SetConfigsDefaultGroupInfo(List<GroupInfo> groupInfos)
        {
            var defaultGroup = groupInfos.OrderByDescending(info => info.BeLocalGroup)
                .Select(info => info.Group).FirstOrDefault(group => group != null && group.entries.Count > 0);
            if (defaultGroup == null)
                throw new InvalidOperationException("未找到可作为 Addressables 默认组的非空资源组，已停止打包。");
            AddressableAssetSettingsDefaultObject.Settings.DefaultGroup = defaultGroup;
        }

        /// <summary>
        /// 根据配置设置组，热更时保留各组的打包模式。
        /// </summary>
        private static void SetAllGroupSchema(List<GroupInfo> groupInfos, bool beUpdateAssetGroup = false)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            foreach (var group in settings.groups)
            {
                if (group == null || group.HasSchema<PlayerDataGroupSchema>()) continue;
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                if (schema == null)
                    throw new InvalidOperationException($"资源组 {group.Name} 缺少 BundledAssetGroupSchema。");
                var bundleMode = schema.BundleMode;
                if (IsContentUpdateGroup(group))
                {
                    SetGroupSchema(group, false, false, bundleMode);
                    continue;
                }

                var info = groupInfos.Find(x => x.Group == group);
                bool isDuplicate = IsDuplicateGroup(group);
                // 热更保留已退出目录配置的空组及默认组，避免改变母包的组标识。
                if (beUpdateAssetGroup && info == null && !isDuplicate) continue;
                if (info == null && !isDuplicate)
                    throw new InvalidOperationException($"资源组 {group.Name} 未匹配到目录配置。");
                if (!beUpdateAssetGroup)
                {
                    bundleMode = info?.BundleMode ?? BundledAssetGroupSchema.BundlePackingMode.PackTogether;
                }
                bool beLocal = ConfigHmAddressables.ForceRemoteAssetsToLocal ||
                    (isDuplicate ? !ConfigHmAddressables.DuplicateDependenciesGroupBeRemote : info.BeLocalGroup);
                SetGroupSchema(group, beLocal, true, bundleMode);
            }

            if (!beUpdateAssetGroup) SetConfigsDefaultGroupInfo(groupInfos);
        }

        internal static bool IsContentUpdateGroup(AddressableAssetGroup group)
        {
            if (group == null) return false;
            if (group.Name.StartsWith("Content Update", StringComparison.Ordinal)) return true;
            const string marker = "_Content Update_";
            int index = group.Name.LastIndexOf(marker, StringComparison.Ordinal);
            return index >= 0 && int.TryParse(group.Name.Substring(index + marker.Length), out var sequence) && sequence > 0;
        }

        internal static bool IsDuplicateGroup(AddressableAssetGroup group)
        {
            return group != null && (group.Name == "Duplicate Asset Isolation" ||
                group.Name.StartsWith("Duplicate Asset Isolation ", StringComparison.Ordinal) ||
                group.Name.StartsWith("Duplicate Asset Isolation_Content Update_", StringComparison.Ordinal));
        }

        /// <summary>
        /// 增量同步目录资源，保留自定义 Address；默认路径地址由资源移动回调同步。
        /// </summary>
        private static void SetAssetsToGroup(List<GroupInfo> groupInfos, HashSet<(string, string)> motherMembers = null)
        {
            bool beUpdateAssets = motherMembers != null;
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var desiredEntries = new Dictionary<string, GroupInfo>();
            var publishedShared = new HashSet<string>();
            foreach (var info in groupInfos)
            {
                foreach (var path in info.allAssetsInFolder)
                {
                    desiredEntries.Add(AssetDatabase.AssetPathToGUID(path), info);
                }
            }

            if (beUpdateAssets)
            {
                // 共享条目的磁盘目录可能不在配置中；原组和累计更新组都以母包记录为准。
                foreach (var pair in HMLabelPackingSchema.GetSharedEntries(settings))
                {
                    var entry = settings.FindAssetEntry(pair.Key);
                    string path = AssetDatabase.GUIDToAssetPath(pair.Key);
                    if (string.IsNullOrEmpty(path) || AssetDatabase.GetMainAssetTypeAtPath(path) == null)
                    {
                        if (entry != null)
                        {
                            settings.RemoveAssetEntry(pair.Key);
                        }
                        continue;
                    }
                    var (owner, label) = pair.Value;
                    if (!motherMembers.Contains((pair.Key, owner.Guid)) || entry == null ||
                        (entry.parentGroup != owner && !IsContentUpdateGroup(entry.parentGroup)) ||
                        entry.labels.Count != 1 || !entry.labels.Contains(label))
                    {
                        throw new InvalidOperationException($"共享依赖 {pair.Key} 缺少母包归属或 Label {label}，请恢复当前平台的母包或累计更新设置。");
                    }
                    publishedShared.Add(pair.Key);
                }
                // 旧母包曾给隔离依赖加上业务目录 Label。仅转换可从隔离组名称确认归属的自动 Label。
                foreach (var isolation in settings.groups.Where(IsDuplicateGroup))
                {
                    foreach (var dependency in isolation.entries)
                    {
                        string legacy = FindAutomaticGroupLabel(dependency);
                        if (legacy != null && IsDirectoryLabel(legacy))
                        {
                            dependency.SetLabel(legacy, false);
                            dependency.SetLabel("Duplicate Asset Isolation " + legacy.Replace('/', '-'), true, true);
                        }
                    }
                }
            }
            foreach (var pair in desiredEntries)
            {
                if (publishedShared.Contains(pair.Key))
                {
                    continue;
                }
                // 热更读取已发布组的模式，配置表里的模式变更只在下次母包整理应用。
                bool useDirectoryLabel = beUpdateAssets
                    ? !pair.Value.Group.HasSchema<HMLabelPackingSchema>()
                    : pair.Value.BundleMode != BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel;
                var entry = settings.FindAssetEntry(pair.Key);
                if (entry != null)
                {
                    if (beUpdateAssets && IsDuplicateGroup(entry.parentGroup))
                    {
                        continue;
                    }
                    // 仅启用自定义分散时，未命中条目必须只保留目录标签，防止额外的标签组合拆出多个包。
                    // 移动条目前用原组识别自动标签，避免后续分片清掉业务标签。
                    if (pair.Value.MergeRemainingAssets && entry.labels.Count > 0)
                    {
                        string automatic = FindAutomaticGroupLabel(entry, pair.Value.Path);
                        CheckCustomLabelConflict(pair.Value, entry, entry.labels.Where(label => label != automatic));
                    }
                    if (useDirectoryLabel)
                    {
                        SynchronizeDirectoryLabel(entry, pair.Value.Path);
                    }
                    else if (beUpdateAssets)
                    {
                        SynchronizeHotUpdateLabels(entry, pair.Value, motherMembers.Contains((entry.guid, pair.Value.Group.Guid)));
                    }
                    if (beUpdateAssets && IsContentUpdateGroup(entry.parentGroup))
                        continue;
                    if (entry.parentGroup != pair.Value.Group)
                        settings.MoveEntry(entry, pair.Value.Group, entry.ReadOnly);
                    Debug.Assert(ReferenceEquals(settings.FindAssetEntry(pair.Key), entry),
                        $"资源条目 {pair.Key} 在同步时被重新创建。");
                    continue;
                }
                if (beUpdateAssets && !useDirectoryLabel && motherMembers.Contains((pair.Key, pair.Value.Group.Guid)))
                {
                    throw new InvalidOperationException($"母包分片资源 {AssetDatabase.GUIDToAssetPath(pair.Key)} 缺少原条目，请恢复该平台母包或累计更新组后再热更。");
                }
                entry = settings.CreateOrMoveEntry(pair.Key, pair.Value.Group);
                if (entry == null)
                    throw new InvalidOperationException("无法创建 Addressables 条目：" + AssetDatabase.GUIDToAssetPath(pair.Key));
                // 新增的热更条目可以沿用目录标签，保证仅将 Labels 写入 Catalog 的 preset 也有可用键。
                if (useDirectoryLabel || beUpdateAssets)
                {
                    entry.SetLabel(pair.Value.Path, true, true);
                }
            }

            // 完成移动后再移除失效条目，避免跨目录移动时丢失自定义 Address 和 Labels。
            foreach (var group in settings.groups.ToArray())
            {
                if (group == null || group.HasSchema<PlayerDataGroupSchema>() ||
                    IsContentUpdateGroup(group) || IsDuplicateGroup(group)) continue;
                foreach (var entry in group.entries.ToArray())
                {
                    if (!desiredEntries.ContainsKey(entry.guid) && !publishedShared.Contains(entry.guid))
                        settings.RemoveAssetEntry(entry.guid);
                }
                EditorUtility.SetDirty(group);
            }
            EditorUtility.SetDirty(settings);
        }

        /// <summary>普通合包目录转为分片时，若会丢失非自动标签则停止整理，由现有快照恢复原设置。</summary>
        private static void CheckCustomLabelConflict(GroupInfo info, AddressableAssetEntry entry,
            IEnumerable<string> manualLabels)
        {
            string conflict = manualLabels.FirstOrDefault();
            if (conflict != null)
            {
                throw new InvalidOperationException(
                    $"自定义分散打包会覆盖资源 {entry.AssetPath} 的手工 Label “{conflict}”。" +
                    $"请检查目录 {info.Path} 的规则和标签后再整理母包。");
            }
        }

        private static void SynchronizeHotUpdateLabels(AddressableAssetEntry entry, GroupInfo info, bool wasInMotherGroup)
        {
            // 新母包可在一个分片组内同时使用目录 Label 和独立 Label。热更只核对母包记录，不重新分配。
            if (wasInMotherGroup && info.Group.GetSchema<HMLabelPackingSchema>().UsedDirectoryLabel(entry.guid))
            {
                if (entry.labels.Count != 1 || !entry.labels.Contains(info.Path))
                {
                    throw new InvalidOperationException($"母包合包资源 {entry.AssetPath} 必须保留原目录 Label {info.Path}。");
                }
                return;
            }

            // 原始 state 区分母包成员和后来预先登记的新增资源；累计更新组中的成员也按原 GUID 判断。
            var parts = entry.labels.Where(label => HMGroupLabelIndex.TryGetPartGroup(label, out var owner, out _) &&
                owner == info.GroupName).ToArray();
            if (wasInMotherGroup)
            {
                if (parts.Length != 1)
                {
                    throw new InvalidOperationException($"母包分片资源 {entry.AssetPath} 缺少唯一分片 Label，请恢复该平台母包的原分片 Label 后再热更。");
                }
                return;
            }

            foreach (var part in parts)
            {
                entry.SetLabel(part, false);
            }
            SynchronizeDirectoryLabel(entry, info.Path);
        }

        private static void SynchronizeDirectoryLabel(AddressableAssetEntry entry, string directory)
        {
            var previousLabel = FindAutomaticGroupLabel(entry, directory);
            if (previousLabel != null && previousLabel != directory) entry.SetLabel(previousLabel, false);
            entry.SetLabel(directory, true, true);
            Debug.Assert(entry.labels.Contains(directory) &&
                (previousLabel == null || previousLabel == directory || !entry.labels.Contains(previousLabel)),
                $"资源条目 {entry.guid} 的目录标签未正确同步。");
        }

        private static string FindAutomaticGroupLabel(AddressableAssetEntry entry, string currentDirectory = null)
        {
            string groupName = entry.parentGroup.Name;
            const string marker = "_Content Update_";
            int markerIndex = groupName.LastIndexOf(marker, StringComparison.Ordinal);
            bool hasSourceGroup = markerIndex >= 0 &&
                int.TryParse(groupName.Substring(markerIndex + marker.Length), out var sequence) && sequence > 0;
            string sourceName = hasSourceGroup ? groupName.Substring(0, markerIndex) : groupName;
            bool truncatedSource = hasSourceGroup && sourceName.Length == 48;
            var candidates = entry.labels.Where(label => MatchesAutomaticGroupLabel(label, sourceName, truncatedSource, entry.parentGroup.Settings)).ToArray();
            if (candidates.Length == 1) return candidates[0];

            // 历史条目没有标签来源记录，不能把目录形式的自定义标签直接删除。
            if ((currentDirectory == null || !entry.labels.Contains(currentDirectory)) &&
                entry.labels.Any(label => label == "Duplicate Asset Isolation" || IsDirectoryLabel(label)))
            {
                Debug.LogWarning($"资源 {entry.AssetPath}（{entry.guid}）在组 {groupName} 中的自动标签无法唯一识别，" +
                    "已保留原标签，请人工检查是否需要删除旧目录标签。");
            }
            return null;
        }

        private static bool MatchesAutomaticGroupLabel(string label, string sourceName, bool truncatedSource,
            AddressableAssetSettings settings)
        {
            string normalized = label.Replace('\\', '/').TrimEnd('/');
            if (HMGroupLabelIndex.TryGetPartGroup(normalized, out string partGroup, out _) &&
                settings.FindGroup(partGroup)?.HasSchema<HMLabelPackingSchema>() == true)
            {
                // 资源跨目录移动时只清除原母包分配的分片，目录内迁入热更组时保留原片。
                return sourceName == (truncatedSource ? partGroup.Substring(0, Math.Min(48, partGroup.Length)) : partGroup);
            }
            if (normalized == "Duplicate Asset Isolation" || normalized.StartsWith("Duplicate Asset Isolation ", StringComparison.Ordinal))
            {
                var name = truncatedSource ? normalized.Substring(0, Math.Min(48, normalized.Length)) : normalized;
                return sourceName == name;
            }
            if (!IsDirectoryLabel(normalized)) return false;
            string directoryGroup = normalized.Replace('/', '-');
            string duplicateGroup = "Duplicate Asset Isolation " + directoryGroup;
            if (truncatedSource)
            {
                directoryGroup = directoryGroup.Substring(0, Math.Min(48, directoryGroup.Length));
                duplicateGroup = duplicateGroup.Substring(0, Math.Min(48, duplicateGroup.Length));
            }
            return string.Equals(sourceName, directoryGroup, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceName, duplicateGroup, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDirectoryLabel(string label)
        {
            string normalized = label.Replace('\\', '/').TrimEnd('/');
            return normalized == "Assets" || normalized.StartsWith("Assets/", StringComparison.Ordinal);
        }

        internal static bool IsPackableAssetPath(string path)
        {
            return !AssetDatabase.IsValidFolder(path) && AddressableAssetUtility.IsPathValidForEntry(path);
        }

        private static void SetGroupSchema(AddressableAssetGroup group, bool beLocal,
            bool beStaticContent, BundledAssetGroupSchema.BundlePackingMode bundleMode)
        {
            var updateGroupSchema = group.GetSchema<ContentUpdateGroupSchema>();
            updateGroupSchema.StaticContent = beLocal || (beStaticContent ? true : false);
            string buildPath =
                beLocal ? AddressableAssetSettings.kLocalBuildPath : AddressableAssetSettings.kRemoteBuildPath;
            var bundledAssetGroupSchema = group.GetSchema<BundledAssetGroupSchema>();
            ApplyBundledAssetGroupSchemaPreset(bundledAssetGroupSchema);
            if (!bundledAssetGroupSchema.BuildPath.SetVariableByName(group.Settings, buildPath))
                throw new InvalidOperationException($"资源组 {group.Name} 无法设置 BuildPath：{buildPath}。");
            string loadPath =
                beLocal ? AddressableAssetSettings.kLocalLoadPath : AddressableAssetSettings.kRemoteLoadPath;
            if (!bundledAssetGroupSchema.LoadPath.SetVariableByName(group.Settings, loadPath))
                throw new InvalidOperationException($"资源组 {group.Name} 无法设置 LoadPath：{loadPath}。");

            // 打包模式由调用方决定，不能被 preset 中的默认值覆盖。
            bundledAssetGroupSchema.BundleMode = bundleMode;
            EditorUtility.SetDirty(updateGroupSchema);
            UnityEditor.EditorUtility.SetDirty(bundledAssetGroupSchema);
        }

        private static void ApplyBundledAssetGroupSchemaPreset(BundledAssetGroupSchema schema)
        {
            if (schema == null)
            {
                return;
            }

            var configuredPreset = ConfigHmAddressables?.BundledAssetGroupSchemaPreset;
            if (configuredPreset != null)
            {
                if (!configuredPreset.CanBeAppliedTo(schema))
                    throw new InvalidOperationException("平台配置中的 preset 不是 BundledAssetGroupSchema，已停止打包。");
                ApplyPresetAndKeepGroup(configuredPreset, schema);
                return;
            }

            var defaultSchema = ScriptableObject.CreateInstance<BundledAssetGroupSchema>();
            defaultSchema.OnAfterDeserialize();
            var defaultPreset = new Preset(defaultSchema)
            {
                excludedProperties = new[] { "m_Group" }
            };
            try
            {
                ApplyPresetAndKeepGroup(defaultPreset, schema);
            }
            finally
            {
                Object.DestroyImmediate(defaultPreset);
                Object.DestroyImmediate(defaultSchema);
            }
        }

        private static void ApplyPresetAndKeepGroup(Preset preset, BundledAssetGroupSchema schema)
        {
            var group = schema.Group;
            if (!preset.ApplyTo(schema))
                throw new InvalidOperationException("无法应用 BundledAssetGroupSchema preset：" + preset.name);

            var serializedSchema = new SerializedObject(schema);
            var groupProperty = serializedSchema.FindProperty("m_Group");
            if (groupProperty != null)
            {
                groupProperty.objectReferenceValue = group;
                serializedSchema.ApplyModifiedPropertiesWithoutUndo();
            }
            ResetSchemaProviderTypeCache(schema);
        }

        private static void ResetSchemaProviderTypeCache(BundledAssetGroupSchema schema)
        {
            // Preset 只覆盖序列化字段，SerializedType 的旧类型缓存需要随整个值一起替换。
            foreach (var fieldName in new[] { "m_BundledAssetProviderType", "m_AssetBundleProviderType" })
            {
                var field = typeof(BundledAssetGroupSchema).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null || field.FieldType != typeof(SerializedType))
                    throw new InvalidOperationException("无法刷新 Provider 类型，请检查 Addressables 版本：" + fieldName);
                var provider = (SerializedType)field.GetValue(schema);
                var refreshed = JsonUtility.FromJson<SerializedType>(JsonUtility.ToJson(provider));
                Debug.Assert(refreshed.AssemblyName == provider.AssemblyName && refreshed.ClassName == provider.ClassName,
                    "刷新 Provider 类型缓存不能修改序列化类型配置。");
                field.SetValue(schema, refreshed);
            }
        }


        /// <summary>
        /// 逐级收集可打包的直属文件，规则匹配和资源条目同步使用同一份结果。
        /// </summary>
        /// <param name="folder"></param>
        /// <param name="groupInfos"></param>
        /// <param name="parentGroupInfo"></param>
        /// <param name="beLocalGroup"></param>
        private static void GetAllSubFolderAndCreateGroupInfo(string folder, ref List<GroupInfo> groupInfos,
            GroupInfo parentGroupInfo, bool beLocalGroup)
        {
            if (!AssetDatabase.IsValidFolder(folder)) return;
            if (groupInfos.Any(info => string.Equals(info.Path, folder, StringComparison.OrdinalIgnoreCase))) return;

            var baseInfo = CreateGroupInfo(folder, parentGroupInfo, beLocalGroup);
            if (baseInfo != null)
            {
                groupInfos.Add(baseInfo);
            }

            var allAssetsGuids = AssetDatabase.FindAssets("", new[] { folder });
            var folderDirInfo = new System.IO.DirectoryInfo(folder);
            for (int i = 0; i < allAssetsGuids.Length; i++)
            {
                var path = AssetDatabase.GUIDToAssetPath(allAssetsGuids[i]);
                var dic = new System.IO.DirectoryInfo(path);
                if (dic.Parent.FullName == folderDirInfo.FullName && IsPackableAssetPath(path))
                {
                    baseInfo.allAssetsInFolder.Add(path);
                }
            }


            var subFolders = AssetDatabase.GetSubFolders(folder);
            if (subFolders == null || subFolders.Length <= 0) return;
            foreach (var subFolder in subFolders)
            {
                GetAllSubFolderAndCreateGroupInfo(subFolder, ref groupInfos, baseInfo, beLocalGroup);
            }
        }

        /// <summary>
        /// 创建组信息
        /// </summary>
        /// <param name="groupPath"></param>
        /// <param name="parentGroupInfo"></param>
        /// <param name="beLocalGroup"></param>
        /// <returns></returns>
        private static GroupInfo CreateGroupInfo(string groupPath, GroupInfo parentGroupInfo, bool beLocalGroup)
        {
            var groupName = GroupNameByPath(groupPath);
            if (string.IsNullOrEmpty(groupName))
            {
                return null;
            }


            var info = new GroupInfo()
            {
                GroupName = groupName, Path = groupPath,
                MyDirectoryInfo = new DirectoryInfo(groupPath),
                MyParentGroupInfo = parentGroupInfo,

                MyChildrenGroupInfos = new List<GroupInfo>(),
                BeLocalGroup = beLocalGroup
            };
            if (parentGroupInfo != null) parentGroupInfo.MyChildrenGroupInfos.Add(info);

            return info;
        }

        private static string GroupNameByPath(string path)
        {
            return HMAddressablesConfig.NormalizeAssetFolder(path).Replace('/', '-');
        }

        private static void ClearGroupMissingReferences()
        {
            var groups = AddressableAssetSettingsDefaultObject.Settings.groups;
            List<int> missingGroupsIndices = new List<int>();
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (g == null)
                    missingGroupsIndices.Add(i);
            }

            if (missingGroupsIndices.Count > 0)
            {
                // Debug.Log("Addressable settings contains " + missingGroupsIndices.Count +
                //     " group reference(s) that are no longer there. Removing reference(s).");
                for (int i = missingGroupsIndices.Count - 1; i >= 0; i--)
                {
                    groups.RemoveAt(missingGroupsIndices[i]);
                }

                AddressableAssetSettingsDefaultObject.Settings.SetDirty(
                    AddressableAssetSettings.ModificationEvent.GroupRemoved, null, true, true);
            }
        }

        /// <summary>
        /// 删除某个文件夹下所有资源
        /// </summary>
        /// <param name="folderPath"></param>
        /// <param name="beDeleteSubFolder"></param>
        /// <param name="predicate"></param>
        private static void DeleteAllSubAssetsByFolderPath(string folderPath, bool beDeleteSubFolder = false,
            System.Predicate<string> predicate = null)
        {
            var strs = AssetDatabase.FindAssets("", new[] { folderPath });
            List<string> paths = new List<string>();
            for (int i = 0; i < strs.Length; i++)
            {
                var pathTmp = AssetDatabase.GUIDToAssetPath(strs[i]);
                if (beDeleteSubFolder || !AssetDatabase.IsValidFolder(pathTmp))
                {
                    if (predicate == null || predicate.Invoke(pathTmp))
                    {
                        paths.Add(pathTmp);
                    }
                }
            }

            if (paths.Count <= 0) return;
            AssetDatabase.DeleteAssets(paths.ToArray(), new List<string> { });
            AssetDatabase.SaveAssets();
        }

        private static void DeleteEmptyGroup()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            List<AddressableAssetGroup> needDeleteGroups = new List<AddressableAssetGroup>();
            for (int i = 0; i < AddressableAssetSettingsDefaultObject.Settings.groups.Count; i++)
            {
                var group = settings.groups[i];
                if (group != null && group != settings.DefaultGroup && !group.HasSchema<PlayerDataGroupSchema>()
                    && group.entries.Count <= 0)
                {
                    needDeleteGroups.Add(AddressableAssetSettingsDefaultObject.Settings.groups[i]);
                }
            }

            for (int i = 0; i < needDeleteGroups.Count; i++)
            {
                AddressableAssetSettingsDefaultObject.Settings.RemoveGroup(needDeleteGroups[i]);
            }

            UnityEditor.EditorUtility.SetDirty(AddressableAssetSettingsDefaultObject.Settings);
            EditorUtility.FocusProjectWindow();
        }

        /// <summary>
        /// 创建缺失的目录组，不修改已有组的打包模式。
        /// </summary>
        /// <param name="groupInfos"></param>
        private static void CreateGroups(List<GroupInfo> groupInfos, bool updating = false)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            foreach (var info in groupInfos)
            {
                info.Group = settings.FindGroup(info.GroupName);
                if (info.Group != null) continue;
                info.Group = settings.CreateGroup(info.GroupName, false, false, false, null,
                    typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
                var mode = info.BundleMode;
                if (updating && mode == BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel)
                {
                    mode = BundledAssetGroupSchema.BundlePackingMode.PackTogether;
                }
                SetGroupSchema(info.Group, ConfigHmAddressables.ForceRemoteAssetsToLocal || info.BeLocalGroup, true, mode);
                EditorUtility.SetDirty(info.Group);
                Debug.Log("创建" + info.GroupName);
            }
            EditorUtility.SetDirty(settings);
        }

        /// <summary>
        /// 设置配置文件
        /// </summary>
        private static void SetProfiles()
        {
            if (AddressableAssetSettingsDefaultObject.Settings == null)
            {
                throw new InvalidOperationException(
                    "Addressables Settings 未初始化，不能设置构建 Profile。");
            }

            //设置Default设置
            var defaultId = AddressableAssetSettingsDefaultObject.Settings.profileSettings.GetProfileId("Default");
            AddressableAssetSettingsDefaultObject.Settings.profileSettings.SetValue(defaultId,
                AddressableAssetSettings.kRemoteLoadPath, ConfigHmAddressables.RemoteLoadPath);
            //创建和设置TestProfile设置
            var profileId = AddressableAssetSettingsDefaultObject.Settings.profileSettings.GetProfileId("TestProfile");
            if (string.IsNullOrEmpty(profileId))
            {
                profileId = AddressableAssetSettingsDefaultObject.Settings.profileSettings.AddProfile("TestProfile",
                    defaultId);
            }

            AddressableAssetSettingsDefaultObject.Settings.profileSettings.SetValue(profileId,
                AddressableAssetSettings.kRemoteLoadPath, ConfigHmAddressables.TestRemoteLoadPath);

            //修复AA包中AddressableAssetSettings类m_RemoteCatalogLoadPath.Id == null 和 m_RemoteCatalogBuildPath.Id == null 的bug
            if (string.IsNullOrEmpty(AddressableAssetSettingsDefaultObject.Settings.RemoteCatalogBuildPath?.Id))
            {
                AddressableAssetSettingsDefaultObject.Settings.RemoteCatalogBuildPath = new ProfileValueReference();
                AddressableAssetSettingsDefaultObject.Settings.RemoteCatalogBuildPath.SetVariableByName(
                    AddressableAssetSettingsDefaultObject.Settings,
                    AddressableAssetSettings.kRemoteBuildPath);
            }

            if (string.IsNullOrEmpty(AddressableAssetSettingsDefaultObject.Settings.RemoteCatalogLoadPath?.Id))
            {
                AddressableAssetSettingsDefaultObject.Settings.RemoteCatalogLoadPath = new ProfileValueReference();
                AddressableAssetSettingsDefaultObject.Settings.RemoteCatalogLoadPath.SetVariableByName(
                    AddressableAssetSettingsDefaultObject.Settings,
                    AddressableAssetSettings.kRemoteLoadPath);
            }

            //设置请求Catlog文件的超时时间,大概300K左右
            AddressableAssetSettingsDefaultObject.Settings.CatalogRequestsTimeout = 10;
        }

        private static void CheckForContentUpdateRestructions()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            // 原生入口会合并直接变化项和必须随之迁移的依赖项。
            var items = ContentUpdateScript.GatherModifiedEntries(settings, GetContentStatePath());
            if (items == null)
                throw new InvalidDataException("检查资源变更失败：" + GetContentStatePath());
            items = items.GroupBy(entry => entry.guid).Select(group => group.First()).ToList();
            if (items.Count == 0)
            {
                Debug.Log("没有发现需要更新的静态资源，或资源已移入更新组。");
                return;
            }

            var itemsByGroup = items.GroupBy(entry => entry.parentGroup).ToList();
            var groupNames = new Dictionary<AddressableAssetGroup, string>();
            var reservedNames = new HashSet<string>(settings.groups.Where(x => x != null).Select(x => x.Name),
                StringComparer.OrdinalIgnoreCase);
            foreach (var groupItems in itemsByGroup)
            {
                var sourceGroup = groupItems.Key;
                if (sourceGroup == null || sourceGroup.GetSchema<BundledAssetGroupSchema>() == null)
                    throw new InvalidOperationException("更新资源的来源组缺少 BundledAssetGroupSchema。");
                var sourceName = sourceGroup.Name.Length > 48 ? sourceGroup.Name.Substring(0, 48) : sourceGroup.Name;
                groupNames.Add(sourceGroup, FindUniqueGroupName(sourceName + "_Content Update_", reservedNames));
            }

            foreach (var groupItems in itemsByGroup)
            {
                CreateContentUpdateGroup(settings, groupItems.ToList(), groupItems.Key, groupNames[groupItems.Key]);
            }
        }

        private static void CreateContentUpdateGroup(AddressableAssetSettings settings,
            List<AddressableAssetEntry> items, AddressableAssetGroup sourceGroup, string groupName)
        {
            var sourceSchema = sourceGroup.GetSchema<BundledAssetGroupSchema>();
            var contentGroup = settings.CreateGroup(groupName, false, false, false, null);
            var schema = contentGroup.AddSchema<BundledAssetGroupSchema>();
            var contentUpdateSchema = contentGroup.AddSchema<ContentUpdateGroupSchema>();
            var updateMode = sourceGroup.HasSchema<HMLabelPackingSchema>()
                ? BundledAssetGroupSchema.BundlePackingMode.PackTogether : sourceSchema.BundleMode;
            SetGroupSchema(contentGroup, false, false, updateMode);
            foreach (var entry in items) settings.MoveEntry(entry, contentGroup, entry.ReadOnly);
            Debug.Assert(schema.BundleMode == updateMode &&
                         items.All(entry => entry.parentGroup == contentGroup),
                $"更新组 {contentGroup.Name} 未正确继承来源组的打包模式或资源。");
            EditorUtility.SetDirty(contentGroup);
            EditorUtility.SetDirty(schema);
            EditorUtility.SetDirty(contentUpdateSchema);
        }

        private static string FindUniqueGroupName(string potentialName, HashSet<string> reservedNames)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            for (int index = 1; index <= 1000; index++)
            {
                var name = potentialName + index;
                var path = settings.GroupFolder + "/" + name + ".asset";
                if (!reservedNames.Contains(name) && !File.Exists(path) &&
                    string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)))
                {
                    reservedNames.Add(name);
                    return name;
                }
            }
            throw new InvalidOperationException("无法为更新组生成唯一名称：" + potentialName);
        }



        private static void SetActiveProfiles(bool beTest = false)
        {
            if (AddressableAssetSettingsDefaultObject.Settings == null)
            {
                throw new InvalidOperationException(
                    "AddressableAssetSettingsDefaultObject.Settings 不存在，不能切换构建 Profile。");
            }

            string profileName = beTest ? "TestProfile" : "Default";
            string profileId = AddressableAssetSettingsDefaultObject.Settings.profileSettings
                .GetProfileId(profileName);
            if (string.IsNullOrEmpty(profileId))
            {
                throw new InvalidOperationException(
                    $"Addressables Profile 不存在：{profileName}");
            }

            AddressableAssetSettingsDefaultObject.Settings.activeProfileId = profileId;
        }


        private static void SaveAssetAndRefresh()
        {
            UnityEditor.AssetDatabase.SaveAssets();
            UnityEditor.AssetDatabase.Refresh();
            UnityEditor.EditorUtility.FocusProjectWindow();
            EditorUtility.RequestScriptReload();
        }

    }

    /// <summary>记录一个业务目录的直属文件、资源组和本次整理使用的打包设置。</summary>
    public class GroupInfo
    {
        /// <summary>当前目录的直属资源是否全部独立打包。</summary>
        internal bool PackSeparately { get; set; }

        /// <summary>仅由当前目录的“自动按大小打包”选项决定，不受自定义规则影响。</summary>
        internal bool AutoPackBySize { get; set; }

        /// <summary>自定义分散和自动按大小打包共用 Addressables 的按 Label 分包模式。</summary>
        internal BundledAssetGroupSchema.BundlePackingMode BundleMode
        {
            get
            {
                if (PackSeparately)
                {
                    return BundledAssetGroupSchema.BundlePackingMode.PackSeparately;
                }
                return AutoPackBySize || CustomPartLabels.Count > 0
                    ? BundledAssetGroupSchema.BundlePackingMode.PackTogetherByLabel
                    : BundledAssetGroupSchema.BundlePackingMode.PackTogether;
            }
        }

        public string Path;
        public string GroupName;
        public System.IO.DirectoryInfo MyDirectoryInfo;
        public GroupInfo MyParentGroupInfo;
        public List<GroupInfo> MyChildrenGroupInfos;
        public AddressableAssetGroup Group;
        public bool BeLocalGroup;
        /// <summary>本次扫描中当前目录下可打包的直属文件路径。</summary>
        public List<string> allAssetsInFolder = new List<string>();
        public AddressableAssetGroup DuplicateAssetIsolationGroup;

        /// <summary>本次母包整理按资源 GUID 记录的独立 Label，分片写入和回调后校验共用。</summary>
        internal Dictionary<string, string> CustomPartLabels { get; } =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>仅因自定义规则启用分片时，其余资源仍合包，不按大小拆分。</summary>
        internal bool MergeRemainingAssets => !AutoPackBySize && CustomPartLabels.Count > 0;
    }

    public class JsonClass
    {
        public string m_LocatorId;
        public string[] m_InternalIds;
    }
}
