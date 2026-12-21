using System;
using System.Collections.Generic;
using System.Linq;

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Presets;
#endif

using UnityEngine;

namespace HM
{
    /// <summary>保存当前平台的目录、打包规则和运行时资源加载设置。</summary>
    [CreateAssetMenu(fileName = "ConfigHMAddressables", menuName = "HMAddressables/创建Config对象")]
    public class HMAddressablesConfig : ScriptableObject
    {
#if UNITY_EDITOR
        public Preset BundledAssetGroupSchemaPreset;
#endif

        [Header("AA资源目录")] public string[] AAAssetsPath = new[] { "Assets/Bundles" };
        [Header("尚未分配本地/远程的资源目录")] public AssetGroupLoadPath[] UnassignedAssetsPath = new AssetGroupLoadPath[] { };

        [Header("未分配的资源目录打包到本地?默认为true,打包到本地")]
        public bool UnassignedAssetsBeLocal = true;

        [Header("要包含在APP中的资源目录")] public string[] LocalAseetsPaths = new string[] { "Assets/Bundles" };
        [Header("要远程下载的资源目录")] public string[] RemoteAseetsPaths = new string[] { };
        [Header("要分散打包的资源目录")] public string[] SeparatelyPackAssetsPaths = new string[] { };
#if UNITY_EDITOR
        /// <summary>母包整理时按资源路径匹配的独立打包规则。</summary>
        [Tooltip("每行填写以 Assets/ 开头的资源路径。匹配时忽略大小写，* 不跨目录。每个匹配的资源单独打包。")]
        public string[] CustomSeparatePackAssetsPaths = Array.Empty<string>();
#endif

        // 仅记录母包中因自定义规则转为分片的普通目录，供 Player 查找分片。下一次母包整理时替换。
        [SerializeField, HideInInspector]
        private string[] _customPartGroupNames = Array.Empty<string>();

        /// <summary>启用自动按大小打包的目录。保留原字段名以兼容已有平台配置。</summary>
        [Header("自动按大小打包的资源目录"), Tooltip("仅勾选的目录按预估大小拆分剩余资源。与分散打包互斥。")]
        public string[] LabelPackAssetsPaths = Array.Empty<string>();

        /// <summary>按大小划分的普通分片和共享分片的估算上限，1 K 为 1024 字节。</summary>
        [Min(1), Tooltip("仅用于自动按大小打包的普通分片和共享分片，1 K = 1024 字节。计入资源及随包依赖，自定义独立资源不占用额度。")]
        public int LabelSizeK = 1024;

        [Header("正式资源服务器分发地址")] public string RemoteLoadPath = "http://[PrivateIpAddress]/[BuildTarget]";
        [Header("测试资源服务器分发地址")] public string TestRemoteLoadPath = "http://[PrivateIpAddress]/Test/[BuildTarget]";


#if UNITY_2021_1_OR_NEWER
        [Space(40), Header("=============加密================"),
         Header("此文件夹(不包含子文件夹)生成的资源组需要加密,采用下面的加密方式"), Header("需要加密的文件夹(资源组)")]
#else
        [Header("需要加密的文件夹(资源组)"), Header("此文件夹(不包含子文件夹)生成的资源组需要加密,采用下面的加密方式"),
         Header("============加密================="), Space(40)]
#endif
        public string[] EncryptAssetsGroup;


#if UNITY_2022_2_OR_NEWER
        [Header("注意:Unity2022.2版本以上暂时无法使用加密功能,会默认采用官方的资源打包方式--注意更新")]
#else
        [Header("上述加密文件夹使用的资源加密类型")]
#endif
        public EncrypyType MyDefaultAssetsEncryptType = EncrypyType.AESStreamProcessorWithSeek;


#if UNITY_2021_1_OR_NEWER
        [Space(20), Header("=========重复依赖组=============="), Header("重复依赖组放到远端?默认为false,放在本地")]
#else
        [Header("重复依赖组放到远端?默认为false,放在本地"), Header("===========重复依赖组=============="), Space(40)]
#endif
        public bool DuplicateDependenciesGroupBeRemote;


#if UNITY_2021_1_OR_NEWER
        [Space(40), Header("==========Debug测试整包==============="), Header("强制将远程资源全部打入本地包(Debug测试整包)")]
#else
        [Header("强制将远程资源全部打入本地包(Debug测试整包)"), Header("=============Debug测试整包============="), Space(40)]
#endif
        public bool ForceRemoteAssetsToLocal;


#if UNITY_2021_1_OR_NEWER
        [SerializeField, Space(40),
         Header(
             "已弃用,请直接在playerSettings中设置Split Application Binary,同时需要在build Settings 中设置 Build App Bundle (Google Play)")]
#else
        [SerializeField,
         Header(
             "已弃用,请直接在playerSettings中设置Split Application Binary,同时需要在build Settings 中设置 Build App Bundle (Google Play)"),
         Space(40)]
#endif
        private bool useGooglePlayAssetDelivery;

