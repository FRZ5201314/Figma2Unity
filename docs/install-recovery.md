# Figma2Unity 安装与版本恢复

Figma2Unity 0.8.1 包含 Unity 导入器和可选的 Unity MCP 0.5.0。设计端使用 [FigmaBridge 0.1.0](https://github.com/FRZ5201314/FigmaBridge)。完整 v1 设计包可以离线交接。

## 用 Git 安装或升级

安装 Git 后重启 Unity Hub 与编辑器。打开 **Window → Package Manager → + → Add package from git URL**，粘贴以下完整地址。

```text
https://gitee.com/furanzhang/figma2unity.git#v0.8.1
```

已有本地依赖时，也可直接替换 `Packages/manifest.json` 的 `dependencies` 对象中同名条目的值。保留其余包和 JSON 逗号，避免重复声明。

```json
{
  "dependencies": {
    "com.frz.figma2unity": "https://gitee.com/furanzhang/figma2unity.git#v0.8.1"
  }
}
```

若使用 GitHub，可改为 `https://github.com/FRZ5201314/Figma2Unity.git#v0.8.1`。如果工程内嵌了同名包，需先检查并处理其中的本地改动。等待 Unity 解析后，核对 Package Manager 的版本、菜单 **Tools → Figma2Unity** 和 `Packages/packages-lock.json` 中的 `source` 为 `git`。项目已跟踪锁文件时，将锁文件与清单一起提交。固定标签不会随主分支前进，升级时显式更换标签。

## 其他安装方式与首次确认

1. 在独立工程的 Package Manager 中选择 **Add package from tarball**，指定 `com.frz.figma2unity-0.8.1.tgz`。也可以通过 **Add package from disk** 选择源码根目录的 `package.json`。核对 `Packages/packages-lock.json` 中的来源和 Package Manager 中的版本。使用 TMP 文字前请导入 TMP Essential Resources。
2. 从设计包入口选择本仓库的 `Tools~/Contracts/sample.figdesign.json`，在独立输出目录试导入。按实际 Prefab 检查层级和缺失引用。真稿先核对字体映射、画框参考图、切图和目标路径。未匹配字体在 Verified 模式下可保留为切图。
3. 需要 AI 时安装 Node.js 20+，在 Tools / Figma2Unity AI Bridge 安装、启动服务并获取客户端配置。Unity 默认使用 45813。FigmaBridge 使用 45814，需在设计端单独安装和配对。无需将凭据发给智能体。
4. 从 MCP 用 `figma2unity_status` 核对工程，再用 `figma2unity_list_unity_targets` 选择目标。用 `figma2unity_import_packages` 先预检。只交付 Prefab 时使用 `@prefab-only`，核准后才写入。再次导入同一来源应显示 `unchanged`。有本地冲突时先检查具体属性和已有引用。

### 可选的命令行验证

在 Unity 包根目录运行。第一条命令会部署到当前用户的托管目录并输出配置，第二条核对安装状态。二者均不注册外部客户端。

```sh
node Tools~/Figma2Unity.Mcp/src/setup.js config
node Tools~/Figma2Unity.Mcp/src/setup.js check
```

仅运行时安装可以直接使用以上入口。开发回归需在包含 `Tools~/Figma2Unity.Mcp/README.md`、`Tools~/Contracts` 和 `Tools~/DesktopFixture` 的源码检出中，进入 `Tools~/Figma2Unity.Mcp` 执行以下命令。不要在 Unity 的 PackageCache 下安装开发依赖。

```sh
npm ci --ignore-scripts
npm run test:setup
npm test
```

## 升级与回退

- 记录工程、包依赖和生成资产对应的 Git 提交。等待任务完成并关闭 MCP 客户端。使用旧版的 AI Bridge 窗口停止共享服务，或运行 `node Tools~/Figma2Unity.Mcp/src/setup.js stop`。仅使用离线导入时可以跳过服务操作。
- 切换包版本，重新核对依赖来源和编译结果。若使用托管服务，重新安装并启动，核对 MCP 工具列表。保留同步清单与共享精灵，先做预检。切勿把导入版本切换当成授权删除图层。发生结构变更时，审查本次预检给出的变更和受影响引用。
- 回退要同时选用匹配的场景、Prefab、同步清单和包依赖。旧项目原有的 `Image` 不会在无变化重导时自动替换。新版在 Unity 2021.1 起可为画框等大的底图生成 `FigmaFrameImage`。旧包中没有该类，不能只降级包再保存含这个组件的资产。若发生缺脚本，先恢复提供该类的版本，再核对项目提交。
- 设计端升级不改变 v1 读取入口。收到 `.figdelta.json` 时，在新版 FigmaBridge 使用原始基线还原，向 Unity 传完整的 `.figdesign.json`。同稿另一次导出的时间和内容可能已变，不能替代原始基线。老式 `.figma2unity.json` v1、v2 仍走兼容入口。

## 兼容范围

| 环境 | 已核对的能力 |
| --- | --- |
| Windows，Unity 2021.3.40f1 和 2022.3.62f1，内置渲染管线 | UGUI 与 Prefab、TMP 字形验证、设计包、编辑模式和播放模式测试 |
| Unity 2022.3.62f1 | 跨进程恢复、预检、已完成的 Prefab 跳过写入 |
| FigmaBridge 0.1.0 | 完整 v1 设计包。旧版 .figma2unity.json 仍可直接导入 |
| Node.js 20+ | 可选 Unity MCP 服务。Windows 回归环境使用 Node.js 24.15.0 |

Unity 2019.4.40f1 已验证包解析和编译，尚未完成该版本的全量功能回归。请在目标渲染管线、业务字体、设备和实际页面上分别验收。回退后发现缺脚本时避免保存受影响的 Prefab。

## 0.5 服务的批次恢复

先用新版服务核对 list_unity_targets 返回 importRecoveryVersion 1。新服务和旧编辑器仍可常规导入，缺少此标记时不要请求续传。0.4 服务没有 resumeJobId 参数，必须先更新。

1. 首次正式任务预检全部通过后，Unity 在 Library/Figma2Unity/Imports 写入记录。保留原包、参数和 jobId。不要清空 Library。预检不会创建新记录。
2. 断线后先确认原操作是否还在执行。用 figma2unity_job_status 仅传 projectPath 可查最近 20 个任务，再加 jobId 查看 checkpoint.entries，index 从零开始。imported 和 unchanged 已完成，pending 或 skipped 未执行，restored 表示已回滚，failed 和 unconfirmed 要先检查残留。
3. 向 figma2unity_import_packages 传原工程、完整包列表、相同顺序和设置，增加 resumeJobId，保持 dryRun=true。核对 previousState 和 syncStatus。输入、目标或文件摘要有变化时，检查失败原因。不要删除共享文件，未保存的场景改动单独确认。
4. 预检通过并经授权才传 dryRun=false，记录新的任务号。已核实的页面不会重写。恢复流程不会自动保存场景。

联合回归时，在 Tools~/Figma2Unity.Mcp 执行 npm run test:contracts -- ../../../FigmaBridge，末尾可换成另一个检出目录。2026-12-30 的 Windows 隔离验证通过两个版本各 182 项编辑模式和 29 项插件播放模式用例，以及三次重启之间的取消、预检与恢复。测试使用合成设计包。
