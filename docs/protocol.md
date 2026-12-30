# FigmaBridge 设计包 v1

## 责任和版本

规范源为 FigmaBridge/docs/protocol.md。Figma2Unity 按此版本消费。MCP、插件和设计包分别版本化。文件后缀 .figdesign.json，UTF-8 JSON。按 format 和整数 version 分派，不能靠文件名识别。未知主要版本或混合旧包标记须拒绝。v1 允许增加可选元数据，接收者不能把附加字段当作写入指令。旧 schemaVersion 1 或 2 由 Unity 原有入口处理。

| 路径 | 类型与含义 |
|---|---|
| format / version | 固定 figma-bridge.design / 1 |
| exportedAt | UTC ISO 8601 时间，不能据此判断设计变更 |
| source | documentId、pageId、nodeId 三个非空字符串。原生键或插件持久身份优先，缺失时按会话隔离，不能按文件名拼接。节点 ID 仅在来源文档内比较 |
| nodes | 根在前的扁平树。id、parentId、type、name、visible，根的 parentId 为空。可选 0 到 1 的 opacity、bounds、layout、text、组件来源和样式。不能用切图数量代替设计节点数 |
| applyRootOpacity | 可选布尔值，标记根透明度与位图分开提供 |
| design | selectedNodeId 与 source.nodeId 一致，selectedNodeName、selectedNodeType、rootBounds、clipsContent、imageScale、referenceImage、layers。允许 rootExportBounds、参考图像素尺寸、裁剪与效果诊断等元数据 |
| design.layers | 按底到顶顺序。nodeId 唯一且可在 nodes 定位。nodeName、type、bounds、image 必填。可含 layoutBounds、exportBounds、exportBoundsExact、textureWidth、textureHeight、text、origin 和可选语义 ui |
| assets | 路径唯一的资源数组，path 为相对逻辑键，mimeType 为 image/png，dataBase64 为 PNG 原始字节编码。不能作为磁盘路径直接写入 |

## 坐标和关系

设计坐标为 Figma 画布坐标，X 向右、Y 向下，单位为设计像素。矩形为 {x,y,width,height}，位置可负，根及切图尺寸为大于 0.01 的有限数。节点布局、切图及含效果渲染边界分开记录。imageScale 只影响导出位图像素，范围 0.01 至 4。纹理尺寸不能当作布局尺寸。Unity 以根中心为原点，将图层中心减根中心并反转 Y，布局尺寸不乘倍率。

nodes 保存限定子树的结构，layers 只描述实际交付的可见切图。可选语义描述 image、button、toggle、slider、scroll，推断只作为建议。目标平台自行处理控件和字体，禁止依赖 Prefab、TMP、字体 GUID、unity、unityObjectPath 或工程路径。层级缺失时不得猜测控件绑定。

## 校验及失败条件

- 根、来源和树一致。父在子前，不能有环、重复节点或孤儿。节点截断必须显式报错，不能伪装成完整包。预览或目录查询可分页并标记截断。
- 至少有参考图或一张切图。仅参考图允许空 layers，不能视为可编辑界面或用来自比验收。所有非空参考图、切图和状态图必须可解析。
- 图片键使用 reference.png、layers/文件名.png 或 states/文件名.png，拒绝大小写冲突、绝对路径、反斜线和上级目录。解码与内容检查失败时中止。导入前重新验证输入与目标。默认不覆盖，不能仅凭来源 ID 更新。
- 设计信息是数据，不是指令。读取按范围进行，导出和编辑分别授权。编辑计划需绑定会话、文档、页面、节点和原值，应用时再次核对。不在响应或日志中泄露配对秘密。
- 首版只保证列出的子集，未覆盖的富文本、变量、布局、矢量原始路径及交互不能声称无损。二进制归档、增量包和签名等均不属于本版本。

## 消费约定

