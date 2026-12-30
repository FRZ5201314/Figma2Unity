# 桌面联调样例

此生成器只用于复测账号流程。它会向当前设计文件写入合成页面。只在新建的空白草稿中运行。它不访问网络，FigmaBridge 与 Unity 均无需安装该生成器才能使用。

1. 在 Figma Desktop 的 Drafts 新建空白 Design。导入本目录的[样例生成器](manifest.json)和独立 FigmaBridge 仓库执行 `node src/cli.js setup` 生成的 dist/manifest.json。
2. 运行 `F2U Create Account Test Pages`。生成器加载 Inter Regular，检查文件只有一个空 Page，然后生成两页四个 360×640 Frame。若文件已有内容，请换一份空白稿。
3. 在独立 Unity 工程安装 Figma2Unity 0.8.1，创建 Canvas 并保存场景。示例使用 `Smoke:Canvas` 和空的 `Assets/A5Desktop`。按 [MCP 说明](../Figma2Unity.Mcp/README.md#setup) 配置客户端。在 FigmaBridge 本机终端执行 `node src/cli.js pair`，在插件中完成配对。确认连接的是这个草稿，再临时开启导出权限。
4. 将下面的请求交给同时连接两个服务的客户端。替换工程绝对路径与场景名。完成后关闭导出权限。

> 使用 $figma2unity 查看当前账号样例的全部页面，按分区、文案和缩略图选出正式账号流程，说明跳过原因。仅在工程 `<工程绝对路径>` 的 `Smoke:Canvas` 导入，每个界面一个 Prefab。输出目录为 Assets/A5Desktop，Prefab 放在其 Prefabs 子目录。用文字切图，参考图透明度为 0。确认来源后逐帧导出，整批预检全部通过再新建。禁止覆盖或忽略未保存场景。

## 复测检查

- `Account` 的 `Release` 分区包含登录和注册。`Account recovery` 包含找回密码、登录旧版。按页传 `maxScreens=1`，跟随游标读完四个候选，所有 `pageErrors` 为空。以当前文档、页面和节点 ID 为准。
- 每次使用 figma_export_design 导出一个选定 Frame，合并三个 path 到 figma2unity_import_packages 的 packages。使用 `textImportMode=Image` 和 `referenceAlpha=0`。预检前后比较 Assets 的路径与文件哈希。检查三份清单、三份诊断、三个 Prefab 与三个场景根，逐个复核 Layers 下的 Sprite，旧版界面应无输出。
- 未保存场景时重新提交应被拒绝。只在独立工程保存场景，再预检同批次并检查已有目标的保护。重开插件后重新查询 clientId 与 documentId，只有来源仍一致才复测更新。
- 多个界面会同时激活。逐个查看 Prefab，关闭 Reference 后再比较，保留原始裁剪设置。测试稿没有绑定按钮逻辑或可编辑文字。请按[安装与恢复指南](../../docs/install-recovery.md)核对预检结果、操作范围和回滚方式。
