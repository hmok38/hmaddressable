using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.ResourceManagement.Util;
#if UNITY_6000_3_OR_NEWER
using ResourceObjectId = UnityEngine.EntityId;
#else
using ResourceObjectId = System.Int32;
#endif

namespace HM.Editor
{
    /// <summary>按资源名和来源查看上次刷新的清单，定位工程资源，并按需保存当前完整快照。</summary>
    internal sealed class HMLoadedResourcesWindow : EditorWindow
    {
        private const string PageSizeKey = "HMAddressable.HMLoadedResourcesWindow.PageSize";
        private const float SourceTitleWidth = 48f;
        private const float SourceArrowWidth = 24f;
        private const float StackPadding = 8f;
        private const float StackLineGap = 4f;
        private static readonly GUIContent CopyStack = new GUIContent(string.Empty, "点击复制完整堆栈");
        private static readonly GUIContent[] ViewModes =
        {
            new GUIContent("资源名", "按资源查看各次加载的来源"),
            new GUIContent("标签", "按加载标签查看关联的资源")
        };

        private static readonly GUIContent PingButton = new GUIContent("查找", "在 Project 窗口中定位此资源");
        private static readonly GUIContent SnapshotNameLabel = new GUIContent("快照名称", "留空时使用当前场景名和采集时间");
        private static readonly GUIContent SaveSnapshotButton = new GUIContent("保存快照",
            "重新读取管理器中的全部已加载资源并保存为 JSON，不受当前筛选、分页或刷新时间影响");
        private static readonly GUIContent OpenSnapshotDirectoryButton = new GUIContent("打开快照目录",
            "打开当前项目的 Logs/HMAA/Snapshots 目录，每次播放的文件分别保存在子目录中");

        /// <summary>区分列表主项、来源详情和堆栈的背景。</summary>
        private enum Band
        {
            Heading,
            Detail,
            Caller,
            Stack
        }

        private (string Name, string Address, string AssetType, ResourceObjectId ObjectId, string InternalId,
            HMAddressableManager.LoadSource[] Sources)[] _resources;
        private int[] _visibleResources = Array.Empty<int>();
        private HMAddressableManager.LoadSource[][] _visibleSources;
        private IGrouping<string, int>[] _tagGroups = Array.Empty<IGrouping<string, int>>();
        private readonly HashSet<int> _expandedResources = new HashSet<int>();
        private readonly HashSet<(int Resource, HMAddressableManager.LoadSource Source)> _expandedSources =
            new HashSet<(int, HMAddressableManager.LoadSource)>();
        private readonly HashSet<string> _expandedTags = new HashSet<string>(StringComparer.Ordinal);
        private string _resourceFilter = string.Empty;
        private string _stackFilter = string.Empty;
        private string _snapshotName = string.Empty;
        private string _snapshotMessage;
        private MessageType _snapshotMessageType;
        [NonSerialized] private GUIStyle _callerStyle;
        [NonSerialized] private GUIStyle _stackStyle;
        private readonly Dictionary<string, GUIContent[]> _stackLines = new Dictionary<string, GUIContent[]>();
        private int _stackTextWidth;
        private Vector2 _scroll;
        private int _page = 1;
        private int _pageSize;
        private bool _byTag;
        private bool _sortByType;
        private bool _ascending = true;

        private int ItemCount => _byTag ? _tagGroups.Length : _visibleResources.Length;

