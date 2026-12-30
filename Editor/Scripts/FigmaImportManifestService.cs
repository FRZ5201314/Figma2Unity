using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static FigmaUiImporter.Editor.FigmaLocalization;

namespace FigmaUiImporter.Editor
{
    internal sealed class FigmaImportManifestService
    {
        public string SaveManifest(
            FigmaImportSettings settings,
            FigmaNodeInfo selectedRoot,
            string outputFolder,
            string referenceAssetPath,
            IList<ImportedLayerInfo> layers)
        {
            ManifestDto manifest = new ManifestDto();
            manifest.fileKey = settings.FileKey;
            manifest.imageScale = settings.ImageScale;
            manifest.selectedNodeId = selectedRoot.Id;
            manifest.selectedNodeName = selectedRoot.Name;
            manifest.selectedNodeType = selectedRoot.Type;
            manifest.responsive = selectedRoot.Responsive;
            // version 用于区分旧 manifest（没有裁剪字段）和显式 false。
            manifest.clipsContentVersion = 1;
            manifest.clipsContent = selectedRoot.ClipsContent;
            manifest.containerSliceStrategy = settings.ContainerSliceStrategy.ToString();
            manifest.textImportMode = settings.TextImportMode.ToString();
            manifest.importedAt = DateTime.UtcNow.ToString("o");
            manifest.rootBounds = ToBoundsDto(selectedRoot.AbsoluteBounds);
            manifest.referenceImage = string.IsNullOrEmpty(referenceAssetPath)
                ? string.Empty
                : MakeRelativeAssetPath(outputFolder, referenceAssetPath);
            manifest.layers = new List<LayerDto>();

            for (int i = 0; i < layers.Count; i++)
            {
                ImportedLayerInfo layer = layers[i];
                LayerDto dto = new LayerDto();
                dto.nodeId = layer.NodeId;
                dto.blendMode = layer.BlendMode;
                dto.compositeGroups = layer.Groups;
                dto.maskType = layer.MaskType;
                dto.nodeName = layer.NodeName;
                dto.type = layer.NodeType;
                dto.kind = layer.IsTextLayer ? "text" : "image";
                dto.ui = layer.Ui;
                dto.anchorX = layer.AnchorX;
                dto.anchorY = layer.AnchorY;
                if (layer.Ui != null) manifest.recipeVersion = 1;
                dto.image = MakeRelativeAssetPath(outputFolder, layer.AssetPath);
                dto.text = layer.HasTextStyle ? ToTextDto(layer.TextStyle) : null;
                dto.bounds = ToBoundsDto(layer.FigmaBounds);
                if (layer.HasUsableLayoutBounds)
                {
                    dto.layoutBounds = ToBoundsDto(layer.LayoutBounds);
                }
                if (layer.BackgroundBlur != null && layer.BackgroundBlur.Enabled)
                {
                    dto.backgroundBlur = new BackgroundBlurDto
                    {
                        radius = layer.BackgroundBlur.Radius,
                        coverageAlpha = layer.BackgroundBlur.CoverageAlpha,
                        backdropNodeId = layer.BackgroundBlur.BackdropNodeId,
                        bounds = layer.BackgroundBlur.HasBounds
                            ? ToBoundsDto(layer.BackgroundBlur.Bounds)
                            : null,
                        cornerRadius = new CornerRadiusDto
                        {
                            topLeft = layer.BackgroundBlur.CornerRadii.x,
                            topRight = layer.BackgroundBlur.CornerRadii.y,
                            bottomRight = layer.BackgroundBlur.CornerRadii.z,
                            bottomLeft = layer.BackgroundBlur.CornerRadii.w
                        }
                    };
                }
                if (layer.HasUsableExportBounds)
                {
                    dto.exportBounds = ToBoundsDto(layer.ExportBounds);
                    dto.exportBoundsExact = layer.ExportBoundsExact;
                }
                dto.unity = new UnityRectDto();
                dto.unity.anchoredPosition = ToVectorDto(layer.AnchoredPosition);
                dto.unity.sizeDelta = ToVectorDto(layer.SizeDelta);
                dto.siblingIndex = layer.SiblingIndex;
                dto.unityObjectPath = layer.UnityObjectPath;
                manifest.layers.Add(dto);
            }

            string json = JsonUtility.ToJson(manifest, true);
            string manifestPath = FigmaPathUtility.CombineAssetPath(outputFolder, "manifest.json");
            string fullPath = FigmaPathUtility.ToFullPath(manifestPath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, json);
            UnityEditor.AssetDatabase.Refresh();
            return manifestPath;
        }

