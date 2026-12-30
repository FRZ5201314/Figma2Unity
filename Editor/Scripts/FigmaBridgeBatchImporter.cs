using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    /// <summary>在 Unity 主线程先预检整批，再按顺序构建场景与可选 Prefab。</summary>
    internal sealed class FigmaBridgeBatchImporter : IProgress<FigmaImportProgress>
    {
        private readonly FigmaPluginPackageImporter _importer = new FigmaPluginPackageImporter();
        private readonly Dictionary<string, string> _spriteNames = new Dictionary<string, string>();
        private readonly HashSet<string> _plannedSprites = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _roots = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _prefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>按标准的 文件标识/节点标识/manifest.json 结构查询，不加载或刷新资源。</summary>
        internal static Figma2UnityImportedList ListImported(string folder)
        {
            ValidateFolder(folder);
            var result = new Figma2UnityImportedList();
            string root = FigmaPathUtility.ToFullPath(folder);
            if (!Directory.Exists(root)) return result;
            foreach (string document in Directory.GetDirectories(root))
            {
                foreach (string node in Directory.GetDirectories(document))
                {
                    if (!File.Exists(Path.Combine(node, "manifest.json"))) continue;
                    string assetPath = FigmaPathUtility.CombineAssetPath(
                        folder, Path.GetFileName(document), Path.GetFileName(node), "manifest.json");
                    try
                    {
                        result.items.Add(ReadIdentity(assetPath));
                    }
                    catch (Exception)
                    {
                        result.unreadable.Add(assetPath);
                    }
                }
            }
            result.items.Sort((a, b) => string.CompareOrdinal(a.manifestPath, b.manifestPath));
            return result;
        }

        private static Figma2UnityManifestSummary ReadIdentity(string path)
        {
            string json = File.ReadAllText(FigmaPathUtility.ToFullPath(path));
            var info = JsonUtility.FromJson<Figma2UnityManifestSummary>(json);
            if (info == null || string.IsNullOrEmpty(info.fileKey) || string.IsNullOrEmpty(info.selectedNodeId))
            {
                throw new InvalidOperationException(F("无法确认来源：{0}", "Cannot determine source: {0}", path));
            }
            var baseline = FigmaPrefabSync.Read(Path.GetDirectoryName(path).Replace('\\', '/'));
            // 禁止把替换过的清单与另一来源的 Prefab 关联到一起。
            if (baseline != null && (baseline.fileKey != info.fileKey || baseline.nodeId != info.selectedNodeId))
                throw new InvalidDataException("Manifest and sync record identify different design pages.");
            info.hasBaseline = baseline != null;
            info.baselineVersion = baseline?.version ?? 0;
            info.inputHash = baseline?.inputHash;
            info.prefabPath = baseline?.prefabPath;
            info.manifestPath = path;
            return info;
        }

        /// <summary>预检失败不写入任何包。执行中断时保留逐项状态，方便检查已写入资产。</summary>
        internal static Figma2UnityBatchResult Run(string[] paths, FigmaImportSettings settings, bool dryRun, string jobId,
            FigmaImportJournal journal = null)
        {
            if (!string.IsNullOrEmpty(settings.ApprovedStructure) && (paths.Length != 1 ||
                !settings.PrefabOnly || !settings.SavePrefab || !settings.OverwriteExisting || !string.IsNullOrEmpty(settings.ApprovedReorder)))
                throw new InvalidOperationException("Structure approval requires one authorized Prefab update without reorder approval.");
            if (!string.IsNullOrEmpty(settings.ApprovedReorder) &&
                (paths.Length != 1 || !settings.PrefabOnly || !settings.OverwriteExisting))
                throw new InvalidOperationException("Reorder requires one authorized Prefab update.");
            var batch = new FigmaBridgeBatchImporter();
            var response = new Figma2UnityBatchResult();
            bool blocked = false;
            foreach (string path in paths)
            {
                int index = response.results.Count;
                var item = new Figma2UnityImportPackageResult
                    { packagePath = path, dryRun = dryRun, previousState = journal?.Previous(index) };
                response.results.Add(item);
                try
                {
                    batch.Preflight(item, settings);
                    journal?.Check(index, item);
                    item.success = true;
                    item.state = "validated";
                }
                catch (Exception exception)
                {
                    blocked = true;
                    if (exception is InvalidDataException || exception is IOException) item.syncStatus = "conflict";
                    item.state = "invalid";
                    item.error = exception.Message;
                }
            }

            if (blocked || dryRun)
            {
                if (blocked && !dryRun)
                {
                    foreach (var item in response.results)
                    {
                        if (item.success)
                        {
                            Skip(item, L("同批预检失败。", "Batch preflight failed."));
                        }
                    }
                }
                return response;
            }

            // 整批通过后才创建新任务记录，恢复预检不改变原记录。
            journal?.Begin();
            // 在主线程执行时不能等待下一次 HTTP 轮询，桥通过本地标记请求在包之间停止。
            Guid job;
            string marker = Guid.TryParse(jobId, out job)
                ? FigmaPathUtility.ToFullPath("Library/Figma2Unity/Cancel/" + job.ToString("D"))
                : null;
            int group = -1;
            if (!settings.PrefabOnly)
            {
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName("Figma2Unity Import");
            }
            string stopReason = null;
            string baseFolder = settings.OutputFolder;
            try
            {
                for (int index = 0; index < response.results.Count; index++)
                {
                    var item = response.results[index];
                    if (stopReason == null && marker != null && File.Exists(marker))
                    {
                        stopReason = L("批次已取消。", "Batch cancelled.");
                    }
                    if (stopReason != null)
                    {
                        Skip(item, stopReason);
                        if (item.syncStatus != "unchanged") journal?.Mark(index, "skipped");
                        continue;
                    }
                    if (item.syncStatus == "unchanged")
                    {
                        item.state = "unchanged";
                        journal?.Mark(index, item.state, item);
                        continue;
                    }
                    // 写资产前先标记未知，断电或域重载后不把正在执行的页面误报成未执行。
                    journal?.Mark(index, "unconfirmed");
                    try
                    {
                        // Rebuild 会把 OutputFolder 改成当前节点目录，下一包需要恢复原基目录。
                        settings.OutputFolder = baseFolder;
                        settings.SharedFolder = item.sharedFolder;
                        if (item.syncStatus == "modified") FigmaPrefabSync.Backup(item);
                        batch.Import(item, settings);
                        if (settings.SavePrefab) FigmaPrefabSync.Save(item);
                        item.state = "imported";
                    }
                    catch (Exception exception)
                    {
                        item.state = "failed";
                        item.success = false;
                        item.error = exception.Message;
                        if (!string.IsNullOrEmpty(item.backupPath))
                        {
                            try { FigmaPrefabSync.Restore(item); item.state = "restored"; }
                            catch (Exception restore) { item.error += " Restore failed: " + restore.Message; }
                        }
                        stopReason = L("前一包导入失败。", "A preceding import failed.");
                    }
                    // 记录失败时立即停批，不让日志错误触发资产回滚。
                    journal?.Mark(index, item.state, item);
                }
            }
            finally
            {
                settings.OutputFolder = baseFolder;
                if (group >= 0) Undo.CollapseUndoOperations(group);
            }
            return response;
        }

        private void Preflight(Figma2UnityImportPackageResult item, FigmaImportSettings settings)
        {
            ValidateFolder(settings.OutputFolder);
            FigmaPluginPackageInfo info = _importer.ReadPackageInfo(item.packagePath, true, settings.TextImportMode == FigmaTextImportMode.Verified, settings, _spriteNames);
            item.sharedFolder = settings.SharedFolder;
            // 每页按唯一内容统计。前一包计划创建的图片也计入本批复用。
            foreach (var name in info.Sprites)
            {
                var path = settings.SharedFolder + "/Sprites/" + name;
                if (File.Exists(path) || !_plannedSprites.Add(path)) item.reusedSprites++;
                else item.newSprites++;
            }
            item.packageHash = info.PackageHash;
            item.fileKey = info.FileKey;
            item.nodeId = info.SelectedNodeId;
            item.nodeName = info.SelectedNodeName;
            item.layerCount = info.LayerCount;
            item.textLayerCount = info.TextLayerCount;
            item.imageLayerCount = info.LayerCount - info.TextLayerCount;
            item.decodedImageCount = info.DecodedImageCount;
            item.unmappedFonts = info.UnmappedFonts;
            item.fontChecks = info.FontChecks;
            item.transparentImages = info.TransparentImages;
            item.opaqueBackgrounds = info.OpaqueBackgrounds;
            if (item.unmappedFonts.Count > 0)
                item.warnings.Add(L("存在未映射的字体，转 TMP 前请核对字形。", "Unmapped fonts. Check glyphs before using TMP."));
            if (item.transparentImages.Count > 0)
                item.warnings.Add(L("发现完全透明的图片，请检查蒙版或空容器。", "Fully transparent images found. Check masks or empty containers."));
            if (item.opaqueBackgrounds.Count > 1)
                item.warnings.Add(L("多张不透明图片覆盖整个界面，请核对背景或状态。", "Multiple opaque images cover the entire screen. Check backgrounds or states."));
            if (info.LayerCount == 0 && (!settings.CreateReference || !info.HasReferenceImage || settings.ReferenceAlpha <= 0))
            {
                throw new InvalidOperationException(L("没有要显示的图层或参考图。", "No visible layers or reference to import."));
            }

            item.outputFolder = FigmaPathUtility.BuildImportFolder(settings.OutputFolder, item.fileKey, item.nodeId);
            ValidateFolder(item.outputFolder);
            item.manifestPath = FigmaPathUtility.CombineAssetPath(item.outputFolder, "manifest.json");
            item.existingOutput = FigmaPathUtility.AssetFolderHasContents(item.outputFolder);
            string rootName = FigmaPathUtility.BuildSceneRootName(item.nodeName, item.nodeId);
            Transform root = null;
            if (!settings.PrefabOnly)
            {
                Transform canvas = settings.TargetCanvas.transform;
                item.rootObjectPath = Figma2UnityBridgeClient.GetHierarchyPath(canvas) + "/" + rootName;
                root = canvas.Find(rootName);
            }
            item.existingRoot = root != null;
            if (settings.SavePrefab)
            {
                ValidateFolder(settings.PrefabFolder);
                item.prefabPath = FigmaPrefabSync.ResolvePrefabPath(item, settings);
                item.existingPrefab = File.Exists(FigmaPathUtility.ToFullPath(item.prefabPath));
            }

            if (!_outputs.Add(item.outputFolder) || !_roots.Add(rootName)
                || (settings.SavePrefab && !_prefabs.Add(item.prefabPath)))
            {
                throw new InvalidOperationException(L("同一批内存在重复输出目录、根节点或 Prefab。", "Duplicate output folder, root or prefab within this batch."));
            }
            if (settings.SavePrefab)
            {
                FigmaPrefabSync.Prepare(item, info, settings);
                bool completed = item.syncStatus == "unchanged" && FigmaImportJournal.Completed(item.previousState);
                if (!completed && !string.IsNullOrEmpty(settings.ApprovedStructure) && settings.ApprovedStructure != item.structureVersion)
                    throw new InvalidDataException("Stale structure approval.");
                if (!completed && !string.IsNullOrEmpty(settings.ApprovedReorder) && settings.ApprovedReorder != item.reorderVersion)
                    throw new InvalidDataException("Stale reorder approval.");
                if (!completed && !settings.PrefabOnly && !settings.OverwriteExisting && item.existingRoot)
                    throw new InvalidOperationException("Scene root already exists.");
            }
            else if (FigmaImportJournal.Completed(item.previousState) && item.existingOutput && item.existingRoot)
            {
                // 仅场景导入没有同步基线。必须同时核实原根、清单、绑定以及日志中的文件摘要。
                item.syncStatus = "unchanged";
            }
            else if (!settings.OverwriteExisting && (item.existingOutput || item.existingRoot || item.existingPrefab))
            {
                throw new InvalidOperationException(L("目标目录、场景根或 Prefab 已存在，未允许覆盖。", "Output, scene root or prefab exists and overwrite is disabled."));
            }

            if (item.existingOutput || item.existingRoot || item.existingPrefab)
            {
                // 不同文件可能有相同名称和节点 ID，覆盖前同时核对清单和实际资源绑定。
                var previous = ReadIdentity(item.manifestPath);
                if (previous.fileKey != item.fileKey || previous.selectedNodeId != item.nodeId
                    || item.fileKey == "figma-local-file" || item.fileKey == "figma-plugin")
                {
                    throw new InvalidOperationException(L("旧资源来源不明或不一致，已阻止覆盖。", "Unknown or different source. Overwrite blocked."));
                }
                if (!settings.SavePrefab && item.syncStatus != "unchanged")
                    throw new InvalidOperationException("Scene-only imports have no safe update baseline.");
                if (item.existingRoot) CheckBindings(root.gameObject, item.outputFolder, item.sharedFolder);
                if (item.existingPrefab) CheckBindings(AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath), item.outputFolder, item.sharedFolder);
            }
        }

        private static void CheckBindings(GameObject root, string folder, string shared)
        {
            if (root != null)
            {
                var layers = root.GetComponentsInChildren<FigmaLayerBinding>(true);
                foreach (var layer in layers)
                {
                    if (layer.ManifestPath == folder + "/manifest.json" && !string.IsNullOrEmpty(layer.AssetPath)
                        && layer.AssetPath.StartsWith(shared + "/Sprites/", StringComparison.Ordinal)) continue;
                    if (string.IsNullOrEmpty(layer.AssetPath) || !layer.AssetPath.StartsWith(folder + "/", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(L("图层来源与目标目录不符。", "Layer source differs from the target folder."));
                    }
                }
                if (layers.Length > 0) return;
                // 纯参考图没有图层绑定，通过实际引用的纹理核对来源。
                Transform reference = root.transform.Find("Reference/DesignReference");
                var graphic = reference == null ? null : reference.GetComponent<UnityEngine.UI.Graphic>();
                if (graphic != null && graphic.mainTexture != null
                    && AssetDatabase.GetAssetPath(graphic.mainTexture) ==
                        new FigmaImportManifestService().LoadForRebuild(folder + "/manifest.json").ReferenceAssetPath) return;
            }
            throw new InvalidOperationException(L("无法确认对象来源，已阻止覆盖。", "Cannot verify object ownership. Overwrite blocked."));
        }

        internal static void ValidateFolder(string folder)
        {
            string normalized = folder.Replace('\\', '/').TrimEnd('/');
            if (FigmaPathUtility.NormalizeAssetFolder(folder) != normalized)
            {
                throw new InvalidOperationException(F("输出目录必须位于 Assets 下：{0}", "Output must be under Assets: {0}", folder));
            }

            foreach (string part in normalized.Split('/'))
            {
                if (string.IsNullOrWhiteSpace(part) || part.EndsWith(".") || part.EndsWith(" ")
                    || FigmaPathUtility.SafeFileName(part) != part)
                {
                    throw new InvalidOperationException(F("输出路径无效：{0}", "Invalid output path: {0}", folder));
                }
            }
        }

        private void Import(Figma2UnityImportPackageResult item, FigmaImportSettings settings)
        {
            string manifest = _importer.ImportPackage(item.packagePath, settings, this, item.packageHash, item.merge);
            FigmaImportResult result;
            if (settings.PrefabOnly)
            {
                // 每个包单独创建预览场景，任何异常都要释放临时 Canvas。
                Scene preview = EditorSceneManager.NewPreviewScene();
                try
                {
                    var holder = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
                    SceneManager.MoveGameObjectToScene(holder, preview);
                    settings.TargetCanvas = holder.GetComponent<Canvas>();
                    result = new FigmaOfflineSceneRebuilder().Rebuild(settings, manifest, this, item.merge);
                }
                finally
                {
                    settings.TargetCanvas = null;
                    EditorSceneManager.ClosePreviewScene(preview);
                }
            }
            else
            {
                result = new FigmaOfflineSceneRebuilder().Rebuild(settings, manifest, this);
                item.rootObjectPath = Figma2UnityBridgeClient.GetHierarchyPath(result.RootObject.transform);
            }
            item.outputFolder = result.OutputFolder;
            item.manifestPath = result.ManifestPath;
            item.diagnosticReportPath = result.DiagnosticReportPath;
            item.prefabPath = result.PrefabPath;
            item.layerCount = result.LayerCount;
            item.fontMappingAddedEntries = result.FontMappingAddedEntries;
            item.fontMappingUpdatedEntries = result.FontMappingUpdatedEntries;
        }

        private static void Skip(Figma2UnityImportPackageResult item, string reason)
        {
            item.success = false;
            item.state = "skipped";
            item.error = reason;
        }

        void IProgress<FigmaImportProgress>.Report(FigmaImportProgress value)
        {
            // 同步导入期间不重入 Editor 更新循环，完成后统一返回每包结果。
        }
    }
}
