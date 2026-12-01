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
using UnityEngine;

namespace HM
{
    /// <summary>在编辑器中记录普通资源的加载来源，并提供当前缓存的只读快照。</summary>
    public static partial class HMAddressableManager
    {
        /// <summary>保存一次调用的业务标签、直接调用点和当时可见的调用链。</summary>
        internal readonly struct LoadSource : IEquatable<LoadSource>
        {
            internal readonly string Tag;
            internal readonly string Caller;
            internal readonly string FirstFrame;
            internal readonly string CallChain;

            private LoadSource(string tag, string caller, string firstFrame, string callChain)
            {
                Tag = tag;
                Caller = caller;
                FirstFrame = firstFrame;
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
                        if (caller == null)
                        {
                            var file = frame.GetFileName();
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
                    // 界面的接口标题取显示顺序中的第一帧，Caller 单独保留直接调用点及行号。
                    return new LoadSource(tag, caller ?? "未知调用点", methods.FirstOrDefault(), string.Join(" -> ", methods));
                }
                catch (Exception)
                {
                    // 某些动态方法没有可读的调试元数据，保留标签并继续正常加载。
                    return new LoadSource(tag, "无法读取调用栈", null, string.Empty);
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

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEditorLoadSources()
        {
            // 关闭 Domain Reload 时，上一轮 Play Mode 的调用来源不能带入本轮。
            foreach (var load in ResourceLoads.Values)
            {
                load.Sources = null;
            }
        }

        internal static (string Name, string Address, string AssetType, int InstanceId, string InternalId,
            LoadSource[] Sources)[] GetEditorLoadedResources()
        {
            // 窗口通过实例 ID 和目录中的资源标识定位工程文件，快照不持有资源对象或句柄。
            return ResourceLoads.Values.Where(load => load.Resource != null && load.Completion.Task.Status == UniTaskStatus.Succeeded)
                .Select(load => (Name: load.Resource.name, Address: load.Address, AssetType: load.Resource.GetType().Name,
                    InstanceId: load.Resource.GetInstanceID(), InternalId: load.Location?.InternalId,
                    Sources: load.Sources?.OrderBy(source => source.Caller, StringComparer.Ordinal)
                        .ThenBy(source => source.Tag, StringComparer.Ordinal)
                        .ThenBy(source => source.CallChain, StringComparer.Ordinal).ToArray() ?? Array.Empty<LoadSource>()))
                .ToArray();
        }
    }
}
#endif
