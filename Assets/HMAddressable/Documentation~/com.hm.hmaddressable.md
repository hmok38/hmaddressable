# HMAddressable 资源构建生命周期回调

通过 [HMAddressablesEditor](../Editor/HMAddressablesEditor.cs) 整理资源分组或构建资源时，插件会自动调用项目实现的接口。按需实现其中一个或多个即可，无需手动注册。

## 四个回调

| 执行顺序 | 接口与方法 | 触发时机和用途 |
|---|---|---|
| 1. 更新分组前 | [IHMAddressablesBeforeUpdateGroups](../Editor/IHMAddressablesBeforeUpdateGroups.cs) · `OnBeforeUpdateGroups` | 插件取得平台配置表后、校验具体配置和扫描目录前。可切换 `context.Config`、生成并导入资源、调整目录归属和打包模式。 |
| 2. 更新分组后 | [IHMAddressablesAfterUpdateGroups](../Editor/IHMAddressablesAfterUpdateGroups.cs) · `OnAfterUpdateGroups` | 母包完成分组和重复依赖处理，或热更完成资源迁移后。可检查分组或调整 Address。回调结束后插件执行最终 Label 校验。 |
| 3. 打包资源前 | [IHMAddressablesBeforeBuildAssets](../Editor/IHMAddressablesBeforeBuildAssets.cs) · `OnBeforeBuildAssets` | 分组和 Label 校验通过后，调用 Addressables 构建接口前。可检查当前 Profile 和构建条件。 |
| 4. 打包资源后 | [IHMAddressablesAfterBuildAssets](../Editor/IHMAddressablesAfterBuildAssets.cs) · `OnAfterBuildAssets` | 构建结果通过检查后、插件最终保存与刷新前。通过 `AddressablesPlayerBuildResult result` 读取构建结果，检查或整理产物。 |

分组后的修改不会触发新一轮依赖分析或 Label 分片。要让新资源参与本次分组，请在第 1 阶段返回前完成导入，并确保所在目录已纳入配置。热更沿用已发布组的打包模式，配置中的模式变更在下次母包整理时生效。

## 触发入口

在 Unity 的 **HMAA资源管理** 菜单操作，或在编辑器脚本中调用下列 `HMAddressablesEditor` 静态方法。表中列出每个入口成功时触发的阶段。

| 菜单 | 公共方法 | 阶段 |
|---|---|---|
| 更新(创建)资源分组并处理重复依赖 | `BuildAddressablesSettingsMenuItem(bool beTest)` | 1 → 2 |
| 检查资源升级并设置升级组 | `CheckForContentUpdateRestructionsMenuItem(bool beTest)` | 1 → 2 |
| 一键打出包资源(正式包) | `BuildAddressablesAssetsMenuItem()` | 1 → 2 → 3 → 4 |
| 一键打出包资源(测试包) | `BuildAddressablesTestAssetsMenuItem()` | 1 → 2 → 3 → 4 |
| 一键打更新资源包(正式包) | `BuildUpdateMenuItem()` | 1 → 2 → 3 → 4 |
| 一键打更新资源包(测试包) | `BuildUpdateTestMenuItem()` | 1 → 2 → 3 → 4 |

两个独立分组菜单默认使用正式环境。通过代码调用时，传入 `beTest: true` 可使用测试环境。直接从原生 Addressables 窗口构建、构建 Player 或进入播放模式不会触发这四个接口。

## 接入示例

将下面的代码保存为 `Assets/Editor/ResourceBuildLog.cs`。如果项目使用自定义程序集，请将示例放在仅面向 Editor 的程序集中，并引用 `HMAddressable.Editor`、`HMAddressable.Runtime` 和 `Unity.Addressables.Editor`。

