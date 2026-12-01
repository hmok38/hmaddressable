using System;
using System.Linq;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.Events;
using UnityEngine.AddressableAssets.ResourceLocators;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine.ResourceManagement.ResourceLocations;

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("HMAddressable.Editor")]

namespace HM
{
    /// <summary>
    /// HMAddresablesAsset资源管理系统的运行时代码,可以通过它进行资源升级和加载
    /// </summary>
    public static partial class HMAddressableManager
    {
        //-------防止代码裁剪的类
        private static HMAAEncrypt_AssetBundleProvider test = new HMAAEncrypt_AssetBundleProvider();
        private static HMAAEncrypt_AssetBundleProvider_AES test6 = new HMAAEncrypt_AssetBundleProvider_AES();

        private static HMAAEncrypt_AssetBundleProvider_AESWithSeek test7 =
            new HMAAEncrypt_AssetBundleProvider_AESWithSeek();

        private static AESStreamProcessor test2 = new AESStreamProcessor();
        private static AESStreamProcessorWithSeek test4 = new AESStreamProcessorWithSeek();

        private static AssetBundleProvider test5 = new AssetBundleProvider();

        //-------防止代码裁剪的类
        private const string PrefsName = "ADDRESSABLES_NEEDUPDATE_NEWV3";

        private static readonly Dictionary<(string Address, Type Type), UniTaskCompletionSource<ResourceLoad>> ResolvingLoads =
            new Dictionary<(string Address, Type Type), UniTaskCompletionSource<ResourceLoad>>();
        private static readonly Dictionary<(string InternalId, string ProviderId, Type ResourceType, int DependencyHash, Type Type), ResourceLoad> ResourceLoads =
            new Dictionary<(string InternalId, string ProviderId, Type ResourceType, int DependencyHash, Type Type), ResourceLoad>();

        /// <summary>记录一次按位置和类型加载的资源、句柄及用于释放它的业务归属。</summary>
        private sealed class ResourceLoad
        {
            public (string InternalId, string ProviderId, Type ResourceType, int DependencyHash, Type Type) Key;
            public IResourceLocation Location;
            public string Address;
            public string RequestAddress;
            /// <summary>按单个地址加载时使用的别名，供 Catalog 更换后定位旧句柄。</summary>
            internal HashSet<string> Aliases;
            /// <summary>标记该加载记录所属的业务目录。</summary>
            internal string GroupFolder;
            internal void RememberAlias(string address)
            {
                if (address != Address)
                {
                    if (Aliases == null)
                    {
                        Aliases = new HashSet<string>(StringComparer.Ordinal);
                    }
                    Aliases.Add(address);
                }
            }
            public Object Resource;
            public AsyncOperationHandle Handle;
#if UNITY_EDITOR
            internal HashSet<LoadSource> Sources;

            internal void RememberSource(LoadSource source)
            {
                if (source.Caller != null)
                {
                    Sources ??= new HashSet<LoadSource>();
                    Sources.Add(source);
                }
            }
#endif
            public readonly UniTaskCompletionSource<Object> Completion = new UniTaskCompletionSource<Object>();
        }

        private static readonly Dictionary<string, (Scene Scene, SceneInstance AddressableInstance)> LoadedSceneMap =
            new Dictionary<string, (Scene Scene, SceneInstance AddressableInstance)>();
        private static readonly Dictionary<string, UniTaskCompletionSource<Scene>> LoadingSceneMap =
            new Dictionary<string, UniTaskCompletionSource<Scene>>();
        private static readonly Dictionary<string, UniTaskCompletionSource> ActivatingSceneMap =
            new Dictionary<string, UniTaskCompletionSource>();
        private static readonly Dictionary<string, UniTaskCompletionSource> UnloadingSceneMap =
            new Dictionary<string, UniTaskCompletionSource>();


        public static Action<string, Exception> OnLoadingResException;

        /// <summary>
        /// HMAA的配置表,位于Assets/HMAddressables/Resource/ConfigHMAddressables.asset
        /// </summary>
        public static HMAddressablesConfig HMAAConfig
        {
            get
            {
                var platformConfig = HMAddressablePlatformConfig;

                return platformConfig.CurrentConfig;
            }
        }

        /// <summary>
        /// 多平台配置表
        /// </summary>
        public static HMAddressablePlatformConfig HMAddressablePlatformConfig
        {
            get
            {
                var platformConfig = Resources.Load<HMAddressablePlatformConfig>("HMAddressablePlatformConfig");
                if (platformConfig == null)
                {
                    Debug.LogError("未找到HMAA插件的平台配置表,请创建和配置,位于:Assets/HMAddressables/Resource/");
                    return null;
                }

                return platformConfig;
            }
        }

        /// <summary>
        /// 统一化路径分隔符，将反斜杠(\)转为正斜杠(/)。
        /// 运行时字符串中转义符已被解析为控制字符，不会被误修改。
        /// 正斜杠 Unity 全平台兼容。
        /// </summary>
        /// <param name="path">原始路径</param>
        /// <param name="removeTrailingSeparator">是否移除末尾分隔符</param>
        /// <returns>规范化后的路径</returns>
        public static string NormalizePath(string path, bool removeTrailingSeparator = false)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            // 统一分隔符：反斜杠 → 正斜杠
            var normalized = path.Replace('\\', '/');

            // // 移除末尾分隔符
            // if (removeTrailingSeparator && normalized.Length > 1 && normalized.EndsWith("/"))
            //     normalized = normalized.TrimEnd('/');

            return normalized;
        }

        /// <summary>
        /// 同步加载资源，可用 sourceTag 标识编辑器中的加载来源。WebGL 未缓存的资源请使用 LoadAsync。
        /// </summary>
        public static T Load<T>(string resNameP, string sourceTag = null) where T : UnityEngine.Object
        {
#if UNITY_EDITOR
            var source = LoadSource.Capture(sourceTag);
#endif
            var resName = NormalizePath(resNameP);
            if (string.IsNullOrEmpty(resName)) throw new ArgumentException("资源地址不能为空。", nameof(resNameP));
            ResourceLoad load;
            try { load = FindResourceLoad(resName, typeof(T)); }
            catch (Exception exception)
            {
                NotifyLoadingFailure(resName, exception);
                return null;
            }
            if (load != null && load.Completion.Task.Status == UniTaskStatus.Succeeded)
            {
#if UNITY_EDITOR
                load.RememberSource(source);
#endif
                return load.Resource as T;
            }
            if (_catalogChanging != null)
            {
                throw new InvalidOperationException("Catalog 正在更新，请使用 LoadAsync 等待新资源位置。");
            }
            RequireSynchronousLoading(nameof(LoadAsync));
            var addressKey = (resName, typeof(T));
            if (load != null || ResolvingLoads.ContainsKey(addressKey))
                throw new InvalidOperationException($"资源 {resName} 正在异步加载，请使用 LoadAsync 等待同一次加载。");

            var resolving = new UniTaskCompletionSource<ResourceLoad>();
            ResolvingLoads.Add(addressKey, resolving);
            bool created = false;
            Exception failure = null;
            AsyncOperationHandle<IList<IResourceLocation>> locationsOperation = default;
            try
            {
                IResourceLocation location = null;
#if UNITY_EDITOR
                if (AssetDatabase.LoadAssetAtPath<Object>("Assets/AddressableAssetsData/AddressableAssetSettings.asset") != null)
#endif
                {
                    locationsOperation = Addressables.LoadResourceLocationsAsync(resName, typeof(T));
                    var locations = locationsOperation.WaitForCompletion();
                    if (locationsOperation.Status != AsyncOperationStatus.Succeeded)
                        throw locationsOperation.OperationException ?? new InvalidOperationException("资源位置查询失败：" + resName);
                    location = SelectResourceLocation(locations, typeof(T));
                }
#if !UNITY_EDITOR
                if (location == null) throw new InvalidOperationException("找不到资源地址：" + resName);
#endif
                load = GetOrCreateResourceLoad(location, typeof(T), resName, out created);
                load.RememberAlias(resName);
#if UNITY_EDITOR
                if (created || load.Completion.Task.Status == UniTaskStatus.Succeeded)
                {
                    load.RememberSource(source);
                }
#endif
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                if (locationsOperation.IsValid()) Addressables.Release(locationsOperation);
                ResolvingLoads.Remove(addressKey);
                resolving.TrySetResult(load);
            }
            if (failure != null)
            {
                NotifyLoadingFailure(resName, failure);
                return null;
            }
            if (created) LoadResource<T>(load);
            else if (load.Completion.Task.Status != UniTaskStatus.Succeeded)
                throw new InvalidOperationException($"资源 {resName} 正在异步加载，请使用 LoadAsync 等待同一次加载。");
            return load.Resource as T;
        }