        // 只识别受管图片字段。图层名和普通文字也可能以 @shared/ 开头。
        internal static bool UsesSharedImages(string json)
        {
            bool Shared(string token) => token?.Trim().Replace('\\', '/').StartsWith(FigmaSharedAssets.Prefix, StringComparison.Ordinal) == true;
            var manifest = JsonUtility.FromJson<ManifestDto>(json);
            return Shared(manifest?.referenceImage) ||
                manifest?.layers?.Exists(layer => Shared(layer?.image) || Shared(layer?.ui?.stateImage)) == true;
        }

        public FigmaManifestRebuildData LoadForRebuild(string manifestPath)
        {
            string normalizedManifestPath = NormalizeManifestAssetPath(manifestPath);
            string fullPath = FigmaPathUtility.ToFullPath(normalizedManifestPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException(F("未找到 manifest 文件：{0}", "Manifest file not found: {0}", normalizedManifestPath));
            }

            return ParseManifest(normalizedManifestPath, File.ReadAllText(fullPath), null);
        }

        // 预检仅能读取已验证包中的图片，离线重建仍校验磁盘路径和内容。
        internal FigmaManifestRebuildData ParseManifest(string normalizedManifestPath, string json, FigmaPreviewAssets preview)
        {
            ManifestDto manifest = JsonUtility.FromJson<ManifestDto>(json);
            if (manifest == null || string.IsNullOrEmpty(manifest.selectedNodeId))
            {
                throw new InvalidOperationException(L("manifest 内容无效，缺少 selectedNodeId。", "Invalid manifest: selectedNodeId is missing."));
            }

            string outputFolder = GetAssetDirectory(normalizedManifestPath);
            FigmaManifestRebuildData data = new FigmaManifestRebuildData();
            data.FileKey = manifest.fileKey;
            data.ImageScale = manifest.imageScale > 0.01f ? manifest.imageScale : 1f;
            data.ContainerSliceStrategy = manifest.containerSliceStrategy;
            data.TextImportMode = manifest.textImportMode;
            data.ManifestPath = normalizedManifestPath;
            data.OutputFolder = outputFolder;
            data.RootNode = CreateRootNode(manifest);
            data.ReferenceAssetPath = ResolveAssetPath(outputFolder, manifest.referenceImage, preview);

            Rect rootExportBounds;
            data.ReferenceGeometry.HasExportBounds = TryToRect(manifest.rootExportBounds, out rootExportBounds);
            data.ReferenceGeometry.ExportBounds = rootExportBounds;
            data.ReferenceGeometry.ExportBoundsExact = manifest.rootExportBoundsExact;
            if (manifest.referenceTextureWidth > 0 && manifest.referenceTextureHeight > 0)
            {
                data.ReferenceGeometry.TextureSize = new Vector2Int(
                    manifest.referenceTextureWidth,
                    manifest.referenceTextureHeight);
            }

            if (preview == null && !string.IsNullOrEmpty(data.ReferenceAssetPath))
            {
                EnsureAssetFileExists(data.ReferenceAssetPath, L("参考图", "reference image"));
            }

            if (manifest.layers != null)
            {
                for (int i = 0; i < manifest.layers.Count; i++)
                {
                    LayerDto dto = manifest.layers[i];
                    if (dto == null)
                    {
                        continue;
                    }

                    ImportedLayerInfo layer = CreateLayerInfo(outputFolder, data.RootNode.AbsoluteBounds, dto, i, preview);
                    if (string.Equals(layer.NodeId, data.RootNode.Id, StringComparison.Ordinal))
                    {
                        // 根节点是上下文背景，不应作为 blur 图层处理；兼容旧导出。
                        layer.BackgroundBlur = null;
                    }

                    if (preview == null) EnsureAssetFileExists(layer.AssetPath, L("切图", "slice"));
                    data.Layers.Add(layer);
                }
            }

            return data;
        }

