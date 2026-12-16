#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor.Compilation;
using UnityEditor.PackageManager;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HM
{
    /// <summary>在编辑器播放时按需采集普通资源缓存，并将一次采集写入独立的 JSON 文件。</summary>
    public static partial class HMAddressableManager
    {
        // 编号与静态 ResourceLoads 同寿命，关闭 Domain Reload 时不可随播放会话归零。
        private static long _lastEditorLoadId;
        private static string _editorSnapshotSessionId;
        private static long _editorSnapshotSequence;
        private static string _editorHmaaVersion;

        internal static string EditorSnapshotRoot => Path.GetFullPath(
            Path.Combine(Application.dataPath, "..", "Logs", "HMAA", "Snapshots"));

        private static void BeginEditorSnapshotSession()
        {
            string start = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            _editorSnapshotSessionId = $"{start}_{Guid.NewGuid():N}";
            _editorSnapshotSequence = 0;
            // 只在本轮第一次采集时查询版本，避免每次采集都读取源仓库的包清单。
            _editorHmaaVersion = null;
        }

        /// <summary>在 Unity 主线程采集当前完整的已加载资源清单，不创建文件，也不等待加载完成。</summary>
        /// <param name="snapshotName">快照名称。传入 null、空串或空白时使用活动场景名和时间。</param>
        /// <returns>由调用方持有的独立数据，后续加载和释放不会改变这份快照。</returns>
        /// <exception cref="InvalidOperationException">调用时不在 Unity 主线程或编辑器未播放。</exception>
        public static HMResourceSnapshot CaptureEditorSnapshot(string snapshotName)
        {
            if (!PlayerLoopHelper.IsMainThread)
            {
                throw new InvalidOperationException("请在 Unity 主线程采集 HMAA 资源快照。");
            }
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException("请进入编辑器播放模式后再采集 HMAA 资源快照。");
            }

            // 播放中重载脚本可能清空静态字段，此时缓存也已重建，不能沿用旧会话的编号。
            if (_editorSnapshotSessionId == null)
            {
                BeginEditorSnapshotSession();
            }
            var now = DateTimeOffset.Now;
            if (string.IsNullOrWhiteSpace(snapshotName))
            {
                string scene = SceneManager.GetActiveScene().name;
                snapshotName = (string.IsNullOrEmpty(scene) ? "未命名场景" : scene) + "_" +
                    now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            }

            var snapshot = new HMResourceSnapshot
            {
                SessionId = _editorSnapshotSessionId,
                Sequence = ++_editorSnapshotSequence,
                SnapshotName = snapshotName,
                ProjectName = Application.productName,
                GameVersion = Application.version,
                HMAAVersion = _editorHmaaVersion ??= GetEditorHmaaVersion(),
                CaptureTime = now.ToString("O", CultureInfo.InvariantCulture),
                RunTime = Time.unscaledTimeAsDouble,
                FrameCount = Time.frameCount
            };

            // 按记录排序后再分配来源编号。同一地址的不同缓存记录都要保留。
            var sourceIds = new Dictionary<LoadSource, int>();
            var sourceTable = new List<HMResourceSnapshotSource>();
            snapshot.Resources = CollectEditorLoadedResources(out int loadingCount)
                .OrderBy(load => load.Address, StringComparer.Ordinal)
                .ThenBy(load => load.Key.Type.FullName, StringComparer.Ordinal)
                .ThenBy(load => load.LoadId)
                .Select(load => new HMResourceSnapshotItem
                {
                    LoadId = load.LoadId,
                    Address = load.Address,
                    AssetName = load.Resource.name,
                    AssetType = load.Resource.GetType().FullName,
                    RequestType = load.Key.Type.FullName,
                    InternalId = load.Key.InternalId ?? string.Empty,
                    ObjectId = GetEditorObjectId(load.Resource).ToString(),
                    GroupFolder = load.GroupFolder ?? string.Empty,
                    Aliases = load.Aliases?.OrderBy(alias => alias, StringComparer.Ordinal).ToArray()
                        ?? Array.Empty<string>(),
                    SourceIds = load.GetOrderedSources().Select(GetSourceId).ToArray()
                }).ToArray();
            snapshot.LoadingCount = loadingCount;
            snapshot.SourceTable = sourceTable.ToArray();
            return snapshot;

            // 只按已有 LoadSource 的相等规则去重，不重新采集堆栈，也不跨快照共享来源表。
            int GetSourceId(LoadSource source)
            {
                if (sourceIds.TryGetValue(source, out int id))
                {
                    return id;
                }

                id = sourceTable.Count + 1;
                sourceIds.Add(source, id);
                sourceTable.Add(new HMResourceSnapshotSource
                {
                    SourceId = id,
                    Tag = source.Tag,
                    Caller = source.Caller,
                    InterfaceMethod = source.InterfaceMethod ?? string.Empty,
                    CallChain = source.CallChain
                });
                return id;
            }
        }

        /// <summary>在编辑器播放时从 Unity 主线程采集一次，并同步保存为 UTF-8 JSON。</summary>
        /// <param name="snapshotName">快照名称。为空时使用活动场景名和时间。</param>
        /// <param name="filePath">成功时为文件绝对路径，失败时为空字符串。</param>
        /// <param name="error">成功时为空字符串，失败时说明采集或写入失败的原因。</param>
        /// <returns>完整文件已保存时返回 true，失败时返回 false。</returns>
        public static bool TrySaveEditorSnapshot(string snapshotName, out string filePath, out string error)
        {
            filePath = string.Empty;
            string temporaryPath = null;
            try
            {
                var snapshot = CaptureEditorSnapshot(snapshotName);
                string directory = Path.Combine(EditorSnapshotRoot, snapshot.SessionId);
                Directory.CreateDirectory(directory);
                string destination = Path.Combine(directory, snapshot.GetFileName());

                // 只清理本次成功创建的临时文件。关闭文件后再在同一目录改名，已有 JSON 不会被覆盖。
                string pending = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temporaryPath = pending;
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        // 使用独立序列化器，避免项目的全局 JSON 设置改写字段名或省略零值。
                        var serializer = new JsonSerializer { Formatting = Formatting.Indented };
                        serializer.Serialize(writer, snapshot);
                    }
                }
                File.Move(temporaryPath, destination);
                filePath = destination;
                error = string.Empty;
                return true;
            }
            catch (Exception exception)
            {
                error = $"无法保存 HMAA 资源快照。{exception.Message}";
                if (temporaryPath != null)
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch (Exception cleanupException)
                    {
                        error += $" 无法删除临时文件 {temporaryPath}。{cleanupException.Message}";
                    }
                }
                return false;
            }
        }

        private static string GetEditorHmaaVersion()
        {
            // 通过 UPM 安装时使用当前程序集的包信息。源仓库位于 Assets 下，改读 Runtime 上一级的清单。
            var assembly = typeof(HMAddressableManager).Assembly;
            var package = PackageInfo.FindForAssembly(assembly);
            if (package != null)
            {
                return package.version;
            }

            string definition = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(
                assembly.GetName().Name);
            if (string.IsNullOrEmpty(definition))
            {
                return string.Empty;
            }
            string manifest = Path.Combine(Application.dataPath, "..", Path.GetDirectoryName(definition),
                "..", "package.json");
            if (!File.Exists(manifest))
            {
                return string.Empty;
            }
            return (string)JObject.Parse(File.ReadAllText(manifest))["version"] ?? string.Empty;
        }
    }
}
#endif
