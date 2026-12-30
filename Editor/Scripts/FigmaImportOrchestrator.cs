using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    internal sealed class FigmaImportOrchestrator
    {
        private readonly FigmaApiClient _client;
        private readonly FigmaImageExporter _imageExporter;
        private readonly FigmaSceneBuilder _sceneBuilder;
        private readonly FigmaImportManifestService _manifestService;
        private readonly FigmaImportDiagnosticService _diagnosticService;
        private readonly FigmaPrefabSaver _prefabSaver;

        public FigmaImportOrchestrator(FigmaApiClient client)
        {
            _client = client;
            UnitySpriteAssetImporter spriteImporter = new UnitySpriteAssetImporter();
            _imageExporter = new FigmaImageExporter(client, spriteImporter);
            _sceneBuilder = new FigmaSceneBuilder();
            _manifestService = new FigmaImportManifestService();
            _diagnosticService = new FigmaImportDiagnosticService();
            _prefabSaver = new FigmaPrefabSaver();
        }

        public async Task<FigmaImportResult> ImportAsync(
            FigmaImportSettings settings,
            FigmaNodeInfo selectedNode,
            IProgress<FigmaImportProgress> progress,
            CancellationToken cancellationToken)
        {
            progress.Report(new FigmaImportProgress(L("读取所选节点...", "Reading selected node..."), 0.08f));
            FigmaNodeInfo selectedRoot = null;
            if (settings.UseLoadedNodeTree && selectedNode != null)
            {
                selectedRoot = selectedNode;
                progress.Report(new FigmaImportProgress(L("使用已加载的节点结构，跳过节点 API 请求...", "Using the loaded node tree; skipping the node API request..."), 0.1f));
            }
            else
            {
                selectedRoot = await _client.LoadNodeTreeAsync(settings.FileKey, selectedNode.Id, cancellationToken);
            }

            FigmaDocumentParser.EnsureBoundsFromChildren(selectedRoot);

            if (!selectedRoot.HasUsableBounds)
            {
                throw new System.InvalidOperationException(L("所选节点没有可用尺寸，无法导入。", "The selected node has no usable size and cannot be imported."));
            }

            string outputFolder = FigmaPathUtility.BuildImportFolder(settings.OutputFolder, settings.FileKey, selectedRoot.Id);
            // REST 下载开始前就核对可能被覆盖的目标。
            FigmaImportProtection.CheckTargets(settings, outputFolder, selectedRoot.Name, selectedRoot.Id);
            if (!settings.OverwriteExisting && FigmaPathUtility.AssetFolderHasContents(outputFolder))
            {
                throw new InvalidOperationException(F("输出目录已存在导入内容：{0}。请勾选“覆盖同名场景根节点 / Prefab”，或更换输出资源目录后再导入，避免旧场景和新 manifest 不一致。", "The output folder already contains imported content: {0}. Enable \"Overwrite scene root / Prefab\" or choose another output folder to avoid mismatches between the old scene and the new manifest.", outputFolder));
            }

            FigmaPathUtility.EnsureAssetFolder(outputFolder);

            string referenceAssetPath = string.Empty;
            if (settings.CreateReference && selectedRoot.IsPage)
            {
                progress.Report(new FigmaImportProgress(L("Page 导入跳过整页参考图，避免下载超大页面图片...", "Page import skips the full-page reference image to avoid huge downloads..."), 0.24f));
            }
            else if (settings.CreateReference)
            {
                referenceAssetPath = FigmaPathUtility.CombineAssetPath(outputFolder, "reference.png");
                await _imageExporter.ExportSingleImageAsync(
                    settings,
                    selectedRoot.Id,
                    referenceAssetPath,
                    progress,
                    cancellationToken);
            }

            progress.Report(new FigmaImportProgress(L("筛选可导入图层...", "Selecting importable layers..."), 0.38f));
            FigmaImportPlan importPlan = FigmaDocumentParser.CreateImportPlan(
                selectedRoot,
                settings.SliceMode,
                settings.ContainerSliceStrategy);
            List<FigmaNodeInfo> importableNodes = importPlan.Nodes;

            Dictionary<string, string> layerAssetPaths = new Dictionary<string, string>();
            if (settings.SliceMode != FigmaSliceMode.FlattenSelectedFrameAsSingleImage && importableNodes.Count > 0)
            {
                string layersFolder = FigmaPathUtility.CombineAssetPath(outputFolder, "layers");
                layerAssetPaths = await _imageExporter.ExportLayerImagesAsync(
                    settings,
                    importableNodes,
                    layersFolder,
                    progress,
                    cancellationToken);
            }

            progress.Report(new FigmaImportProgress(L("计算 Unity 布局...", "Calculating Unity layout..."), 0.88f));
            List<ImportedLayerInfo> layers = BuildLayerInfos(settings, selectedRoot, importableNodes, layerAssetPaths);

            progress.Report(new FigmaImportProgress(L("更新全局字体映射...", "Updating global font mapping..."), 0.9f));
            FigmaFontMappingAsset fontMapping = FigmaFontMappingService.EnsureSettingsUseGlobalMapping(settings);
            FontMappingUpdateResult fontMappingResult = FigmaFontMappingService.UpdateFromLayers(fontMapping, layers);

            progress.Report(new FigmaImportProgress(L("生成场景对象...", "Building scene objects..."), 0.92f));
            GameObject rootObject = _sceneBuilder.BuildSceneObjects(settings, selectedRoot, referenceAssetPath, layers);

            progress.Report(new FigmaImportProgress(L("保存 manifest...", "Saving manifest..."), 0.97f));
            string manifestPath = _manifestService.SaveManifest(settings, selectedRoot, outputFolder, referenceAssetPath, layers);

            progress.Report(new FigmaImportProgress(L("保存导入诊断报告...", "Saving diagnostics..."), 0.98f));
            string diagnosticReportPath = _diagnosticService.SaveReport(settings, selectedRoot, outputFolder, importPlan, layers);

            string prefabPath = string.Empty;
            if (settings.SavePrefab)
            {
                progress.Report(new FigmaImportProgress(L("保存 Prefab...", "Saving Prefab..."), 0.99f));
                prefabPath = _prefabSaver.SavePrefab(settings, selectedRoot, rootObject);
            }

            progress.Report(new FigmaImportProgress(L("导入完成。", "Import complete."), 1f));
            return new FigmaImportResult
            {
                OutputFolder = outputFolder,
                ManifestPath = manifestPath,
                DiagnosticReportPath = diagnosticReportPath,
                PrefabPath = prefabPath,
                FontMappingPath = fontMappingResult.MappingAssetPath,
                FontMappingTextStyleCount = fontMappingResult.TextStyleCount,
                FontMappingAddedEntries = fontMappingResult.AddedEntries,
                FontMappingUpdatedEntries = fontMappingResult.UpdatedEntries,
                RootObject = rootObject,
                LayerCount = layers.Count
            };
        }

        private static List<ImportedLayerInfo> BuildLayerInfos(
            FigmaImportSettings settings,
            FigmaNodeInfo selectedRoot,
            IList<FigmaNodeInfo> nodes,
            IDictionary<string, string> assetPaths)
        {
            List<ImportedLayerInfo> layers = new List<ImportedLayerInfo>();
            Rect rootBounds = selectedRoot.AbsoluteBounds;

            for (int i = 0; i < nodes.Count; i++)
            {
                FigmaNodeInfo node = nodes[i];
                string assetPath;
                if (!assetPaths.TryGetValue(node.Id, out assetPath))
                {
                    continue;
                }

                ImportedLayerInfo layer = new ImportedLayerInfo();
                layer.NodeId = node.Id;
                layer.NodeName = node.Name;
                layer.NodeType = node.Type;
                layer.AssetPath = assetPath;
                bool useTextLayer = ShouldCreateTextLayer(settings, node);
                layer.Kind = useTextLayer ? ImportedLayerKind.Text : ImportedLayerKind.Image;
                layer.TextStyle = IsTextNode(node) ? CopyTextStyle(node.TextStyle) : null;

                Rect sliceBounds = useTextLayer && node.HasUsableBounds
                    ? node.AbsoluteBounds
                    : GetSliceLayoutBounds(node);
                layer.FigmaBounds = sliceBounds;
                layer.AnchoredPosition = FigmaCoordinateUtility.ToUnityAnchoredPosition(rootBounds, sliceBounds);
                layer.SizeDelta = new Vector2(sliceBounds.width, sliceBounds.height);
                layer.SiblingIndex = layers.Count;
                layers.Add(layer);
            }

            return layers;
        }

        private static bool ShouldCreateTextLayer(FigmaImportSettings settings, FigmaNodeInfo node)
        {
            if (settings == null
                || node == null
                || !string.Equals(node.Type, "TEXT", StringComparison.OrdinalIgnoreCase)
                || node.TextStyle == null
                || settings.TextImportMode == FigmaTextImportMode.Image)
            {
                return false;
            }

            if (settings.TextImportMode == FigmaTextImportMode.TextMeshPro)
            {
                return node.TextStyle.HasUsableStyle;
            }

            return node.TextStyle.IsSmartImportSafe;
        }

        private static FigmaTextStyleInfo CopyTextStyle(FigmaTextStyleInfo source)
        {
            if (source == null)
            {
                return null;
            }

            return new FigmaTextStyleInfo
            {
                Characters = source.Characters,
                FontFamily = source.FontFamily,
                FontStyleName = source.FontStyleName,
                FontPostScriptName = source.FontPostScriptName,
                FontWeight = source.FontWeight,
                FontSize = source.FontSize,
                LineHeightPx = source.LineHeightPx,
                LetterSpacing = source.LetterSpacing,
                Color = source.Color,
                HorizontalAlign = source.HorizontalAlign,
                VerticalAlign = source.VerticalAlign,
                AutoResize = source.AutoResize,
                HasMixedStyles = source.HasMixedStyles,
                HasUnsupportedVisuals = source.HasUnsupportedVisuals
            };
        }

        private static Rect GetSliceLayoutBounds(FigmaNodeInfo node)
        {
            if (node == null)
            {
                return new Rect();
            }

            return node.HasAbsoluteRenderBounds ? node.AbsoluteRenderBounds : node.AbsoluteBounds;
        }

        private static bool IsTextNode(FigmaNodeInfo node)
        {
            return node != null && string.Equals(node.Type, "TEXT", StringComparison.OrdinalIgnoreCase);
        }
    }
}