        [MenuItem("HMAA资源管理/已加载资源")]
        private static void Open()
        {
            GetWindow<HMLoadedResourcesWindow>();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("HMAddressable资源查看窗口");
            _pageSize = Mathf.Max(1, EditorPrefs.GetInt(PageSizeKey, 50));
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Refresh();
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            _resources = null;
            _visibleResources = Array.Empty<int>();
            _visibleSources = null;
            _expandedSources.Clear();
            _stackLines.Clear();
            _tagGroups = Array.Empty<IGrouping<string, int>>();
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                _snapshotMessage = null;
            }
            if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.EnteredEditMode)
            {
                Refresh();
            }
        }

        private void Refresh()
        {
            _resources = EditorApplication.isPlaying ? HMAddressableManager.GetEditorLoadedResources() : null;
            _expandedResources.Clear();
            _expandedSources.Clear();
            _expandedTags.Clear();
            _stackLines.Clear();
            _scroll = Vector2.zero;
            RebuildView();
            Repaint();
        }

        private void RebuildView()
        {
            // 资源筛选匹配名称或地址，堆栈筛选再限定加载来源。
            int count = _resources?.Length ?? 0;
            var indices = new List<int>(count);
            _visibleSources = new HMAddressableManager.LoadSource[count][];
            for (int i = 0; i < count; i++)
            {
                if (!string.IsNullOrEmpty(_resourceFilter) && !MatchesFilter(_resources[i].Name, _resourceFilter) &&
                    !MatchesFilter(_resources[i].Address, _resourceFilter))
                {
                    continue;
                }
                var sources = _resources[i].Sources;
                if (!string.IsNullOrEmpty(_stackFilter))
                {
                    sources = sources.Where(source => MatchesFilter(source.Tag, _stackFilter) ||
                        MatchesFilter(source.Caller, _stackFilter) || MatchesFilter(source.CallChain, _stackFilter)).ToArray();
                    if (sources.Length == 0)
                    {
                        continue;
                    }
                }
                _visibleSources[i] = sources;
                indices.Add(i);
            }
            var comparer = StringComparer.OrdinalIgnoreCase;
            string SortKey(int i) => _sortByType ? _resources[i].AssetType : _resources[i].Address;
            var sorted = _ascending ? indices.OrderBy(SortKey, comparer) : indices.OrderByDescending(SortKey, comparer);
            _visibleResources = sorted.ThenBy(i => _resources[i].Address, comparer)
                .ThenBy(i => _resources[i].AssetType, comparer)
                .ThenBy(i => _resources[i].Address, StringComparer.Ordinal).ToArray();

            if (!_byTag)
            {
                _tagGroups = Array.Empty<IGrouping<string, int>>();
                return;
            }

            // 同一资源可能从多个位置传入同一个标签。每个标签下只列一次该资源。
            var groups = _visibleResources.SelectMany(i => _visibleSources[i]
                    .Select(source => string.IsNullOrWhiteSpace(source.Tag) ? source.Caller : source.Tag)
                    .DefaultIfEmpty("未记录来源").Distinct(StringComparer.Ordinal)
                    .Select(tag => (Tag: tag, Resource: i)))
                .GroupBy(entry => entry.Tag, entry => entry.Resource, StringComparer.Ordinal);
            _tagGroups = (!_sortByType && !_ascending
                ? groups.OrderByDescending(group => group.Key, comparer)
                : groups.OrderBy(group => group.Key, comparer)).ToArray();
        }

        private void OnGUI()
        {
            bool byTag;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("查看模式", EditorStyles.label, GUILayout.Width(56));
                byTag = EditorGUILayout.Popup(_byTag ? 1 : 0, ViewModes,
                    EditorStyles.popup, GUILayout.Width(86)) == 1;
                GUILayout.Space(30f);
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                {
                    var previousColor = GUI.backgroundColor;
                    GUI.backgroundColor = EditorGUIUtility.isProSkin
                        ? new Color(0.45f, 0.78f, 1f) : new Color(0.63f, 0.84f, 1f);
                    bool refresh = GUILayout.Button(new GUIContent("刷新", "重新读取当前已加载资源及其调用来源"),
                        GUILayout.Width(64));
                    GUI.backgroundColor = previousColor;
                    if (refresh)
                    {
                        Refresh();
                    }
                }
                if (EditorApplication.isPlaying)
                {
                    GUILayout.Space(30f);
                    DrawPagination(ItemCount);
                }
            }
            DrawSnapshotControls();
            string resourceFilter = DrawFilter("筛选资源", "在资源名或资源地址中查找连续文本，忽略大小写", _resourceFilter);
            string stackFilter = DrawFilter("筛选堆栈", "在标签、接口或堆栈中查找连续文本，忽略大小写", _stackFilter);
            if (byTag != _byTag || resourceFilter != _resourceFilter || stackFilter != _stackFilter)
            {
                _byTag = byTag;
                _resourceFilter = resourceFilter;
                _stackFilter = stackFilter;
                _page = 1;
                _scroll = Vector2.zero;
                RebuildView();
            }

            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox("进入播放模式后可查看通过 HMAddressableManager 加载的资源。", MessageType.Info);
                return;
            }

            int itemCount = ItemCount;
            DrawHeader();
            // 在已排序的主项中直接取本页范围，展开的子项跟随父项显示。
            int first = (_page - 1) * _pageSize;
            int end = first + Mathf.Min(_pageSize, itemCount - first);
            using (var view = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = view.scrollPosition;
                if (itemCount == 0)
                {
                    GUILayout.Label(_resources == null || _resources.Length == 0
                        ? "上次刷新时没有已加载资源。" : "没有符合筛选条件的资源。");
                }
                else if (_byTag)
                {
                    for (int index = first; index < end; index++)
                    {
                        var group = _tagGroups[index];
                        var rect = GetTableRowRect();
                        DrawBand(rect, Band.Heading);
                        if (DrawFoldout(rect, new GUIContent(group.Key, group.Key), group.Key, _expandedTags))
                        {
                            foreach (int i in group)
                            {
                                DrawResource(i, false);
                            }
                        }
                    }
                }
                else
                {
                    for (int index = first; index < end; index++)
                    {
                        DrawResource(_visibleResources[index], true);
                    }
                }
            }
        }

        private void DrawSnapshotControls()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(SnapshotNameLabel, GUILayout.Width(56));
                _snapshotName = EditorGUILayout.TextField(_snapshotName);
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                {
                    if (GUILayout.Button(SaveSnapshotButton, GUILayout.ExpandWidth(false)))
                    {
                        // 保存直接读取管理器，不改变列表的筛选、展开和分页状态。
                        bool saved = HMAddressableManager.TrySaveEditorSnapshot(_snapshotName, out string path,
                            out string error);
                        _snapshotMessage = saved ? $"已保存快照到 {path}" : error;
                        _snapshotMessageType = saved ? MessageType.Info : MessageType.Error;
                    }
                }

                if (GUILayout.Button(OpenSnapshotDirectoryButton, GUILayout.ExpandWidth(false)))
                {
                    string directory = HMAddressableManager.EditorSnapshotRoot;
                    if (Directory.Exists(directory))
                    {
                        EditorUtility.OpenWithDefaultApp(directory);
                    }
                    else
                    {
                        _snapshotMessage = $"快照目录尚未创建或无法访问。{directory}";
                        _snapshotMessageType = MessageType.Warning;
                    }
                }
            }
            if (!string.IsNullOrEmpty(_snapshotMessage))
            {
                EditorGUILayout.HelpBox(_snapshotMessage, _snapshotMessageType);
            }
        }

        private static string DrawFilter(string label, string tooltip, string value)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label(new GUIContent(label, tooltip), GUILayout.Width(56));
                return EditorGUILayout.TextField(value, EditorStyles.toolbarSearchField);
            }
        }

        private void DrawPagination(int itemCount)
        {
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandWidth(false)))
            {
                GUILayout.Label(new GUIContent("每页条数", "资源名视图按资源数分页，标签视图按标签组数分页"),
                    GUILayout.ExpandWidth(false));
                int size = Mathf.Max(1, EditorGUILayout.DelayedIntField(_pageSize, GUILayout.Width(50)));
                if (size != _pageSize)
                {
                    _pageSize = size;
                    EditorPrefs.SetInt(PageSizeKey, size);
                    _page = 1;
                    _scroll = Vector2.zero;
                }

                // 刷新后尽量保留当前页，末页消失时退到新的末页。
                int pageCount = itemCount == 0 ? 0 : 1 + (itemCount - 1) / _pageSize;
                int page = Mathf.Clamp(_page, 1, Mathf.Max(1, pageCount));
                using (new EditorGUI.DisabledScope(page <= 1))
                {
                    if (GUILayout.Button("上一页", GUILayout.ExpandWidth(false)))
                    {
                        page--;
                    }
                }
                using (new EditorGUI.DisabledScope(pageCount == 0))
                {
                    int input = EditorGUILayout.DelayedIntField(pageCount == 0 ? 0 : page, GUILayout.Width(48));
                    page = Mathf.Clamp(input, 1, Mathf.Max(1, pageCount));
                }
                GUILayout.Label($"/ {pageCount}", GUILayout.ExpandWidth(false));
                using (new EditorGUI.DisabledScope(page >= pageCount))
                {
                    if (GUILayout.Button("下一页", GUILayout.ExpandWidth(false)))
                    {
                        page++;
                    }
                }
                GUILayout.Label($"共 {itemCount} 条", GUILayout.ExpandWidth(false));
                if (page != _page)
                {
                    _page = page;
                    _scroll = Vector2.zero;
                }
            }
        }

        private void DrawHeader()
        {
            var rect = GetTableRowRect();
            SplitColumns(rect, out var name, out var type);
            string arrow = _ascending ? " ▲" : " ▼";
            string nameLabel = _byTag ? "标签 / 资源名" : "资源名";
            bool nameClicked = GUI.Button(name, new GUIContent(_sortByType ? nameLabel : nameLabel + arrow,
                "点击切换名称升序或降序"), EditorStyles.toolbarButton);
            bool typeClicked = GUI.Button(type, new GUIContent(_sortByType ? "类型" + arrow : "类型",
                "点击切换资源类型升序或降序"), EditorStyles.toolbarButton);
            if (nameClicked || typeClicked)
            {
                if (_sortByType == typeClicked)
                {
                    _ascending = !_ascending;
                }
                else
                {
                    _sortByType = typeClicked;
                    _ascending = true;
                }
                _page = 1;
                _scroll = Vector2.zero;
                RebuildView();
            }
        }

        private void DrawResource(int index, bool isParent)
        {
            var row = _resources[index];
            var rect = GetTableRowRect();
            DrawBand(rect, isParent ? Band.Heading : Band.Detail);
            SplitColumns(rect, out var name, out var type);
            var title = new GUIContent(row.Address, row.Address);
            EditorGUI.LabelField(type, row.AssetType);
            // 地址较长时截断显示，为右侧的查找按钮保留点击区域。
            const float buttonWidth = 40f;
            float buttonX = Mathf.Min(name.x + 24f + EditorStyles.label.CalcSize(title).x,
                Mathf.Max(name.x, name.xMax - buttonWidth - 2f));
            var ping = new Rect(buttonX, rect.center.y - EditorGUIUtility.singleLineHeight / 2f,
                Mathf.Min(buttonWidth, name.xMax - buttonX), EditorGUIUtility.singleLineHeight);
            name.xMax = Mathf.Max(name.x, ping.x - 2f);
            if (GUI.Button(ping, PingButton, EditorStyles.miniButton))
            {
                PingResource(index);
            }
            if (!isParent)
            {
                name.xMin += 22f;
                EditorGUI.LabelField(name, title);
                return;
            }
            if (!DrawFoldout(name, title, index, _expandedResources))
            {
                return;
            }
            foreach (var source in _visibleSources[index])
            {
                string titleText = source.InterfaceMethod ?? "未找到业务源码";
                if (!string.IsNullOrWhiteSpace(source.Tag))
                {
                    titleText = source.InterfaceMethod == null ? source.Tag : $"{source.InterfaceMethod}  [{source.Tag}]";
                }
                var content = new GUIContent(titleText, $"直接调用点：{source.Caller}");
                if (DrawSourceRow(Band.Caller, content, (index, source)))
                {
                    DrawSourceRow(Band.Stack, new GUIContent(source.CallChain), (index, source));
                }
            }
            if (_visibleSources[index].Length == 0)
            {
                DrawSourceRow(Band.Caller, new GUIContent("本轮播放尚未记录调用来源。"));
            }
        }

        private void PingResource(int index)
        {
            var row = _resources[index];
            if (AssetDatabase.Contains(row.ObjectId))
            {
#if UNITY_6000_3_OR_NEWER && !UNITY_6000_6_OR_NEWER
                // Unity 6.3 已支持 EntityId，但 PingObject 仍需传入对象。
                var target = EditorUtility.EntityIdToObject(row.ObjectId);
                if (target != null)
                {
                    EditorGUIUtility.PingObject(target);
                    return;
                }
#else
                EditorGUIUtility.PingObject(row.ObjectId);
                return;
#endif
            }

            // 从 Bundle 加载的对象可能没有工程路径。只在点击时查找对应的源文件。
            string address = ResourceManagerConfig.ExtractKeyAndSubKey(row.Address, out var mainKey, out _)
                ? mainKey : row.Address;
            string internalId = ResourceManagerConfig.ExtractKeyAndSubKey(row.InternalId, out var mainId, out _)
                ? mainId : row.InternalId;
            string path = GetProjectPath(internalId) ?? GetProjectPath(address);
            if (path == null && AddressableAssetSettingsDefaultObject.SettingsExists)
            {
                var entries = new List<AddressableAssetEntry>();
                AddressableAssetSettingsDefaultObject.Settings?.GetAllAssets(entries, false);
                var matches = entries.Where(entry => entry.address == address).Take(2).ToArray();
                if (matches.Length == 1)
                {
                    path = matches[0].AssetPath;
                }
            }

            var asset = path == null ? null : AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
            {
                ShowNotification(new GUIContent($"无法在当前工程定位资源：{row.Address}"));
                return;
            }
            if (asset.name != row.Name || asset.GetType().Name != row.AssetType)
            {
                // 图集、模型等文件可以包含多个子资源，优先定位本次加载的对象。
                asset = AssetDatabase.LoadAllAssetsAtPath(path).FirstOrDefault(item => item != null &&
                    item.name == row.Name && item.GetType().Name == row.AssetType) ?? asset;
            }
            EditorGUIUtility.PingObject(asset);
        }

        private static string GetProjectPath(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }
            string path = Guid.TryParseExact(key, "N", out _) ? AssetDatabase.GUIDToAssetPath(key) : key;
            if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                return AssetDatabase.GetMainAssetTypeAtPath(path) != null ? path : null;
            }
            return null;
        }

        private bool DrawSourceRow(Band category, GUIContent content,
            (int Resource, HMAddressableManager.LoadSource Source)? key = null)
        {
            // 同一来源的接口和堆栈底色直接相接，只在下一条来源开始时留间距。
            if (category == Band.Caller)
            {
                GUILayout.Space(EditorGUIUtility.standardVerticalSpacing);
            }
            _callerStyle ??= CreateSourceStyle(EditorStyles.label);
            if (_stackStyle == null)
            {
                _stackStyle = CreateSourceStyle(EditorStyles.miniLabel);
                _stackStyle.padding = new RectOffset(0, 4, 0, 0);
            }
            bool stack = category == Band.Stack;
            using (var row = new EditorGUILayout.HorizontalScope())
            {
                // 左列固定显示标题；右列为箭头留出空间，方法名和换行后的堆栈左侧对齐。
                var title = GUILayoutUtility.GetRect(SourceTitleWidth, EditorGUIUtility.singleLineHeight +
                    (stack ? 2f * StackPadding : 4f),
                    GUILayout.ExpandWidth(false));
                GUILayout.Space(SourceArrowWidth);
                var lines = stack ? GetStackLines(content) : null;
                float lineHeight = Mathf.Ceil(_stackStyle.lineHeight);
                var textRect = stack
                    ? GUILayoutUtility.GetRect(0f, 2f * StackPadding + lines.Length * lineHeight +
                        (lines.Length - 1) * StackLineGap, GUILayout.ExpandWidth(true))
                    : GUILayoutUtility.GetRect(content, _callerStyle, GUILayout.ExpandWidth(true));
                DrawBand(row.rect, category, false);
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(new Rect(title.xMax - 1f, row.rect.y, 1f, row.rect.height),
                        new Color(1f, 1f, 1f, 0.32f));
                }
                title.xMin += 4f;
                if (stack)
                {
                    // 标题样式已有上内边距，让两列第一行文字从同一高度开始。
                    title.yMin += StackPadding - _callerStyle.padding.top;
                    GUI.Label(title, "堆栈", _callerStyle);
                    DrawStackLines(textRect, lines, lineHeight, key.GetValueOrDefault().Source);
                    EditorGUIUtility.AddCursorRect(row.rect, MouseCursor.Link);
                    if (GUI.Button(row.rect, CopyStack, GUIStyle.none))
                    {
                        EditorGUIUtility.systemCopyBuffer = content.text;
                        ShowNotification(new GUIContent("已复制堆栈"));
                    }
                    return false;
                }

                GUI.Label(title, "接口", _callerStyle);
                bool open = false;
                if (key.HasValue && !string.IsNullOrEmpty(key.Value.Source.CallChain))
                {
                    var foldout = row.rect;
                    foldout.xMin = title.xMax;
                    foldout.height = EditorGUIUtility.singleLineHeight;
                    open = DrawFoldout(foldout, GUIContent.none, key.Value, _expandedSources);
                }
                GUI.Label(textRect, content, _callerStyle);
                return open;
            }
        }

        private void DrawStackLines(Rect textRect, GUIContent[] lines, float lineHeight, HMAddressableManager.LoadSource source)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            // 实际列宽包含滚动条的影响，尺寸变化后按新宽度重新排版。
            int width = Mathf.Max(1, Mathf.FloorToInt(textRect.width));
            if (_stackTextWidth != width)
            {
                _stackTextWidth = width;
                _stackLines.Clear();
                Repaint();
            }
            var lineRect = new Rect(textRect.x, textRect.y + StackPadding, textRect.width, lineHeight);
            int lineStart = 0;
            int interfaceEnd = source.InterfaceStart + (source.InterfaceMethod?.Length ?? 0);
            foreach (var line in lines)
            {
                if (lineRect.yMax > textRect.yMax)
                {
                    break;
                }
                // 只给落在本行的接口文字加底色，方法名跨行时分别绘制。
                int start = Mathf.Max(0, source.InterfaceStart - lineStart);
                int end = Mathf.Min(line.text.Length, interfaceEnd - lineStart);
                if (start < end)
                {
                    var measure = new Rect(0f, 0f, Mathf.Max(lineRect.width, _stackStyle.CalcSize(line).x + 1f), lineHeight);
                    float left = _stackStyle.GetCursorPixelPosition(measure, line, start).x;
                    float right = _stackStyle.GetCursorPixelPosition(measure, line, end).x;
                    var highlight = Rect.MinMaxRect(Mathf.Min(lineRect.xMax, lineRect.x + left), lineRect.y,
                        Mathf.Min(lineRect.xMax, lineRect.x + right), lineRect.yMax);
                    EditorGUI.DrawRect(highlight, new Color(0.12f, 0.36f, 0.60f));
                    EditorGUI.DrawRect(new Rect(highlight.x, highlight.yMax - 1f, highlight.width, 1f),
                        new Color(0.53f, 0.83f, 1f));
                }
                GUI.Label(lineRect, line, _stackStyle);
                lineStart += line.text.Length;
                lineRect.y += lineHeight + StackLineGap;
            }
        }

        private GUIContent[] GetStackLines(GUIContent content)
        {
            if (_stackLines.TryGetValue(content.text, out var lines))
            {
                return lines;
            }

            // 用同一字号、宽度和 Unity 的自动换行位置分行。只为实际展开的堆栈缓存结果。
            float width = _stackTextWidth > 0 ? _stackTextWidth :
                Mathf.Max(1f, position.width - SourceTitleWidth - SourceArrowWidth - GUI.skin.verticalScrollbar.fixedWidth);
            var rect = new Rect(0f, 0f, width, _stackStyle.CalcHeight(content, width));
            var result = new List<GUIContent>();
            int start = 0;
            while (start < content.text.Length)
            {
                float y = _stackStyle.GetCursorPixelPosition(rect, content, start).y;
                int low = start + 1;
                int high = content.text.Length;
                // 找到下一行的首字符，长方法名在单词内部换行时也能完整显示。
                while (low < high)
                {
                    int mid = low + (high - low) / 2;
                    if (_stackStyle.GetCursorPixelPosition(rect, content, mid).y > y + 0.5f)
                    {
                        high = mid;
                    }
                    else
                    {
                        low = mid + 1;
                    }
                }
                result.Add(new GUIContent(content.text.Substring(start, low - start)));
                start = low;
            }
            lines = result.ToArray();
            _stackLines.Add(content.text, lines);
            return lines;
        }

        private static GUIStyle CreateSourceStyle(GUIStyle label)
        {
            var style = new GUIStyle
            {
                font = label.font,
                fontSize = label.fontSize,
                wordWrap = true,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 4, 2, 2)
            };
            style.normal.textColor = Color.white;
            style.hover.textColor = Color.white;
            return style;
        }

        private static Rect GetTableRowRect()
        {
            return EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight + 4f);
        }

        private void SplitColumns(Rect row, out Rect name, out Rect type)
        {
            // 以窗口宽度确定分界，让固定表头和出现滚动条后的数据行仍然对齐。
            float split = row.x + Mathf.Clamp(position.width * 0.70f, 0f, Mathf.Max(0f, row.width - 60f));
            name = row;
            name.xMax = split;
            type = row;
            type.xMin = split;
        }

        private static bool DrawFoldout<T>(Rect rect, GUIContent title, T key, HashSet<T> expanded)
        {
            rect.xMin += 4f;
            bool previous = expanded.Contains(key);
            bool open = EditorGUI.Foldout(rect, previous, title, true);
            if (open != previous)
            {
                if (open)
                {
                    expanded.Add(key);
                }
                else
                {
                    expanded.Remove(key);
                }
            }
            return open;
        }

        private static void DrawBand(Rect rect, Band category, bool drawSeparator = true)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            bool dark = EditorGUIUtility.isProSkin;
            float gray = category switch
            {
                Band.Heading => dark ? 0.27f : 0.74f,
                Band.Detail => dark ? 0.20f : 0.84f,
                Band.Caller => dark ? 0.20f : 0.38f,
                _ => dark ? 0.14f : 0.32f
            };
            EditorGUI.DrawRect(rect, new Color(gray, gray, gray));
            if (drawSeparator)
            {
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), new Color(0f, 0f, 0f, 0.25f));
            }
        }

        private static bool MatchesFilter(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
