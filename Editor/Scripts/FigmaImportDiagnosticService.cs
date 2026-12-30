using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    internal sealed class FigmaImportDiagnosticService
    {
        public string SaveReport(
            FigmaImportSettings settings,
            FigmaNodeInfo selectedRoot,
            string outputFolder,
            FigmaImportPlan plan,
            IList<ImportedLayerInfo> layers)
        {
            if (settings == null || selectedRoot == null || plan == null)
            {
                return string.Empty;
            }

            ReportDto report = CreateBaseReport(settings, selectedRoot);
            report.source = "Figma API";
            report.exportedLayerCount = layers == null ? 0 : layers.Count;
            int overlapCount = FigmaDocumentParser.CountNodesWithSelectedAncestor(plan.Nodes);
            if (overlapCount > 0)
            {
                report.warnings.Add(F("REST 图片接口无法隐藏已单独导出的子级，检测到 {0} 个切图的祖先容器也会导出，半透明/阴影区域可能出现重复叠加。", "The REST image endpoint cannot hide separately exported descendants. {0} slices have exported ancestor containers; semi-transparent or shadowed areas may overdraw.", overlapCount));
            }

            Dictionary<string, ImportedLayerInfo> layerMap = ToLayerMap(layers);

            for (int i = 0; i < plan.Diagnostics.Count; i++)
            {
                FigmaImportDiagnosticEntry diagnostic = plan.Diagnostics[i];
                NodeDto node = new NodeDto();
                node.nodeId = diagnostic.NodeId;
                node.nodeName = diagnostic.NodeName;
                node.type = diagnostic.NodeType;
                node.layoutMode = diagnostic.LayoutMode;
                node.action = diagnostic.Action;
                node.reason = diagnostic.Reason;

                ImportedLayerInfo layer;
                if (!string.IsNullOrEmpty(diagnostic.NodeId) && layerMap.TryGetValue(diagnostic.NodeId, out layer))
                {
                    node.kind = layer.IsTextLayer ? "text" : "image";
                    node.assetPath = layer.AssetPath;
                    node.unityObjectPath = layer.UnityObjectPath;
                }

                report.nodes.Add(node);
            }

            return WriteReport(outputFolder, report);
        }

        public string SaveOfflineReport(FigmaImportSettings settings, FigmaManifestRebuildData data)
        {
            if (settings == null || data == null || data.RootNode == null)
            {
                return string.Empty;
            }

            ReportDto report = CreateBaseReport(settings, data.RootNode);
            report.source = "Manifest";
            if (!string.IsNullOrEmpty(data.ContainerSliceStrategy))
            {
                report.containerSliceStrategy = data.ContainerSliceStrategy;
            }

            report.exportedLayerCount = data.Layers.Count;
            report.hasReferenceExportBounds = data.ReferenceGeometry.HasUsableExportBounds;
            report.rootExportBoundsExact = data.ReferenceGeometry.ExportBoundsExact;
            report.referenceTextureWidth = data.ReferenceGeometry.TextureSize.x;
            report.referenceTextureHeight = data.ReferenceGeometry.TextureSize.y;
            if (data.ReferenceGeometry.HasUsableExportBounds)
            {
                report.rootExportBounds = ToBoundsDto(data.ReferenceGeometry.ExportBounds);
            }
            else if (settings.CreateReference)
            {
                report.warnings.Add(L(
                    "manifest 未包含参考图导出画布，将回退到旧版几何推断；请使用新版插件重新导出。",
                    "The manifest has no reference export bounds; legacy geometry inference will be used. Re-export with the newer plugin."));
            }

            int layersWithoutExportBounds = 0;
            int estimatedExportBounds = 0;
            int backgroundBlurLayerCount = 0;
            for (int i = 0; i < data.Layers.Count; i++)
            {
                ImportedLayerInfo layer = data.Layers[i];
                NodeDto node = new NodeDto();
                node.role = layer.Ui?.role;
                node.sourceId = layer.Ui?.sourceId;
                node.stateAssetPath = layer.StateAssetPath;
                node.componentPath = layer.ComponentPath;
                node.fontDecision = layer.FontDecision;
                node.bindingKey = layer.Ui?.bindingKey;
                node.percentOf = layer.Ui?.percentOf;
                node.fallbackFontGuid = layer.Ui?.fallbackFontGuid;
                node.designFont = layer.HasTextStyle ? layer.TextStyle.FontFamily + " " + layer.TextStyle.FontStyleName : null;
                node.nodeId = layer.NodeId;
                node.nodeName = layer.NodeName;
                node.type = layer.NodeType;
                node.action = L("导出", "Export");
                node.reason = L("来自 manifest 的切图记录。", "Slice record from the manifest.");
                node.kind = layer.IsTextLayer ? "text" : "image";
                node.assetPath = layer.AssetPath;
                node.unityObjectPath = layer.UnityObjectPath;
                if (layer.HasUsableLayoutBounds)
                {
                    node.layoutBounds = ToBoundsDto(layer.LayoutBounds);
                }
                if (layer.BackgroundBlur != null && layer.BackgroundBlur.Enabled)
                {
                    backgroundBlurLayerCount++;
                    node.backgroundBlurRadius = layer.BackgroundBlur.Radius;
                    node.backgroundBlurBackdropNodeId = layer.BackgroundBlur.BackdropNodeId;
                }
                if (layer.HasUsableExportBounds)
                {
                    node.exportBounds = ToBoundsDto(layer.ExportBounds);
                    node.exportBoundsExact = layer.ExportBoundsExact;
                    if (!layer.ExportBoundsExact)
                    {
                        estimatedExportBounds++;
                    }
                }
                else if (!layer.IsTextLayer)
                {
                    layersWithoutExportBounds++;
                }

                report.nodes.Add(node);
            }

            if (layersWithoutExportBounds > 0)
            {
                report.warnings.Add(F(
                    "{0} 个图片图层缺少 exportBounds，将回退到旧版几何推断。",
                    "{0} image layers have no exportBounds and will use legacy geometry inference.",
                    layersWithoutExportBounds));
            }

            if (estimatedExportBounds > 0)
            {
                report.warnings.Add(F(
                    "{0} 个图层的导出画布由 PNG 尺寸对称估算，阴影偏移时可能有几像素误差。",
                    "{0} layers have estimated export bounds; asymmetric shadows may cause a few pixels of offset.",
                    estimatedExportBounds));
            }

            report.backgroundBlurLayerCount = backgroundBlurLayerCount;
            return WriteReport(data.OutputFolder, report);
        }

        private static ReportDto CreateBaseReport(FigmaImportSettings settings, FigmaNodeInfo selectedRoot)
        {
            ReportDto report = new ReportDto();
            report.generatedAt = DateTime.UtcNow.ToString("o");
            report.fileKey = settings.FileKey;
            report.selectedNodeId = selectedRoot.Id;
            report.selectedNodeName = selectedRoot.Name;
            report.selectedNodeType = selectedRoot.Type;
            report.sliceMode = settings.SliceMode.ToString();
            report.containerSliceStrategy = settings.ContainerSliceStrategy.ToString();
            report.textImportMode = settings.TextImportMode.ToString();
            return report;
        }

        private static string WriteReport(string outputFolder, ReportDto report)
        {
            string reportPath = FigmaPathUtility.CombineAssetPath(outputFolder, "diagnostics.json");
            string fullPath = FigmaPathUtility.ToFullPath(reportPath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, JsonUtility.ToJson(report, true));
            AssetDatabase.Refresh();
            return reportPath;
        }

        private static Dictionary<string, ImportedLayerInfo> ToLayerMap(IList<ImportedLayerInfo> layers)
        {
            Dictionary<string, ImportedLayerInfo> map = new Dictionary<string, ImportedLayerInfo>();
            if (layers == null)
            {
                return map;
            }

            for (int i = 0; i < layers.Count; i++)
            {
                ImportedLayerInfo layer = layers[i];
                if (layer != null && !string.IsNullOrEmpty(layer.NodeId) && !map.ContainsKey(layer.NodeId))
                {
                    map.Add(layer.NodeId, layer);
                }
            }

            return map;
        }

        private static BoundsDto ToBoundsDto(Rect rect)
        {
            BoundsDto dto = new BoundsDto();
            dto.x = rect.x;
            dto.y = rect.y;
            dto.width = rect.width;
            dto.height = rect.height;
            return dto;
        }

        [Serializable]
        private sealed class ReportDto
        {
            public string generatedAt;
            public string source;
            public string fileKey;
            public string selectedNodeId;
            public string selectedNodeName;
            public string selectedNodeType;
            public string sliceMode;
            public string containerSliceStrategy;
            public string textImportMode;
            public int exportedLayerCount;
            public int backgroundBlurLayerCount;
            public bool hasReferenceExportBounds;
            public BoundsDto rootExportBounds;
            public bool rootExportBoundsExact;
            public int referenceTextureWidth;
            public int referenceTextureHeight;
            public List<string> warnings = new List<string>();
            public List<NodeDto> nodes = new List<NodeDto>();
        }

        [Serializable]
        private sealed class NodeDto
        {
            public string nodeId;
            public string nodeName;
            public string type;
            public string layoutMode;
            public string action;
            public string reason;
            public string kind;
            public string assetPath;
            public string bindingKey, percentOf, fallbackFontGuid, designFont;
            public string role, sourceId, stateAssetPath, componentPath, fontDecision;
            public string unityObjectPath;
            public BoundsDto layoutBounds;
            public float backgroundBlurRadius;
            public string backgroundBlurBackdropNodeId;
            public BoundsDto exportBounds;
            public bool exportBoundsExact;
        }

        [Serializable]
        private sealed class BoundsDto
        {
            public float x;
            public float y;
            public float width;
            public float height;
        }
    }
}