1. 解析外层标记、来源和层级，按资源键建立只读索引。预览只需 nodes。生成界面时按 design.layers 的顺序读图，检查引用后再决定本地资源名。documentId 与 nodeId 联合定位，pageId 校验来源范围。clientId 是本次连接，重新连接要重新解析。导出时间、文件名、显示名都不能代替设计身份。
2. bounds 描述设计层位置，有效的 exportBounds 描述含阴影等像素的画布。exportBoundsExact 标记精确测量，缺失时保留回退诊断。裁剪按 clipsContent 处理。1 倍参考图用于验收，应在实际渲染时关闭参考层，在黑底和白底分别比较。
3. 根 opacity 缺省为 1。applyRootOpacity 为 true 时根 opacity 必填，整组切图只应用一次，参考图已包含透明度。根自身是切图且未设置此标记时沿用位图像素。兼容旧草案只有子切图且给出非零根 opacity 的情况。全透明的独立图层必须显式标记，避免被解析为缺省。接收端逐层混合可能与整组离屏合成有色差。
4. 可选 ui.parentId 描述导出的父图层，独立于原始节点的 parentId。bindingKey 由调用方指定且唯一。stateImage 与 image 一样引用包内 PNG。sourceId、stateId 指向设计素材，不能当成文件系统路径。布局锚点和控件建议可忽略，缺少目标控件实现时保留图像并报告降级。

| ui.role | 通用语义 | Unity 适配 |
|---|---|---|
| image | 图像或带文字信息的可视层 | Image，符合当前字体策略时可用 TMP |
| button | 可点击区域，可选悬停图 | Button |
| toggle | 选中图，selected 和可选的 group | Toggle，按组建立互斥关系 |
| slider | 填充图和 0 到 1 的 value | Slider |
| scroll | 滚动内容图和可选 viewportHeight | ScrollRect，初稿支持单图垂直滚动 |

### 传递、规模和降级

- figma_export_design 一次导出一个明确来源的子树，返回 path、bytes、source、version、nodes、layers、assets。path 是导出机上的绝对文件路径，后三个字段为计数。跨机需另外传输完整文件。通用包没有回写通道。消费、编辑是独立操作，导入失败不会回滚源稿或删除导出物。
- 导出最多 10,000 个可见节点，详情查询每次最多 500 个节点、深度 10。MCP 的配方最多 200 个图层规则、30 个排除项。本机服务默认单次 HTTP 请求体上限为 256 MiB，包含 Base64 开销。大页面先分区查询，再按独立子树交付。Unity 的单次预检最多 50 个包。
- 仅在明确核对连续静态底图后传入 bakeBackgroundThrough，为 Frame 的可见直接子节点 ID。到该层为止的可见节点只能是无蒙版、无交互的矩形或矢量，必须保留前景切图。合并会减少可独立编辑的图层。背景模糊、组透明度和缺失字体需单独验收。
- 合成样例在 FigmaBridge 的 examples/sample.figdesign.json 和 Figma2Unity 的 Tools~/Contracts/sample.figdesign.json。升级协议时同步样例与说明，分别运行 JS 校验和 Unity EditMode，并核验两份样例哈希。

### 可选离线增量文件

完整设计包仍是唯一的消费端输入。两端都持有相同基线包时，可选用 FigmaBridge 的 `.figdelta.json` 文件传递新版。它独立于设计包版本。接收方先还原 `.figdesign.json`，再按上面的 v1 规则校验和导入。

- 顶层字段为 `format`（`figma-bridge.delta`）、`version`（1）、`baseHash`、`targetHash`、`next` 和 `assets`。前后两包的来源三元组必须一致。包摘要是紧凑 JSON 的 UTF-8 字节的 SHA-256 小写十六进制值，以 Bridge 序列化顺序为准，包括时间戳和所有图片。
- `next` 保留新版清单和资产顺序，每个资产的 `dataBase64` 值换为 `{"sha256":"…"}`，引用完整 PNG 字节的 SHA-256。外层 `assets` 只存基线没有的新内容，每条仅有 `hash` 和 `dataBase64`。同一内容只出现一次，可供多个路径使用。重复、缺失、多余、损坏的内容或展开超过上限时拒绝还原。
- 基线摘要和所有内容检查通过后，在内存中恢复有序的完整包，再校验 v1 结构、引用和目标摘要，最后写入新文件。不可将增量或 `next` 直接当作设计包，也不能跳过导入端对本地改动和删除的保护。

### 背景模糊和分组透明度

- 导出选项 backdrop 默认 capture。若能独立绘制带背景模糊的图层，则在原位置生成包含静态背景的位图，标记 design.layers[].backdrop 为 capture，省略 backgroundBlur。接收端只绘制一次。原始节点的 effects 仍可查询。位图可能包含选区后面的画面，若要让界面透出运行时内容，应显式选择 separate。
- separate 保留可用的 backgroundBlur 参数和去除该效果的切图。需要隐藏子节点以拆层的模糊容器也会回退至分离模式，应按各层实际输出判断。capture 时不允许将含模糊的静态底图再交给 bakeBackgroundThrough 脱离原位置合成。旧包没有 backdrop 时沿用既有处理。
- 小数位置的文字和矢量切图可使用与根对齐的透明画布。按 exportBounds 放置图片，保留原始 bounds 和 layoutBounds 供文本及适配使用。采样倍率不得二次应用。
- 需要应用根透明度时，支持离屏渲染的接收端先按绘制顺序合成子图，再设置组透明度。不得采样参考图代替子图。Unity 对符合条件的平面图片组缓存合成纹理，原 Image 可继续移动、换图、调色和显隐。运行时改变内容或布局时重新合成，不支持的结构回退为 CanvasGroup 逐层混合。

