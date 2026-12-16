#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Cysharp.Threading.Tasks;
using Cysharp.Threading.Tasks.CompilerServices;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
#if UNITY_6000_3_OR_NEWER
using ResourceObjectId = UnityEngine.EntityId;
#else
using ResourceObjectId = System.Int32;
#endif

namespace HM
{
    /// <summary>记录普通资源的加载来源，供编辑器窗口和快照共用。</summary>
    public static partial class HMAddressableManager
    {
        /// <summary>保存一次调用的业务标签、直接调用点和当时可见的调用链。</summary>
        internal readonly struct LoadSource : IEquatable<LoadSource>
        {
            private const string FrameSeparator = " -> ";
            internal readonly string Tag;
            internal readonly string Caller;
            internal readonly string InterfaceMethod;
            internal readonly int InterfaceStart;
            internal readonly string CallChain;

            private LoadSource(string tag, string caller, string interfaceMethod, int interfaceStart, string callChain)
            {
                Tag = tag;
                Caller = caller;
                InterfaceMethod = interfaceMethod;
                InterfaceStart = interfaceStart;
                CallChain = callChain;
            }

            [ThreadStatic] private static LoadSource? _forwardedSource;

            // 子加载在第一个 await 前取走来源。任务返回后立即还原，其他并发请求各自保留自己的来源。
            internal UniTask<T> StartChild<T>(Func<UniTask<T>> start)
            {
                var previous = _forwardedSource;
                _forwardedSource = this;
                try { return start(); }
                finally { _forwardedSource = previous; }
            }

            internal static LoadSource TakeForwarded()
            {
                var source = _forwardedSource.GetValueOrDefault();
                _forwardedSource = null;
                return source;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static LoadSource Capture(string tag)
            {
                if (_forwardedSource.HasValue)
                {
                    return TakeForwarded();
                }
                if (!Application.isPlaying)
                {
                    return default;
                }

                // 在首次等待前采集。先还原 async 方法名，再跳过加载入口及其 UniTask 启动帧。
                tag = tag ?? string.Empty;
                try
                {
                    var frames = new StackTrace(1, true).GetFrames();
                    var methods = new List<string>();
                    string caller = null;
                    string interfaceMethod = null;
                    int interfaceStart = -1;
                    var sourceFiles = GetInterfaceSourceFiles();
                    foreach (var frame in frames ?? Array.Empty<StackFrame>())
                    {
                        var method = frame.GetMethod();
                        if (method == null)
                        {
                            continue;
                        }
                        method = GetOriginalMethod(method);
                        var type = method.DeclaringType;
                        if (type != null && type.IsGenericType)
                        {
                            type = type.GetGenericTypeDefinition();
                        }
                        if (caller == null && (type == typeof(HMAddressableManager) ||
                            (type == typeof(AsyncUniTaskMethodBuilder<>) && method.Name == "Start")))
                        {
                            continue;
                        }
                        var name = type == null ? method.Name : $"{type.FullName}.{method.Name}";
                        var file = frame.GetFileName();
                        // StackTrace 从加载点向外遍历，最后一个匹配项就是界面从左往右的第一个业务方法。
                        if (!string.IsNullOrEmpty(file) &&
                            sourceFiles.TryGetValue(ProjectRelativeSourcePath(file), out var assemblyName) &&
                            assemblyName == method.Module.Assembly.GetName().Name)
                        {
                            interfaceMethod = name;
                            interfaceStart = 0;
                        }
                        else if (interfaceStart >= 0)
                        {
                            // 反转后，外层帧和分隔符排在接口之前。记录字符位置可区分堆栈中的同名方法。
                            interfaceStart += name.Length + FrameSeparator.Length;
                        }
                        if (caller == null)
                        {
                            var line = frame.GetFileLineNumber();
                            caller = name;
                            if (!string.IsNullOrEmpty(file) && line > 0)
                            {
                                caller = $"{name} ({Path.GetFileName(file)}:{line})";
                            }
                            else if (frame.GetILOffset() >= 0)
                            {
                                caller = $"{name} (IL_{frame.GetILOffset():X4})";
                            }
                        }
                        methods.Add(name);
                    }
                    methods.Reverse();
                    return new LoadSource(tag, caller ?? "未知调用点", interfaceMethod, interfaceStart,
                        string.Join(FrameSeparator, methods));
                }
                catch (Exception)
                {
                    // 某些动态方法没有可读的调试元数据，保留标签并继续正常加载。
                    return new LoadSource(tag, "无法读取调用栈", null, -1, string.Empty);
                }
            }

            private static MethodBase GetOriginalMethod(MethodBase method)
            {
                var stateType = method.DeclaringType;
                if (method.Name != "MoveNext" || stateType?.DeclaringType == null ||
                    !typeof(IAsyncStateMachine).IsAssignableFrom(stateType))
                {
                    return method;
                }

                // 泛型 async 方法的栈帧可能是封闭类型，而特性中保存的是泛型定义。
                var definition = stateType.IsGenericType ? stateType.GetGenericTypeDefinition() : stateType;
                if (!AsyncMethods.TryGetValue(definition, out var original))
                {
                    const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
                        BindingFlags.Instance | BindingFlags.Static;
                    original = definition.DeclaringType.GetMethods(flags).FirstOrDefault(candidate =>
                    {
                        var declared = candidate.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
                        return (declared?.IsGenericType == true ? declared.GetGenericTypeDefinition() : declared) == definition;
                    });
                    AsyncMethods.Add(definition, original);
                }
                return original ?? method;
            }

            private static readonly Dictionary<Type, MethodInfo> AsyncMethods = new Dictionary<Type, MethodInfo>();

            /// <summary>按标签、直接调用点和调用链判断两次加载是否来自同一处。</summary>
            public bool Equals(LoadSource other)
            {
                return Tag == other.Tag && Caller == other.Caller && CallChain == other.CallChain;
            }

            /// <summary>判断指定对象是否记录了相同的调用来源。</summary>
            public override bool Equals(object obj) => obj is LoadSource other && Equals(other);

            /// <summary>取得调用来源去重所用的哈希值。</summary>
            public override int GetHashCode() => (Tag, Caller, CallChain).GetHashCode();
        }

        private static Func<string, string, bool> _interfaceSourceFilter;
        private static Dictionary<string, string> _interfaceSourceFiles;
        private static string _projectRoot;
        private static readonly StringComparison SourcePathComparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>设置编辑器接口标题的源码范围，建议在进入播放前调用。传 null 恢复默认的 Assets 目录。</summary>
        /// <param name="filter">接收 Unity 程序集名和脚本路径，返回该文件是否可作为接口来源。</param>
        public static void SetEditorInterfaceSourceFilter(Func<string, string, bool> filter)
        {
            _interfaceSourceFilter = filter;
            _interfaceSourceFiles = null;
        }

        private static string ProjectRelativeSourcePath(string path)
        {
            path = NormalizePath(path);
            if (path.StartsWith(_projectRoot, SourcePathComparison)) path = path.Substring(_projectRoot.Length);
            // Unity 的调试符号可能把同一个文件记为 ./Assets/... 或 ./Library/PackageCache/...。
            return path.StartsWith("./", StringComparison.Ordinal) ? path.Substring(2) : path;
        }

        private static Dictionary<string, string> GetInterfaceSourceFiles()
        {
            if (_interfaceSourceFiles != null) return _interfaceSourceFiles;

            _projectRoot = NormalizePath(Path.GetDirectoryName(Application.dataPath)) + "/";
            var files = new Dictionary<string, string>(Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            try
            {
                string managerAssembly = typeof(HMAddressableManager).Assembly.GetName().Name;
                foreach (var assembly in CompilationPipeline.GetAssemblies(AssembliesType.Editor))
                {
                    if (assembly.name == managerAssembly) continue;
                    foreach (var sourceFile in assembly.sourceFiles)
                    {
                        string path = ProjectRelativeSourcePath(sourceFile);
                        if (!path.EndsWith(".cs", SourcePathComparison)) continue;
                        bool inAssets = path.StartsWith("Assets/", SourcePathComparison);
                        if (_interfaceSourceFilter == null && !inAssets) continue;
                        string logical = path;
                        if (!inAssets && !path.StartsWith("Packages/", StringComparison.Ordinal))
                        {
                            string packagePath = FileUtil.GetLogicalPath(path);
                            if (!string.IsNullOrEmpty(packagePath)) logical = ProjectRelativeSourcePath(packagePath);
                        }
                        if (_interfaceSourceFilter != null && !_interfaceSourceFilter(assembly.name, logical)) continue;

                        files[path] = assembly.name;
                        // 调试符号和编译清单可能分别使用包的逻辑路径与磁盘路径。
                        if (logical.StartsWith("Packages/", StringComparison.Ordinal))
                        {
                            files[logical] = assembly.name;
                            string physical = FileUtil.GetPhysicalPath(logical);
                            if (!string.IsNullOrEmpty(physical)) files[ProjectRelativeSourcePath(physical)] = assembly.name;
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                files.Clear();
                UnityEngine.Debug.LogWarning($"无法读取接口源码范围，将使用加载标签或缺省标题。{exception.Message}");
            }
            return _interfaceSourceFiles = files;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEditorLoadSources()
        {
            // 关闭 Domain Reload 时保留缓存和记录编号，只重置播放会话和调用来源。
            BeginEditorSnapshotSession();
            foreach (var load in ResourceLoads.Values)
            {
                load.Sources = null;
            }
        }

        internal static (string Name, string Address, string AssetType, ResourceObjectId ObjectId, string InternalId,
            LoadSource[] Sources)[] GetEditorLoadedResources()
        {
            // 窗口只保留定位工程文件和显示调用来源需要的数据。
            return CollectEditorLoadedResources(out _)
                .Select(load => (Name: load.Resource.name, Address: load.Address, AssetType: load.Resource.GetType().Name,
                    ObjectId: GetEditorObjectId(load.Resource), InternalId: load.Location?.InternalId,
                    Sources: load.GetOrderedSources().ToArray()))
                .ToArray();
        }

        private static List<ResourceLoad> CollectEditorLoadedResources(out int loadingCount)
        {
            // 只遍历普通资源缓存。多个解析请求可能共用同一条记录，不能再累加 ResolvingLoads。
            loadingCount = 0;
            var loaded = new List<ResourceLoad>(ResourceLoads.Count);
            foreach (var load in ResourceLoads.Values)
            {
                var status = load.Completion.Task.Status;
                if (status == UniTaskStatus.Pending)
                {
                    loadingCount++;
                }
                else if (status == UniTaskStatus.Succeeded && load.Resource != null)
                {
                    loaded.Add(load);
                }
            }
            return loaded;
        }

        private static ResourceObjectId GetEditorObjectId(UnityEngine.Object resource)
        {
#if UNITY_6000_3_OR_NEWER
            return resource.GetEntityId();
#else
            return resource.GetInstanceID();
#endif
        }
    }
}
#endif
