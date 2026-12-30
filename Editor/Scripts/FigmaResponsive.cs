using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FigmaUiImporter.Editor
{
    /// <summary>在原尺寸下保持边界不变，将 Figma 双轴约束转换为 Unity 的相对锚点。</summary>
    internal static class FigmaResponsive
    {
        internal static void Validate(string mode)
        {
            if (!string.IsNullOrEmpty(mode) && mode != "MIN" && mode != "CENTER" && mode != "MAX" &&
                mode != "STRETCH" && mode != "SCALE") throw new ArgumentException("Unknown constraint: " + mode);
        }

        private static void Axis(RectTransform rect, int axis, string mode)
        {
            Validate(mode);
            var parent = (RectTransform)rect.parent;
            var span = parent.rect.size[axis];
            if (span <= 0) throw new InvalidOperationException("Empty layout parent.");
            var min = rect.anchorMin;
            var max = rect.anchorMax;
            var offset = rect.anchoredPosition;
            var delta = rect.sizeDelta;
            var pivot = rect.pivot[axis];
            var center = rect.localPosition[axis] - parent.rect.min[axis];
            var size = rect.rect.size[axis];
            // Figma 纵轴 MIN 为顶部，Unity 为底部。
            float low = .5f, high = .5f;
            if (mode == "MIN") low = high = axis;
            if (mode == "MAX") low = high = 1 - axis;
            if (mode == "STRETCH") { low = 0; high = 1; }
            if (mode == "SCALE")
            {
                low = (center - size * pivot) / span;
                high = low + size / span;
            }
            min[axis] = low;
            max[axis] = high;
            offset[axis] = center - Mathf.LerpUnclamped(low, high, pivot) * span;
            delta[axis] = size - (high - low) * span;
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.anchoredPosition = offset;
            rect.sizeDelta = delta;
        }

        internal static void Apply(RectTransform container, IList<ImportedLayerInfo> layers)
        {
            var byId = layers.ToDictionary(l => l.NodeId);
            Axis(container, 0, "STRETCH");
            Axis(container, 1, "STRETCH");
            foreach (var binding in container.GetComponentsInChildren<FigmaLayerBinding>(true))
            {
                var layer = byId[binding.NodeId];
                if (!string.IsNullOrEmpty(layer.Ui?.followSlider) || binding.BlurGroup) continue;
                var rect = (RectTransform)binding.transform;
                Axis(rect, 0, layer.AnchorX);
                Axis(rect, 1, layer.AnchorY);
                if (PrefabUtility.IsPartOfPrefabInstance(rect))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(rect);
            }
        }
    }
}