        /// <summary>
        /// 异步加载资源，可用 sourceTag 标识编辑器中的加载来源。同位置、同类型的并发请求共用一次加载，失败返回 null 并通知 OnLoadingResException。
        /// </summary>
#if UNITY_EDITOR
        public static UniTask<T> LoadAsync<T>(string resNameP, string sourceTag = null) where T : UnityEngine.Object
        {
            // 在进入异步状态机前记录业务调用栈。
            return LoadTrackedAsync<T>(resNameP, LoadSource.Capture(sourceTag));
        }

        private static async UniTask<T> LoadTrackedAsync<T>(string resNameP, LoadSource source) where T : UnityEngine.Object
#else
        public static async UniTask<T> LoadAsync<T>(string resNameP, string sourceTag = null) where T : UnityEngine.Object
#endif
        {
            var resName = NormalizePath(resNameP);
            if (string.IsNullOrEmpty(resName)) throw new ArgumentException("资源地址不能为空。", nameof(resNameP));
            if (_catalogChanging != null)
            {
                await _catalogChanging.Task;
            }
            ResourceLoad load;
            try { load = FindResourceLoad(resName, typeof(T)); }
            catch (Exception exception)
            {
                NotifyLoadingFailure(resName, exception);
                return null;
            }
            if (load != null)
            {
#if UNITY_EDITOR
                load.RememberSource(source);
#endif
                return await load.Completion.Task as T;
            }
            var addressKey = (resName, typeof(T));
            if (ResolvingLoads.TryGetValue(addressKey, out var pending))
            {
                load = await pending.Task;
#if UNITY_EDITOR
                load?.RememberSource(source);
#endif
                return load == null ? null : await load.Completion.Task as T;
            }

            var resolving = new UniTaskCompletionSource<ResourceLoad>();
            ResolvingLoads.Add(addressKey, resolving);
            bool created = false;
            Exception failure = null;
            try
            {
                IResourceLocation location = null;
#if UNITY_EDITOR
                if (AssetDatabase.LoadAssetAtPath<Object>("Assets/AddressableAssetsData/AddressableAssetSettings.asset") != null)
#endif
                {
                    var locations = await GetResourceLocationsAsync(resName, typeof(T));
                    location = SelectResourceLocation(locations, typeof(T));
                }
#if !UNITY_EDITOR
                if (location == null) throw new InvalidOperationException("找不到资源地址：" + resName);
#endif
                load = GetOrCreateResourceLoad(location, typeof(T), resName, out created);
                load.RememberAlias(resName);
#if UNITY_EDITOR
                load.RememberSource(source);
#endif
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                ResolvingLoads.Remove(addressKey);
                resolving.TrySetResult(load);
            }
            if (failure != null)
            {
                NotifyLoadingFailure(resName, failure);
                return null;
            }
            if (created) await LoadResourceAsync<T>(load);
            return await load.Completion.Task as T;
        }

        private static ResourceLoad FindResourceLoad(string address, Type type)
        {
            // 只查当前 Catalog 的首个可加载位置，不能用先缓存的同名变体代替地址选择。
            foreach (var locator in Addressables.ResourceLocators)
            {
                if (!locator.Locate(address, type, out var locations)) continue;
                var location = SelectResourceLocation(locations, type);
                if (location == null) continue;
                if (!ResourceLoads.TryGetValue(GetResourceKey(location, type), out var load)) return null;
                load.RememberAlias(address);
                return load;
            }
#if UNITY_EDITOR
            ResourceLoads.TryGetValue(GetResourceKey(null, type, address), out var direct);
            return direct;
#else
            return null;
#endif
        }

        private static IResourceLocation SelectResourceLocation(IList<IResourceLocation> locations, Type type)
        {
            return locations?.FirstOrDefault(location => Addressables.ResourceManager.GetResourceProvider(type, location) != null);
        }

        private static (string InternalId, string ProviderId, Type ResourceType, int DependencyHash, Type Type)
            GetResourceKey(IResourceLocation location, Type type, string editorPath = null)
        {
            // 位置还需区分 Provider、资源类型和依赖；编辑器直读用资源路径区分。
            return (location?.InternalId ?? editorPath, location?.ProviderId, location?.ResourceType,
                location?.DependencyHashCode ?? 0, type);
        }

        private static ResourceLoad GetOrCreateResourceLoad(IResourceLocation location, Type type, string address, out bool created)
        {
            var key = GetResourceKey(location, type, address);
            created = !ResourceLoads.TryGetValue(key, out var load);
            if (created)
            {
                load = new ResourceLoad
                {
                    Key = key, Location = location, Address = NormalizePath(location?.PrimaryKey ?? address),
                    RequestAddress = address
                };
                ResourceLoads.Add(key, load);
            }
            return load;
        }

        private static void LoadResource<T>(ResourceLoad load) where T : UnityEngine.Object
        {
            AsyncOperationHandle<T> operation = default;
            T result = null;
            Exception failure = null;
            try
            {
#if UNITY_EDITOR
                if (load.Location == null) result = AssetDatabase.LoadAssetAtPath<T>(load.Address);
                else
#endif
                {
                    operation = Addressables.LoadAssetAsync<T>(load.Location);
                    result = operation.WaitForCompletion();
                    if (operation.Status != AsyncOperationStatus.Succeeded)
                        throw operation.OperationException ?? new InvalidOperationException("资源加载失败：" + load.RequestAddress);
                }
                if (result == null) throw new InvalidOperationException("资源加载结果为空：" + load.RequestAddress);
            }
            catch (Exception exception)
            {
                result = null;
                failure = exception;
            }
            FinishResourceLoad(load, result, operation, failure);
        }

        private static async UniTask LoadResourceAsync<T>(ResourceLoad load) where T : UnityEngine.Object
        {
            AsyncOperationHandle<T> operation = default;
            T result = null;
            Exception failure = null;
            try
            {
#if UNITY_EDITOR
                if (load.Location == null) result = AssetDatabase.LoadAssetAtPath<T>(load.Address);
                else
#endif
                {
                    operation = Addressables.LoadAssetAsync<T>(load.Location);
                    result = await operation.ToUniTask();
                }
                if (result == null) throw new InvalidOperationException("资源加载结果为空：" + load.RequestAddress);
            }
            catch (Exception exception)
            {
                result = null;
                failure = exception;
            }
            FinishResourceLoad(load, result, operation, failure);
        }

