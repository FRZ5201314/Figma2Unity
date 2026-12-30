using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>将平台无关的设计包转换到既有的预检、导入和三方同步流程。</summary>
    internal sealed partial class FigmaPluginPackageImporter
    {
        // JsonUtility 只读取需要的字段。旧包的图片只反序列化一次。
        [Serializable]
        private sealed class PackageHeader
        {
            public string format;
            public int version;
            public int schemaVersion;
        }

        [Serializable]
        private sealed class DesignPackage
        {
            public string exportedAt;
            public Source source;
            public bool applyRootOpacity;
            public List<DesignNode> nodes;
            public ManifestDto design;
            public ManifestDto manifest;
            public List<FigmaPluginAssetDto> assets;
        }

        [Serializable]
        private sealed class Source
        {
            public string documentId, pageId, nodeId;
        }

        [Serializable]
        private sealed class DesignNode
        {
            public string id, parentId, type, name, blendMode, maskType;
            public bool isMask;
            public float opacity;
        }

        // 只有需要补透明度的包才增加清单字段。原有不透明包和旧包维持原序列化摘要。
        [Serializable]
        private sealed class TranslucentDesign
        {
            public TranslucentManifest design;
        }

        [Serializable]
        private sealed class TranslucentManifest : ManifestDto
        {
            public bool hasLayerOpacity;
            public float layerOpacity;
        }

        // 通用协议只允许逻辑键。禁止将包内路径、字体或坐标当作工程指令。
        private static readonly Regex AssetKey = new Regex(
            @"\A(reference|(?:layers|states)/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*)\.png\z", RegexOptions.CultureInvariant);

        private static FigmaPluginPackageDto ParsePackage(string json)
        {
            var header = JsonUtility.FromJson<PackageHeader>(json);
            if (header == null || string.IsNullOrEmpty(header.format) && header.version == 0)
            {
                var legacy = JsonUtility.FromJson<FigmaPluginPackageDto>(json);
                if (legacy?.manifest?.layers != null && legacy.manifest.layers.Exists(l =>
                    !string.IsNullOrEmpty(l?.maskType) || l?.compositeGroups != null && l.compositeGroups.Length > 0 || l?.compositePath != null && l.compositePath.Length > 0))
                    throw new InvalidDataException("Independent groups require a FigmaBridge design package.");
                return legacy;
            }
            if (header.format != "figma-bridge.design" || header.version != 1 || header.schemaVersion != 0)
                throw new InvalidDataException("Unsupported or mixed FigmaBridge package version.");

            // FromJson 会为缺省引用生成空对象。因此下方按节点 ID 判断是否含有旧清单。
            var pkg = JsonUtility.FromJson<DesignPackage>(json);
            var source = pkg.source;
            var design = pkg.design;
            if (pkg.manifest != null && !string.IsNullOrEmpty(pkg.manifest.selectedNodeId))
                throw new InvalidDataException("Mixed design and legacy manifest.");
            if (source == null || design == null || string.IsNullOrWhiteSpace(pkg.exportedAt) ||
                string.IsNullOrWhiteSpace(source.documentId) || string.IsNullOrWhiteSpace(source.pageId) ||
                string.IsNullOrWhiteSpace(source.nodeId))
                throw new InvalidDataException("Missing FigmaBridge identity.");
            if (design.selectedNodeId != source.nodeId || design.selectedNodeName == null ||
                string.IsNullOrWhiteSpace(design.selectedNodeType))
                throw new InvalidDataException("Invalid FigmaBridge root.");
            if (!(design.imageScale >= 0.01f && design.imageScale <= 4f))
                throw new InvalidDataException("Invalid FigmaBridge scale.");

            if (pkg.nodes == null || pkg.nodes.Count < 1 || pkg.nodes.Count > 10000)
                throw new InvalidDataException("Missing or oversized FigmaBridge tree.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in pkg.nodes)
            {
                if (node == null || string.IsNullOrWhiteSpace(node.id) || string.IsNullOrWhiteSpace(node.type) ||
                    node.name == null || (ids.Count == 0 ? node.id != source.nodeId || node.parentId != "" :
                    string.IsNullOrEmpty(node.parentId) || !ids.Contains(node.parentId)) || !ids.Add(node.id))
                    throw new InvalidDataException("Duplicate node, missing parent or mismatched root.");
                if (!(node.opacity >= 0f && node.opacity <= 1f))
                    throw new InvalidDataException("Invalid node opacity.");
            }

            if (design.layers == null || (design.layers.Count == 0 && string.IsNullOrEmpty(design.referenceImage)) ||
                pkg.assets == null || pkg.assets.Count == 0)
                throw new InvalidDataException("Empty FigmaBridge design.");
            foreach (var asset in pkg.assets)
                if (asset == null || asset.mimeType != "image/png" || !AssetKey.IsMatch(asset.path ?? "") ||
                    !(asset.dataBase64 ?? "").StartsWith("iVBORw0KGgo", StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid FigmaBridge PNG or asset key.");

            float opacity = pkg.nodes[0].opacity;
            // JsonUtility 把缺省数值读为 0。全透明的独立图层必须显式开启标记，旧版缺省仍按不透明处理。
            bool separate = pkg.applyRootOpacity || (opacity > 0f && !design.layers.Exists(l => l != null && l.nodeId == source.nodeId));
            if (separate && opacity < 1f && design.layers.Count > 0)
            {
                var translucent = JsonUtility.FromJson<TranslucentDesign>(json).design;
                translucent.hasLayerOpacity = true;
                translucent.layerOpacity = opacity;
                design = translucent;
            }
            design.fileKey = source.documentId;
            design.sourcePageId = source.pageId;
            design.importedAt = pkg.exportedAt;
            design.clipsContentVersion = 1;
            var root = DesignRect(design.rootBounds);
            if (design.rootExportBoundsExact) DesignRect(design.rootExportBounds);
            else if (EmptyBounds(design.rootExportBounds)) design.rootExportBounds = null;
            if (!string.IsNullOrEmpty(design.referenceImage)) RequireImageKey(design.referenceImage);
            var layerIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < design.layers.Count; i++)
            {
                var layer = design.layers[i];
                if (layer == null || !ids.Contains(layer.nodeId) || !layerIds.Add(layer.nodeId) ||
                    layer.nodeName == null || string.IsNullOrWhiteSpace(layer.type))
                    throw new InvalidDataException("Unknown or duplicate FigmaBridge layer.");
                FigmaLayerComposition.Parse(layer.blendMode);
                // capture 已携带原位背景，不允许另一个来源再次叠加动态效果。
                if (!string.IsNullOrEmpty(layer.backdrop) && layer.backdrop != "capture" && layer.backdrop != "separate")
                    throw new InvalidDataException("Invalid FigmaBridge backdrop.");
                var blur = layer.backgroundBlur;
                if (layer.backdrop == "capture" && (blur != null && blur.radius > 0 || !string.IsNullOrEmpty(layer.blendMode)))
                    throw new InvalidDataException("Captured pixels cannot request a second backdrop effect.");
                // 边界校验完成后，实际绘制只取决于 PNG 与已分离参数。
                if (!string.IsNullOrEmpty(layer.maskType) && (!string.IsNullOrEmpty(layer.blendMode) ||
                    !string.IsNullOrEmpty(layer.backdrop) || blur != null && blur.radius > 0))
                    throw new InvalidDataException("Mask sources cannot have backdrop effects.");
                layer.backdrop = null;
                if (blur != null && (!(blur.radius >= 0 && blur.radius <= float.MaxValue) ||
                    !(blur.coverageAlpha >= 0 && blur.coverageAlpha <= 1)))
                    throw new InvalidDataException("Invalid FigmaBridge blur parameters.");
                RequireImageKey(layer.image);
                var bounds = DesignRect(layer.bounds);
                if (layer.exportBoundsExact || !EmptyBounds(layer.exportBounds)) DesignRect(layer.exportBounds);
                else layer.exportBounds = null;
                if (!EmptyBounds(layer.layoutBounds)) DesignRect(layer.layoutBounds);
                else layer.layoutBounds = null;
                // Unity 使用根中心坐标。倍率只影响纹理，不能再次缩放布局。
                var pos = FigmaCoordinateUtility.ToUnityAnchoredPosition(root, bounds);
                layer.unity = new UnityRectDto
                {
                    anchoredPosition = new VectorDto { x = pos.x, y = pos.y },
                    sizeDelta = new VectorDto { x = bounds.width, y = bounds.height }
                };
                layer.unityObjectPath = "";
                layer.siblingIndex = i;
                if (layer.ui == null || string.IsNullOrEmpty(layer.ui.role) && string.IsNullOrEmpty(layer.ui.fallbackFontGuid))
                {
                    layer.ui = null;
                    continue;
                }
                design.recipeVersion = 1;
                if (!string.IsNullOrEmpty(layer.ui.fallbackFontGuid))
                    throw new InvalidDataException("Project fonts must be configured in Unity.");
                if (!string.IsNullOrEmpty(layer.ui.stateImage)) RequireImageKey(layer.ui.stateImage);
                switch (layer.ui.role)
                {
                    case "image": layer.ui.role = "Image"; break;
                    case "button": layer.ui.role = "Button"; break;
                    case "toggle": layer.ui.role = "Toggle"; break;
                    case "slider": layer.ui.role = "Slider"; break;
                    case "scroll": layer.ui.role = "ScrollRect"; break;
                    default: throw new InvalidDataException("Unsupported FigmaBridge role.");
                }
            }

            ResolveGroups(design, pkg.nodes);
            // 输出内部清单结构，后续仍走原入口的资源检查、哈希和覆盖保护。
            return new FigmaPluginPackageDto
            {
                schemaVersion = SupportedSchemaVersion, fileKey = source.documentId,
                imageScale = design.imageScale, exportedAt = pkg.exportedAt, manifest = design, assets = pkg.assets
            };
        }

        // 只在协议入口解析原节点。禁止跨父级、重入旧组或使用外部注入的内部清单。
        private static void ResolveGroups(ManifestDto design, List<DesignNode> nodes)
        {
            if (design.layers.Exists(l => l?.compositeGroups != null && l.compositeGroups.Length > 0))
                throw new InvalidDataException("Unexpected composite metadata.");
            if (!design.layers.Exists(l => !string.IsNullOrEmpty(l?.maskType) || l?.compositePath != null && l.compositePath.Length > 0)) return;
            if (design.responsive || design.recipeVersion != 0 || !string.IsNullOrEmpty(design.bakedBackgroundThrough))
                throw new InvalidDataException("Independent groups cannot be combined with a recipe.");
            var tree = new Dictionary<string, DesignNode>();
            foreach (var node in nodes) tree.Add(node.id, node);
            var last = new Dictionary<string, int>();
            for (int i = 0; i < design.layers.Count; i++)
            {
                var layer = design.layers[i];
                var path = layer.compositePath ?? Array.Empty<string>();
                if (layer.ui != null || path.Length > 8)
                    throw new InvalidDataException("Invalid composite path or control.");
                var original = tree[layer.nodeId];
                if (!string.IsNullOrEmpty(layer.maskType) || original.isMask && original.id != design.selectedNodeId)
                {
                    if (!original.isMask || original.id == design.selectedNodeId || original.maskType != layer.maskType ||
                        FigmaLayerComposition.Mask(layer.maskType) == FigmaMaskMode.None)
                        throw new InvalidDataException("Invalid composite mask.");
                }
                var parent = design.selectedNodeId;
                var groups = new FigmaCompositeGroup[path.Length];
                for (int j = 0; j < path.Length; j++)
                {
                    var id = path[j];
                    if (string.IsNullOrEmpty(id) || !tree.TryGetValue(id, out var node) || node.isMask || node.parentId != parent ||
                        node.type != "GROUP" && node.type != "FRAME" || node.opacity <= 0 ||
                        last.TryGetValue(id, out int index) && (index != i - 1 || layer.nodeId == id))
                        throw new InvalidDataException("Invalid or non-contiguous composite group.");
                    FigmaLayerComposition.Parse(node.blendMode);
                    groups[j] = new FigmaCompositeGroup { id = id, name = node.name, opacity = node.opacity, blendMode = node.blendMode };
                    parent = id;
                    last[id] = i;
                }
                if (last.Count > 128 || (layer.nodeId == parent
                    ? path.Length > 0 && !string.IsNullOrEmpty(layer.blendMode) : tree[layer.nodeId].parentId != parent))
                    throw new InvalidDataException("Invalid composite ancestry.");
                layer.compositeGroups = groups;
            }
        }

        private static void RequireImageKey(string key)
        {
            if (!AssetKey.IsMatch(key ?? "")) throw new InvalidDataException("Invalid FigmaBridge image reference.");
        }

        private static bool EmptyBounds(BoundsDto b)
        {
            return b == null || (b.x == 0 && b.y == 0 && b.width == 0 && b.height == 0);
        }

        private static Rect DesignRect(BoundsDto b)
        {
            if (b == null || float.IsNaN(b.x) || float.IsNaN(b.y) || float.IsInfinity(b.x) || float.IsInfinity(b.y) ||
                !(b.width > 0.01f && b.height > 0.01f) || float.IsInfinity(b.width) || float.IsInfinity(b.height))
                throw new InvalidDataException("Invalid FigmaBridge bounds.");
            return new Rect(b.x, b.y, b.width, b.height);
        }
    }
}
