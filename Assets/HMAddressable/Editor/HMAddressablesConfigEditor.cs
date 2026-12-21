using System.Collections.Generic;
using HM.Editor;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.Presets;
using UnityEditorInternal;
using UnityEngine;

namespace HM
{
    /// <summary>编辑当前平台的资源目录、打包方式和自定义分散规则。</summary>
    [CustomEditor(typeof(HMAddressablesConfig))]
    public class HMAddressablesConfigEditor : UnityEditor.Editor
    {
        private const string PresetAssetDirectory = "Assets/HMAddressables";

        private static readonly GUIContent PingFolderButton = new GUIContent("定位", "在 Project 窗口中定位此目录。");
        private static readonly GUIContent PingRuleButton = new GUIContent("定位",
            "在 Project 窗口中定位资源。通配符匹配多个文件时，直接定位按路径排序的第一个文件。");

        private ReorderableList _unassignedList;
        private ReorderableList _aaAssetsList;
        private ReorderableList _customSeparateList;
        private ReorderableList _encryptPathsList;
        private ReorderableList _localPathsList;
        private ReorderableList _remotePathsList;
        private bool _showUnassignedList;
        private readonly Dictionary<string, string> _folderPaths = new Dictionary<string, string>();

        private void OnEnable()
        {
            _unassignedList = new ReorderableList(serializedObject,
                serializedObject.FindProperty("UnassignedAssetsPath"), false, false, false, false);
            _unassignedList.drawHeaderCallback = rect => { };
            _unassignedList.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                SerializedProperty element = _unassignedList.serializedProperty.GetArrayElementAtIndex(index);
                SerializedProperty groupName = element.FindPropertyRelative("GroupName");
                SerializedProperty beLocal = element.FindPropertyRelative("BeLocal");
                SerializedProperty beRemote = element.FindPropertyRelative("BeRemote");

                float toggleLabelWidth = 35;
                float toggleWidth = 20;
                float rowHeight = EditorGUIUtility.singleLineHeight;
                Rect groupValueRect = new Rect(rect.x, rect.y, rect.width, rowHeight);
                rect.y += rowHeight + EditorGUIUtility.standardVerticalSpacing;
                rect.height = rowHeight;
                float rightStart = rect.x;
                Rect localLabelRect = new Rect(rightStart, rect.y, toggleLabelWidth, rect.height);
                Rect localToggleRect = new Rect(localLabelRect.xMax, rect.y, toggleWidth, rect.height);
                Rect remoteLabelRect = new Rect(localToggleRect.xMax, rect.y, toggleLabelWidth, rect.height);
                Rect remoteToggleRect = new Rect(remoteLabelRect.xMax, rect.y, toggleWidth, rect.height);
                Rect packRect = new Rect(remoteToggleRect.xMax + 5, rect.y, PACK_OPTIONS_WIDTH, rect.height);

                DrawFolderLink(groupValueRect, groupName.stringValue);

                EditorGUI.LabelField(localLabelRect, "本地:");
                EditorGUI.BeginChangeCheck();
                beLocal.boolValue = EditorGUI.Toggle(localToggleRect, beLocal.boolValue);
                if (EditorGUI.EndChangeCheck() && beLocal.boolValue)
                    beRemote.boolValue = false;

                EditorGUI.LabelField(remoteLabelRect, "远程:");
                EditorGUI.BeginChangeCheck();
                beRemote.boolValue = EditorGUI.Toggle(remoteToggleRect, beRemote.boolValue);
                if (EditorGUI.EndChangeCheck() && beRemote.boolValue)
                    beLocal.boolValue = false;

                DrawPackOptions(packRect, groupName.stringValue);
            };
            _unassignedList.elementHeight = EditorGUIUtility.singleLineHeight * 2 + EditorGUIUtility.standardVerticalSpacing;

            _aaAssetsList = CreateEditablePathList(nameof(HMAddressablesConfig.AAAssetsPath));
            _customSeparateList = CreateEditablePathList(nameof(HMAddressablesConfig.CustomSeparatePackAssetsPaths));
            _encryptPathsList = CreateEditablePathList(nameof(HMAddressablesConfig.EncryptAssetsGroup));