        private static void FinishResourceLoad(ResourceLoad load, Object result, AsyncOperationHandle handle, Exception failure)
        {
            load.Resource = result;
            load.Handle = handle;
            try
            {
                if (failure != null) ReleaseLoadedResource(load);
            }
            finally
            {
                load.Completion.TrySetResult(result);
            }
            if (failure != null) NotifyLoadingFailure(load.RequestAddress, failure);
        }

        private static void RequireSynchronousLoading(string asyncMethod)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            throw new PlatformNotSupportedException($"WebGL 不支持同步等待 Addressables，请使用 {asyncMethod}。");
#endif
        }

        private static void NotifyLoadingFailure(string key, Exception exception)
        {
            var callbacks = OnLoadingResException;
            if (callbacks == null)
            {
                Debug.LogException(exception);
                return;
            }
            foreach (Action<string, Exception> callback in callbacks.GetInvocationList())
            {
                try { callback(key, exception); }
                catch (Exception callbackException) { Debug.LogException(callbackException); }
            }
        }

        /// <summary>
        /// 按列表加载资源，sourceTag 标识整批资源在编辑器中的加载来源。
        /// </summary>
#if UNITY_EDITOR
        public static UniTask<List<T>> loadAssetsAsync<T>(List<string> resNames, string sourceTag = null) where T : UnityEngine.Object
        {
            return LoadTrackedListAsync<T>(resNames, LoadSource.Capture(sourceTag));
        }

        private static async UniTask<List<T>> LoadTrackedListAsync<T>(List<string> resNames, LoadSource source) where T : UnityEngine.Object
#else
        public static async UniTask<List<T>> loadAssetsAsync<T>(List<string> resNames, string sourceTag = null) where T : UnityEngine.Object
#endif
        {
            UniTask<T>[] uniTasks = new UniTask<T>[resNames.Count];
            for (int i = 0; i < resNames.Count; i++)
            {
#if UNITY_EDITOR
                uniTasks[i] = LoadTrackedAsync<T>(resNames[i], source);
#else
                uniTasks[i] = (LoadAsync<T>(resNames[i]));
#endif
            }

            var objs = await UniTask.WhenAll(uniTasks);

            return objs.ToList();
        }

        private static HMGroupLabelIndex _groupLabels;
        private static UniTaskCompletionSource _catalogChanging;