        public bool TryLoadTextStyleForLayer(
            string manifestPath,
            string nodeId,
            out FigmaTextStyleInfo textStyle)
        {
            textStyle = null;
            if (string.IsNullOrEmpty(nodeId))
            {
                return false;
            }

            string normalizedManifestPath = NormalizeManifestAssetPath(manifestPath);
            string fullPath = FigmaPathUtility.ToFullPath(normalizedManifestPath);
            if (!File.Exists(fullPath))
            {
                return false;
            }

            ManifestDto manifest = JsonUtility.FromJson<ManifestDto>(File.ReadAllText(fullPath));
            if (manifest == null || manifest.layers == null)
            {
                return false;
            }

            for (int i = 0; i < manifest.layers.Count; i++)
            {
                LayerDto layer = manifest.layers[i];
                if (layer != null
                    && layer.text != null
                    && string.Equals(layer.nodeId, nodeId, StringComparison.Ordinal))
                {
                    textStyle = ToTextStyle(layer.text);
                    return true;
                }
            }

            return false;
        }

        public bool TryLoadLayerForConversion(
            string manifestPath,
            string nodeId,
            out FigmaManifestRebuildData data)
        {
            data = null;
            if (string.IsNullOrEmpty(nodeId))
            {
                return false;
            }

            string normalizedManifestPath = NormalizeManifestAssetPath(manifestPath);
            string fullPath = FigmaPathUtility.ToFullPath(normalizedManifestPath);
            if (!File.Exists(fullPath))
            {
                return false;
            }

            ManifestDto manifest = JsonUtility.FromJson<ManifestDto>(File.ReadAllText(fullPath));
            if (manifest == null || manifest.layers == null)
            {
                return false;
            }

            string outputFolder = GetAssetDirectory(normalizedManifestPath);
            FigmaNodeInfo rootNode = CreateRootNode(manifest);
            for (int i = 0; i < manifest.layers.Count; i++)
            {
                LayerDto layerDto = manifest.layers[i];
                if (layerDto == null || !string.Equals(layerDto.nodeId, nodeId, StringComparison.Ordinal))
                {
                    continue;
                }

                data = new FigmaManifestRebuildData();
                data.FileKey = manifest.fileKey;
                data.ImageScale = manifest.imageScale > 0.01f ? manifest.imageScale : 1f;
                data.ContainerSliceStrategy = manifest.containerSliceStrategy;
                data.TextImportMode = manifest.textImportMode;
                data.ManifestPath = normalizedManifestPath;
                data.OutputFolder = outputFolder;
                data.RootNode = rootNode;
                data.ReferenceAssetPath = ResolveAssetPath(outputFolder, manifest.referenceImage);
                data.Layers.Add(CreateLayerInfo(outputFolder, rootNode.AbsoluteBounds, layerDto, i));
                return true;
            }

            return false;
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

        private static VectorDto ToVectorDto(Vector2 vector)
        {
            VectorDto dto = new VectorDto();
            dto.x = vector.x;
            dto.y = vector.y;
            return dto;
        }

        private static string MakeRelativeAssetPath(string outputFolder, string assetPath)
        {
            string normalizedOutput = outputFolder.Replace('\\', '/').TrimEnd('/');
            string normalizedAsset = assetPath.Replace('\\', '/');
            if (normalizedAsset.StartsWith(normalizedOutput + "/", StringComparison.Ordinal))
            {
                return normalizedAsset.Substring(normalizedOutput.Length + 1);
            }

            return normalizedAsset;
        }

        private static FigmaNodeInfo CreateRootNode(ManifestDto manifest)
        {
            FigmaNodeInfo root = new FigmaNodeInfo();
            root.Id = manifest.selectedNodeId;
            root.Name = manifest.selectedNodeName;
            root.Type = string.IsNullOrEmpty(manifest.selectedNodeType) ? "FRAME" : manifest.selectedNodeType;
            root.Visible = true;
            root.Responsive = manifest.responsive;
            root.LayerOpacity = manifest.hasLayerOpacity ? Mathf.Clamp01(manifest.layerOpacity) : 1f;
            // 旧 manifest 没有 clipsContentVersion，沿用历史行为：默认裁剪。
            root.ClipsContent = manifest.clipsContentVersion > 0 ? manifest.clipsContent : true;
            root.AbsoluteBounds = ToRect(manifest.rootBounds);
            root.HasAbsoluteBounds = true;
            return root;
        }

        private static ImportedLayerInfo CreateLayerInfo(
            string outputFolder,
            Rect rootBounds,
            LayerDto dto,
            int fallbackSiblingIndex, FigmaPreviewAssets preview = null)
        {
            ImportedLayerInfo layer = new ImportedLayerInfo();
            layer.NodeId = dto.nodeId;
            layer.BlendMode = dto.blendMode;
            layer.Groups = dto.compositeGroups;
            layer.MaskType = dto.maskType;
            layer.AnchorX = dto.anchorX;
            layer.AnchorY = dto.anchorY;
            layer.NodeName = dto.nodeName;
            layer.NodeType = dto.type;
            layer.Kind = string.Equals(dto.kind, "text", StringComparison.OrdinalIgnoreCase) && dto.text != null
                ? ImportedLayerKind.Text
                : ImportedLayerKind.Image;
            layer.AssetPath = ResolveAssetPath(outputFolder, dto.image, preview);
            if (!string.IsNullOrEmpty(dto.ui?.role))
            {
                dto.ui.Validate();
                layer.Ui = dto.ui;
                if (!string.IsNullOrEmpty(dto.ui.stateImage))
                {
                    string state = dto.ui.stateImage.Replace('\\', '/');
                    if (!state.StartsWith("states/", StringComparison.Ordinal) && !state.StartsWith(FigmaSharedAssets.Prefix, StringComparison.Ordinal) || state.Contains("..") || state.Contains(":"))
                        throw new InvalidOperationException("Invalid state path.");
                    layer.StateAssetPath = ResolveAssetPath(outputFolder, state, preview);
                    if (preview == null) EnsureAssetFileExists(layer.StateAssetPath, "state image");
                }
            }
            layer.TextStyle = dto.text != null ? ToTextStyle(dto.text) : null;
            layer.FigmaBounds = ToRect(dto.bounds);

            Rect layoutBounds;
            if (TryToRect(dto.layoutBounds, out layoutBounds))
            {
                layer.LayoutBounds = layoutBounds;
                layer.HasLayoutBounds = true;
            }
            else
            {
                layer.LayoutBounds = layer.FigmaBounds;
                layer.HasLayoutBounds = true;
            }

            if (dto.backgroundBlur != null && dto.backgroundBlur.radius > 0.01f)
            {
                CornerRadiusDto corners = dto.backgroundBlur.cornerRadius;
                FigmaBackgroundBlurInfo blur = new FigmaBackgroundBlurInfo
                {
                    Radius = dto.backgroundBlur.radius,
                    CoverageAlpha = dto.backgroundBlur.coverageAlpha,
                    CornerRadii = corners != null
                        ? new Vector4(corners.topLeft, corners.topRight, corners.bottomRight, corners.bottomLeft)
                        : Vector4.zero,
                    BackdropNodeId = dto.backgroundBlur.backdropNodeId
                };

                Rect blurBounds;
                if (TryToRect(dto.backgroundBlur.bounds, out blurBounds))
                {
                    blur.Bounds = blurBounds;
                    blur.HasBounds = true;
                }
                else
                {
                    blur.Bounds = layer.LayoutBounds;
                    blur.HasBounds = layer.HasLayoutBounds;
                }

                layer.BackgroundBlur = blur;
            }

            Rect exportBounds;
            if (TryToRect(dto.exportBounds, out exportBounds))
            {
                layer.ExportBounds = exportBounds;
                layer.HasExportBounds = true;
                layer.ExportBoundsExact = dto.exportBoundsExact;
            }

            layer.SiblingIndex = dto.siblingIndex;

            if (layer.SiblingIndex < 0)
            {
                layer.SiblingIndex = fallbackSiblingIndex;
            }

            if (dto.unity != null)
            {
                layer.AnchoredPosition = ToVector(dto.unity.anchoredPosition);
                layer.SizeDelta = ToVector(dto.unity.sizeDelta);
            }

            if (layer.SizeDelta.x <= 0.01f || layer.SizeDelta.y <= 0.01f)
            {
                // JsonUtility 会将旧包缺失的 unity 字段实例化为全零对象。
                // 没有有效布局时用 Figma 边界同时还原尺寸与中心点。
                layer.SizeDelta = new Vector2(layer.FigmaBounds.width, layer.FigmaBounds.height);
                if (layer.AnchoredPosition == Vector2.zero)
                {
                    layer.AnchoredPosition = FigmaCoordinateUtility.ToUnityAnchoredPosition(rootBounds, layer.FigmaBounds);
                }
            }

            if (layer.SizeDelta.x <= 0.01f || layer.SizeDelta.y <= 0.01f)
            {
                throw new InvalidOperationException(F("manifest 中存在尺寸无效的切图：{0}", "Manifest contains a slice with an invalid size: {0}", layer.NodeName));
            }

            layer.UnityObjectPath = dto.unityObjectPath;
            return layer;
        }

        private static TextDto ToTextDto(FigmaTextStyleInfo text)
        {
            if (text == null)
            {
                return null;
            }

            TextDto dto = new TextDto();
            dto.characters = text.Characters;
            dto.fontFamily = text.FontFamily;
            dto.fontStyleName = text.FontStyleName;
            dto.fontPostScriptName = text.FontPostScriptName;
            dto.fontWeight = text.FontWeight;
            dto.fontSize = text.FontSize;
            dto.lineHeightPx = text.LineHeightPx;
            dto.letterSpacing = text.LetterSpacing;
            dto.color = ToColorDto(text.Color);
            dto.horizontalAlign = text.HorizontalAlign;
            dto.verticalAlign = text.VerticalAlign;
            dto.autoResize = text.AutoResize;
            dto.hasMixedStyles = text.HasMixedStyles;
            dto.hasUnsupportedVisuals = text.HasUnsupportedVisuals;
            return dto;
        }

        private static FigmaTextStyleInfo ToTextStyle(TextDto dto)
        {
            if (dto == null)
            {
                return null;
            }

            FigmaTextStyleInfo text = new FigmaTextStyleInfo();
            text.Characters = dto.characters;
            text.FontFamily = dto.fontFamily;
            text.FontStyleName = dto.fontStyleName;
            text.FontPostScriptName = dto.fontPostScriptName;
            text.FontWeight = dto.fontWeight;
            text.FontSize = dto.fontSize;
            text.LineHeightPx = dto.lineHeightPx;
            text.LetterSpacing = dto.letterSpacing;
            text.Color = ToColor(dto.color);
            text.HorizontalAlign = dto.horizontalAlign;
            text.VerticalAlign = dto.verticalAlign;
            text.AutoResize = dto.autoResize;
            text.HasMixedStyles = dto.hasMixedStyles;
            text.HasUnsupportedVisuals = dto.hasUnsupportedVisuals;
            return text;
        }

        private static ColorDto ToColorDto(Color color)
        {
            ColorDto dto = new ColorDto();
            dto.r = color.r;
            dto.g = color.g;
            dto.b = color.b;
            dto.a = color.a;
            return dto;
        }

        private static Color ToColor(ColorDto dto)
        {
            if (dto == null)
            {
                return Color.white;
            }

            return new Color(dto.r, dto.g, dto.b, dto.a);
        }

        private static Rect ToRect(BoundsDto dto)
        {
            if (dto == null)
            {
                return new Rect();
            }

            return new Rect(dto.x, dto.y, dto.width, dto.height);
        }

        private static bool TryToRect(BoundsDto dto, out Rect rect)
        {
            rect = new Rect();
            if (dto == null || dto.width <= 0.01f || dto.height <= 0.01f)
            {
                return false;
            }

            rect = new Rect(dto.x, dto.y, dto.width, dto.height);
            return true;
        }

        private static Vector2 ToVector(VectorDto dto)
        {
            if (dto == null)
            {
                return Vector2.zero;
            }

            return new Vector2(dto.x, dto.y);
        }

        private static string ResolveAssetPath(string outputFolder, string path, FigmaPreviewAssets preview = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string normalized = path.Trim().Replace('\\', '/');
            if (preview != null) return preview.Resolve(normalized);
            if (normalized.StartsWith(FigmaSharedAssets.Prefix, StringComparison.Ordinal))
                return FigmaSharedAssets.Resolve(outputFolder, normalized);
            if (normalized.Contains("../") || normalized.Contains("/..") || normalized.Contains(":"))
                throw new InvalidDataException("Invalid manifest image path.");
            if (normalized.StartsWith("Assets/", StringComparison.Ordinal) || string.Equals(normalized, "Assets", StringComparison.Ordinal))
            {
                if (!normalized.StartsWith(outputFolder + "/", StringComparison.Ordinal))
                    throw new InvalidDataException("Image outside page folder.");
                return normalized;
            }

            return FigmaPathUtility.CombineAssetPath(outputFolder, normalized);
        }

        private static void EnsureAssetFileExists(string assetPath, string label)
        {
            if (string.IsNullOrEmpty(assetPath) || !File.Exists(FigmaPathUtility.ToFullPath(assetPath)))
            {
                throw new FileNotFoundException(F("{0}资源不存在：{1}", "{0} asset not found: {1}", label, assetPath));
            }
        }

        private static string NormalizeManifestAssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException(L("请先选择 manifest.json。", "Select a manifest.json first."));
            }