            _localPathsList = new ReorderableList(serializedObject,
                serializedObject.FindProperty("LocalAseetsPaths"), true, true, false, false);
            _localPathsList.drawHeaderCallback = rect => { };
            _localPathsList.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                if (index >= _localPathsList.serializedProperty.arraySize)
                    return;
                SerializedProperty element = _localPathsList.serializedProperty.GetArrayElementAtIndex(index);
                if (element == null) return;
                const float btnWidth = 50;
                var btnRect = new Rect(rect.xMax - btnWidth, rect.y, btnWidth, rect.height);
                var packRect = new Rect(btnRect.x - PACK_OPTIONS_WIDTH - 5, rect.y, PACK_OPTIONS_WIDTH, rect.height);
                var propRect = new Rect(rect.x, rect.y, Mathf.Max(0, packRect.x - rect.x - 5), rect.height);
                string localPath = element.stringValue;
                DrawFolderLink(propRect, localPath);
                DrawPackOptions(packRect, localPath);

                if (GUI.Button(btnRect, "移除"))
                {
                    _localPathsList.serializedProperty.DeleteArrayElementAtIndex(index);
                    AddToUnassigned(localPath, isLocal: true);
                }
            };
            _localPathsList.elementHeight = EditorGUIUtility.singleLineHeight;

            _remotePathsList = new ReorderableList(serializedObject,
                serializedObject.FindProperty("RemoteAseetsPaths"), true, true, false, false);
            _remotePathsList.drawHeaderCallback = rect => { };
            _remotePathsList.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                if (index >= _remotePathsList.serializedProperty.arraySize)
                    return;
                SerializedProperty element = _remotePathsList.serializedProperty.GetArrayElementAtIndex(index);
                const float btnWidth = 50;
                var btnRect = new Rect(rect.xMax - btnWidth, rect.y, btnWidth, rect.height);
                var packRect = new Rect(btnRect.x - PACK_OPTIONS_WIDTH - 5, rect.y, PACK_OPTIONS_WIDTH, rect.height);
                var propRect = new Rect(rect.x, rect.y, Mathf.Max(0, packRect.x - rect.x - 5), rect.height);
                string remotePath = element.stringValue;
                DrawFolderLink(propRect, remotePath);
                DrawPackOptions(packRect, remotePath);

