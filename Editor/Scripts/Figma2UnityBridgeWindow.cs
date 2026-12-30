using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    /// <summary>统一管理本机服务、CLI 配置、设计包导入与工程连接。</summary>
    internal sealed class Figma2UnityBridgeWindow : EditorWindow
    {
        private Vector2 _scroll;
        private Task<string> _task;
        private string _action, _notice, _versions;
        private bool _failed;
        private double _refresh;
        private UnityWebRequest _request;
        private Figma2UnitySetup.Result _status;
        private string _project;

        /// <summary>保留原菜单入口，打开窗口不会自动安装或修改 CLI 配置。</summary>
        [MenuItem("Tools/Figma2Unity AI Bridge")]
        public static void Open()
        {
            var window = GetWindow<Figma2UnityBridgeWindow>();
            window.titleContent = new GUIContent("Figma2Unity AI Bridge");
            window.minSize = new Vector2(520f, 440f);
            window.Show();
        }

        private void Begin(string action)
        {
            _action = action;
            _failed = false;
            _notice = L("处理中，首次安装需要从 npm 下载依赖…", "Working. First install downloads npm dependencies…");
            try { _task = Figma2UnitySetup.Run(action); }
            catch (Exception e) { Fail(e); }
        }

        private void Fail(Exception error)
        {
            _failed = true;
            _notice = error.GetBaseException().Message;
        }

        private void Complete()
        {
            try
            {
                var result = JsonUtility.FromJson<Figma2UnitySetup.Result>(_task.Result);
                if (!result.ok) throw new InvalidOperationException(result.message);
                if (_action == "check")
                {
                    _versions = result.message;
                    _notice = result.installed ? L("本机版本已就绪", "Local version ready") :
                        L("点击安装并启动，部署当前包。", "Install and start to deploy this package.");
                }
                else if (_action == "config")
                {
                    EditorGUIUtility.systemCopyBuffer = result.config;
                    _notice = L("已复制通用 MCP 配置", "MCP JSON copied");
                }
                else if (_action == "stop")
                {
                    _status = null;
                    _notice = L("已停止共享服务", "Shared service stopped");
                }
                else
                {
                    _status = result;
                    _notice = _action == "start" ? L("服务已启动", "Service running") :
                        _action + L(" 已配置，重启 CLI 后生效。", " configured. Restart your CLI.");
                    if (!Figma2UnityBridgeClient.Connected) Figma2UnityBridgeClient.Restart();
                }
                _refresh = 0;
            }
            catch (Exception e) { Fail(e); }
            finally { _task = null; }
        }

        private double _nextTick;

        private void OnEnable()
        {
            // 独立浮窗或主编辑器最小化时，Inspector 的刷新回调可能暂停。
            EditorApplication.update += RefreshService;
        }

        private void OnDisable()
        {
            EditorApplication.update -= RefreshService;
            _request?.Dispose();
            _request = null;
        }

        private void RefreshService()
        {
            if (EditorApplication.timeSinceStartup < _nextTick) return;
            _nextTick = EditorApplication.timeSinceStartup + .25;
            if (_task == null && _request == null && EditorApplication.timeSinceStartup < _refresh) return;
            if (_task != null && _task.IsCompleted) Complete();
            // 状态面板只读取连接摘要，避免把任务中的设计详情带回窗口。
            if (_request != null && _request.isDone)
            {
                try
                {
                    _status = _request.responseCode == 200 ?
                        JsonUtility.FromJson<Figma2UnitySetup.Result>(_request.downloadHandler.text) : null;
                }
                catch (Exception) { _status = null; }
                finally { _request.Dispose(); _request = null; }
            }
            if (_request == null && EditorApplication.timeSinceStartup >= _refresh)
            {
                _refresh = EditorApplication.timeSinceStartup + 3;
                var info = Figma2UnityBridgeClient.ReadBridgeInfo();
                if (info == null) _status = null;
                else
                {
                    _request = UnityWebRequest.Get("http://127.0.0.1:" + info.port + "/status?summary=1");
                    _request.timeout = 3;
                    _request.redirectLimit = 0;
                    _request.SetRequestHeader("Authorization", "Bearer " + info.token);
                    _request.SendWebRequest();
                }
            }
            Repaint();
        }

        // 服务与任务可能在 Layout 和 Repaint 之间完成。会增减控件的状态只在下一次布局生效。
        private Figma2UnitySetup.Result _layoutStatus;
        private string _layoutError, _layoutNotice, _layoutVersions;
        private bool _layoutFailed;

        private void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
            {
                _layoutStatus = _status;
                _layoutVersions = _versions;
                _layoutNotice = _notice;
                _layoutFailed = _failed;
                _layoutError = Figma2UnityBridgeClient.LastError;
            }
            EditorGUI.DrawRect(new Rect(0, 0, position.width, position.height), FigmaWorkspaceGui.Canvas);
            FigmaWorkspaceGui.Header("Figma2Unity  /  AI Bridge",
                L("本机连接与智能体配置", "Local service and agent setup"), false, _task != null);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            GUILayout.Space(12);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(14);
            EditorGUILayout.BeginVertical();
            FigmaWorkspaceGui.BeginPanel(L("本机服务", "Local service"));
            bool enabled = EditorGUILayout.ToggleLeft(L("允许此编辑器连接", "Enable editor connection"), Figma2UnityBridgeClient.Enabled);
            if (enabled != Figma2UnityBridgeClient.Enabled) Figma2UnityBridgeClient.SetEnabled(enabled);
            var service = _layoutStatus?.bridge;
            EditorGUILayout.LabelField(L("服务", "Service"), service == null ?
                (Figma2UnityBridgeClient.Connected ? L("已连接，等待服务详情", "Online, waiting for details") :
                 _request != null ? L("正在检查连接…", "Checking connection…") : L("未连接", "Offline")) :
                $"v{service.version}   ·   127.0.0.1:{service.port}   ·   MCP × {service.sessions}");
            // 显示实际连接的配置，避免把可导入旧服务误认为双仓版本。
            if (service != null && service.version != null && service.version.StartsWith("0.3.", StringComparison.Ordinal))
                EditorGUILayout.LabelField(L("当前连接旧版联合服务。升级前请完成任务并退出旧客户端。",
                    "Connected to the legacy service. Finish jobs and exit old clients before upgrading."), EditorStyles.wordWrappedMiniLabel);
            if (service != null && Version.TryParse(service.version, out var version) && version < new Version(0, 3))
                EditorGUILayout.HelpBox(L("当前服务尚无资源清理工具。完成任务并关闭 MCP 客户端后，依次点击「停止共享服务」「安装并启动」，再重开智能体。",
                    "Cleanup requires a newer service. Finish jobs and close MCP clients, then Stop shared service, Install and start, and reopen your agent."), MessageType.Info);
            EditorGUILayout.LabelField(L("当前工程", "Current editor"), Figma2UnityBridgeClient.GetStatusMessage());
            EditorGUILayout.SelectableLabel(Figma2UnityBridgeClient.ProjectPath, GUILayout.Height(18));
            if (!string.IsNullOrEmpty(_layoutError))
                EditorGUILayout.HelpBox(_layoutError, MessageType.Warning);

            using (new EditorGUI.DisabledScope(_task != null))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(L("检查环境", "Check tools"), GUILayout.Height(26))) Begin("check");
                    if (FigmaWorkspaceGui.Primary(L("安装并启动", "Install and start"), 26)) Begin("start");
                    if (GUILayout.Button(L("重连", "Reconnect"), GUILayout.Height(26))) Figma2UnityBridgeClient.Restart();
                    if (GUILayout.Button(L("停止共享服务", "Stop shared service"), GUILayout.Height(26)) &&
                        EditorUtility.DisplayDialog("Figma2Unity", L("此服务上的所有 Unity 工程都会断开。", "All Unity projects using this service will disconnect."),
                        L("停止", "Stop"), L("取消", "Cancel"))) Begin("stop");
                }
                if (!string.IsNullOrEmpty(_layoutVersions)) EditorGUILayout.LabelField(_layoutVersions, EditorStyles.wordWrappedLabel);
                if (!string.IsNullOrEmpty(_layoutNotice)) EditorGUILayout.HelpBox(_layoutNotice, _layoutFailed ? MessageType.Warning : MessageType.Info);

                EditorGUILayout.EndVertical();
                GUILayout.Space(10);
                FigmaWorkspaceGui.BeginPanel(L("智能体配置", "Agent setup"));
                EditorGUILayout.LabelField(L("首次安装需要 Node.js 20+ 和 npm。点击 CLI 名称注册到用户配置。", "Requires Node.js 20+ and npm. Click a CLI to register in user settings."), EditorStyles.wordWrappedLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Codex CLI", GUILayout.Height(26))) Begin("codex");
                    if (GUILayout.Button("Claude Code", GUILayout.Height(26))) Begin("claude");
                    if (GUILayout.Button(L("复制 MCP 配置", "Copy MCP JSON"), GUILayout.Height(26))) Begin("config");
                }
            }
            EditorGUILayout.EndVertical();
            GUILayout.Space(10);
            // FigmaBridge 独立运行，工程端只提供设计包的交接入口。
            FigmaWorkspaceGui.BeginPanel(L("导入设计包", "Import designs"));
            EditorGUILayout.LabelField(L("在独立的 FigmaBridge 中导出 .figdesign.json。可直接打开导入器，也可交给智能体预检。兼容旧版 .figma2unity.json。",
                "Export .figdesign.json in FigmaBridge. Use the importer or ask your agent to preflight it. Legacy .figma2unity.json packages are supported."), EditorStyles.wordWrappedLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (FigmaWorkspaceGui.Primary(L("打开导入器", "Open importer"), 26)) FigmaUiImporterWindow.Open();
                string directory = Path.GetDirectoryName(Figma2UnityBridgeClient.GetBridgeInfoPath());
                if (GUILayout.Button(L("打开本机目录", "Show data folder"), GUILayout.Height(26)) && Directory.Exists(directory))
                    EditorUtility.RevealInFinder(directory);
            }

            EditorGUILayout.EndVertical();
            GUILayout.Space(10);
            FigmaWorkspaceGui.BeginPanel(L("目标工程", "Target project"));
            var projects = Online(_layoutStatus?.unityClients);
            if (projects.Length > 0)
            {
                var paths = projects.Select(p => p.projectPath).ToArray();
                _project = Pick("Unity", paths, paths, _project ?? Figma2UnityBridgeClient.ProjectPath);
            }
            else
            {
                EditorGUILayout.LabelField(L("暂无可选工程", "No editors available"), EditorStyles.miniLabel);
            }
            // 复制时仍核对最新连接，避免在旧布局中复制刚刚断开的目标。
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_project) ||
                !Online(_status?.unityClients).Any(p => p.projectPath == _project)))
                if (GUILayout.Button(L("复制所选连接参数给智能体", "Copy selected targets for your agent"), GUILayout.Height(26)))
                {
                    EditorGUIUtility.systemCopyBuffer = JsonUtility.ToJson(new Target { projectPath = _project });
                    ShowNotification(new GUIContent(L("已复制目标", "Targets copied")));
                }
            EditorGUILayout.LabelField(L("最近命令", "Last command"), Figma2UnityBridgeClient.LastCommand ?? "");
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndVertical();
            GUILayout.Space(14);
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(12);
            EditorGUILayout.EndScrollView();
        }

        [Serializable]
        private sealed class Target { public string projectPath; }

        private static Figma2UnitySetup.Client[] Online(Figma2UnitySetup.Client[] clients)
        {
            return (clients ?? Array.Empty<Figma2UnitySetup.Client>()).Where(c => c.connected).ToArray();
        }

        // 用稳定键保持选中项，断线或顺序变化后不自动改选另一工程。
        private static string Pick(string label, string[] ids, string[] names, string selected)
        {
            int index = Array.IndexOf(ids, selected) + 1;
            var options = new[] { L("未选择", "Unselected") }.Concat(names).ToArray();
            int next = EditorGUILayout.Popup(label, index, options);
            return next == 0 ? "" : ids[next - 1];
        }
    }
}