```csharp
using HM.Editor;
using UnityEditor.AddressableAssets.Build;
using UnityEngine;

namespace Game.Editor
{
    /// <summary>在 Console 中记录资源分组和构建的各个阶段。</summary>
    public sealed class ResourceBuildLog : IHMAddressablesBeforeUpdateGroups,
        IHMAddressablesAfterUpdateGroups, IHMAddressablesBeforeBuildAssets, IHMAddressablesAfterBuildAssets
    {
        /// <summary>同一阶段内，负权重的实现会先于本类执行。</summary>
        public int callbackOrder => 0;

        /// <summary>记录本次操作的目标平台和构建类型。</summary>
        public void OnBeforeUpdateGroups(HMAddressablesBuildContext context)
        {
            Debug.Log($"更新分组前，平台 {context.BuildTarget}，热更 {context.IsContentUpdate}，测试 {context.IsTest}");
        }

        /// <summary>读取本次使用的配置和整理后的分组数量。</summary>
        public void OnAfterUpdateGroups(HMAddressablesBuildContext context)
        {
            Debug.Log($"更新分组后，配置 {context.Config.name}，共 {context.Settings.groups.Count} 个组");
        }

        /// <summary>查看即将用于构建的 Profile。</summary>
        public void OnBeforeBuildAssets(HMAddressablesBuildContext context)
        {
            var settings = context.Settings;
            string profile = settings.profileSettings.GetProfileName(settings.activeProfileId);
            Debug.Log($"打包资源前，当前 Profile 为 {profile}");
        }

        /// <summary>读取成功构建的耗时和运行时设置文件路径。</summary>
        public void OnAfterBuildAssets(HMAddressablesBuildContext context, AddressablesPlayerBuildResult result)
        {
            Debug.Log($"打包资源后，耗时 {result.Duration:F2} 秒，设置文件 {result.OutputPath}");
        }
    }
}
```

Unity 编译完成后，执行任意一个分组入口，Console 中应依次出现“更新分组前”和“更新分组后”。执行一键构建并成功时，还会依次出现“打包资源前”和“打包资源后”。

## 回调上下文

同一次操作的所有回调共享一个 [HMAddressablesBuildContext](../Editor/HMAddressablesBuildContext.cs)。除 `Config` 可以在更新分组前赋值外，其余属性均为只读。

| 属性 | 含义 |
|---|---|
| `BuildTarget` | 操作开始时的 Unity 构建目标。操作期间不要切换构建目标。 |
| `IsContentUpdate` | `true` 表示热更，`false` 表示母包。独立整理分组时也可以据此区分两种流程。 |
| `IsTest` | `true` 使用 `TestProfile`，`false` 使用 `Default`。插件在整理分组时才切换 Profile，分组前应通过此属性判断环境。 |
| `PlatformConfig` | 当前的 `HMAddressablePlatformConfig` 平台配置表。 |
| `Config` | 当前平台对应的 `HMAddressablesConfig`。尚未关联配置时，读取会记录错误并返回 `null`，可先在分组前赋值。 |
| `Settings` | 当前的 `AddressableAssetSettings`。首次创建母包设置前可能为空。 |

### 切换资源配置

在 `OnBeforeUpdateGroups` 中，将目标 `HMAddressablesConfig` 资产赋给 `context.Config` 即可切换配置。若需按路径加载，在上例文件开头添加 `using HM;` 和 `using UnityEditor;`，将以下代码放入该方法，并替换为项目中的配置路径。

```csharp
var config = AssetDatabase.LoadAssetAtPath<HMAddressablesConfig>(
    "Assets/HMAddressables/Resources/ConfigHMAddressables.asset");
context.Config = config;
```

赋值会立即更新当前平台的映射，后续回调、目录校验、分组和构建都会读取新配置。平台表必须存在。当前平台缺少条目时，插件会补充条目。

如果当前平台有重复条目、配置为空或配置尚未保存为项目资产，赋值会失败。离开更新分组前阶段后，再给 `context.Config` 赋值会抛出 `InvalidOperationException`。

## 发现与排序

- 插件通过 Unity 的 `TypeCache` 查找当前编辑器已加载程序集中的实现。实现类必须是具有公共无参构造函数的普通 C# 类，不能继承 `UnityEngine.Object`。插件会跳过抽象类和未闭合泛型。
- 四个接口都继承 `IOrderedCallback`。同一阶段按 `callbackOrder` 从小到大执行，例如 `-100 → 0 → 100`。权重相同时，插件先比较程序集名称，再比较类型全名，两次比较都使用区分大小写的 `StringComparer.Ordinal`。
- 权重只在当前阶段内生效。同一类实现多个接口时，插件在一次操作内复用该实例，下一次操作重新创建。不同阶段需要不同权重时，可分别实现对应接口。

## 失败与取消

回调在编辑器主线程同步串行执行。请在方法返回前完成工作，避免使用 `async void`。回调中再次调用分组或构建入口会报错。

构造实例、读取权重或执行回调时抛出异常，插件会报告阶段和实现类，并停止剩余操作。抛出 `OperationCanceledException` 可取消操作。更新分组后回调失败时，插件会尝试按分组快照恢复。

只有构建成功且插件检查通过，才会进入打包资源后阶段。原生构建没有返回结果、`result.Error` 非空或热更内置 Shader 检查失败时，插件会停止。打包后回调自身抛出异常时，已生成的产物可能仍然存在。