        /// <summary>
        /// 使用谷歌PlayAssetDelivery分包,发布大于150M的包
        /// </summary>
        [Obsolete(
            "已弃用,请直接在playerSettings中设置Split Application Binary,同时需要在build Settings 中设置 Build App Bundle (Google Play)")]
        public bool UseGooglePlayAssetDelivery
        {
            get { return false; }

            set { }
        }


#if UNITY_2021_1_OR_NEWER
        [Space(40), Header("===========跳过更新================="),
         Header("跳过检查更新,在运行时不进行更新操作,方便测试")]
#else
        [Header("跳过检查更新,在运行时不进行更新操作,方便测试"),
         Header("=============跳过更新================"), Space(40)]
#endif
        public bool BeSkipUpdateCheck;

        internal IEnumerable<string> CustomPartGroupNames => _customPartGroupNames ?? Array.Empty<string>();

        /// <summary>
        /// 获得默认的资源供应器类型
        /// </summary>
        /// <returns></returns>
        public Type GetMyDefaultAssetBundleProvider()
        {
            switch (MyDefaultAssetsEncryptType)
            {
                case EncrypyType.AESStreamProcessor: return typeof(HMAAEncrypt_AssetBundleProvider_AES);
                // case EncrypyType.GZipDataStreamProc: return typeof(HMAAEncrypt_AssetBundleProvider_GZip);
                case EncrypyType.AESStreamProcessorWithSeek: return typeof(HMAAEncrypt_AssetBundleProvider_AESWithSeek);
                default: return typeof(HMAAEncrypt_AssetBundleProvider);
            }
        }

        /// <summary>
        /// 获得不加密的资源供应器类型
        /// </summary>
        /// <returns></returns>
        public Type GetNonEncryptAssetBundleProvider()
        {
            return typeof(HMAAEncrypt_AssetBundleProvider);
        }

        /// <summary>
        /// 根据资源供应器确定加密类
        /// </summary>
        /// <param name="typeInt"></param>
        /// <returns></returns>
        public static Type GetEncrypyType(Type assetBundleProviderType)
        {
            if (assetBundleProviderType == typeof(HMAAEncrypt_AssetBundleProvider_AES))
            {
                return typeof(AESStreamProcessor);
            }

            // if (assetBundleProviderType == typeof(HMAAEncrypt_AssetBundleProvider_GZip))
            // {
            //     return typeof( GZipDataStreamProc);
            // }
            if (assetBundleProviderType == typeof(HMAAEncrypt_AssetBundleProvider_AESWithSeek))
            {
                return typeof(AESStreamProcessorWithSeek);
            }

            return null;
        }


        [Obsolete(
            "已弃用,请直接在playerSettings中设置Split Application Binary,同时需要在build Settings 中设置 Build App Bundle (Google Play)")]
        public void OnUseGooglePlayAssetDelivery()
        {
        }

        /// <summary>
        /// 获得配置表提示,用来在打包资源前对配置表配置在日志上进行提醒
        /// </summary>
        public void CheckConfigTips()
        {
            if (BeSkipUpdateCheck)
            {
                Debug.Log($"重要提示:本次资源打包跳过了资源更新检查,在运行时不会进行资源更新检查,如非特意设置,请修改本配置表设置");
            }
        }

#if UNITY_EDITOR

        private Dictionary<string, AssetGroupLoadPath> map = new Dictionary<string, AssetGroupLoadPath>();