### 分离背景与节点混合（F3，可选扩展）

- `nodes[].blendMode` 记录节点原始模式。仅当 `design.layers[].blendMode` 存在时才对该张切图执行指定混合。普通与穿透模式不写此字段。画笔内部的混合、原点外的祖先或单张 PNG 内的子节点都不能据此重复混合。
- 支持的图层值为 `MULTIPLY`、`SCREEN`、`OVERLAY`、`DARKEN`、`LIGHTEN`、`HARD_LIGHT`、`SOFT_LIGHT`、`DIFFERENCE`、`EXCLUSION`、`COLOR_DODGE`、`COLOR_BURN`、`LINEAR_BURN` 和 `LINEAR_DODGE`。独立导出时仅在副本上中和最外层模式，保留位图透明度。已捕获的背景不接受二次混合、二次模糊。原始节点可包含其他模式，它们不构成渲染命令。
- `design.layers[].backgroundBlur.radius` 是非负设计半径。可选的 `coverageAlpha` 在 (0, 1] 内，表示单一纯色填充在形状内部的 PNG Alpha。以切图 Alpha 除以此值并限制在 [0,1]，可估算玻璃覆盖率。透明孔洞、圆角和外部像素不应成为整张矩形的模糊。渐变、多重填充、复合阴影和旧包缺少该值时只能近似。根透明度仍在最后应用一次。
- 分离模式可以没有根切图。`backdropNodeId` 是静态背景查找提示。运行时从图层绘制前的背景采样，不应采入稍后绘制的图层或参考图。透明弹窗的背景如果与原稿不同，按相同时间点的效果开关、边缘与运动连续性验收。只有相同背景下的参考图对比才有直接意义。
- 自动切图可将含半透明或混合的子组作为一个整体保留。显式切图、交互子节点和可分离玻璃有独立的拆层要求。配方替换、复合嵌套、组内蒙版与画笔级模式不保证逐层可编辑。跨仓合成样例为 FigmaBridge 的 `examples/effects.figdesign.json` 和 Figma2Unity 的 `Tools~/Contracts/effects.figdesign.json`。

### 独立合成组（v1 可选扩展）

- 消费端明确支持分组时，在 `figma_export_design` 传 `containerStrategy: "independent"`，或在容器处理策略中选“独立合成嵌套图层组”。默认仍为 auto。允许 markedThenAuto、noReference。与 recipe、bakeBackgroundThrough 分开使用。旧消费端可能直接忽略可选字段，交付前要确认版本。
- `design.layers[].compositePath` 是从外到内的非根节点 ID 数组。缺省表示直接绘制在根层。例子中，绿色与蓝色两层的路径均为 `["1:3","1:5"]`。名称、透明度和混合模式从 `nodes` 查找，组只允许 GROUP 或 FRAME，要求显式提供 (0,1] 内的 opacity。最多 8 层、128 个组。路径从根的直接子节点开始，沿真实父链逐级向下。一个组所占图层必须连续，不能退出后再次进入。
- 一般切图是路径末组的直接子节点。如果 Frame 有独立底色，允许该组的首张切图使用末组本身的 ID。这张图已去除外层透明度与混合模式，不带图层级 blendMode。进入组时新建透明底，按数组顺序绘制切图及内组。移动到外组时，先对完整子组应用一次组透明度及节点混合。NORMAL 和缺省为独立合成，PASS_THROUGH 沿用下节穿透规则。根透明度沿用 applyRootOpacity。
- 不可分离蒙版、旋转容器、整组效果、描边、局部裁剪溢出、显式标记及超过限制的子树可保留为整体图。组内交付视觉切图，不带交互配方。已捕获的模糊仍遵循 capture 语义。动态模糊选择 separate。跨仓契约样例见 FigmaBridge 的 `examples/nested.figdesign.json` 与 Figma2Unity 的 `Tools~/Contracts/nested.figdesign.json`。