            string normalized = path.Trim().Replace('\\', '/');
            if (normalized.Contains("../") || normalized.Contains("/..")) throw new InvalidDataException("Invalid manifest location.");
            if (normalized.StartsWith("Assets/", StringComparison.Ordinal) || string.Equals(normalized, "Assets", StringComparison.Ordinal))
            {
                return normalized;
            }

            string projectRoot = Directory.GetParent(Application.dataPath).FullName.Replace('\\', '/');
            string fullPath = Path.GetFullPath(path).Replace('\\', '/');
            if (!fullPath.StartsWith(projectRoot + "/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L("manifest 必须位于当前 Unity 项目的 Assets 目录内。", "The manifest must be inside the current Unity project's Assets folder."));
            }

            string assetPath = fullPath.Substring(projectRoot.Length + 1);
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(L("manifest 必须位于当前 Unity 项目的 Assets 目录内。", "The manifest must be inside the current Unity project's Assets folder."));
            }

            return assetPath;
        }

        private static string GetAssetDirectory(string assetPath)
        {
            string normalized = assetPath.Replace('\\', '/');
            int slashIndex = normalized.LastIndexOf("/", StringComparison.Ordinal);
            if (slashIndex <= 0)
            {
                return "Assets";
            }

            return normalized.Substring(0, slashIndex);
        }

