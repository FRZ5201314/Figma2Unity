using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter.Editor
{
    /// <summary>从已保存的设计页列出可复用的实际引用。按图层分页，保留同一素材的不同用法。</summary>
    internal static class FigmaReusableAssets
    {
        [Serializable]
        private sealed class Request
        {
            public string prefabPath = "";
            public int offset = 0, limit = 50;
        }

        [Serializable]
        internal sealed class SpriteRef
        {
            public string slot, path;
            public float width, height;
        }

        [Serializable]
        internal sealed class Layer
        {
            public string nodeId, nodeName, role, componentPath, fontPath;
            public float width, height;
            public List<SpriteRef> sprites = new List<SpriteRef>();
            public List<SpriteRef> componentSprites = new List<SpriteRef>();
        }

        [Serializable]
        internal sealed class Result
        {
            public string prefabPath;
            public int total, nextOffset;
            public bool hasMore;
            public Layer[] items;
        }

        /// <summary>只访问目标 Prefab 的生成层，不加载工作场景或扫描其他页面。</summary>
        internal static string Execute(string payload)
        {
            var request = JsonUtility.FromJson<Request>(payload);
            if (request == null || request.offset < 0 || request.limit < 1 || request.limit > 100)
                throw new ArgumentException("Expected offset >= 0 and limit between 1 and 100.");
            FigmaPrefabInspection.LoadDesign(request.prefabPath, out var bindings);
            var items = bindings.Skip(request.offset).Take(request.limit).Select(Describe).ToArray();
            int next = Math.Min(request.offset, bindings.Length) + items.Length;
            return JsonUtility.ToJson(new Result
            {
                prefabPath = request.prefabPath, items = items, total = bindings.Length,
                nextOffset = next, hasMore = next < bindings.Length
            });
        }

        internal static Layer Describe(FigmaLayerBinding binding)
        {
            var rect = binding.transform as RectTransform;
            var item = new Layer
            {
                nodeId = binding.NodeId, nodeName = binding.NodeName,
                width = rect ? rect.rect.width : 0, height = rect ? rect.rect.height : 0
            };
            var text = binding.GetComponent<TextMeshProUGUI>();
            if (text)
            {
                item.role = "Text";
                if (text.font) item.fontPath = AssetDatabase.GetAssetPath(text.font);
                return item;
            }

            var go = binding.gameObject;
            item.role = ReadSprites(go, item.sprites);
            // 增量同步可在页面实例上换图。单独读取嵌套源，避免误报源组件的默认外观。
            if (PrefabUtility.IsAnyPrefabInstanceRoot(go))
            {
                var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go);
                var source = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (source)
                {
                    item.componentPath = path;
                    ReadSprites(source, item.componentSprites);
                }
            }
            return item;
        }

        // 仅取控件约定的图槽，排除参考图、预览素材和用户另加的子物体。
        private static string ReadSprites(GameObject go, List<SpriteRef> sprites)
        {
            void Add(string slot, Sprite sprite)
            {
                if (!sprite) return;
                string path = AssetDatabase.GetAssetPath(sprite);
                if (string.IsNullOrEmpty(path)) return;
                sprites.Add(new SpriteRef { slot = slot, path = path, width = sprite.rect.width, height = sprite.rect.height });
            }
            var image = go.GetComponent<Image>();
            var swap = go.GetComponent<FigmaToggleSprite>();
            if (swap)
            {
                Add("normal", swap.normal);
                Add("selected", swap.selected);
                return "Toggle";
            }
            var scroll = go.GetComponent<ScrollRect>();
            if (scroll)
            {
                if (scroll.content) Add("content", scroll.content.GetComponent<Image>()?.sprite);
                return "ScrollRect";
            }
            if (image) Add("normal", image.sprite);
            var slider = go.GetComponent<Slider>();
            if (slider)
            {
                if (slider.fillRect) Add("fill", slider.fillRect.GetComponent<Image>()?.sprite);
                return "Slider";
            }
            var button = go.GetComponent<Button>();
            if (!button) return image ? "Image" : "Unknown";
            var state = button.spriteState;
            Add("highlighted", state.highlightedSprite);
            Add("pressed", state.pressedSprite);
            Add("selected", state.selectedSprite);
            Add("disabled", state.disabledSprite);
            return "Button";
        }
    }
}