        /// <summary>
        /// 按规范路径整理资源目录，保留已有本地、远程和分散打包设置，清理失效配置。
        /// </summary>
        public void OrganizeAssetsPaths()
        {
            var allSubFolders = new List<string>();
            for (int i = 0; i < AAAssetsPath.Length; i++)
            {
                GetAllSubFolders(AAAssetsPath[i], allSubFolders);
            }

            var allSub = new HashSet<string>(allSubFolders, StringComparer.OrdinalIgnoreCase);
            Debug.Log($"共 {allSubFolders.Count} 个资源组");
            bool needSave = false;
            if (UnassignedAssetsPath.Length != 0)
            {
                for (int i = 0; i < UnassignedAssetsPath.Length; i++)
                {
                    if (allSub.Contains(NormalizeFolderForComparison(UnassignedAssetsPath[i].GroupName)))
                    {
                        //合法的groupName,继续检查路径是否合法
                        if (UnassignedAssetsPath[i].BeLocal) //设置了本地
                        {
                            LocalAseetsPaths = LocalAseetsPaths.Append(UnassignedAssetsPath[i].GroupName).ToArray();
                            needSave = true;
                        }

                        if (UnassignedAssetsPath[i].BeRemote) //设置了远程
                        {
                            RemoteAseetsPaths = RemoteAseetsPaths.Append(UnassignedAssetsPath[i].GroupName).ToArray();
                            needSave = true;
                        }
                    }
                }
            }

            List<int> needRemoveIndex = new List<int>();
            needRemoveIndex.Clear();
            // 比较时规范化路径，避免将不同分隔符写法误判为失效目录。
            for (int i = LocalAseetsPaths.Length - 1; i >= 0; i--)
            {
                var localAssets = NormalizeFolderForComparison(LocalAseetsPaths[i]);
                if (!allSub.Contains(localAssets))
                {
                    Debug.LogError($"LocalAseetsPaths 资源组中存在不合法的路径:{localAssets},已经移除");
                    needRemoveIndex.Add(i);
                }
                else
                {
                    allSub.Remove(localAssets);
                }
            }

            if (needRemoveIndex.Count > 0)
            {
                LocalAseetsPaths = LocalAseetsPaths.Where((x, index) => !needRemoveIndex.Contains(index)).ToArray();
                needSave = true;
            }


            needRemoveIndex.Clear();
            for (int i = RemoteAseetsPaths.Length - 1; i >= 0; i--)
            {
                var remoteAseetsPath = NormalizeFolderForComparison(RemoteAseetsPaths[i]);
                if (!allSub.Contains(remoteAseetsPath))
                {
                    Debug.LogError($"RemoteAseetsPaths 资源组中存在不合法的路径:{remoteAseetsPath},已经移除");
                    needRemoveIndex.Add(i);
                }
                else
                {
                    allSub.Remove(remoteAseetsPath);
                }
            }

            if (needRemoveIndex.Count > 0)
            {
                RemoteAseetsPaths = RemoteAseetsPaths.Where((path, index) => !needRemoveIndex.Contains(index))
                    .ToArray();
                needSave = true;
            }

            needSave |= RemoveInvalidPackFolders(ref SeparatelyPackAssetsPaths, allSubFolders);
            needSave |= RemoveInvalidPackFolders(ref LabelPackAssetsPaths, allSubFolders);

            //还有一些路径没有被LocalAseetsPaths和RemoteAseetsPaths包含,说明这些路径没有被分配到资源组,需要进行提醒
            if (allSub.Count > 0)
            {
                needSave = true;
                var list = allSub.ToList();
                list.Sort();
                UnassignedAssetsPath = new AssetGroupLoadPath[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    var path = list[i];
                    var assetGroupLoadPath = new AssetGroupLoadPath();
                    assetGroupLoadPath.GroupName = path;
                    UnassignedAssetsPath[i] = assetGroupLoadPath;
                }
            }
            else
            {
                if (UnassignedAssetsPath.Length > 0)
                {
                    UnassignedAssetsPath = Array.Empty<AssetGroupLoadPath>();
                    needSave = true;
                }
            }

            if (needSave)
            {
                UnityEditor.EditorUtility.SetDirty(this);
                UnityEditor.AssetDatabase.SaveAssets();
                UnityEditor.AssetDatabase.Refresh();
            }
        }