#if UNITY_EDITOR
        internal static Func<bool> HasEditorSettings;
        internal static Func<string, List<string>> GetEditorGroupFiles;
        internal static void InvalidateEditorGroupLabels()
        {
            _groupLabels = null;
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetGroupLabels()
        {
            _groupLabels = null;
            _catalogChanging = null;
        }

        /// <summary>初始化 Addressables 并从当前 Catalog 建立目录和分片 Label 索引。</summary>
        public static async UniTask InitializeAsync()
        {
            await EnsureGroupLabelsAsync(true);
        }

        private static async UniTask EnsureGroupLabelsAsync(bool refresh = false)
        {
            if (_catalogChanging != null)
            {
                await _catalogChanging.Task;
            }
#if UNITY_EDITOR
            if (HasEditorSettings != null && !HasEditorSettings())
            {
                if (_groupLabels == null || refresh)
                {
                    _groupLabels = new HMGroupLabelIndex(HMAddressablePlatformConfig?.CurrentConfig,
                        Array.Empty<IResourceLocator>());
                }
                return;
            }
#endif
            if (!refresh && _groupLabels != null && _groupLabels.IsCurrent(Addressables.ResourceLocators))
            {
                return;
            }
            // 原生初始化句柄可被其他调用方复用，只释放本次持有的引用。
            var initialization = Addressables.ResourceManager.Acquire(Addressables.InitializeAsync());
            try
            {
                var locator = await initialization.ToUniTask();
                if (locator == null)
                {
                    throw new InvalidOperationException("Addressables 初始化未返回有效 Catalog。");
                }
                if (_catalogChanging != null)
                {
                    await _catalogChanging.Task;
                }
                if (refresh || _groupLabels == null || !_groupLabels.IsCurrent(Addressables.ResourceLocators))
                {
                    RebuildGroupLabels();
                }
            }
            finally
            {
                if (initialization.IsValid())
                {
                    Addressables.Release(initialization);
                }
            }
        }

        private static void RebuildGroupLabels()
        {
            var current = Addressables.ResourceLocators;
            var next = new HMGroupLabelIndex(HMAddressablePlatformConfig?.CurrentConfig, current);
            if (_groupLabels != null && !_groupLabels.IsCurrent(current))
            {
                RememberPreviousGroupOwners(_groupLabels);
            }
            _groupLabels = next;
        }

        /// <summary>按原业务目录加载目录 Label 与所有分片 Label 的并集，包括已迁入热更组的资源。sourceTag 标识编辑器中的加载来源。</summary>
#if UNITY_EDITOR
        public static UniTask<List<T>> LoadAssetsAsyncByGroup<T>(string groupPath, string sourceTag = null) where T : Object
        {
            return LoadTrackedGroupAsync<T>(groupPath, LoadSource.Capture(sourceTag));
        }

        private static async UniTask<List<T>> LoadTrackedGroupAsync<T>(string groupPath, LoadSource source) where T : Object
#else
        public static async UniTask<List<T>> LoadAssetsAsyncByGroup<T>(string groupPath, string sourceTag = null) where T : Object
#endif
        {
            string folder = NormalizePath(groupPath)?.TrimEnd('/');
            if (string.IsNullOrEmpty(folder))
            {
                return new List<T>();
            }
            await EnsureGroupLabelsAsync();
            var keys = _groupLabels.GetGroupKeys(folder);
            if (keys == null)
            {
                return new List<T>();
            }
#if UNITY_EDITOR
            if (HasEditorSettings != null && !HasEditorSettings())
            {
                var paths = GetEditorGroupFiles(folder).Where(path => AssetDatabase.LoadAssetAtPath<T>(path) != null).ToList();
                return await LoadTrackedListAsync<T>(paths, source);
            }
            return await LoadLabelLocationsAsync<T>(keys, folder, source);
#else
            return await LoadLabelLocationsAsync<T>(keys, folder);
#endif
        }

        /// <summary>按原生 Label 的完整名称加载符合类型的资源。传入分片 Label 时只查询该分片。sourceTag 标识编辑器中的加载来源。</summary>
#if UNITY_EDITOR
        public static UniTask<List<T>> LoadAssetsAsyncByLabel<T>(string label, string sourceTag = null) where T : Object
        {
            return LoadTrackedLabelAsync<T>(label, LoadSource.Capture(sourceTag));
        }

        private static async UniTask<List<T>> LoadTrackedLabelAsync<T>(string label, LoadSource source) where T : Object
#else
        public static async UniTask<List<T>> LoadAssetsAsyncByLabel<T>(string label, string sourceTag = null) where T : Object
#endif
        {
            if (string.IsNullOrEmpty(label))
            {
                return new List<T>();
            }
#if UNITY_EDITOR
            if (HasEditorSettings != null && !HasEditorSettings())
            {
                return new List<T>();
            }
#endif
            await EnsureGroupLabelsAsync();
#if UNITY_EDITOR
            return await LoadLabelLocationsAsync<T>(new List<string> { label }, _groupLabels.GetOwner(label), source);
#else
            return await LoadLabelLocationsAsync<T>(new List<string> { label }, _groupLabels.GetOwner(label));
#endif
        }

#if UNITY_EDITOR
        private static async UniTask<List<T>> LoadLabelLocationsAsync<T>(List<string> keys, string folder, LoadSource source) where T : Object
#else
        private static async UniTask<List<T>> LoadLabelLocationsAsync<T>(List<string> keys, string folder) where T : Object
#endif
        {
            // 原生多键 Union 不比较依赖。按实际位置去重，保留不同 Bundle 中内部 ID 相同的成员。
            var locations = _groupLabels.Locate(keys, typeof(T)).GroupBy(GetLocationIdentity).Select(group => group.First());
#if UNITY_EDITOR
            return (await UniTask.WhenAll(locations.Select(location => LoadResourceAtLocationAsync<T>(location, folder, source)))).ToList();
#else
            return (await UniTask.WhenAll(locations.Select(location => LoadResourceAtLocationAsync<T>(location, folder)))).ToList();
#endif
        }

#if UNITY_EDITOR
        private static async UniTask<T> LoadResourceAtLocationAsync<T>(IResourceLocation location, string folder, LoadSource source) where T : UnityEngine.Object
#else
        private static async UniTask<T> LoadResourceAtLocationAsync<T>(IResourceLocation location, string folder) where T : UnityEngine.Object
#endif
        {
            var load = GetOrCreateResourceLoad(location, typeof(T), location.PrimaryKey, out var created);
#if UNITY_EDITOR
            load.RememberSource(source);
#endif
            if (folder != null)
            {
                load.GroupFolder = folder;
            }
            if (created) await LoadResourceAsync<T>(load);
            return await load.Completion.Task as T;
        }

        /// <summary>
        /// 同步判断是否有资源；WebGL 请使用 HasAssetsAsync。
        /// </summary>
        /// <param name="resName"></param>
        /// <returns></returns>
        public static bool HasAssets(string resName)
        {
            resName = NormalizePath(resName);
            if (string.IsNullOrEmpty(resName)) return false;
            RequireSynchronousLoading(nameof(HasAssetsAsync));
#if UNITY_EDITOR
            //编辑器下检查是不是有设置,没有就直接返回,有就真的判断是不是存在资源
            var sett = AssetDatabase.LoadAssetAtPath<Object>(
                "Assets/AddressableAssetsData/AddressableAssetSettings.asset");
            if (sett == null)
            {
                return false;
            }
#endif
            var rs = Addressables.LoadResourceLocationsAsync(resName);

            try
            {
                rs.WaitForCompletion();
                return rs.Status == AsyncOperationStatus.Succeeded && rs.Result != null && rs.Result.Count > 0;
            }
            finally
            {
                if (rs.IsValid()) Addressables.Release(rs);
            }
        }

        /// <summary>异步判断 Catalog 中是否存在资源，可在 WebGL 使用；查询异常会传给调用方。</summary>
        public static async UniTask<bool> HasAssetsAsync(string resName)
        {
            resName = NormalizePath(resName);
            if (string.IsNullOrEmpty(resName)) return false;
#if UNITY_EDITOR
            if (AssetDatabase.LoadAssetAtPath<Object>("Assets/AddressableAssetsData/AddressableAssetSettings.asset") == null)
                return false;
#endif
            var operation = Addressables.LoadResourceLocationsAsync(resName);
            try
            {
                var locations = await operation.ToUniTask();
                return locations != null && locations.Count > 0;
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
            }
        }

        private static async UniTask<List<IResourceLocation>> GetResourceLocationsAsync(string key, Type type = null)
        {
            var operation = Addressables.LoadResourceLocationsAsync(key, type);
            try
            {
                var locations = await operation.ToUniTask();
                return locations.ToList();
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
            }
        }

        /// <summary>
        /// 判断是否有资源
        /// </summary>
        /// <param name="resName"></param>
        /// <returns></returns>
        public static bool HasSceneAssets(string resName)
        {
#if UNITY_EDITOR
            //编辑器下检查是不是有设置,没有就直接返回,有就真的判断是不是存在资源
            var sett = AssetDatabase.LoadAssetAtPath<Object>(
                "Assets/AddressableAssetsData/AddressableAssetSettings.asset");
            if (sett == null)
            {
                return false;
            }
#endif
            //对于场景来说,有AA资源就用aa加载.如果没有设置为AA资源的情况下,只要加入了Build Settings中,并勾选了也可以通过aa加载出来
            //如果没有设置为AA资源,并且也没有勾选,则会报错,没有AA路径-因为默认加入了Build Settings就会在打包时成为AA资源
            return true;
        }

        /// <summary>
        /// 释放指向该对象的所有缓存记录及其句柄。
        /// </summary>
        /// <param name="res"></param>
        /// <returns></returns>
        public static bool ReleaseRes(Object res)
        {
            if (res == null) return false;
            var loads = ResourceLoads.Values.Where(load => load.Resource == res).ToArray();
            var released = false;
            foreach (var load in loads) released |= ReleaseLoadedResource(load);
            return released;
        }

        /// <summary>释放该地址关联的所有位置和类型；正在加载的请求各自在完成后释放，不会重新发起加载。</summary>
        public static async void ReleaseRes(string resNameP)
        {
            var resName = NormalizePath(resNameP);
            if (string.IsNullOrEmpty(resName)) return;
            try
            {
                var loads = ResourceLoads.Values.Where(load => load.Address == resName || load.Aliases?.Contains(resName) == true)
                    .ToArray();
                var resolving = ResolvingLoads.Where(pair => pair.Key.Address == resName)
                    .Select(pair => pair.Value).ToArray();
                var tasks = loads.Select(ReleaseResourceAsync)
                    .Concat(resolving.Select(pending => ReleaseResolvingResourceAsync(pending))).ToArray();
                await UniTask.WhenAll(tasks);
            }
            catch (Exception exception)
            {
                NotifyLoadingFailure(resName, exception);
            }
        }

        private static async UniTask ReleaseResolvingResourceAsync(UniTaskCompletionSource<ResourceLoad> resolving,
            Func<ResourceLoad, bool> matches = null)
        {
            var load = await resolving.Task;
            if (load != null && (matches == null || matches(load))) await ReleaseResourceAsync(load);
        }

        private static async UniTask ReleaseResourceAsync(ResourceLoad load)
        {
            try
            {
                await load.Completion.Task;
                ReleaseLoadedResource(load);
            }
            catch (Exception exception)
            {
                NotifyLoadingFailure(load.RequestAddress, exception);
            }
        }

        private static bool ReleaseLoadedResource(ResourceLoad load)
        {
            // 释放绑定到这一次加载记录，旧请求不能删除相同位置上后来创建的缓存。
            if (!ResourceLoads.TryGetValue(load.Key, out var current) || !ReferenceEquals(current, load)) return false;
            ResourceLoads.Remove(load.Key);
#if UNITY_EDITOR
            load.Sources = null;
#endif
            var handle = load.Handle;
            load.Handle = default;
            if (handle.IsValid()) Addressables.Release(handle);
            return true;
        }

        /// <summary>释放多个资源。</summary>
        public static void ReleaseRes(List<string> resNames)
        {
            foreach (var name in resNames) ReleaseRes(name);
        }

        /// <summary>按业务目录释放直属资源对应的所有加载类型及图集子资源。</summary>
        public static async void ReleaseResGroup(string groupPath)
        {
            try
            {
                string folder = NormalizePath(groupPath)?.TrimEnd('/');
                if (string.IsNullOrEmpty(folder))
                {
                    return;
                }
                await EnsureGroupLabelsAsync();
                var groupKeys = _groupLabels.GetGroupKeys(folder);
                if (groupKeys == null)
                {
                    return;
                }
#if UNITY_EDITOR
                if (HasEditorSettings != null && !HasEditorSettings())
                {
                    ReleaseRes(GetEditorGroupFiles(folder));
                    return;
                }
#endif
                // 目录和所有分片共用本次快照。补查已请求类型，以覆盖只在指定类型下公开的位置。
                var index = _groupLabels;
                var types = ResourceLoads.Keys.Select(key => key.Type)
                    .Concat(ResolvingLoads.Keys.Select(key => key.Type)).Prepend(null).Distinct();
                var keys = types.SelectMany(type => index.Locate(groupKeys, type)).Select(GetLocationIdentity).ToHashSet();
                // Catalog 替换后旧资源位置可能已消失，仍按加载时登记的原目录释放。
                Func<ResourceLoad, bool> matches = load => load.GroupFolder == folder || MatchesResourceGroup(load, keys);
                var loads = ResourceLoads.Values.Where(matches).ToArray();
                var resolving = ResolvingLoads.Values.ToArray();
                var tasks = loads.Select(ReleaseResourceAsync)
                    .Concat(resolving.Select(pending => ReleaseResolvingResourceAsync(pending, matches))).ToArray();
                await UniTask.WhenAll(tasks);
            }
            catch (Exception exception)
            {
                NotifyLoadingFailure(groupPath, exception);
            }
        }

        private static bool MatchesResourceGroup(ResourceLoad load,
            HashSet<(string InternalId, string ProviderId, int DependencyHash)> keys)
        {
            var location = load.Location;
            if (location == null) return false;
            return keys.Contains(GetLocationIdentity(location)) ||
                keys.Contains(GetLocationIdentity(GetGroupMemberLocation(load)));
        }

        private static (string InternalId, string ProviderId, int DependencyHash) GetLocationIdentity(IResourceLocation location)
        {
            return (location.InternalId, location.ProviderId, location.DependencyHashCode);
        }

        private static IResourceLocation GetGroupMemberLocation(ResourceLoad load)
        {
            // 图集子 Sprite 的第一个依赖是图集。普通资源的 Bundle 依赖不能作为目录成员。
            var location = load.Location;
            return location.HasDependencies && Addressables.ResourceManager.GetResourceProvider(load.Key.Type, location) is AtlasSpriteProvider
                ? location.Dependencies[0] : location;
        }

        private static void RememberPreviousGroupOwners(HMGroupLabelIndex previous)
        {
            // 通过 Address 或自定义 Label 加载的资源可能尚无目录记录。只在替换 Catalog 时匹配这些仍存活的旧位置。
            var unowned = ResourceLoads.Values.Where(load => load.GroupFolder == null && load.Location != null)
                .GroupBy(load => GetLocationIdentity(GetGroupMemberLocation(load)))
                .ToDictionary(group => group.Key, group => group.ToArray());
            foreach (var group in previous.Groups)
            {
                if (unowned.Count == 0)
                {
                    break;
                }
                foreach (var location in previous.Locate(group.Value, null))
                {
                    var key = GetLocationIdentity(location);
                    if (unowned.TryGetValue(key, out var loads))
                    {
                        foreach (var load in loads)
                        {
                            load.GroupFolder = group.Key;
                        }
                        unowned.Remove(key);
                    }
                }
            }
        }

        /// <summary>
        /// 异步加载场景，同一地址的并发请求共用一次加载。未激活场景按加载操作完成判断，不等待 isLoaded。
        /// </summary>
        public static async UniTask<Scene> LoadSceneAsync(string sceneName,
            LoadSceneMode loadSceneMode = LoadSceneMode.Single, bool activeteOnLoad = true)
        {
            sceneName = NormalizePath(sceneName);
            if (string.IsNullOrEmpty(sceneName)) throw new ArgumentException("场景地址不能为空。", nameof(sceneName));
            if (UnloadingSceneMap.TryGetValue(sceneName, out var unloading)) await unloading.Task;
            if (LoadingSceneMap.TryGetValue(sceneName, out var pending)) return await pending.Task;
            if (LoadedSceneMap.TryGetValue(sceneName, out var loaded) && loaded.Scene.IsValid()) return loaded.Scene;
            LoadedSceneMap.Remove(sceneName);

            var completion = new UniTaskCompletionSource<Scene>();
            LoadingSceneMap.Add(sceneName, completion);
            return await LoadSceneCoreAsync(sceneName, loadSceneMode, activeteOnLoad, completion);
        }

        private static async UniTask<Scene> LoadSceneCoreAsync(string sceneName, LoadSceneMode mode, bool activate,
            UniTaskCompletionSource<Scene> completion, AsyncOperationHandle<SceneInstance> operation = default)
        {
            Scene result = default;
            Exception failure = null;
            try
            {
#if UNITY_EDITOR
                if (!operation.IsValid() && !HasSceneAssets(sceneName))
                {
                    var editorOperation = SceneManager.LoadSceneAsync(sceneName, mode);
                    if (editorOperation == null) throw new InvalidOperationException("无法加载场景：" + sceneName);
                    await editorOperation.ToUniTask();
                    result = GetSceneByPathOrName(sceneName);
                    if (!result.IsValid()) throw new InvalidOperationException("场景加载结果无效：" + sceneName);
                    LoadedSceneMap[sceneName] = (result, default);
                    Debug.Assert(LoadedSceneMap[sceneName].Scene == result, "编辑器直读场景未登记。");
                }
                else
#endif
                {
                    if (!operation.IsValid()) operation = Addressables.LoadSceneAsync(sceneName, mode, activate);
                    var instance = await operation.ToUniTask();
                    if (!instance.Scene.IsValid()) throw new InvalidOperationException("场景加载结果无效：" + sceneName);
                    LoadedSceneMap[sceneName] = (instance.Scene, instance);
                    result = instance.Scene;
                    operation = default; // 成功句柄交给场景卸载流程释放。
                }
            }
            catch (Exception exception)
            {
                LoadedSceneMap.Remove(sceneName);
                failure = exception;
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
                LoadingSceneMap.Remove(sceneName);
                Debug.Assert(!LoadingSceneMap.ContainsKey(sceneName), "场景加载结束后仍存在加载标记。");
                completion.TrySetResult(result);
            }
            if (failure != null) NotifyLoadingFailure(sceneName, failure);
            return result;
        }

        /// <summary>
        /// 同步取得场景。WebGL 请使用 LoadSceneAsync；其他平台的场景激活仍可能等待下一帧。
        /// </summary>
        public static Scene LoadScene(string sceneName, LoadSceneMode loadSceneMode = LoadSceneMode.Single,
            bool activeteOnLoad = true)
        {
            sceneName = NormalizePath(sceneName);
            if (string.IsNullOrEmpty(sceneName)) throw new ArgumentException("场景地址不能为空。", nameof(sceneName));
            if (LoadingSceneMap.ContainsKey(sceneName) || UnloadingSceneMap.ContainsKey(sceneName))
                throw new InvalidOperationException("场景正在加载或卸载，请使用 LoadSceneAsync：" + sceneName);
            if (LoadedSceneMap.TryGetValue(sceneName, out var loaded) && loaded.Scene.IsValid()) return loaded.Scene;
            RequireSynchronousLoading(nameof(LoadSceneAsync));
            LoadedSceneMap.Remove(sceneName);

            var completion = new UniTaskCompletionSource<Scene>();
            LoadingSceneMap.Add(sceneName, completion);
            AsyncOperationHandle<SceneInstance> operation = default;
            Scene result = default;
            Exception failure = null;
            bool delegated = false;
            try
            {
#if UNITY_EDITOR
                if (!HasSceneAssets(sceneName))
                {
                    result = SceneManager.LoadScene(sceneName, new LoadSceneParameters(loadSceneMode));
                    if (!result.IsValid()) throw new InvalidOperationException("场景加载结果无效：" + sceneName);
                    LoadedSceneMap[sceneName] = (result, default);
                    Debug.Assert(LoadedSceneMap[sceneName].Scene == result, "编辑器直读场景未登记。");
                }
                else
#endif
                {
                    operation = Addressables.LoadSceneAsync(sceneName, loadSceneMode, activeteOnLoad);
                    var instance = operation.WaitForCompletion();
                    if (!operation.IsDone)
                    {
                        // 场景激活可能尚未结束，保留句柄并由异步流程完成清理。
                        if (instance.Scene.IsValid()) LoadedSceneMap[sceneName] = (instance.Scene, instance);
                        delegated = true;
                        LoadSceneCoreAsync(sceneName, loadSceneMode, activeteOnLoad, completion, operation).Forget();
                        operation = default;
                        return instance.Scene;
                    }
                    if (operation.Status != AsyncOperationStatus.Succeeded || !instance.Scene.IsValid())
                        throw operation.OperationException ?? new InvalidOperationException("场景加载结果无效：" + sceneName);
                    LoadedSceneMap[sceneName] = (instance.Scene, instance);
                    result = instance.Scene;
                    operation = default;
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
                if (!delegated)
                {
                    LoadingSceneMap.Remove(sceneName);
                    completion.TrySetResult(result);
                }
            }
            if (failure != null) NotifyLoadingFailure(sceneName, failure);
            return result;
        }

        /// <summary>
        /// 显式激活已加载的场景，同一地址的并发请求共用一次激活；失败会传给调用方。
        /// </summary>
        public static async UniTask ActivateSceneAsync(string scenePath)
        {
            scenePath = NormalizePath(scenePath);
            if (string.IsNullOrEmpty(scenePath)) throw new ArgumentException("场景地址不能为空。", nameof(scenePath));
            if (LoadingSceneMap.TryGetValue(scenePath, out var loading)) await loading.Task;
            if (UnloadingSceneMap.ContainsKey(scenePath))
                throw new InvalidOperationException("场景正在卸载，不能激活：" + scenePath);
            if (ActivatingSceneMap.TryGetValue(scenePath, out var pending))
            {
                await pending.Task;
                return;
            }
            if (!LoadedSceneMap.TryGetValue(scenePath, out var instance) || !instance.Scene.IsValid())
                throw new InvalidOperationException("场景尚未加载或已经失效，不能激活：" + scenePath);
            if (instance.Scene.isLoaded) return;

            var completion = new UniTaskCompletionSource();
            ActivatingSceneMap.Add(scenePath, completion);
            Exception failure = null;
            try
            {
#if UNITY_EDITOR
                if (!instance.AddressableInstance.Scene.IsValid())
                {
                    // SceneManager.LoadScene 返回句柄后，Unity 仍可能在下一帧完成自动激活。
                    await UniTask.WaitUntil(() => !instance.Scene.IsValid() || instance.Scene.isLoaded);
                }
                else
#endif
                {
                    var operation = instance.AddressableInstance.ActivateAsync();
                    if (operation == null) throw new InvalidOperationException("场景未返回有效的激活操作：" + scenePath);
                    await operation.ToUniTask();
                }
                if (!instance.Scene.IsValid() || !instance.Scene.isLoaded)
                    throw new InvalidOperationException("场景激活后仍未加载完成：" + scenePath);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                ActivatingSceneMap.Remove(scenePath);
                Debug.Assert(!ActivatingSceneMap.ContainsKey(scenePath), "场景激活结束后仍存在激活标记。");
                if (failure == null) completion.TrySetResult();
                else completion.TrySetException(failure);
            }
            await completion.Task;
        }

        /// <summary>按实际 Scene 激活已保存的 SceneInstance，不依赖场景短名称。</summary>
        public static async UniTask ActivateSceneAsync(Scene scene)
        {
            if (!scene.IsValid()) throw new ArgumentException("场景无效，不能激活。", nameof(scene));
            var entry = LoadedSceneMap.FirstOrDefault(pair => pair.Value.Scene == scene);
            if (entry.Key == null) throw new InvalidOperationException("场景未由 HMAddressableManager 加载，不能激活：" + scene.path);
            await ActivateSceneAsync(entry.Key);
        }

        /// <summary>
        /// 按加载地址卸载，并发卸载共用同一次操作；失败会传给调用方。未激活、正在激活或最后一个已加载场景会被拒绝卸载。
        /// </summary>
        public static async UniTask UnloadSceneAsync(string scenePath)
        {
            scenePath = NormalizePath(scenePath);
            if (string.IsNullOrEmpty(scenePath)) return;
            if (LoadingSceneMap.TryGetValue(scenePath, out var loading)) await loading.Task;
            if (UnloadingSceneMap.TryGetValue(scenePath, out var pending))
            {
                await pending.Task;
                return;
            }
            if (!LoadedSceneMap.TryGetValue(scenePath, out var instance)) return;
            if (!instance.Scene.IsValid())
            {
                LoadedSceneMap.Remove(scenePath);
                return;
            }

            var completion = new UniTaskCompletionSource();
            UnloadingSceneMap.Add(scenePath, completion);
            AsyncOperationHandle<SceneInstance> operation = default;
            Exception failure = null;
            try
            {
                if (ActivatingSceneMap.ContainsKey(scenePath))
                    throw new InvalidOperationException("场景正在激活，请等待 ActivateSceneAsync 完成后再卸载：" + scenePath);
                if (!instance.Scene.isLoaded)
                    throw new InvalidOperationException("场景尚未激活，不能直接卸载：" + scenePath);
                if (!HasOtherLoadedScene(instance.Scene))
                    throw new InvalidOperationException("不能卸载最后一个已加载场景，请先加载其他场景：" + scenePath);
#if UNITY_EDITOR
                if (!instance.AddressableInstance.Scene.IsValid())
                {
                    var editorOperation = SceneManager.UnloadSceneAsync(instance.Scene, UnloadSceneOptions.UnloadAllEmbeddedSceneObjects);
                    if (editorOperation == null) throw new InvalidOperationException("无法卸载编辑器直读场景：" + scenePath);
                    await editorOperation.ToUniTask();
                }
                else
#endif
                {
                    operation = Addressables.UnloadSceneAsync(instance.AddressableInstance, UnloadSceneOptions.UnloadAllEmbeddedSceneObjects, false);
                    await operation.ToUniTask();
                }
                if (instance.Scene.IsValid() && instance.Scene.isLoaded)
                    throw new InvalidOperationException("场景卸载操作结束，但场景仍处于已加载状态：" + scenePath);
                LoadedSceneMap.Remove(scenePath);
                Debug.Assert(!LoadedSceneMap.ContainsKey(scenePath), "场景卸载成功后仍存在场景记录。");
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                // SceneProvider 会释放加载句柄，此处只释放卸载操作。
                if (operation.IsValid()) Addressables.Release(operation);
                UnloadingSceneMap.Remove(scenePath);
                if (failure == null) completion.TrySetResult();
                else completion.TrySetException(failure);
            }
            await completion.Task;
        }

        private static bool HasOtherLoadedScene(Scene targetScene)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.IsValid() || !scene.isLoaded || scene == targetScene) continue;
                // 已开始卸载的场景不能作为另一个并发卸载请求的保留场景。
                if (LoadedSceneMap.Any(pair => pair.Value.Scene == scene && UnloadingSceneMap.ContainsKey(pair.Key))) continue;
                return true;
            }
            return false;
        }

        /// <summary>按实际 Scene 匹配保存的 SceneInstance，不依赖场景短名称。</summary>
        public static async UniTask UnloadSceneAsync(Scene scene)
        {
            if (!scene.IsValid()) return;
            var entry = LoadedSceneMap.FirstOrDefault(pair => pair.Value.Scene == scene);
            if (entry.Key != null) await UnloadSceneAsync(entry.Key);
        }