        [Serializable]
        private sealed class ManifestDto
        {
            public int recipeVersion;
            public string[] excludedNodeIds;
            public string bakedBackgroundThrough;
            public string fileKey;
            public float imageScale;
            public string selectedNodeId;
            public string selectedNodeName;
            public string selectedNodeType;
            public bool responsive;
            public bool hasLayerOpacity;
            public float layerOpacity;
            public bool clipsContent;
            public int clipsContentVersion;
            public string containerSliceStrategy;
            public string textImportMode;
            public string importedAt;
            public BoundsDto rootBounds;
            public BoundsDto rootExportBounds;
            public bool rootExportBoundsExact;
            public int referenceTextureWidth;
            public int referenceTextureHeight;
            public string referenceImage;
            public List<LayerDto> layers;
        }

        [Serializable]
        private sealed class LayerDto
        {
            public string nodeId;
            public string nodeName;
            public string type;
            public string kind;
            public string blendMode;
            public string maskType;
            public FigmaCompositeGroup[] compositeGroups;
            public string image;
            public FigmaLayerUi ui;
            public string anchorX, anchorY;
            public TextDto text;
            public BoundsDto bounds;
            public BoundsDto layoutBounds;
            public BackgroundBlurDto backgroundBlur;
            public BoundsDto exportBounds;
            public bool exportBoundsExact;
            public int textureWidth;
            public int textureHeight;
            public UnityRectDto unity;
            public int siblingIndex;
            public string unityObjectPath;
        }