        private static bool RemoveInvalidPackFolders(ref string[] paths, List<string> folders)
        {
            var valid = new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
            var kept = new List<string>();
            foreach (var path in paths ?? Array.Empty<string>())
            {
                if (valid.Remove(NormalizeFolderForComparison(path)))
                {
                    kept.Add(path);
                }
                else
                {
                    Debug.LogWarning($"已移除失效或重复的打包目录：{path}");
                }
            }
            if (paths != null && paths.Length == kept.Count)
            {
                return false;
            }
            paths = kept.ToArray();
            return true;
        }

        internal static string NormalizeFolderForComparison(string path)
        {
            try
            {
                return NormalizeAssetFolder(path);
            }
            catch (Exception exception) when (exception is ArgumentException ||
                                               exception is NotSupportedException ||
                                               exception is System.IO.PathTooLongException)
            {
                // 失效目录仍交给整理流程移除，不能因规范化失败中断整个列表的清理。
                return path;
            }
        }

        private void GetAllSubFolders(string folder, List<string> allSubFolders)
        {
            folder = NormalizeAssetFolder(folder);
            if (!AssetDatabase.IsValidFolder(folder)) return;

            var allAssetsGuids = AssetDatabase.FindAssets("", new[] { folder });
            var folderDirInfo = new System.IO.DirectoryInfo(folder);
            var hasNotFolderAssets = false; //是否有不在任何子文件夹中的资源
            for (int i = 0; i < allAssetsGuids.Length; i++)
            {
                var path = AssetDatabase.GUIDToAssetPath(allAssetsGuids[i]);
                if (AssetDatabase.IsValidFolder(path)) continue;
                var dic = new System.IO.DirectoryInfo(path);
                if (dic.Parent.FullName == folderDirInfo.FullName)
                {
                    hasNotFolderAssets = true;
                    break;
                }
            }

            if (hasNotFolderAssets)
            {
                if (!allSubFolders.Contains(folder)) allSubFolders.Add(folder);
            }


            var subFolders = AssetDatabase.GetSubFolders(folder);
            if (subFolders == null || subFolders.Length <= 0) return;
            foreach (var subFolder in subFolders)
            {
                GetAllSubFolders(subFolder, allSubFolders);
            }
        }

        public bool CheckAllAssetsPathIsInList()
        {
            try
            {
                if (AAAssetsPath == null || AAAssetsPath.Length == 0 || LocalAseetsPaths == null ||
                    RemoteAseetsPaths == null || UnassignedAssetsPath == null || SeparatelyPackAssetsPaths == null)
                    throw new InvalidOperationException("资源目录列表缺失或 AAAssetsPath 为空。");

                var allSubFolders = new List<string>();
                var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in AAAssetsPath)
                {
                    var folder = NormalizeAssetFolder(path);
                    if (!roots.Add(folder)) throw new InvalidOperationException("AAAssetsPath 重复配置目录：" + folder);
                    GetAllSubFolders(folder, allSubFolders);
                }

                var expected = new HashSet<string>(allSubFolders, StringComparer.OrdinalIgnoreCase);
                var configured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in UnassignedAssetsPath)
                {
                    if (item == null || (item.BeLocal && item.BeRemote))
                        throw new InvalidOperationException("未分配目录存在空条目，或同时勾选了本地和远程。");
                }
                foreach (var path in LocalAseetsPaths.Concat(RemoteAseetsPaths).Concat(UnassignedAssetsPath.Select(x => x.GroupName)))
                {
                    var folder = NormalizeAssetFolder(path);
                    if (!configured.Add(folder))
                        throw new InvalidOperationException("本地、远程、未分配列表重复配置了目录：" + folder);
                }

                var missing = expected.Except(configured, StringComparer.OrdinalIgnoreCase).ToArray();
                var extra = configured.Except(expected, StringComparer.OrdinalIgnoreCase).ToArray();
                if (missing.Length > 0 || extra.Length > 0)
                    throw new InvalidOperationException($"资源目录集合不匹配。未配置：{string.Join(", ", missing)}；已失效：{string.Join(", ", extra)}。请点击“整理资源目录”后检查配置。");

