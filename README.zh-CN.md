# Figma2Unity

[English](README.md) · **简体中文** · [更新记录](CHANGELOG.md) · [安装、升级和回退](docs/install-recovery.md)

把 Figma 画框导入 Unity，生成带有独立切图、文字和控件的 UGUI 层级或 Prefab。设计师用 FigmaBridge 导出一份 `.figdesign.json`，开发者拿到文件就能离线导入。手动流程无需 Token、Node.js 或 AI 客户端。

## 通过 Git 安装

安装 Git 并重启 Unity Hub 后，打开 **Window → Package Manager → + → Add package from git URL**，粘贴 Gitee 地址并点击 **Add**。

```text
https://gitee.com/furanzhang/figma2unity.git#v0.8.1
```

已有项目也可[修改清单中的同名依赖](docs/install-recovery.md)。安装后核对包名 `com.frz.figma2unity` 和版本 **0.8.1**。Unity 2019.4 请使用此补丁或更新的兼容版本。

**[下载离线安装包 0.8.1](https://github.com/FRZ5201314/Figma2Unity/releases/download/v0.8.1/com.frz.figma2unity-0.8.1.tgz)**　·　[下载 Figma 插件 0.1.0](https://github.com/FRZ5201314/FigmaBridge/releases/download/v0.1.0/FigmaBridge-Plugin-v0.1.0.zip)　·　[获取进度面板样例](https://raw.githubusercontent.com/FRZ5201314/Figma2Unity/v0.8.1/Tools~/Contracts/progress.figdesign.json)

![FigmaBridge 检查画框、Figma2Unity 导入设计包，并在 Unity 中驱动进度条和百分比](docs/images/demo-zh.webp)

演示使用[公开样例](Tools~/Contracts/progress.figdesign.json)。设计端由正式插件面板加载模拟选区，导入窗口和进度条画面来自 Unity 2022.3。进度条从 25% 走到 100%，百分比文字随绑定值变化。

## 第一次导入

1. **准备文字资源。** 通过 Git 安装后，使用可编辑文字时从 **Window → TextMeshPro** 导入 **TMP Essential Resources**。离线安装可在 Package Manager 选择 **Add package from tarball**，指定 `com.frz.figma2unity-0.8.1.tgz`。
2. **准备设计包。** 可以直接用上方样例。要导出自己的设计，请把 [FigmaBridge 插件](https://github.com/FRZ5201314/FigmaBridge/releases/download/v0.1.0/FigmaBridge-Plugin-v0.1.0.zip) 解压到固定目录，在 Figma Desktop 的 **Plugins → Development → Import plugin from manifest** 选择 `manifest.json`。选中一个画框，预检缺失字体与大图，再点击 **导出设计包**。
3. **指定导入位置。** 在场景中新建或选定 Canvas，打开 **Tools → Figma2Unity**，切换到 **设计包**。设置目标 Canvas 和独立的输出目录，勾选 **保存为 Prefab**，首次导入保持覆盖关闭。
4. **核对结果。** 选择 **验证字体和字形后转 TMP**，拖入一个 JSON 文件，核对预览后确认。使用样例时应看到一个进度条、一个按钮和三层 TMP 文字。示例的版本号使用故意缺失的字体，因此保留 PNG。

![0.8 设计包窗口，左侧选择文件，右侧设置 Canvas、字体和 Prefab](docs/images/editor-view.webp)

已有完整设计包时，安装 Unity 包后可跳到第 3 步。旧 `.figma2unity.json` v1/v2 仍可使用。收到 `.figdelta.json` 时，先按 [FigmaBridge 交付指南](https://github.com/FRZ5201314/FigmaBridge/blob/v0.1.0/README.zh-CN.md) 用生成增量时的原始基线还原完整包。

## 选择还原方式

| 目标 | 设置与检查 |
| --- | --- |
| 保留设计稿外观 | FigmaBridge 选择 **保留原稿背景**，Unity 点击 **应用静态还原设置**。文字保留 PNG，参考图透明度为 0。 |
| 修改文案 | 在 **字体映射** 配置项目 TMP 字体，使用字形验证模式。检查 `diagnostics.json` 中的回退原因。 |
| 接入脚本 | 对带有控件配方的设计包，使用 `FigmaScreenBindings` 按键访问控件。按钮业务逻辑由项目绑定。 |
| 安全更新 | **导入历史** 可按清单重建。更新受管理的 Prefab 前先预检，核对手工修改、资源引用和冲突。 |

<details>
<summary>查看字体映射与进度条绑定示例</summary>

![按字体族、字重和样式配置 TMP 映射](docs/images/editor-view-2.webp)

在已实例化的样例根对象上获取绑定组件。百分比由进度条驱动，更新进度只需一次调用。

```csharp
// root 是已实例化的样例根对象。
var bindings = root.GetComponent<FigmaUiImporter.FigmaScreenBindings>();
bindings.SetProgress("progress", 0.75f);
```

</details>

## 源码安装与 AI 工作流

本地源码可用 **Add package from disk** 指向仓库根目录的 `package.json`。如需 GitHub 源，可用以下地址安装同一版本。

```text
https://github.com/FRZ5201314/Figma2Unity.git#v0.8.1
```

需要批量导入或像素对比时，安装 Node.js 20+，在 **Tools → Figma2Unity AI Bridge** 启动 [Unity MCP 0.5.0](Tools~/Figma2Unity.Mcp/README.md)。设计端服务使用 45814，Unity 端使用 45813。只读预检无需开启编辑。由 AI 导出时，仅为已确认的画框临时开启导出权限，结束后关闭。

1. 用 `figma2unity_status` 和 `figma2unity_list_unity_targets` 确认工程。只需生成 Prefab 时选择返回的 `prefabOnlyTarget`，启用 `savePrefab`。
2. 将完整包路径传给 `figma2unity_import_packages`，先以 `dryRun=true` 检查输出路径和冲突。确认后再写入。
3. 用 `figma2unity_get_diagnostics` 检查缺失资源。需要黑白底像素对比时，请在导出时包含 1× 画框参考图，导入后调用 `figma2unity_compare_screens`。进度面板样例不含参考图。

<details>
<summary>渲染与布局：静态还原、动态背景、URP、嵌套组和输出结构</summary>

**静态设计还原**　FigmaBridge 的“背景模糊”选择“保留原稿背景”。在 Unity 的“设计包”页点击“应用静态还原设置”，再检查目标并选择文件。该操作保留文字 PNG，关闭图片射线、额外模糊和纹理压缩，参考图透明度设为 0。输出目录、Prefab 和覆盖开关保持原值。若需要字形验证或可编辑文本，可另选文本导入模式。

需要透出实时场景时，在设计端选择“分离，供运行时处理”，再由 Unity 选择模糊模式。已经捕获背景的图层不会重复添加模糊。平面图片组满足条件时会整体混合透明度。控件、TMP、嵌套布局等不适用时沿用 UGUI 默认混合。见[分组合成限制](docs/protocol.md)。

**动态背景与图层混合**

1. 在 FigmaBridge 把“背景模糊”设为“分离，供运行时处理”，保留独立底图与玻璃，导出设计包。
2. 在 Unity 选择“动态模糊（实时画面与下层 UI）”，关闭参考图或将其透明度设为 0，再选择设计包。静态还原预设会重置模糊模式。已按静态方式捕获的图层需要从 Figma 重新分离导出。
3. 内置管线在绘制玻璃前采样场景和已绘制 UI，可直接使用没有底图的弹窗。单层可在 FigmaLayerBinding 检查器切换。运行时通过 FigmaLayerEffect.Configure 修改半径、混合与覆盖率。带实时效果的文字保留 PNG。
4. 支持正片叠底、滤色、叠加等 [13 种节点级模式](docs/protocol.md)。半透明组首层是玻璃时，符合条件的平面图片可先合成前景。不适合整组合成的布局仍由 UGUI 逐层绘制，组透明度有近似误差。

**URP 安装与质量档**

- 已在 URP 12 和 14 的 Universal Renderer 验证。打开相机使用的 Renderer Data，点击 Add Renderer Feature，添加 **Figma Backdrop Feature**。使用不同 Renderer 的相机需要分别配置。无需打开全局 Opaque Texture。插件不自动修改工程的管线资源，未安装 URP 的工程不会引用其程序集。
- 在导入器选择“动态模糊（URP 共享背景）”。相机及世界空间画布读取透明阶段之前的不透明场景。Screen Space Overlay 读取相机透明阶段结束时的画面，Overlay Downsample 默认为 2。多张卡片共享同一背景，不能逐层读取同一 Overlay 上前面的 UI。未安装该功能时显示原图。HDRP 沿用相机兼容路径，XR 与 2D Renderer 未验证。
- FigmaLayerEffect 的 Quality 默认为 Balanced（24 个采样点），High 保留原 48 点，Fast 使用 12 点。可以用脚本调整 `effect.Quality`。高频细线或大半径出现颗粒时可切回 High。内置管线每个单独的实时面板仍需读取当前画面，叠加多个全屏效果前请测量 GPU 耗时。
- 移动端可独立选用 `group.Resolution = FigmaCompositeResolution.HalfOnMobile` 和 `effect.Quality = FigmaBlurQuality.FastOnMobile`，其他平台保持 Full 和 Balanced。桌面预览可设 Half 和 Fast。半分辨率沿子树只降一次，保留设计模糊半径，组内图标和图片文字也会变软，建议对细字单独检查。`group.CachedBytes` 只估算本组常驻颜色、透射率和蒙版权重纹理，不包含子组、临时缓冲和驱动开销。

**独立合成嵌套图层组**

1. 使用新版 FigmaBridge 的“独立合成嵌套图层组”或 `containerStrategy: "independent"`。需要动态玻璃时选“分离，供运行时处理”，导入时选择动态模糊。建议保留“禁用 Raycast Target”。不要同时指定响应式配方、静态底图合并或烘焙玻璃。
2. 导入会创建嵌套的 FigmaOpacityGroup。子图保留为 Image，文字以 PNG 呈现。修改子图颜色、位置或显隐时，只重新绘制有变化的组及其祖先。可在 CanvasGroup 调整组透明度，在 FigmaOpacityGroup 调整子组向父组的混合模式。根合成组最多支持四层玻璃联合采样。内部仅含普通叠加的 NORMAL 隔离组可传递底色上方的玻璃，子组内存在混合算子时保留隔离。按图层顺序缓存各层的覆盖与透射率，每个采样点从上向下追溯至相机，前景图标不进入采样。检查根组 `CameraGlassCount`、`UsesJointSampling` 和 `CachedBytes`。单层无蒙版时可使用紧凑缓存。多层或带范围蒙版时，每层额外一张 ARGB32，采用参与层中最高采样档。范围蒙版和半透明穿透组按整段结算，可在不同区域独立淡出。Alpha、亮度和矢量蒙版只影响同组内后续兄弟，直至下一道蒙版或组尾。穿透组按画序重放。独立组内的混合算子仍在透明底上计算，再用合成后的组图参与父级混合。

   根组支持 13 种非普通混合。用 `UsesLiveBlend` 检查是否启用。相机玻璃与实时颜色操作各有四个位置。`LiveBlendLayerCount` 包含第一层实时混合到最后参与层之间的普通图片和独立组，分段时还包括末尾普通前景。例如两层混合玻璃中间有一张普通图片，`CameraGlassCount` 为 2，`LiveBlendLayerCount` 为 3。操作过多时优先保留可完整处理的最上段，其他部分可退回局部合成。玻璃和混合各最多记录四个不同区间，完全重合的区间复用通道。区间超限时整组退回局部合成。

   底色图集只为非普通操作保留格子。范围透射率和蒙版权重分别按需要使用 R8、RG16 或 ARGB32，双通道优化从 Unity 2021.2 起启用。设备不支持时回退到可用格式。蒙版下方另有玻璃或不透明混合时，部分区域可能多走一路采样。逐层颜色差值共用相机采样，细密色纹、窄缝和大半径存在近似误差。URP 的适用平面图片堆栈也会使用此路径，其他 Canvas 的 Overlay 仍不可见。
3. 每组输出最多 4194304 像素，整棵树最多 16777216 像素，ARGB32 常驻输出上限 64 MiB，另需实时玻璃的透射率纹理和临时纹理。尺寸超限、旋转缩放、子图移动超出组边界、额外遮罩等情况会退回 UGUI。可检查 `IsCompositing` 和实际重绘计数 `Revision`。PASS_THROUGH 允许子层读取同一合成树中更早绘制的下层，NORMAL 组会隔离背景。FigmaOpacitySource 的 Mask Mode 支持 Alpha、亮度与矢量轮廓。移动蒙版可改变可见区域，超出组边界的部分会被裁掉。组外相机内容和额外遮罩仍可能与设计端不同。
4. `@prefab-only` 支持嵌套组增量同步，背景模糊选择 None 或受支持的 Dynamic。先预检，按 `group:` 与 `node:` 核对合并项、保留项及冲突。同一属性被两端改为不同值会停止。旧版未改动的组在首次更新时可通过清单中的子图父链补齐身份。参见[嵌套契约样例](Tools~/Contracts/nested.figdesign.json)。

建议使用独立输出目录评估动态效果。见[验证范围](docs/install-recovery.md)。

**窗口导航**　顶部 AI Bridge 按钮打开本机服务和智能体配置。设计包页显示离线导入相关项，倍率和切图由设计端决定。在线导入页可单独配置 REST 切图参数。导入历史页从清单重建，字体映射页管理项目字体。窄窗口改成单列，上下滚动即可查看完整设置和日志。

在输出目录内查看 `manifest.json`、`diagnostics.json` 和可选的参考图。新版设计包可在 `Shared` 目录复用切图。请保留清单、同步记录和 .meta，具体路径以清单为准。

Unity 2021.1 及以上新建 UI 时，带裁剪的画框如有与画框等大的普通底图，会使用 `FigmaFrameImage`（继承 `Image`）避免边缘重复淡化。底图超出视口、启用软边或加上阴影时仍按 UGUI 裁剪。已有 Prefab 的增量更新保留原组件。如需比较效果，先在独立目录用新版导出包重新生成。回退到缺少该脚本的包之前，请一并还原相匹配的 Prefab 和场景版本。

</details>

<details>
<summary>AI 连接、资源复用、增量同步和 REST API</summary>

### AI Bridge（可选）

1. 设计端按 FigmaBridge 的 setup 输出配置 MCP，用本机交互终端执行 `node src/cli.js pair` 并在插件中配对。设计端默认端口 45814。
2. 工程端打开 Tools / Figma2Unity AI Bridge，安装并启动 Unity 服务（Node.js 20+），选择客户端或复制 MCP 配置。端口 45813 只供 Unity。旧托管服务需等任务结束并关闭旧客户端后停止再升级。
3. 智能体调用 figma_status、figma_resolve_id 或 figma_list_pages 获取来源。使用 figma_export_design 导出，向 figma2unity_import_packages 传入返回的绝对路径。先调用 figma2unity_status 和 figma2unity_list_unity_targets 明确工程和目标。默认 dryRun=true，逐项核对并获授权后才传 false。
4. 下文涉及旧版 validate_plan、export_screens 和大写控件角色的内容仅用于兼容。新协议用小写角色，scroll 映射到 ScrollRect，工程字体在 Unity 端配置。详见 [MCP 指南](Tools~/Figma2Unity.Mcp/README.md)。

在业务工程试导入时，可用 `list_unity_targets` 返回的 `prefabOnlyTarget` 作为 `targetCanvasPath`，启用 `savePrefab` 并指定独立输出目录。插件会在临时预览场景中搭建 UGUI 并保存 Prefab，保留工作场景和全局字体映射。

**更新已有页面**　手动离线包、清单重建和 REST 导入会检查受管目录及覆盖目标。遇到保护提示时请使用 AI Bridge 预检同步，或选择独立目录和场景目标。纯 Prefab 在 Figma 改名后可保留原路径和 GUID，需使用原文件、节点、输出目录和 Prefab 目录。新名称与其他文件冲突时会停止。

**验收透明界面**　新版 `compare_screens` 会在黑底和白底各渲染一次，`changed` 只统计一次差异像素。若 `backgrounds` 缺失或只有黑底，透明区域变黑可能无法检出。纯参考图页面可保留参考层预览，无法与自身做还原比对。

### 公共资源、动态文字与增量同步

桥接导入时，`FigmaImports` 的直接子目录可按模块分别存放页面。例如 `Assets/FigmaImports/Shop` 和 `Assets/FigmaImports/Home` 中的新页面都使用 `Assets/FigmaImports/Shared`。同一 PNG 和压缩设置只生成一份切图。相同来源和版本的动态字体共用独立副本，相同定义的共享控件复用嵌套 Prefab。每个模块可指定各自的 `prefabFolder`，保留独立的页面、清单和同步记录。预检查看 `sharedFolder`、`newSprites` 和 `reusedSprites`。

旧页面更新时仍沿用原库。其他输出目录使用各自的 `outputFolder/Shared`。提取的复合组件留在所属模块。共同保留实际使用的 Shared、校验文件 `*.sha256~`、页面清单、`sync.json`、Prefab 与对应的 `.meta`。单独复制一个页面目录不足以离线重建。

新切图使用 `u_`（不压缩）或 `c_`（常规压缩）加 16 位十六进制摘要。新字体副本和组件也使用类型前缀加 16 位短名，完整来源键与内容一同校验。短名碰撞时回退到完整键。新建纯 Prefab 页面使用 `UI_页面名_节点号.prefab`，页面名最多 24 个 UTF-16 单元。旧资源原地复用，保留原 GUID 和路径。

用 `figma2unity_audit_shared` 查询 `Assets/FigmaImports` 可一起核对公共库和一级模块的旧库。`duplicateGroups` 与 `duplicateBytes` 按同类文件的实际内容统计，每组扣除一份。查看 `identicalPaths`、引用和校验结果后再判断。重复字节可能仍被不同 GUID、导入设置、运行时路径或清单引用。清理只针对指定根目录自己的 Shared，公共库清理会复核各模块记录。

配方为控件和可变文案填写页面内唯一的 `bindingKey`。百分比文字通过 `percentOf` 指向 Slider 的字段名。动态文字使用 `Verified`，缺少同款字体时可按字段指定项目 TMP 字体的 `fallbackFontGuid`。请核对诊断中的原字体、替代结果和渲染图。混合样式、特效或缺字会保留 PNG。

```csharp
// 示例中的字段名需与本页配方一致，组件位于生成的 Prefab 根节点。
var fields = screen.GetComponent<FigmaUiImporter.FigmaScreenBindings>();
fields.SetText("title", "正在准备");
fields.SetProgress("load", 0.68f);
var close = fields.Get<UnityEngine.UI.Button>("close");
if (close) close.onClick.AddListener(ClosePanel);
```

脚本自行管理事件解绑。未找到组件时 `Get<T>` 返回 null，PNG 文字或由进度驱动的文字不能通过 `SetText` 修改。进度以 Slider 的归一化值为准。用 `GetPercentSource("percent")` 核对文字关联的 Slider。

### 从已有设计中复用组件和素材

设计稿可以只交付部分页面。插件还原选中的设计，提供通用控件、组件 Prefab、图片和字体。未交付界面的布局、数据、事件与路由由用户和 AI 在项目内确认和实现。无需向插件注册项目脚本或面板。

1. 通过 `figma2unity_list_imported` 找到已导入的页面及 `prefabPath`，也可以直接使用导入结果中的路径。查询已有资源只需连接目标 Unity 工程。
2. 调用 `figma2unity_list_reusable_assets(projectPath, prefabPath)`。按生成图层返回节点 ID、设计名、控件类型和布局尺寸。每次默认 50 层，`limit` 可设为 1–100。若 `hasMore` 为真，将 `nextOffset` 作为下一次的 `offset`。
3. 有 `componentPath` 时可复用嵌套源 Prefab。要复现当前页面的按钮，先对照 `componentSprites` 和 `sprites` 的同名图槽，前者来自源组件，后者包含页面覆盖。没有组件路径时仍可使用图片路径或 `fontPath`。素材尺寸以像素计，同一图片可能用于多个图层或状态，按路径去重时保留各自用途。
4. 例如设计师只交付了一个弹窗，可列出它的面板图片、关闭按钮和字体，说明缺少哪些内容。新弹窗的排版与关闭行为留给项目侧确认。不要修改共享源来适配单个页面。

跨页查找用 `figma2unity_catalog_assets(projectPath, outputFolder)`。按 `kind` 查组件、Sprite、字体或设计组件族，按 `query` 筛选名称和变体值。检查 `skipped`、`unreadable` 和分页结果。每条最多列出 20 个使用位置，`count` 为匹配总次数。旧包缺少组件来源时，需重新导出才能识别变体。

要把卡片、列表项或按钮保存为独立 Prefab，在配方中将父层标为 Image 或 Button，单独列出图标和文字等子层。父层不使用 `shared` 或 `sourceId`。对保存后的页面调用 `figma2unity_extract_component(projectPath, prefabPath, nodeId)` 预检，核对节点、内部字段和输出路径。授权后回传 `version` 和 `dryRun=false`，生成独立版本。原页面保持不变，外部对象引用会阻断提取。

### 尺寸适配与视觉验收

在导出配方中启用 `responsive` 可沿用保留父级的 Figma 约束，或为图层指定 `anchorX`、`anchorY`。支持 MIN、MAX、CENTER、STRETCH 和 SCALE，纵轴 MIN 为顶部。父级被扁平化或属于 Auto Layout 时默认居中。项目控制页面根尺寸。调用 `render_unity` 时可传 `viewport`，例如 `{"width":1280,"height":720}`。检查 `visualLayers` 的实际坐标、文字行数和遮罩边界。

`compare_screens` 仅按原尺寸和 1× 参考图比对。查看 `analysis.candidates` 中的节点 ID 和 `evidence`，结合差异图复核位置、遮罩、文字换行、重复用图和层序风险。`changed` 与 `atDesign` 分别统计实际区域和设计区域内的差异像素，重叠区域不能相加。候选仅用于定位，修正前应核对原图。

### 更新与引用复核

出现结构冲突时检查 `structureReview` 的 `source`、`node`、`kind` 和 `detail`。重排位置 `before`、`after` 是从零开始的生成节点遍历序号，未知位置为 -1。若唯一冲突为设计侧同级重排，预检会返回 `reorderVersion`。取得明确授权后，针对单个 `@prefab-only` 目标传 `overwrite=true` 和相同的 `approvedReorder`，重新预检后再执行。页面、基线或包变化时重新复核。

删除图层或组、跨组移动、增删蒙版及跨越蒙版边界时，先检查 `removed`、`parent`、`maskScope` 和 `maskedBy`。Unity 返回 `prefabReferenceVersion=1` 时，v2 图片树允许保留已有按钮、业务子对象、组件、持久化回调和可核实的场景、Prefab、ScriptableObject 引用。可逐层追踪多级宿主 Prefab 的实例与覆盖，包括同名实例。检查 `referenceKept` 的目标与引用来源，`via` 表示当前引用所经的宿主。若回调指向待删对象、待删分支含手改、源对象或宿主无法确认，检查 `referenceBlocked` 或 `protected`，不会返回可执行的 `structureVersion`。改名、插入、重排和结构调整还会检查 Animator 与旧版 Animation 的相对路径。`animationKept` 表示曲线目标仍然唯一，`animationBlocked` 表示路径会失效、存在歧义或无法验证。Timeline 的 `timelineKept` 和 `timelineBlocked` 对应 Director 绑定、暴露的场景对象、动画轨道片段、无限片段和覆盖子轨道。场景内存在独立播放器或覆盖时需加载场景再复核。导入器不改写动画。核实运行时路径和动态引用并取得明确授权后，对同一个 `@prefab-only` 包传 `savePrefab=true`、`overwrite=true` 和对应的 `approvedStructure`。先跑 `dryRun=true`，确认通过再执行。不能与重排授权混用。旧授权随输入、引用文件或落盘状态变化失效，保留节点的文件 ID 和 Prefab GUID 会校验，移除图层不会清理共享切图。Unity 2021.2 起，资源依赖与导入产物版本都不变时可复用内存索引。重启编辑器或资源变更后，预检可在 `Library/Figma2Unity` 校验此前没有任何直接依赖的资源指纹。首次建立时有额外耗时。更换平台、编辑器版本或 Prefab 清单会使旧指纹失效。Prefab 和原本有依赖的文件仍实际查询。路径或结构更新写入前绕过两种缓存，逐项重新扫描。

用 `figma2unity_audit_shared(projectPath, outputFolder)` 按需扫描已保存的 Assets 依赖图和该导入根目录的清单与同步记录。可传 `assetNames` 过滤 `retiredAssets` 中的文件名。引用分直接、间接和记录三类，每类最多返回 12 个路径样例及完整计数。核对 `incomplete`、`unreadable`、`integrity`、`notFound`。即使为 `review`，也需人工检查运行时路径、外部包、未保存的场景和备份。工具不会删除资产。

#### 让智能体清理试导入资源

可以告诉智能体“检查当前工程 Assets/FigmaImports 里有哪些切图已经不用了，先列出候选、体积和保留原因”。仅需连接 Unity。

1. 调用 `figma2unity_cleanup_imports`，指定绝对 `projectPath` 和导入根目录 `outputFolder`。默认只预检未引用的共享切图、生成的 Button 或 Image 和动态字体副本。用户单独提取的复合组件始终保留。
2. 若要移除试导入界面，先用 `list_imported` 核实来源，再单独传入准确的 `manifestPaths`。仅接受具备完整 v2 基线、无本地修改、无外部引用的纯 Prefab 导入。不会清空目录或改场景。移走界面后重新预检共享资源。
3. 核对 `candidates`、`bytes`、`protectedItems` 和 `blockers`。静态依赖无法覆盖全部动态加载、外部配置和运行时拼接路径。确认范围和用途后，用候选的 `target` 列表作为 `assetNames` 或 `manifestPaths`，携带本次 `version` 和 `dryRun=false` 执行。缩小范围时先重新预检。
4. 成功后记录 `backupPath`。文件连同元数据和校验文件移至 `Library/Figma2Unity/Cleanup/<批次>/Assets`，此时只减少了 Assets 内的资源。清理 Library 前请将所需备份移到工程外。恢复时关闭 Unity，确认原路径没有新文件，按原相对路径复制回去，先恢复共享资源再恢复界面。

用户授权更新后，确认 Unity 的 `prefabSyncVersion=2`，以相同导入设置、来源和路径对 `@prefab-only` 执行 `import_packages`，先用 `dryRun=true`。新建为 `new`，未变为 `unchanged`，修改为 `modified`，冲突为 `conflict`。正式执行需显式开启 `overwrite`。未变页面跳过写入。

| 预检结果 | 如何判断 |
|---|---|
| `localPrefabChanges` | 页面有本地编辑或之前保留过本地编辑。脚本、监听和子物体需在运行时另验。 |
| `mergedProperties` | 将更新的生成属性，例如 `node:3:4/x`。新增图层另见 `addedLayers`。 |
| `preservedProperties` | 只有本地修改的受跟踪属性，例如手动调整的字号。 |
| `mergeConflicts` | 同一属性被双方改成不同值，或发生不支持的结构变化。还要查看 `error`。整批预检失败时不会写入。 |

v2 基线记录生成值摘要。通过节点 ID 合并布局、文字、图片及控件状态，保留原对象上的脚本和持久事件。允许插入不带业务字段的独立顶层图层，也可在已有合成组插入普通子图或全新的子组。共享控件换图使用实例覆盖。图片树的删除、换组和蒙版作用域变化按上文审批。遇到 protected、本地重排、控件类型或字段关联变动、平面与嵌套互转、场景或烘焙资源时，另选目录复核。v1 基线完整且无手改时可随首次设计更新升级。详见[备份与恢复](Tools~/Figma2Unity.Mcp/README.md#protected-prefab-sync)。

为减少碎图，可先用 `figma_analyze_screen` 核对背景、已有切图与交互状态，再将确认后的 `recipe` 按单帧导出。Unity 的 `Verified` 模式按字形选择 TMP 或保留 PNG。保存 Prefab 后用 `get_diagnostics`、`render_unity` 和 `compare_screens` 关闭参考层验收。升级时等任务结束，关闭 CLI，停止旧 Unity 服务，在连接中心重新安装并启动，再打开 CLI。FigmaBridge 单独升级。

工具说明和排查方法见 [MCP 说明](Tools~/Figma2Unity.Mcp/README.md)。首次验证可使用 [桌面联调样例](Tools~/DesktopFixture/README.md)，在新建空白草稿和独立工程中复测两页四个界面。如果 Figma Web 拦截 localhost 请求，请使用 Figma Desktop。

### REST API（可选）

`Tools/Figma2Unity` → `在线导入` → 填写 Token 和 File Key/URL → `加载 Figma 文件` → 选择目标 → `导入选中项`。

默认使用本地缓存；需要最新设计稿时点击 `强制重新加载`。限流时可在“已导入项目”列表中用本地 manifest 重建场景。

> ⚠️ REST 图片接口无法隐藏已导出的子级，父子同时导出可能重复叠加；严格场景请使用离线包。

### 主要选项

| 选项 | 默认 | 可选 |
| --- | --- | --- |
| 切图模式 | ExportSettings + 自动补齐 | 只导入 Export 节点 / 自动切片 / 仅参考图 |
| 容器策略 | 自动 | 严格 ExportSettings / 强制展开 |
| 文本模式 | 智能 | 验证字体和字形后转 TMP / TextMeshPro / 图片 |
| Prefab | 关闭 | 场景导入使用 `FigmaImport_` 前缀，新的纯 Prefab 默认使用 `UI_` 前缀，已有旧路径时沿用原路径 |
| 覆盖同名场景根节点 / Prefab | 关闭 | 开启后覆盖；关闭时同目录已有内容会中止 |

- **字体映射**：`Assets/FigmaImports/FigmaFontMapping.asset`。匹配顺序：PostScript 名称 → 字体族+样式 → 字体族+字重范围 → 字体族。
- **映射操作**：窗口可更新条目（扫描 `Assets/FigmaImports` 与当前输出目录）或应用到打开场景；未匹配使用 `DefaultFont`，且不会改写 `TMP Settings`。
- **文本转换**：选中带 `FigmaLayerBinding` 的 TEXT 节点，可在 Inspector 中切换 TMP ↔ fallback PNG。
- **诊断报告**：每次导入生成 `diagnostics.json`；REST 重叠风险写入 `warnings`。
- **参考图**：建议保留，用于切图尺寸和位置校准；关闭后仍按 PNG 尺寸导入。

</details>

## 已知限制

- REST 父子切图可能重复叠加，推荐使用 Figma 插件离线包。
- 旋转、蒙版、组透明度和混合效果取决于导出策略与渲染管线，需在目标设备验证。
- 混合样式文字可能保留 PNG。需要按钮、开关、进度条或滚动区域时，先确认设计包带对应的控件配方。业务事件由工程自行接入。
- 不转换 Auto Layout 为 Unity LayoutGroup，不自动生成九宫格。
- Page 可能较大，建议选择具体 Frame。

## 注意

- Token 保存在 `EditorPrefs`；遇到 429 可等待额度或改用离线包。
- 遇到证书错误时先检查系统时间、证书链和代理设置，也可改用离线设计包。
- 文件缓存位于 `Library/FigmaUiImporterCache`，不进入版本库。
- 覆盖导入会保留旧图。桥接导入请先用清理工具预检，手动导入的非共享文件需单独检查。
- 重新导入同一目录需要勾选覆盖，或更换输出目录。
- `maxTextureSize` 最高 `8192`；大 Frame 建议先只导参考图或只导 Export 节点。

## 开发与验证

EditMode 测试位于 `Tests/Editor`，在 Unity 中通过 `Window / General / Test Runner` 运行。

覆盖范围包括：路径/manifest、切图策略、`clipsContent`、诊断报告、离线包校验、重复导入保护、字体映射与 TMP 行距/字距、TMP ↔ PNG 转换。

已在 Windows 内置渲染管线下验证 Unity 2021.3.40f1 和 2022.3.62f1。Unity 2019.4.40f1 已验证包解析和编译，尚未完成该版本的全量功能回归。

## 文档

- [安装、升级和回退](docs/install-recovery.md) · [设计包 v1](docs/protocol.md)
- [Unity MCP](Tools~/Figma2Unity.Mcp/README.md) · [更新日志](CHANGELOG.md)

## License

MIT License © 2026 FRZ
