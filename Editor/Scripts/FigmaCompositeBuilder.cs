using System.Collections.Generic;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>保持原始绘制顺序，将中心坐标转换到每个组自己的局部画布。</summary>
    internal static class FigmaCompositeBuilder
    {
        internal static void Build(GameObject root, IList<ImportedLayerInfo> layers)
        {
            var bounds = new Dictionary<string, Rect>();
            var groups = new Dictionary<string, RectTransform>();
            var images = new RectTransform[layers.Count];
            // 以实际输出图的并集分配纹理，保留羽化边缘和越出布局框的像素。
            for (int i = 0; i < layers.Count; i++)
            {
                var image = images[i] = (RectTransform)root.transform.GetChild(i);
                if (layers[i].Groups == null) continue;
                var rect = image.rect;
                rect.position += image.anchoredPosition;
                foreach (var group in layers[i].Groups)
                {
                    if (bounds.TryGetValue(group.id, out var old))
                    {
                        var union = new Rect();
                        union.min = Vector2.Min(old.min, rect.min);
                        union.max = Vector2.Max(old.max, rect.max);
                        bounds[group.id] = union;
                    }
                    else bounds.Add(group.id, rect);
                }
            }

            root.AddComponent<FigmaOpacityGroup>().raycastTarget = false;
            for (int i = 0; i < layers.Count; i++)
            {
                var image = images[i];
                var parent = root.transform;
                var center = Vector2.zero;
                foreach (var group in layers[i].Groups ?? System.Array.Empty<FigmaCompositeGroup>())
                {
                    var area = bounds[group.id];
                    if (!groups.TryGetValue(group.id, out var rect))
                    {
                        var obj = FigmaSceneBuilder.CreateRectObject(FigmaPathUtility.SafeObjectName(group.name), parent);
                        rect = (RectTransform)obj.transform;
                        rect.sizeDelta = area.size;
                        rect.anchoredPosition = area.center - center;
                        var stack = obj.AddComponent<FigmaOpacityGroup>();
                        stack.raycastTarget = false;
                        stack.SourceId = group.id;
                        stack.PassThrough = group.blendMode == "PASS_THROUGH";
                        stack.BlendMode = FigmaLayerComposition.Parse(group.blendMode);
                        obj.GetComponent<CanvasGroup>().alpha = group.opacity;
                        groups.Add(group.id, rect);
                    }
                    parent = rect;
                    center = area.center;
                }
                var position = image.anchoredPosition;
                image.SetParent(parent, false);
                image.SetAsLastSibling();
                image.anchoredPosition = position - center;
                image.gameObject.AddComponent<FigmaOpacitySource>().MaskMode = FigmaLayerComposition.Mask(layers[i].MaskType);
                layers[i].UnityObjectPath = FigmaSceneBuilder.GetHierarchyPath(image);
            }
        }
    }
}