                if (GUI.Button(btnRect, "移除"))
                {
                    _remotePathsList.serializedProperty.DeleteArrayElementAtIndex(index);
                    AddToUnassigned(remotePath, isRemote: true);
                }
            };
            _remotePathsList.elementHeight = EditorGUIUtility.singleLineHeight;
        }

        private ReorderableList CreateEditablePathList(string propertyName)
        {
            var paths = serializedObject.FindProperty(propertyName);
            var list = new ReorderableList(serializedObject, paths, true, false, true, true);
            bool isRule = propertyName == nameof(HMAddressablesConfig.CustomSeparatePackAssetsPaths);
            var label = new GUIContent(string.Empty, isRule ? paths.tooltip : "填写资源目录路径，例如 Assets/Bundles。");
            list.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                // 将定位按钮放在输入框外，保留单击编辑和拖选文本的行为。
                const float BUTTON_WIDTH = 40f;
                var element = paths.GetArrayElementAtIndex(index);
                rect.height = EditorGUIUtility.singleLineHeight;
                var button = new Rect(rect.xMax - BUTTON_WIDTH, rect.y, BUTTON_WIDTH, rect.height);
                rect.width = Mathf.Max(0f, rect.width - BUTTON_WIDTH - 4f);
                EditorGUI.PropertyField(rect, element, label);
                string path = element.stringValue;
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(path)))
                {
                    if (!GUI.Button(button, isRule ? PingRuleButton : PingFolderButton, EditorStyles.miniButton))
                    {
                        return;
                    }
                }
                if (isRule)
                {
                    PingCustomRule(path.Trim());
                }
                else
                {
                    PingAsset(GetFolderPath(path));
                }
            };
            list.elementHeight = EditorGUIUtility.singleLineHeight;
            return list;
        }

        /// <summary>只读展示已勾选的目录。点击路径可定位，打包方式仍由上方的勾选项控制。</summary>
        private void DrawPackFolderList(SerializedProperty folders, string label)
        {
            var title = new GUIContent($"{label}（{folders.arraySize}）",
                "点击路径可定位目录。请在未分配、本地或远程目录列表中勾选打包方式。");
            folders.isExpanded = EditorGUILayout.Foldout(folders.isExpanded, title, true);
            if (!folders.isExpanded)
            {
                return;
            }

            using (new EditorGUI.IndentLevelScope())
            {
                for (int i = 0; i < folders.arraySize; i++)
                {
                    var rect = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect());
                    DrawFolderLink(rect, folders.GetArrayElementAtIndex(i).stringValue);
                }
            }
        }

        private void DrawEncryptFolderList(SerializedProperty folders)
        {
            EditorGUILayout.Space(40);
            EditorGUILayout.LabelField("=============加密================", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("下方加密方式仅作用于列表中各目录的直属资源，不包含子目录。", EditorStyles.wordWrappedLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                var title = new GUIContent("需要加密的文件夹（资源组）", "编辑和定位需要加密的资源目录。");
                folders.isExpanded = EditorGUILayout.Foldout(folders.isExpanded, title, true);
                var countLabel = new GUIContent(string.Empty, "修改加密目录的数量。");
                int count = EditorGUILayout.DelayedIntField(countLabel, folders.arraySize, GUILayout.Width(50));
                if (count >= 0 && count != folders.arraySize)
                {
                    folders.arraySize = count;
                }
            }
            if (folders.isExpanded)
            {
                _encryptPathsList.DoLayoutList();
            }
        }

        private void DrawFolderLink(Rect rect, string path)
        {
            // 用 Unity 的禁用颜色显示只读路径，定位按钮单独响应点击。
            bool hasPath = !string.IsNullOrWhiteSpace(path);
            using (new EditorGUI.DisabledScope(true))
            {
                GUI.Label(rect, hasPath ? path : "目录路径为空", EditorStyles.textField);
            }
            if (!hasPath)
            {
                return;
            }

            var content = new GUIContent(string.Empty, $"目录路径只读。点击可在 Project 窗口中定位。\n{path}");
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            if (GUI.Button(rect, content, GUIStyle.none))
            {
                PingAsset(GetFolderPath(path));
            }
        }

        private static void PingAsset(string path)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null)
            {
                Debug.LogWarning($"无法在当前工程中定位资源或目录：{path}");
                return;
            }
            EditorGUIUtility.PingObject(asset);
        }

        /// <summary>点击时查找匹配的资源，直接定位按路径排序的第一个文件。</summary>
        private void PingCustomRule(string value)
        {
            string rule = HMAddressableManager.NormalizePath(value);
            int star = rule.IndexOf('*');
            if (star < 0)
            {
                PingAsset(rule);
                return;
            }

            // 目录名也可能包含星号。从第一个星号之前的固定目录开始查找，复用母包的路径匹配规则。
            int separator = rule.LastIndexOf('/', star);
            string folder = separator < 0 ? string.Empty : GetFolderPath(rule.Substring(0, separator));
            string firstMatch = null;
            if (rule.StartsWith("Assets/", System.StringComparison.OrdinalIgnoreCase) &&
                AssetDatabase.IsValidFolder(folder))
            {
                foreach (string guid in AssetDatabase.FindAssets(string.Empty, new[] { folder }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if ((firstMatch == null || string.CompareOrdinal(path, firstMatch) < 0) &&
                        path.MatchesAssetPathPattern(rule) && HMAddressablesEditor.IsPackableAssetPath(path))
                    {
                        firstMatch = path;
                    }
                }
            }

            if (firstMatch == null)
            {
                Debug.LogWarning($"自定义分散打包规则未匹配到可定位的资源：{rule}");
                return;
            }
            PingAsset(firstMatch);
        }

        private bool IsAllSame(string propertyName, bool targetValue)
        {
            SerializedProperty unassignedProp = serializedObject.FindProperty("UnassignedAssetsPath");
            if (unassignedProp.arraySize == 0) return false;
            for (int i = 0; i < unassignedProp.arraySize; i++)
            {
                if (unassignedProp.GetArrayElementAtIndex(i).FindPropertyRelative(propertyName).boolValue !=
                    targetValue)
                    return false;
            }

            return true;
        }

        private void SetAllUnassigned(bool beLocal, bool beRemote)
        {
            SerializedProperty unassignedProp = serializedObject.FindProperty("UnassignedAssetsPath");
            for (int i = 0; i < unassignedProp.arraySize; i++)
            {
                SerializedProperty element = unassignedProp.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("BeLocal").boolValue = beLocal;
                element.FindPropertyRelative("BeRemote").boolValue = beRemote;
            }
        }

        private void AddToUnassigned(string path, bool isLocal = false, bool isRemote = false)
        {
            SerializedProperty unassignedProp = serializedObject.FindProperty("UnassignedAssetsPath");

            for (int i = 0; i < unassignedProp.arraySize; i++)
            {
                if (unassignedProp.GetArrayElementAtIndex(i).FindPropertyRelative("GroupName").stringValue == path)
                    return;
            }

            int newIndex = unassignedProp.arraySize;
            unassignedProp.InsertArrayElementAtIndex(newIndex);
            SerializedProperty newElement = unassignedProp.GetArrayElementAtIndex(newIndex);
            newElement.FindPropertyRelative("GroupName").stringValue = path;
            newElement.FindPropertyRelative("BeLocal").boolValue = false;
            newElement.FindPropertyRelative("BeRemote").boolValue = false;
        }

        private const float SEPARATE_OPTION_WIDTH = 56f;
        private const float PACK_OPTIONS_WIDTH = SEPARATE_OPTION_WIDTH + 120f;
        private static readonly GUIContent SeparateOption = new GUIContent("分散", "每个直属资源单独打包。");
        private static readonly GUIContent AutoSizeOption = new GUIContent("自动按大小打包",
            "勾选后，剩余直属资源按资源及随包依赖的预估大小分包。未勾选时，剩余直属资源共用原目录 Label。");

        private void DrawPackOptions(Rect rect, string path)
        {
            var separate = serializedObject.FindProperty(nameof(HMAddressablesConfig.SeparatelyPackAssetsPaths));
            var autoSizePaths = serializedObject.FindProperty(nameof(HMAddressablesConfig.LabelPackAssetsPaths));
            bool oldSeparate = FindPackFolder(separate, path) >= 0;
            bool oldAutoSize = FindPackFolder(autoSizePaths, path) >= 0;
            bool useSeparate = GUI.Toggle(new Rect(rect.x, rect.y, SEPARATE_OPTION_WIDTH, rect.height),
                oldSeparate, SeparateOption);
            rect.xMin += SEPARATE_OPTION_WIDTH;
            bool useAutoSize = GUI.Toggle(rect, oldAutoSize, AutoSizeOption);
            if (useSeparate != oldSeparate)
            {
                SetPackFolder(separate, path, useSeparate);
                if (useSeparate)
                {
                    SetPackFolder(autoSizePaths, path, false);
                }
            }
            else if (useAutoSize != oldAutoSize)
            {
                SetPackFolder(autoSizePaths, path, useAutoSize);
                if (useAutoSize)
                {
                    SetPackFolder(separate, path, false);
                }
            }
        }

        private string GetFolderPath(string path)
        {
            path = path ?? string.Empty;
            if (!_folderPaths.TryGetValue(path, out var normalized))
            {
                normalized = HMAddressablesConfig.NormalizeFolderForComparison(path);
                _folderPaths.Add(path, normalized);
            }
            return normalized;
        }

        private int FindPackFolder(SerializedProperty list, string path)
        {
            for (int i = list.arraySize - 1; i >= 0; i--)
            {
                var value = list.GetArrayElementAtIndex(i).stringValue;
                if (string.Equals(GetFolderPath(value), GetFolderPath(path), System.StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        private void SetPackFolder(SerializedProperty list, string path, bool enabled)
        {
            int index;
            while ((index = FindPackFolder(list, path)) >= 0)
            {
                list.DeleteArrayElementAtIndex(index);
            }
            if (enabled)
            {
                int next = list.arraySize;
                list.arraySize = next + 1;
                list.GetArrayElementAtIndex(next).stringValue = path;
            }
        }

        private void DrawStringArrayWithReorderableList(ReorderableList list, string foldoutTitle,
            SerializedProperty prop)
        {
            prop.isExpanded = EditorGUILayout.Foldout(prop.isExpanded, foldoutTitle);
            if (prop.isExpanded)
            {
                EditorGUI.indentLevel++;
                list.DoLayoutList();
                EditorGUI.indentLevel--;
            }
        }

        private void DrawBundledAssetGroupSchemaPreset(SerializedProperty presetProperty)
        {
            EditorGUILayout.PropertyField(presetProperty,
                new GUIContent("BundledAssetGroupSchema Preset"));

            var preset = presetProperty.objectReferenceValue as Preset;
            if (preset == null)
            {
                EditorGUILayout.HelpBox(
                    "未指定 Preset，将使用 Addressables 默认的 BundledAssetGroupSchema 配置。",
                    MessageType.Warning);

                if (GUILayout.Button("生成 BundledAssetGroupSchema Preset"))
                {
                    CreateBundledAssetGroupSchemaPreset(presetProperty);
                }
            }
            else if (!CanApplyToBundledAssetGroupSchema(preset))
            {
                EditorGUILayout.HelpBox(
                    "当前 Preset 不能应用于 BundledAssetGroupSchema，将使用 Addressables 默认配置。",
                    MessageType.Error);
            }
            else
            {
                EditorGUILayout.HelpBox(
                    "创建或刷新 Addressable Group 时，将先应用当前平台指定的 Preset。",
                    MessageType.Info);
            }

        }

        private static bool CanApplyToBundledAssetGroupSchema(Preset preset)
        {
            var schema = CreateInstance<BundledAssetGroupSchema>();
            try
            {
                return preset.CanBeAppliedTo(schema);
            }
            finally
            {
                DestroyImmediate(schema);
            }
        }

        private void CreateBundledAssetGroupSchemaPreset(SerializedProperty presetProperty)
        {
            if (!AssetDatabase.IsValidFolder(PresetAssetDirectory))
            {
                AssetDatabase.CreateFolder("Assets", "HMAddressables");
            }

            var config = target as HMAddressablesConfig;
            var schema = CreateInstance<BundledAssetGroupSchema>();
            try
            {
                schema.name = nameof(BundledAssetGroupSchema);
                schema.OnAfterDeserialize();
                var preset = new Preset(schema)
                {
                    excludedProperties = new[] { "m_Group" }
                };
                var assetPath = AssetDatabase.GenerateUniqueAssetPath(
                    $"{PresetAssetDirectory}/{config.name}_BundledAssetGroupSchema.preset");

                AssetDatabase.CreateAsset(preset, assetPath);
                presetProperty.objectReferenceValue = preset;
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(config);
                AssetDatabase.SaveAssets();
                EditorGUIUtility.PingObject(preset);
                GUIUtility.ExitGUI();
            }
            finally
            {
                DestroyImmediate(schema);
            }
        }

        /// <summary>通过序列化属性显示并保存当前平台的配置，支持从列表定位目录和资源。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            _folderPaths.Clear();

            SerializedProperty prop = serializedObject.GetIterator();
            if (prop.NextVisible(true))
            {
                do
                {
                    EditorGUILayout.Space(10);

                    if (prop.name == "BundledAssetGroupSchemaPreset")
                    {
                        DrawBundledAssetGroupSchemaPreset(prop);
                        continue;
                    }

                    if (prop.name == "UnassignedAssetsPath")
                    {
                        int count = prop.arraySize;
                        if (count > 0)
                        {
                            EditorGUILayout.BeginHorizontal();
                            GUI.contentColor = Color.red;
                            _showUnassignedList = EditorGUILayout.Foldout(_showUnassignedList, "尚未分配本地/远程的资源目录");
                            GUILayout.FlexibleSpace();

                            EditorGUILayout.LabelField($"({count})", GUILayout.Width(30));
                            GUI.contentColor = Color.white;
                            EditorGUILayout.EndHorizontal();

                            GUI.contentColor = Color.red;
                            EditorGUILayout.LabelField("以下资源目录尚未分配至本地或远程,请及时处理！");
                            EditorGUILayout.LabelField("设置完毕后,请点击上方的整理资源目录按钮,以保存设置并刷新资源目录列表");
                            GUI.contentColor = Color.white;

                            if (_showUnassignedList)
                            {
                                bool allLocal = IsAllSame("BeLocal", true);
                                bool allRemote = IsAllSame("BeRemote", true);

                                EditorGUILayout.BeginHorizontal();
                                EditorGUI.BeginChangeCheck();
                                bool newAllLocal = EditorGUILayout.Toggle("全部本地", allLocal);
                                if (EditorGUI.EndChangeCheck())
                                {
                                    SetAllUnassigned(beLocal: newAllLocal, beRemote: false);
                                }

                                EditorGUI.BeginChangeCheck();
                                bool newAllRemote = EditorGUILayout.Toggle("全部远程", allRemote);
                                if (EditorGUI.EndChangeCheck())
                                {
                                    SetAllUnassigned(beLocal: false, beRemote: newAllRemote);
                                }

                                EditorGUILayout.EndHorizontal();
                            }

                            if (_showUnassignedList)
                            {
                                EditorGUI.indentLevel++;
                                _unassignedList.DoLayoutList();
                                EditorGUI.indentLevel--;
                            }
                        }

                        continue;
                    }

                    if (prop.name == "AAAssetsPath")
                    {
                        EditorGUILayout.Space(20);

                        GUI.contentColor = Color.red;
                        if (GUILayout.Button("整理资源目录") && !Application.isPlaying)
                        {
                            (this.target as HMAddressablesConfig)?.OrganizeAssetsPaths();
                        }

                        GUI.contentColor = Color.white;

                        EditorGUILayout.Space(20);

                        prop.isExpanded = EditorGUILayout.Foldout(prop.isExpanded, "AA资源目录");
                        if (prop.isExpanded)
                        {
                            EditorGUI.indentLevel++;
                            _aaAssetsList.DoLayoutList();
                            EditorGUI.indentLevel--;
                        }

                        continue;
                    }

                    if (prop.name == "LocalAseetsPaths")
                    {
                        DrawStringArrayWithReorderableList(_localPathsList,
                            $"要包含在APP中的资源目录:{_localPathsList.serializedProperty.arraySize}", prop);
                        continue;
                    }

                    if (prop.name == "RemoteAseetsPaths")
                    {
                        DrawStringArrayWithReorderableList(_remotePathsList,
                            $"要远程下载的资源目录:{_remotePathsList.serializedProperty.arraySize}", prop);
                        continue;
                    }

                    if (prop.name == nameof(HMAddressablesConfig.SeparatelyPackAssetsPaths))
                    {
                        EditorGUILayout.HelpBox(
                            "母包打包优先级（从高到低）\n" +
                            "1. 勾选“分散”的目录中，每个直属资源单独打包，跳过后续规则。\n" +
                            "2. 其他目录按“自定义分散打包”列表匹配，每个命中的资源单独打包。\n" +
                            "3. 勾选“自动按大小打包”时，剩余资源按预估大小分包。\n" +
                            "4. 未勾选“自动按大小打包”时，剩余资源使用原目录 Label 合并打包。",
                            MessageType.Info);
                        DrawPackFolderList(prop, "要分散打包的资源目录");
                        continue;
                    }

                    if (prop.name == nameof(HMAddressablesConfig.CustomSeparatePackAssetsPaths))
                    {
                        var title = new GUIContent($"自定义分散打包（{prop.arraySize}）", prop.tooltip);
                        prop.isExpanded = EditorGUILayout.Foldout(prop.isExpanded, title, true);
                        if (prop.isExpanded)
                        {
                            EditorGUILayout.HelpBox(
                                "每行填写一个资源路径，例如 Assets/TestBundle/sprite/头像*.png。\n" +
                                "* 可匹配零个或多个字符，不跨目录。每个匹配的资源单独打包。",
                                MessageType.Info);
                            _customSeparateList.DoLayoutList();
                        }
                        continue;
                    }

                    if (prop.name == nameof(HMAddressablesConfig.LabelPackAssetsPaths))
                    {
                        DrawPackFolderList(prop, "自动按大小打包的资源目录");
                        continue;
                    }

                    if (prop.name == nameof(HMAddressablesConfig.LabelSizeK))
                    {
                        EditorGUILayout.PropertyField(prop, new GUIContent("单包预估大小上限（K）", prop.tooltip));
                        continue;
                    }

                    if (prop.name == nameof(HMAddressablesConfig.EncryptAssetsGroup))
                    {
                        DrawEncryptFolderList(prop);
                        continue;
                    }

                    EditorGUILayout.PropertyField(prop, true);
                } while (prop.NextVisible(false));
            }

            serializedObject.ApplyModifiedProperties();
        }
    }

    [CustomEditor(typeof(BundledAssetGroupSchema))]
    [CanEditMultipleObjects]
    public class HMBundledAssetGroupSchemaEditor : UnityEditor.Editor
    {
        private static readonly GUIContent AssetBundleCrcLabel = new GUIContent(
            "Asset Bundle CRC",
            "设置 AssetBundle 加载时的 CRC 完整性校验方式。");

        private static readonly GUIContent[] AssetBundleCrcOptions =
        {
            new GUIContent("关闭"),
            new GUIContent("开启，包含已缓存 Bundle"),
            new GUIContent("开启，排除已缓存 Bundle")
        };

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            var property = serializedObject.GetIterator();
            if (property.NextVisible(true))
            {
                do
                {
                    if (property.name == "m_Group" ||
                        property.name == "m_UseAssetBundleCrcForCachedBundles")
                    {
                        continue;
                    }

                    if (property.name == "m_UseAssetBundleCrc")
                    {
                        DrawAssetBundleCrc();
                        continue;
                    }

                    using (new EditorGUI.DisabledScope(property.name == "m_Script"))
                    {
                        EditorGUILayout.PropertyField(property, true);
                    }
                } while (property.NextVisible(false));
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawAssetBundleCrc()
        {
            var useCrcProperty = serializedObject.FindProperty("m_UseAssetBundleCrc");
            var useCrcForCachedBundlesProperty =
                serializedObject.FindProperty("m_UseAssetBundleCrcForCachedBundles");
            if (useCrcProperty == null || useCrcForCachedBundlesProperty == null)
            {
                return;
            }

            var currentValue = 0;
            if (useCrcProperty.boolValue)
            {
                currentValue = useCrcForCachedBundlesProperty.boolValue ? 1 : 2;
            }

            EditorGUI.showMixedValue = useCrcProperty.hasMultipleDifferentValues ||
                                       (useCrcProperty.boolValue &&
                                        useCrcForCachedBundlesProperty.hasMultipleDifferentValues);
            EditorGUI.BeginChangeCheck();
            var newValue = EditorGUILayout.Popup(AssetBundleCrcLabel, currentValue, AssetBundleCrcOptions);
            if (EditorGUI.EndChangeCheck())
            {
                useCrcProperty.boolValue = newValue != 0;
                if (newValue != 0)
                {
                    useCrcForCachedBundlesProperty.boolValue = newValue == 1;
                }
            }

            EditorGUI.showMixedValue = false;
        }
    }
}