        [Serializable]
        private sealed class BackgroundBlurDto
        {
            public float radius;
            public float coverageAlpha;
            public CornerRadiusDto cornerRadius;
            public string backdropNodeId;
            public BoundsDto bounds;
        }

        [Serializable]
        private sealed class CornerRadiusDto
        {
            public float topLeft;
            public float topRight;
            public float bottomRight;
            public float bottomLeft;
        }

        [Serializable]
        private sealed class BoundsDto
        {
            public float x;
            public float y;
            public float width;
            public float height;
        }

        [Serializable]
        private sealed class TextDto
        {
            public string characters;
            public string fontFamily;
            public string fontStyleName;
            public string fontPostScriptName;
            public int fontWeight;
            public float fontSize;
            public float lineHeightPx;
            public float letterSpacing;
            public ColorDto color;
            public string horizontalAlign;
            public string verticalAlign;
            public string autoResize;
            public bool hasMixedStyles;
            public bool hasUnsupportedVisuals;
        }

        [Serializable]
        private sealed class ColorDto
        {
            public float r;
            public float g;
            public float b;
            public float a;
        }

        [Serializable]
        private sealed class UnityRectDto
        {
            public VectorDto anchoredPosition;
            public VectorDto sizeDelta;
        }

        [Serializable]
        private sealed class VectorDto
        {
            public float x;
            public float y;
        }
    }
}
