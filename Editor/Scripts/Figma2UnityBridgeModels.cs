using System;
using System.Collections.Generic;

namespace FigmaUiImporter.Editor
{
    /// <summary>本地 MCP 桥写入的配对信息，Unity 端据此自动连接，无需手工填端口。</summary>
    [Serializable]
    internal sealed class Figma2UnityBridgeInfo
    {
        public int port;
        public string token;
        public int pid;
        public string version;
        public string startedAt;
    }

    /// <summary>桥下发的命令。payloadJson 是 Unity 端用 JsonUtility 解析的载荷字符串。</summary>
    [Serializable]
    internal sealed class Figma2UnityBridgeCommand
    {
        public string requestId;
        public string type;
        public string payloadJson;
    }

    [Serializable]
    internal sealed class Figma2UnityBridgeCommandEnvelope
    {
        public Figma2UnityBridgeCommand command;
    }

    [Serializable]
    internal sealed class Figma2UnityBridgeRegisterRequest
    {
        public string token;
        public string projectPath;
        public string projectName;
        public string unityVersion;
    }

    [Serializable]
    internal sealed class Figma2UnityBridgeResultRequest
    {
        public string token;
        public string projectPath;
        public string requestId;
        public bool ok;
        public string resultJson;
        public string error;
    }

    [Serializable]
    internal sealed class Figma2UnityBridgeProgressRequest
    {
        public string token;
        public string projectPath;
        public string requestId;
        public float progress;
        public string message;
    }

    /// <summary>list-targets 返回结果，供 AI 选择目标 Canvas 并避免覆盖错误场景。</summary>
    [Serializable]
    internal sealed class Figma2UnityTargetsResult
    {
        public string projectPath;
        public string projectName;
        public string unityVersion;
        public string activeScene;
        /// <summary>仅生成 Prefab 的保留目标。旧客户端不返回此字段。</summary>
        public string prefabOnlyTarget;
        public int prefabSyncVersion;
        public int prefabStructureVersion;
        public int prefabReferenceVersion;
        public int importRecoveryVersion;
        public bool sceneDirty;
        public List<Figma2UnityCanvasTarget> canvases = new List<Figma2UnityCanvasTarget>();
        public List<Figma2UnityImportRoot> existingRoots = new List<Figma2UnityImportRoot>();
    }

    [Serializable]
    internal sealed class Figma2UnityCanvasTarget
    {
        /// <summary>导入时使用的唯一 Canvas 路径，格式为 "场景名:层级路径"。</summary>
        public string canvasPath;
        public string sceneName;
        public string hierarchyPath;
        public string renderMode;
        public bool active;
        public bool sceneDirty;
    }

    [Serializable]
    internal sealed class Figma2UnityImportRoot
    {
        public string name;
        public string canvasPath;
        public string sceneName;
    }

    /// <summary>仅加载 manifest 标识与路径，资源完整性由正式预检确认。</summary>
    [Serializable]
    internal sealed class Figma2UnityManifestSummary
    {
        public string fileKey;
        public string selectedNodeId;
        public string sourcePageId;
        public string selectedNodeName;
        public string importedAt;
        public string prefabPath, inputHash;
        public bool hasBaseline;
        public int baselineVersion;
        public string manifestPath;
    }

    [Serializable]
    internal sealed class Figma2UnityImportedList
    {
        public List<Figma2UnityManifestSummary> items = new List<Figma2UnityManifestSummary>();
        public List<string> unreadable = new List<string>();
    }

    [Serializable]
    internal sealed class Figma2UnityImportPayload
    {
        public string packagePath;
        public string[] packages;
        public string jobId;
        public int recoveryVersion;
        public string resumeJobId;
        public Figma2UnityImportSettings settings;
    }

    /// <summary>按输入顺序保留所有结果，包含因预检失败或取消而跳过的包。</summary>
    [Serializable]
    internal sealed class Figma2UnityBatchResult
    {
        public List<Figma2UnityImportPackageResult> results = new List<Figma2UnityImportPackageResult>();
    }

    [Serializable]
    internal sealed class Figma2UnityImportSettings
    {
        public string targetCanvasPath;
        public string outputFolder;
        public bool overwrite;
        public string approvedReorder, approvedStructure;
        public bool savePrefab;
        public string prefabFolder;
        public string textImportMode;
        public string sliceMode;
        public string containerSliceStrategy;
        public float imageScale;
        public string compressionMode;
        public string backgroundBlurMode;
        public bool createReference;
        public float referenceAlpha;
        public bool disableRaycastTarget;
        public bool dryRun;
        public bool allowDirtyScene;
    }

    /// <summary>结构冲突只提供复核依据，位置是生成图层遍历序号，不含项目自行添加的子物体。</summary>
    [Serializable]
    internal sealed class FigmaStructureReview
    {
        public string kind, node, source, detail;
        public int before = -1, after = -1;
    }

    [Serializable]
    internal sealed class Figma2UnityImportPackageResult
    {
        public string packagePath;
        public string fileKey;
        public string state;
        public string previousState;
        public bool existingOutput;
        public bool existingRoot;
        public bool existingPrefab;
        public string nodeId;
        public string nodeName;
        public bool success;
        public string error;
        public bool dryRun;
        public string outputFolder;
        // 预检明确实际资源库，避免把页面目录当成可独立清理的共享目录。
        public string sharedFolder;
        public int reusedSprites, newSprites;
        public string manifestPath;
        public string diagnosticReportPath;
        public string prefabPath;
        public string rootObjectPath;
        public string syncStatus, inputHash, backupPath, reorderVersion, structureVersion;
        public List<string> addedLayers = new List<string>();
        public List<string> changedLayers = new List<string>();
        public List<string> removedLayers = new List<string>();
        public List<string> retiredAssets = new List<string>();
        public List<string> mergedProperties = new List<string>();
        public List<string> preservedProperties = new List<string>();
        public List<string> mergeConflicts = new List<string>();
        public List<FigmaStructureReview> structureReview = new List<FigmaStructureReview>();
        public bool localPrefabChanges;
        public int baselineVersion;
        [NonSerialized] internal FigmaPrefabMerge merge;
        public int unchangedLayers;
        [NonSerialized] internal FigmaSyncRecord pending;
        // 三方同步时保留首次生成磁盘路径所用的名称。
        [NonSerialized] internal string prefabSourceName;
        [NonSerialized] internal string packageHash;
        public int layerCount;
        public int textLayerCount;
        public int imageLayerCount;
        public int decodedImageCount;
        public List<string> unmappedFonts;
        public List<string> fontChecks;
        public List<string> transparentImages;
        public List<string> opaqueBackgrounds;
        public List<string> warnings = new List<string>();
        public int fontMappingAddedEntries;
        public int fontMappingUpdatedEntries;
    }
}
