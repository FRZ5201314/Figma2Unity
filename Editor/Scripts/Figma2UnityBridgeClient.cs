using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FigmaUiImporter;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    /// <summary>
    /// Unity 端的本地桥客户端。使用 UnityWebRequest 在主线程轮询，避免后台线程访问 AssetDatabase，
    /// 也让域重载后可以重新建立长轮询。
    /// </summary>
    [InitializeOnLoad]
    internal static class Figma2UnityBridgeClient
    {
        private const string EnabledPref = "Figma2Unity.Bridge.Enabled";
        private const float RetryDelaySeconds = 5f;
        private const int PollWaitSeconds = 25;
        // 旧版 Editor 找不到此路径时会安全拒绝，不会误写当前 Canvas。
        internal const string PrefabOnlyTarget = "@prefab-only";

        private enum BridgeState
        {
            Stopped,
            Connecting,
            Polling,
            Posting,
            WaitingRetry
        }

        private static BridgeState _state = BridgeState.Stopped;
        private static bool _enabled;
        private static bool _connected;
        private static int _port;
        private static string _token = string.Empty;
        private static string _projectPath = string.Empty;
        private static string _projectName = string.Empty;
        private static string _lastError = string.Empty;
        private static string _lastCommand = string.Empty;
        private static float _nextRetryAt;
        private static UnityWebRequest _request;

        static Figma2UnityBridgeClient()
        {
            // 批处理/CI 不启动本地轮询，避免无意义的后台连接。
            if (Application.isBatchMode)
            {
                _enabled = false;
                return;
            }

            _projectPath = GetProjectPath();
            _projectName = new DirectoryInfo(_projectPath).Name;
            // 默认开启：只有 MCP 服务在运行时才会真正连上，未运行时静默重试。
            _enabled = EditorPrefs.GetBool(EnabledPref, true);
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            if (_enabled)
            {
                Start();
            }
        }

        public static bool Enabled
        {
            get { return _enabled; }
        }

        public static bool Connected
        {
            get { return _connected; }
        }

        public static int Port
        {
            get { return _port; }
        }

        public static string ProjectPath
        {
            get { return _projectPath; }
        }

        public static string LastError
        {
            get { return _lastError; }
        }

        public static string LastCommand
        {
            get { return _lastCommand; }
        }

        public static void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            EditorPrefs.SetBool(EnabledPref, enabled);
            if (enabled)
            {
                Stop();
                Start();
            }
            else
            {
                Stop();
            }
        }

        public static void Restart()
        {
            Stop();
            if (_enabled)
            {
                Start();
            }
        }

        /// <summary>供连接窗口显示当前编辑器连接状态。</summary>
        public static string GetStatusMessage()
        {
            if (!_enabled)
            {
                return L("自动化桥已禁用。", "Automation bridge is disabled.");
            }

            if (_connected)
            {
                return F("已连接 MCP 桥（端口 {0}）。", "Connected to MCP bridge on port {0}.", _port);
            }

            if (!string.IsNullOrEmpty(_lastError))
            {
                return F("未连接：{0}", "Disconnected: {0}", _lastError);
            }

            if (_state == BridgeState.Connecting)
            {
                return L("正在连接 MCP 桥...", "Connecting to MCP bridge...");
            }

            return L("等待 MCP 桥启动。", "Waiting for the MCP bridge.");
        }

        private static void Tick()
        {
            if (!_enabled)
            {
                return;
            }

            try
            {
                Pump();
            }
            catch (Exception exception)
            {
                FailAndRetry(exception.Message);
            }
        }

        private static void Pump()
        {
            switch (_state)
            {
                case BridgeState.WaitingRetry:
                    if (Time.realtimeSinceStartup >= _nextRetryAt)
                    {
                        Start();
                    }
                    break;

                case BridgeState.Connecting:
                case BridgeState.Polling:
                case BridgeState.Posting:
                    if (_request != null && _request.isDone)
                    {
                        UnityWebRequest request = _request;
                        _request = null;
                        BridgeState previousState = _state;
                        try
                        {
                            if (previousState == BridgeState.Connecting)
                            {
                                HandleConnectResponse(request);
                            }
                            else if (previousState == BridgeState.Polling)
                            {
                                HandlePollResponse(request);
                            }
                            else
                            {
                                HandlePostResponse(request);
                            }
                        }
                        finally
                        {
                            request.Dispose();
                        }
                    }
                    break;
            }
        }

        private static void Start()
        {
            DisposeRequest();
            _connected = false;
            _lastError = string.Empty;

            Figma2UnityBridgeInfo info = ReadBridgeInfo();
            if (info == null || info.port <= 0 || string.IsNullOrEmpty(info.token))
            {
                FailAndRetry(L(
                    "未找到 MCP 桥。请先启动 figma2unity MCP 服务。",
                    "MCP bridge not found. Start the figma2unity MCP server first."));
                return;
            }

            _port = info.port;
            _token = info.token;

            try
            {
                var payload = new Figma2UnityBridgeRegisterRequest
                {
                    token = _token,
                    projectPath = _projectPath,
                    projectName = _projectName,
                    unityVersion = Application.unityVersion
                };
                _state = BridgeState.Connecting;
                _request = CreateJsonRequest(BuildUrl("/unity/register"), "POST", JsonUtility.ToJson(payload));
                _request.SendWebRequest();
            }
            catch (Exception exception)
            {
                FailAndRetry(exception.Message);
            }
        }

        private static void HandleConnectResponse(UnityWebRequest request)
        {
            if (!IsSuccess(request) || request.responseCode != 200)
            {
                FailAndRetry(DescribeFailure(request, L(
                    "无法连接 MCP 桥。",
                    "Failed to connect to the MCP bridge.")));
                return;
            }

            _connected = true;
            _lastError = string.Empty;
            _state = BridgeState.Polling;
            StartPoll();
        }

        private static void StartPoll()
        {
            try
            {
                string url = BuildUrl(
                    "/unity/poll?projectPath=" + Uri.EscapeDataString(_projectPath)
                    + "&wait=" + PollWaitSeconds * 1000);
                _request = UnityWebRequest.Get(url);
                // 避免连接失败时把配对凭据带进 URL 和编辑器诊断。
                _request.SetRequestHeader("Authorization", "Bearer " + _token);
                _request.timeout = PollWaitSeconds + 10;
                _state = BridgeState.Polling;
                _request.SendWebRequest();
            }
            catch (Exception exception)
            {
                FailAndRetry(exception.Message);
            }
        }

        private static void HandlePollResponse(UnityWebRequest request)
        {
            if (request.responseCode == 204)
            {
                StartPoll();
                return;
            }

            if (!IsSuccess(request) || request.responseCode != 200)
            {
                FailAndRetry(DescribeFailure(request, L(
                    "MCP 桥轮询失败。",
                    "MCP bridge poll failed.")));
                return;
            }

            string json = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
            if (string.IsNullOrEmpty(json))
            {
                StartPoll();
                return;
            }

            Figma2UnityBridgeCommandEnvelope envelope;
            try
            {
                envelope = JsonUtility.FromJson<Figma2UnityBridgeCommandEnvelope>(json);
            }
            catch (Exception exception)
            {
                FailAndRetry(F("桥命令无法解析：{0}", "Could not parse bridge command: {0}", exception.Message));
                return;
            }

            if (envelope == null || envelope.command == null)
            {
                StartPoll();
                return;
            }

            _lastCommand = envelope.command.type;
            bool ok = true;
            string resultJson = null;
            string error = null;
            try
            {
                resultJson = ExecuteCommand(envelope.command);
            }
            catch (Exception exception)
            {
                ok = false;
                error = exception.Message;
            }

            PostResult(envelope.command, ok, resultJson, error);
        }

        private static void HandlePostResponse(UnityWebRequest request)
        {
            if (!IsSuccess(request) || request.responseCode != 200)
            {
                FailAndRetry(DescribeFailure(request, L(
                    "无法回传导入结果。",
                    "Failed to post the import result.")));
                return;
            }

            _connected = true;
            _lastError = string.Empty;
            _state = BridgeState.Polling;
            StartPoll();
        }

        private static string ExecuteCommand(Figma2UnityBridgeCommand command)
        {
            if (command == null || string.IsNullOrEmpty(command.type))
            {
                throw new InvalidOperationException(L("桥命令缺少 type。", "Bridge command is missing its type."));
            }

            switch (command.type)
            {
                case "extract-component":
                    return FigmaComposite.Execute(command.payloadJson);
                case "catalog-assets":
                    return FigmaAssetCatalog.Execute(command.payloadJson);
                case "list-reusable-assets":
                    return FigmaReusableAssets.Execute(command.payloadJson);
                case "render-unity":
                case "get-diagnostics":
                    return FigmaPrefabInspection.Execute(command.payloadJson, command.type == "render-unity");
                case "list-targets":
                    return ExecuteListTargets();
                case "audit-shared":
                    var audit = JsonUtility.FromJson<Figma2UnityImportSettings>(command.payloadJson);
                    return JsonUtility.ToJson(FigmaSharedAudit.Scan(audit.outputFolder));
                case "cleanup-imports":
                    return FigmaImportCleanup.Execute(command.payloadJson);
                case "list-imported":
                    var query = JsonUtility.FromJson<Figma2UnityImportSettings>(command.payloadJson);
                    return JsonUtility.ToJson(FigmaBridgeBatchImporter.ListImported(query.outputFolder));
                case "import-package":
                case "import-batch":
                case "resume-batch":
                    if (command.type == "resume-batch" && string.IsNullOrEmpty(
                        JsonUtility.FromJson<Figma2UnityImportPayload>(command.payloadJson)?.resumeJobId))
                        throw new InvalidOperationException("Missing import checkpoint.");
                    return ExecuteImportPackage(command.payloadJson, command.type != "import-package");
                default:
                    throw new InvalidOperationException(F(
                        "未知的 Unity 桥命令：{0}",
                        "Unknown Unity bridge command: {0}",
                        command.type));
            }
        }

        private static string ExecuteListTargets()
        {
            var result = new Figma2UnityTargetsResult
            {
                projectPath = _projectPath,
                projectName = _projectName,
                prefabOnlyTarget = PrefabOnlyTarget,
                prefabSyncVersion = 2,
                prefabStructureVersion = 1,
                prefabReferenceVersion = 1,
                importRecoveryVersion = 1,
                unityVersion = Application.unityVersion
            };

            Scene activeScene = EditorSceneManager.GetActiveScene();
            result.activeScene = activeScene.IsValid() ? activeScene.name : string.Empty;
            result.sceneDirty = activeScene.IsValid() && activeScene.isDirty;

            for (int sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
            {
                Scene scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.isLoaded)
                {
                    continue;
                }

                GameObject[] roots = scene.GetRootGameObjects();
                for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
                {
                    Canvas[] canvases = roots[rootIndex].GetComponentsInChildren<Canvas>(true);
                    for (int canvasIndex = 0; canvasIndex < canvases.Length; canvasIndex++)
                    {
                        Canvas canvas = canvases[canvasIndex];
                        string hierarchyPath = GetHierarchyPath(canvas.transform);
                        string canvasPath = MakeCanvasPath(scene, hierarchyPath);
                        result.canvases.Add(new Figma2UnityCanvasTarget
                        {
                            canvasPath = canvasPath,
                            sceneName = scene.name,
                            hierarchyPath = hierarchyPath,
                            renderMode = canvas.renderMode.ToString(),
                            active = canvas.gameObject.activeInHierarchy,
                            sceneDirty = scene.isDirty
                        });

                        for (int childIndex = 0; childIndex < canvas.transform.childCount; childIndex++)
                        {
                            Transform child = canvas.transform.GetChild(childIndex);
                            if (!child.name.StartsWith("FigmaImport_", StringComparison.Ordinal))
                            {
                                continue;
                            }

                            result.existingRoots.Add(new Figma2UnityImportRoot
                            {
                                name = child.name,
                                canvasPath = canvasPath,
                                sceneName = scene.name
                            });
                        }
                    }
                }
            }

            return JsonUtility.ToJson(result);
        }

        /// <summary>新旧命令共享预检，旧版桥仍可接收单个结果对象。</summary>
        internal static string ExecuteImportPackage(string payloadJson, bool batch)
        {
            Figma2UnityImportPayload payload = JsonUtility.FromJson<Figma2UnityImportPayload>(payloadJson);
            if (payload == null || payload.settings == null)
            {
                throw new InvalidOperationException(L("缺少导入参数。", "Missing import settings."));
            }

            string[] paths = batch ? payload.packages : new[] { payload.packagePath };
            if (paths == null || paths.Length < 1 || paths.Length > 50)
            {
                throw new InvalidOperationException(L("每批需要 1 至 50 个包。", "Expected 1 to 50 packages."));
            }

            Figma2UnityImportSettings dto = payload.settings;
            FigmaImportSettings settings;
            FigmaImportJournal journal;
            try
            {
                settings = PrepareImportSettings(dto);
                journal = FigmaImportJournal.Open(payload, settings, paths.Length);
            }
            catch (InvalidOperationException exception)
            {
                // 已明确在写入前拒绝，不能让 CLI 将它当成断线或执行结果未知。
                var rejected = new Figma2UnityBatchResult();
                foreach (string path in paths)
                {
                    rejected.results.Add(new Figma2UnityImportPackageResult
                    {
                        packagePath = path, dryRun = dto.dryRun, success = false,
                        state = "invalid", error = exception.Message
                    });
                }
                return batch ? JsonUtility.ToJson(rejected) : JsonUtility.ToJson(rejected.results[0]);
            }

            var result = FigmaBridgeBatchImporter.Run(paths, settings, dto.dryRun, payload.jobId, journal);
            return batch ? JsonUtility.ToJson(result) : JsonUtility.ToJson(result.results[0]);
        }

        /// <summary>统一解析桥接导入设置，在调用批量预检前核实目标场景。</summary>
        internal static FigmaImportSettings PrepareImportSettings(Figma2UnityImportSettings dto)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                throw new InvalidOperationException(L("请先退出 Play Mode。", "Exit Play Mode before preparing an import."));
            }
            if (dto.targetCanvasPath == PrefabOnlyTarget)
            {
                if (!dto.savePrefab)
                {
                    throw new InvalidOperationException(L("仅生成 Prefab 时必须启用 savePrefab。", "Prefab-only imports require savePrefab."));
                }
                var isolated = BuildImportSettings(dto, null);
                isolated.PrefabOnly = true;
                return isolated;
            }
            Canvas canvas = FindCanvas(dto.targetCanvasPath);
            if (canvas == null)
            {
                throw new InvalidOperationException(F("找不到目标 Canvas：{0}", "Target Canvas not found: {0}", dto.targetCanvasPath));
            }

            // 在同一主线程命令内检查一次。首个界面产生的修改不应阻止后续导入。
            if (!dto.allowDirtyScene && canvas.gameObject.scene.isDirty)
            {
                throw new InvalidOperationException(L(
                    "目标场景有未保存修改。请先保存场景，或在导入参数中设置 allowDirtyScene=true。",
                    "The target scene has unsaved changes. Save it first or set allowDirtyScene=true."));
            }
            return BuildImportSettings(dto, canvas);
        }

        private static FigmaImportSettings BuildImportSettings(Figma2UnityImportSettings dto, Canvas canvas)
        {
            return new FigmaImportSettings
            {
                OutputFolder = string.IsNullOrWhiteSpace(dto.outputFolder)
                    ? "Assets/FigmaImports"
                    : dto.outputFolder,
                TargetCanvas = canvas,
                OverwriteExisting = dto.overwrite,
                ApprovedReorder = dto.approvedReorder,
                ApprovedStructure = dto.approvedStructure,
                SavePrefab = dto.savePrefab,
                PrefabFolder = string.IsNullOrWhiteSpace(dto.prefabFolder)
                    ? "Assets/FigmaImports/Prefabs"
                    : dto.prefabFolder,
                ImageScale = dto.imageScale > 0.01f ? dto.imageScale : 1f,
                CreateReference = dto.createReference,
                ReferenceAlpha = Mathf.Clamp01(dto.referenceAlpha),
                DisableRaycastTarget = dto.disableRaycastTarget,
                CompressionMode = ParseEnum(dto.compressionMode, TextureImporterCompressionMode.None),
                SliceMode = ParseEnum(dto.sliceMode, FigmaSliceMode.ExportSettingsThenAutoSlice),
                ContainerSliceStrategy = ParseEnum(dto.containerSliceStrategy, FigmaContainerSliceStrategy.Auto),
                TextImportMode = ParseEnum(dto.textImportMode, FigmaTextImportMode.Smart),
                BackgroundBlurMode = ParseEnum(dto.backgroundBlurMode, FigmaBackgroundBlurMode.None)
            };
        }

        private static T ParseEnum<T>(string value, T fallback) where T : struct
        {
            T parsed;
            if (!string.IsNullOrEmpty(value) && Enum.TryParse(value, true, out parsed))
            {
                return parsed;
            }

            return fallback;
        }

        private static Canvas FindCanvas(string canvasPath)
        {
            if (string.IsNullOrEmpty(canvasPath))
            {
                return null;
            }

            // 同名场景或同名兄弟节点可能产生相同路径，必须先确认唯一性。
            bool hasScene = canvasPath.IndexOf(':') > 0;
            Canvas match = null;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded)
                {
                    continue;
                }

                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    foreach (Canvas candidate in root.GetComponentsInChildren<Canvas>(true))
                    {
                        string path = GetHierarchyPath(candidate.transform);
                        bool matches = hasScene
                            ? MakeCanvasPath(scene, path) == canvasPath
                            : path == canvasPath || candidate.name == canvasPath;
                        if (!matches)
                        {
                            continue;
                        }
                        if (match != null)
                        {
                            throw new InvalidOperationException(F("存在多个同路径 Canvas：{0}", "Ambiguous Canvas path: {0}", canvasPath));
                        }
                        match = candidate;
                    }
                }
            }

            return match;
        }

        internal static string GetHierarchyPath(Transform transform)
        {
            var parts = new List<string>();
            Transform current = transform;
            while (current != null)
            {
                parts.Add(current.name);
                current = current.parent;
            }

            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string MakeCanvasPath(Scene scene, string hierarchyPath)
        {
            string sceneName = string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name;
            return sceneName + ":" + hierarchyPath;
        }

        private static void PostResult(Figma2UnityBridgeCommand command, bool ok, string resultJson, string error)
        {
            try
            {
                var payload = new Figma2UnityBridgeResultRequest
                {
                    token = _token,
                    projectPath = _projectPath,
                    requestId = command.requestId,
                    ok = ok,
                    resultJson = resultJson,
                    error = error
                };
                _state = BridgeState.Posting;
                _request = CreateJsonRequest(BuildUrl("/unity/result"), "POST", JsonUtility.ToJson(payload));
                _request.SendWebRequest();
            }
            catch (Exception exception)
            {
                FailAndRetry(exception.Message);
            }
        }

        private static UnityWebRequest CreateJsonRequest(string url, string method, string json)
        {
            var request = new UnityWebRequest(url, method);
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json ?? "{}"));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.timeout = 60;
            return request;
        }

        private static string BuildUrl(string pathAndQuery)
        {
            return "http://127.0.0.1:" + _port + pathAndQuery;
        }

        private static bool IsSuccess(UnityWebRequest request)
        {
#if UNITY_2020_1_OR_NEWER
            return request != null && request.result == UnityWebRequest.Result.Success;
#else
            return request != null && !request.isNetworkError && !request.isHttpError;
#endif
        }

        private static string DescribeFailure(UnityWebRequest request, string prefix)
        {
            if (request == null)
            {
                return prefix;
            }

            string detail = request.error;
            if (string.IsNullOrEmpty(detail) && request.downloadHandler != null)
            {
                detail = request.downloadHandler.text;
            }

            if (request.responseCode > 0)
            {
                detail = "HTTP " + request.responseCode + (string.IsNullOrEmpty(detail) ? string.Empty : " " + detail);
            }

            return string.IsNullOrEmpty(detail) ? prefix : prefix + " " + detail;
        }

        private static void FailAndRetry(string message)
        {
            DisposeRequest();
            _connected = false;
            _lastError = string.IsNullOrEmpty(message) ? "Unknown bridge error." : message;
            _state = BridgeState.WaitingRetry;
            _nextRetryAt = Time.realtimeSinceStartup + RetryDelaySeconds;
        }

        private static void Stop()
        {
            DisposeRequest();
            _connected = false;
            _state = BridgeState.Stopped;
        }

        private static void DisposeRequest()
        {
            if (_request == null)
            {
                return;
            }

            try
            {
                _request.Abort();
            }
            catch
            {
                // 请求可能已经完成，Abort 失败不影响后续重连。
            }

            _request.Dispose();
            _request = null;
        }

        internal static Figma2UnityBridgeInfo ReadBridgeInfo()
        {
            string path = GetBridgeInfoPath();
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                Figma2UnityBridgeInfo info = JsonUtility.FromJson<Figma2UnityBridgeInfo>(File.ReadAllText(path));
                if (info == null || info.port <= 0 || string.IsNullOrEmpty(info.token))
                {
                    return null;
                }

                // Windows 上 CLI 可直接结束子进程，导致上次的 bridge.json 没有被清理。
                if (Application.platform == RuntimePlatform.WindowsEditor && !BridgeProcessAvailable(info.pid))
                {
                    return null;
                }
                return info;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>仅在确认进程已退出时忽略旧配置，兼容无 PID 的旧桥及受限环境。</summary>
        internal static bool BridgeProcessAvailable(int pid)
        {
            if (pid <= 0) return true;
            try
            {
                using (var process = System.Diagnostics.Process.GetProcessById(pid))
                {
                    return !process.HasExited;
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return true; }
            catch (NotSupportedException) { return true; }
        }

        public static string GetBridgeInfoPath()
        {
            string overrideDir = Environment.GetEnvironmentVariable("FIGMA2UNITY_DATA_DIR");
            if (!string.IsNullOrEmpty(overrideDir))
            {
                return Path.Combine(overrideDir, "bridge.json");
            }

            string baseDir;
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            else if (Application.platform == RuntimePlatform.OSXEditor)
            {
                baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Personal),
                    "Library",
                    "Application Support");
            }
            else
            {
                string xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                baseDir = string.IsNullOrEmpty(xdg)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), ".config")
                    : xdg;
            }

            return Path.Combine(baseDir, "Figma2Unity", "bridge.json");
        }

        private static string GetProjectPath()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }
    }
}