                var separately = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in SeparatelyPackAssetsPaths)
                {
                    var folder = NormalizeAssetFolder(path);
                    if (!expected.Contains(folder) || !separately.Add(folder))
                        throw new InvalidOperationException("分散打包目录未纳入资源目录或重复配置：" + folder);
                }
                if (LabelSizeK <= 0)
                {
                    throw new InvalidOperationException("单包预估大小上限（K）必须为正整数。");
                }
                var labelFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in LabelPackAssetsPaths ?? Array.Empty<string>())
                {
                    var folder = NormalizeAssetFolder(path);
                    if (separately.Contains(folder))
                    {
                        throw new InvalidOperationException("同一目录不能同时勾选“分散”和“自动按大小打包”：" + folder);
                    }
                    if (!expected.Contains(folder) || !labelFolders.Add(folder))
                    {
                        throw new InvalidOperationException("自动按大小打包的目录未纳入资源目录或重复配置：" + folder);
                    }
                }
                if (expected.Count == 0) throw new InvalidOperationException("配置目录中没有资源，不能打包。");
                Debug.Assert(configured.SetEquals(expected), "资源目录校验结果不一致。");
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogError("HMAA 配置检查失败：" + exception.Message, this);
                EditorGUIUtility.PingObject(this);
                return false;
            }
        }

        /// <summary>规范化目录并保存母包额外启用的分片组，保留用户勾选的按大小分片目录。</summary>
        internal void CanonicalizePlayerGroupPaths(IEnumerable<string> customPartGroupNames)
        {
            bool changed = false;
            string Canonical(string path)
            {
                string canonical = NormalizeAssetFolder(path);
                changed |= canonical != path;
                return canonical;
            }

            foreach (var paths in new[] { LocalAseetsPaths, RemoteAseetsPaths, LabelPackAssetsPaths ?? Array.Empty<string>() })
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    paths[i] = Canonical(paths[i]);
                }
            }
            foreach (var item in UnassignedAssetsPath)
            {
                item.GroupName = Canonical(item.GroupName);
            }
            var published = customPartGroupNames.OrderBy(name => name, StringComparer.Ordinal).ToArray();
            if (!CustomPartGroupNames.SequenceEqual(published))
            {
                _customPartGroupNames = published;
                changed = true;
            }
            if (changed)
            {
                EditorUtility.SetDirty(this);
                AssetDatabase.SaveAssets();
            }
        }

        /// <summary>
        /// 返回 Assets 下已存在目录的规范路径；目录不存在或越出工程时抛出异常。仅用于编辑器。
        /// </summary>
        public static string NormalizeAssetFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("资源目录不能为空。");
            var fullPath = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/').Replace('\\', '/');
            var assetsPath = System.IO.Path.GetFullPath(Application.dataPath).TrimEnd('\\', '/').Replace('\\', '/');
            if (!string.Equals(fullPath, assetsPath, StringComparison.OrdinalIgnoreCase) &&
                !fullPath.StartsWith(assetsPath + "/", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("资源目录必须位于当前工程的 Assets 下：" + path);
            var normalized = "Assets" + fullPath.Substring(assetsPath.Length);
            if (!AssetDatabase.IsValidFolder(normalized))
                throw new ArgumentException("资源目录不存在：" + path);
            var canonicalPath = AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(normalized));
            return string.IsNullOrEmpty(canonicalPath) ? normalized : canonicalPath;
        }
#endif
    }

    public enum EncrypyType
    {
        None = 0,
        AESStreamProcessor = 1,

        // GZipDataStreamProc=2,
        AESStreamProcessorWithSeek = 3
    }

    /// <summary>
    /// 资源组本地化设置,用来在打包资源前对资源组进行本地化设置,如果资源组的路径包含了GroupName,则会按照BeLocal的设置将该资源组打入本地包或者远程包
    /// </summary>
    [Serializable]
    public class AssetGroupLoadPath
    {
        [Header("资源组名")] public string GroupName;
        [Header("打入本地")] public bool BeLocal;
        [Header("打入远程")] public bool BeRemote;
    }
}