#if UNITY_EDITOR
        private static Scene GetSceneByPathOrName(string path)
        {
            var scene = SceneManager.GetSceneByPath(path);
            return scene.IsValid() ? scene : SceneManager.GetSceneByName(Path.GetFileNameWithoutExtension(path));
        }
#endif



        #region ============================资源更新相关==================================================================

        /// <summary>
        /// 设置是否需要额外的Debug信息
        /// </summary>
        public static bool BeOtherDebug = true;

        /// <summary>
        /// 整体更新的状态
        /// </summary>
        private static AsyncOperationStatus _updateStatus = AsyncOperationStatus.Succeeded;

        /// <summary>
        /// 整体更新的信息
        /// </summary>
        private static string _resultMessage;

        private static float _progressValue;
        private static long _totalDownloadSize;
        private static UpdateStatusCode _updateStatusCode;

        /// <summary>
        /// 整体更新的回调
        /// </summary>
        private static UnityAction<AsyncOperationStatus, float, string, UpdateStatusCode> _updateCb;


        private static List<string> _needUpdateCatalogs;
        static readonly List<object> NeedUpdateKeys = new List<object>();

        private static bool _isUpdating;

        /// <summary>
        /// 更新所有资源，通过本次回调报告进度和最终结果。
        /// </summary>
        /// <param name="updateCb">本次更新的回调。传入 null 将无法取得结果，不能据此判断更新成功。</param>
        /// <returns>等待本次调用结束的任务。正常返回不代表更新成功，必须检查本次最终回调状态是否为 Succeeded。</returns>
        /// <exception cref="InvalidOperationException">已有更新尚未结束时拒绝重复调用，且不会通知第二次调用的回调。</exception>
        /// <remarks>
        /// 回调应只记录状态或更新 UI，不要在最终回调中重试。等待本次调用结束后，成功才继续业务，失败由用户手动再次触发。
        /// 回调请使用同步方法；插件只隔离同步回调直接抛出的异常，不处理 async void 回调异常。
        /// </remarks>
        public static async UniTask UpdateAddressablesAllAssets(
            UnityAction<AsyncOperationStatus, float, string, UpdateStatusCode> updateCb)
        {
            if (_isUpdating)
                throw new InvalidOperationException("正在更新所有资源，请等待当前更新结束后再调用。");

            _isUpdating = true;
            _updateCb = updateCb;
            _updateStatus = AsyncOperationStatus.None;
            _updateStatusCode = UpdateStatusCode.CHECKING_RESOURCE_LIST;
            _resultMessage = string.Empty;
            _progressValue = 0;
            _totalDownloadSize = 0;
            _needUpdateCatalogs = null;
            NeedUpdateKeys.Clear();
            try
            {
                await EnsureGroupLabelsAsync();
#if UNITY_EDITOR
                _updateStatus = AsyncOperationStatus.Succeeded;
                _updateStatusCode = UpdateStatusCode.NO_UPDATES_NEEDED;
#else
                var platformConfig = HMAddressablePlatformConfig;
                var config = platformConfig == null ? null : platformConfig.CurrentConfig;
                if (config == null) throw new InvalidOperationException("缺少当前平台的 HMAddressables 配置，不能检查热更。");
                if (config.BeSkipUpdateCheck)
                {
                    _updateStatus = AsyncOperationStatus.Succeeded;
                    _updateStatusCode = UpdateStatusCode.NO_UPDATES_NEEDED;
                }
                else
                {
                    await UpdateWork();
                }
#endif
                if (_updateStatus == AsyncOperationStatus.Succeeded)
                {
                    _progressValue = 1;
                    PlayerPrefs.SetString(PrefsName, string.Empty);
                }
            }
            catch (Exception exception)
            {
                _updateStatus = AsyncOperationStatus.Failed;
                _resultMessage = exception.Message;
                switch (_updateStatusCode)
                {
                    case UpdateStatusCode.CHECKING_CONTENT_OF_UPDATING_RESOURCES:
                        _updateStatusCode = UpdateStatusCode.ERROR_UPDATING_RESOURCE_LIST;
                        break;
                    case UpdateStatusCode.GETTING_TOTAL_SIZE_OF_RESOURCE_FILES:
                        _updateStatusCode = UpdateStatusCode.ERROR_GETTING_RESOURCE_FILE_SIZE;
                        break;
                    case UpdateStatusCode.DOWNLOADING_RESOURCES:
                        _updateStatusCode = UpdateStatusCode.ERROR_DOWNLOADING_RESOURCES;
                        break;
                    default:
                        _updateStatusCode = UpdateStatusCode.ERROR_CHECKING_RESOURCE_LIST;
                        break;
                }
                Debug.LogException(exception);
            }
            finally
            {
                try
                {
                    DispatchUpdateCallback();
                }
                finally
                {
                    _updateCb = null;
                    _needUpdateCatalogs = null;
                    NeedUpdateKeys.Clear();
                    _isUpdating = false;
                    Debug.Assert(_updateStatus != AsyncOperationStatus.None, "资源更新结束后仍处于更新中。");
                }
            }
        }

        private static async UniTask UpdateWork()
        {
            await CheckUpdateMainCatalog();
            await CheckNeedUpdateRecourceLocators();
            if (_updateStatus != AsyncOperationStatus.None) return;
            await CheckNeedDownloadSize();
            if (_updateStatus != AsyncOperationStatus.None) return;
            await DownLoadAssets();
        }

        private static async UniTask CheckUpdateMainCatalog()
        {
            _updateStatusCode = UpdateStatusCode.CHECKING_RESOURCE_LIST;
            var operation = Addressables.CheckForCatalogUpdates(false);
            try
            {
                while (!operation.IsDone)
                {
                    DispatchUpdateCallback();
                    await UniTask.NextFrame();
                }
                if (operation.Status != AsyncOperationStatus.Succeeded)
                    throw operation.OperationException ?? new InvalidOperationException("检查 Catalog 更新失败。");
                _needUpdateCatalogs = operation.Result == null ? new List<string>() : operation.Result.Distinct().ToList();
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
            }
        }

        private static async UniTask CheckNeedUpdateRecourceLocators()
        {
            _updateStatusCode = UpdateStatusCode.CHECKING_CONTENT_OF_UPDATING_RESOURCES;
            if (_needUpdateCatalogs != null && _needUpdateCatalogs.Count > 0)
            {
                var changing = new UniTaskCompletionSource();
                _catalogChanging = changing;
                AsyncOperationHandle<List<IResourceLocator>> operation = default;
                try
                {
                    // 让已发出的单资源请求先登记旧位置；此后新请求等待索引切换，旧句柄仍可按原目录释放。
                    if (ResolvingLoads.Count > 0)
                    {
                        await UniTask.WhenAll(ResolvingLoads.Values.Select(request => request.Task).ToArray());
                    }
                    operation = Addressables.UpdateCatalogs(_needUpdateCatalogs, false);
                    while (!operation.IsDone)
                    {
                        DispatchUpdateCallback();
                        await UniTask.NextFrame();
                    }
                    if (operation.Status != AsyncOperationStatus.Succeeded)
                        throw operation.OperationException ?? new InvalidOperationException("更新 Catalog 失败。");
                    RebuildGroupLabels();
                }
                finally
                {
                    _catalogChanging = null;
                    try
                    {
                        if (operation.IsValid()) Addressables.Release(operation);
                    }
                    finally
                    {
                        changing.TrySetResult();
                    }
                }
            }

            // Catalog 已更新但资源下载中断时，下次仍须检查当前 Catalog 中缺少的资源。
            var keys = new HashSet<object>();
            foreach (var locator in Addressables.ResourceLocators)
            {
                var locatorKeys = locator.Keys;
                if (locatorKeys == null) continue;
                foreach (var key in locatorKeys)
                {
                    if (key != null) keys.Add(key);
                }
            }
            NeedUpdateKeys.Clear();
            NeedUpdateKeys.AddRange(keys);
            if (NeedUpdateKeys.Count == 0)
            {
                _updateStatus = AsyncOperationStatus.Succeeded;
                _updateStatusCode = UpdateStatusCode.NO_UPDATES_NEEDED;
            }
        }

        private static async UniTask CheckNeedDownloadSize()
        {
            _updateStatusCode = UpdateStatusCode.GETTING_TOTAL_SIZE_OF_RESOURCE_FILES;
            var operation = Addressables.GetDownloadSizeAsync(NeedUpdateKeys);
            try
            {
                while (!operation.IsDone)
                {
                    DispatchUpdateCallback();
                    await UniTask.NextFrame();
                }
                if (operation.Status != AsyncOperationStatus.Succeeded)
                    throw operation.OperationException ?? new InvalidOperationException("获取资源下载大小失败。");
                _totalDownloadSize = operation.Result;
                if (_totalDownloadSize <= 0)
                {
                    _updateStatus = AsyncOperationStatus.Succeeded;
                    _resultMessage = "0";
                    _updateStatusCode = UpdateStatusCode.DETECTED_SIZE_OF_RESOURCES_TO_DOWNLOAD;
                }
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
            }
        }

        private static async UniTask DownLoadAssets()
        {
            _updateStatusCode = UpdateStatusCode.DOWNLOADING_RESOURCES;
            var operation = Addressables.DownloadDependenciesAsync(NeedUpdateKeys, Addressables.MergeMode.Union, false);
            try
            {
                while (!operation.IsDone)
                {
                    var download = operation.GetDownloadStatus();
                    _progressValue = download.Percent;
                    _resultMessage = $"{download.DownloadedBytes}/{_totalDownloadSize}";
                    DispatchUpdateCallback();
                    await UniTask.NextFrame();
                }
                if (operation.Status != AsyncOperationStatus.Succeeded)
                    throw operation.OperationException ?? new InvalidOperationException("下载更新资源失败。");
                _updateStatus = AsyncOperationStatus.Succeeded;
                _resultMessage = string.Empty;
                _updateStatusCode = UpdateStatusCode.FINISHED_DOWNLOADING_RESOURCES;
            }
            finally
            {
                if (operation.IsValid()) Addressables.Release(operation);
            }
        }

        private static void DispatchUpdateCallback()
        {
            var callbacks = _updateCb;
            if (callbacks == null) return;
            foreach (UnityAction<AsyncOperationStatus, float, string, UpdateStatusCode> callback in callbacks.GetInvocationList())
            {
                try { callback(_updateStatus, _progressValue, _resultMessage, _updateStatusCode); }
                catch (Exception exception) { Debug.LogException(exception); }
            }
        }


        public static string ListToStr(List<string> listStr)
        {
            if (listStr.Count <= 0)
            {
                return "";
            }

            StringBuilder a = new StringBuilder();
            a.Append(listStr[0]);
            for (int i = 1; i < listStr.Count; i++)
            {
                a.Append("|");
                a.Append(listStr[i]);
            }

            return a.ToString();
        }

        public static List<string> StrToList(string str)
        {
            if (string.IsNullOrEmpty(str)) return new List<string>();
            var listStr = str.Split('|');
            return listStr.ToList();
        }

        #endregion

        /// <summary>清理之前版本的缓存资源</summary>
        public static void ClearLastVerCacheRes()
        {
            var key = $"HMAddressableResVer{Application.version}";
            if (PlayerPrefs.GetInt(key, 0) != 1)
            {
                var path = HMAA_AssetBundleResource.GetEncryptedCachePath();
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true); //删除目录
                    Debug.Log("删除之前的资源缓存");
                }

                PlayerPrefs.SetInt(key, 1);
            }
        }

        /// <summary>
        /// 下载一些资源到本地缓存,但不加载,如果已经下载过则不会重复下载
        /// 整个组的资源都会下载
        /// 所有地址必须有效；输入列表会在等待前复制，失败仍通过返回消息报告。
        /// </summary>
        /// <param name="assetsNames"></param>
        /// <param name="progressCb"></param>
        /// <returns></returns>
        public static async UniTask<(List<string> assetsNames, string message)> DownloadAssetsToLocal(
            List<string> assetsNames, UnityAction<long, long, float> progressCb = null)
        {
            AsyncOperationHandle downloadOp = default;
            try
            {
                if (assetsNames == null) throw new ArgumentNullException(nameof(assetsNames), "下载资源列表不能为空。");
                if (assetsNames.Count == 0) throw new ArgumentException("下载资源列表不能是空列表。", nameof(assetsNames));
                assetsNames = new List<string>(assetsNames);
                foreach (var assetName in assetsNames)
                {
                    if (string.IsNullOrWhiteSpace(assetName))
                        throw new ArgumentException("下载资源列表中存在空地址。", nameof(assetsNames));
                    var locationsOp = Addressables.LoadResourceLocationsAsync(assetName);
                    try
                    {
                        var locations = await locationsOp.ToUniTask();
                        if (locations == null || locations.Count == 0)
                            throw new InvalidOperationException("找不到需要下载的资源地址：" + assetName);
                    }
                    finally
                    {
                        if (locationsOp.IsValid()) Addressables.Release(locationsOp);
                    }
                }
                Debug.Assert(assetsNames.All(name => !string.IsNullOrWhiteSpace(name)), "下载前必须校验所有资源地址。");
                downloadOp = Addressables.DownloadDependenciesAsync(assetsNames, Addressables.MergeMode.Union, false);
                while (!downloadOp.IsDone)
                {
                    var download = downloadOp.GetDownloadStatus();
                    try { progressCb?.Invoke(download.DownloadedBytes, download.TotalBytes, download.Percent); }
                    catch (Exception callbackException) { Debug.LogException(callbackException); }
                    await UniTask.DelayFrame(10);
                }
                if (downloadOp.Status != AsyncOperationStatus.Succeeded)
                    throw downloadOp.OperationException ?? new InvalidOperationException("下载资源组失败。");
                return (assetsNames, "Succeeded");
            }
            catch (Exception exception)
            {
                Debug.LogError("下载资源组失败：" + exception.Message);
                return (assetsNames, "Download Failed:" + exception.Message);
            }
            finally
            {
                if (downloadOp.IsValid()) Addressables.Release(downloadOp);
            }
        }
    }
}