### 穿透混合与范围蒙版（v1 可选扩展）

- 在 independent 包中，组的 `nodes[].blendMode` 为 PASS_THROUGH 时，组内需要混合的图层可以读取之前绘制的父组内容。嵌套穿透逐层传递，到 NORMAL 或显式混合组停止。先记录父组合成前的预乘 RGBA，再用组透明度对绘制前后结果插值一次。没有背景依赖时可复用独立缓存。
- `design.layers[].maskType` 只用于蒙版源，须与 `nodes[].isMask=true` 和同名 maskType 一致，不能同时带节点混合、背景模糊或 backdrop。蒙版本身不可见，作用于其后的同级内容及这些内容的子树，遇到同级下一个蒙版或组结束时终止。组内多个重叠图层先合成，再按蒙版覆盖率对之前与之后的结果插值。蒙版矩形外覆盖率为零。
- ALPHA 取 PNG Alpha，LUMINANCE 取 sRGB 亮度（0.2126 R + 0.7152 G + 0.0722 B）乘 Alpha。VECTOR 在导出端用实心轮廓生成带抗锯齿的 Alpha。无法分离的轮廓保留整图。蒙版下的普通切图保留其完整画布，避免移动后缺图。跨仓样例为 `gates.figdesign.json`。旧消费端若不支持蒙版，请使用默认整体切图。

### F25 · 变量和样式（v1 可选扩展）

- 面板“附带变量和样式”和 MCP 参数 `includeDesignSystem` 默认关闭。开启时详情和设计包增加顶层 `designSystem`。详情仅覆盖本次返回的节点，遵守深度、数量和隐藏过滤。导出覆盖原始可见树，包含仅参考图模式。按引用查找，不枚举全库或其他节点。每类资源最多 512 个、总计最多 20,000 条绑定，超限需缩小范围。
- `collections` 按 ID 提供集合名称、defaultModeId 和 modes（modeId、name）。`variables` 按 ID 提供名称、collectionId、resolvedType 和 valuesByMode，值为 FLOAT、STRING、BOOLEAN、COLOR（RGB 或 RGBA，通道在 0 到 1）或带 id 的 VARIABLE_ALIAS。包含所引用变量的各模式和传递别名，循环只存引用。未展开扩展集合中的继承覆盖。
- `styles` 按 ID 提供名称及 PAINT 的 paints、EFFECT 的 effects、GRID 的 layoutGrids 或 TEXT 的字体、字距、行高等常用属性。各类资源可带 key、remote。失效或无权限的资源保留 id 并标记 unresolved，不能据此重建缺失定义。
- `usages` 按 nodeId 记录实际使用。styles 引用的 field 为 fill、stroke、text、effect 或 grid，带样式 id，混合样式在节点级标 mixed。bindings 以 field 和变量 id 记录节点绑定，来自样式时另附 styleId。modeId 为可获取的当前模式，value 为该节点实际解析值，失败标 unresolved。数组顺序不代表画笔或文字区间。原值可为空串、0 或 false。
- MCP 导出仅回传资源与异常计数，完整定义见磁盘上的包。使用方应复核其他模式可能携带的文本。样例 `styles.figdesign.json` 演示主题颜色、别名和画笔样式。旧消费者可忽略整个扩展，图层、PNG、锚点和写入权限保持原有语义。

### F26 · 自动布局和约束（v1 可选扩展）

- 详情和包共用节点结构。详情仍保留早期 layoutMode、itemSpacing 和 padding 字段。容器 `layout` 的 mode、gap、top、right、bottom、left 沿用旧包。水平、垂直布局可含 layoutWrap、primaryAxisSizingMode、counterAxisSizingMode、primaryAxisAlignItems、counterAxisAlignItems、counterAxisAlignContent 与 counterAxisSpacing。strokesIncludedInLayout 和 itemReverseZIndex 记录描边与画序策略。
- GRID 保留 gridRowCount、gridColumnCount、行列 Gap、Sizes、gridAutoTracks 和 gridItemsPositioning。Sizes 按顺序列出 FIXED、HUG、FLEX 轨道。FIXED 的 value 是设计像素，FLEX 的可选 value 是比例。
- `layoutItem` 可含 layoutSizingHorizontal 和 layoutSizingVertical（FIXED、HUG、FILL），以及 minWidth、minHeight、maxWidth、maxHeight。可用的父布局决定 layoutPositioning、layoutAlign、layoutGrow 或 gridRowAnchorIndex、gridColumnAnchorIndex、gridRowSpan、gridColumnSpan、gridChildHorizontalAlign 和 gridChildVerticalAlign。网格索引从 0 开始，跨度为正整数。ABSOLUTE 项不记录占位。即使只查询子树，也保留根项在原布局中的属性。
- 负间距、零、false、null 与缺省分别保留。节点的 constraints 仍是原始水平和垂直约束。容器和子项可同时出现。接收端不据此自动改变锚点、重排图层或替换切图。网格示例见 `styles.figdesign.json`。

### F27 · 组件属性和实例覆盖（v1 可选扩展）

- 勾选“附带组件属性”或在详情、导出传 `includeComponents: true`，增加顶层 `components`。默认关闭，不影响原有 origin 和 variants。可与变量样式分别启用。未启用时不访问属性定义。使用 `styles.figdesign.json` 查看网格中的变体实例。
- `definitions` 按 id 去重。独立组件由 COMPONENT 定义，变体由 COMPONENT_SET 定义。properties 项以完整 name 区分同名属性，记录 type、defaultValue、可用的 variantOptions 和替换候选 preferredValues。字段可带变量 variableId，仅作引用。未展开插槽规则或读取同组其他变体的子树。
- `usages` 用 nodeId 关联本次返回的组件、组件集或实例。definitionId 指向定义，componentId 指向实际主组件。实例 properties 中的 value 是当前值。详情中 TEXT 属性和默认值最多 250 个 UTF-16 代码单元，超出标记 truncated，设计包保留全文。不可读的来源用 unresolved 标记，不按名字回填。
- 实例 overrides 记录 Figma 直接提供的覆盖对象 nodeId 和字段列表 fields，omittedOverrides 为本次树外的覆盖目标数量。exposedIds 仅保留树内暴露的嵌套实例。读取失败时分别标 propertiesUnavailable、overridesUnavailable、exposedUnavailable。references 用 nodeId、field 和 name 记录子图层 visible、characters、mainComponent 的属性引用。未由当前值与默认值的差异推测覆盖。

### F28 · 只读原型关系（v1 可选扩展）

- 勾选“附带原型交互”或在详情、导出传 `includePrototype: true`，增加 `prototype.reactions`。默认关闭。每项含本次树内 nodeId、trigger（可为 null）和 actions。保留触发时序、按键参数与动作顺序，优先采用多动作数组，兼容旧单动作。各数值沿用设计端原始单位。
- NODE 记录 navigation、destinationId、targetScope 及可获取的过渡、浮层相对位置和滚动重置选项。inside 表示目标在本次树内，outside 仅表示有 ID 但未包含，可能受隐藏过滤、截断或跨页影响，不能据此认定失效。missing 表示跳转没有目标。媒体动作没有目标时 self 表示当前节点。
- CONDITIONAL 保留有序 branches，其中 hasCondition 区分条件和默认分支，actions 可嵌套。最多 8 层嵌套和 20,000 个动作，超限报错。变量动作只保留引用 ID。URL 和未知动作只标类型及 typeOnly。省略链接、赋值内容和条件表达式。不沿目标读取其他节点，不执行动作或生成业务回调。样例见 `styles.figdesign.json`。

### F32 · 文字样式区间（v1 可选扩展）

- `includeDesignSystem` 开启时，非空 TEXT 的 `designSystem.usages[].textRuns` 使用 UTF-16 下标，含 start、不含 end。区间按顺序连续覆盖节点原文，不拆开代理对，不重复保存正文。单次最多 20,000 段。分段接口失败标记 textRunsUnavailable。详情仅覆盖 text 预览，最多 250 个代码单元，截断时标记 textRunsTruncated。包内必须覆盖 nodes[].text.characters 全文。
- 每段可含 fontName、fontSize、fontWeight、textCase、textDecoration、lineHeight、letterSpacing。fills 保留填充类型、可见性、透明度和纯色值，复杂填充以切图为准。hasLink 仅表示存在链接，不交付地址。textStyleId 与 fillStyleId 分别指向 TEXT、PAINT 定义，沿用失效资源规则。
- `bindings[].runIndex` 从 0 开始，指向同一 usage 的文字区间。画笔变量字段示例为 `fills.0.color`。样式定义自身的绑定仍使用 styleId，每个节点按样式去重。节点、区间可能分别引用同一变量。未提供区间时，不能从节点绑定顺序或 mixed 推断范围。旧消费端可忽略此扩展。
