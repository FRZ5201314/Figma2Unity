using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FigmaUiImporter;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>用稳定节点和属性名标识导入器拥有的值。只持久化摘要，不保存设计文案或实例 ID。</summary>
    internal sealed class FigmaLayerSnapshot
    {
        internal sealed class Field
        {
            internal string Hash;
            internal object Value;
            internal Action<object> Write;
            internal Component Owner;
        }

        internal readonly Dictionary<string, Field> Fields = new Dictionary<string, Field>();
        internal readonly Dictionary<string, FigmaLayerBinding> Layers = new Dictionary<string, FigmaLayerBinding>();
        internal readonly Dictionary<string, Transform> Members = new Dictionary<string, Transform>();
        internal readonly Dictionary<FigmaOpacityGroup, string> MissingIds = new Dictionary<FigmaOpacityGroup, string>();
        private readonly Dictionary<Transform, string> groupKeys = new Dictionary<Transform, string>();
        private readonly FigmaPreviewAssets preview;
        private readonly Transform root, container;
        internal Transform Root => root;
        private readonly bool nested;

        private static string Key(string id, string name) => id + "/" + name;
        private static string Escape(string id) => (id ?? "").Replace("%", "%25").Replace("/", "%2F");
        internal static string NodeKey(string id) => "node:" + Escape(id);
        private static string Id(FigmaLayerBinding binding) => NodeKey(binding.NodeId);
        private static string Node(Component c)
        {
            var b = c ? c.GetComponent<FigmaLayerBinding>() : null;
            return b ? Id(b) : throw new InvalidDataException("Invalid layer reference.");
        }

        private string Identity(object value)
        {
            if (value is Object obj) return !obj ? "" : preview != null ? preview.PathOf(obj) : AssetDatabase.GetAssetPath(obj);
            if (value is float n) return Math.Round(n, 4).ToString(CultureInfo.InvariantCulture);
            if (value is string s) return s;
            if (value == null) return "";
            return value.GetType().IsPrimitive || value.GetType().IsEnum ? value.ToString() : JsonUtility.ToJson(value);
        }

        private void Add<T>(string id, string name, T value, Component owner = null, Action<T> write = null)
        {
            Fields.Add(Key(id, name), new Field
            {
                Hash = FigmaSharedAssets.Key(Identity(value)), Value = value, Owner = owner,
                Write = write == null ? null : new Action<object>(other => write((T)other))
            });
        }

        private void RectFields(string id, RectTransform rect)
        {
            if (!rect) throw new InvalidDataException("Missing RectTransform: " + id);
            Add(id, "anchorMin", rect.anchorMin, rect, v => rect.anchorMin = v);
            Add(id, "anchorMax", rect.anchorMax, rect, v => rect.anchorMax = v);
            Add(id, "x", rect.anchoredPosition.x, rect, x => rect.anchoredPosition = new Vector2(x, rect.anchoredPosition.y));
            Add(id, "y", rect.anchoredPosition.y, rect, y => rect.anchoredPosition = new Vector2(rect.anchoredPosition.x, y));
            Add(id, "width", rect.sizeDelta.x, rect, w => rect.sizeDelta = new Vector2(w, rect.sizeDelta.y));
            Add(id, "height", rect.sizeDelta.y, rect, h => rect.sizeDelta = new Vector2(rect.sizeDelta.x, h));
        }

        // 只检查生成节点间的相对关系，业务新增子节点不参与排序。
        private string Parent(Transform t)
        {
            var parent = t.parent;
            if (parent == container) return "@layers";
            if (parent && groupKeys.TryGetValue(parent, out var group)) return group;
            if (parent && parent.GetComponent<FigmaLayerBinding>()) return Node(parent);
            var slider = parent && parent.parent && parent.parent.parent ? parent.parent.parent.GetComponent<Slider>() : null;
            if (slider && slider.handleRect == parent) return Node(slider) + ":handle";
            throw new InvalidDataException("Unknown parent: " + Node(t));
        }

        private void Layer(FigmaLayerBinding b)
        {
            var id = Id(b);
            if (string.IsNullOrEmpty(b.NodeId) || Layers.ContainsKey(id)) throw new InvalidDataException("Duplicate or missing node: " + id);
            Layers.Add(id, b);
            Members.Add(id, b.transform);
            var t = b.transform;
            Add(id, "parent", Parent(t));
            Add(id, "type", b.NodeType);
            Add(id, "shared", preview != null ? preview.IsShared(b.NodeId) : PrefabUtility.IsAnyPrefabInstanceRoot(b.gameObject));
            Add(id, "manifest", b.ManifestPath);
            Add(id, "name", b.name, b, name => b.gameObject.name = name);
            // 设计元数据与业务对象名称独立，保留 Unity 端的自定义名称。
            Add(id, "sourceName", b.NodeName, b, name => b.SetLayerInfo(b.NodeId, name, b.NodeType, b.AssetPath, b.SiblingIndex, b.ManifestPath));
            Add(id, "asset", b.AssetPath, b, path => b.SetLayerInfo(b.NodeId, b.NodeName, b.NodeType, path, b.SiblingIndex, b.ManifestPath));
            Add(id, "index", b.SiblingIndex, b, index => b.SetLayerInfo(b.NodeId, b.NodeName, b.NodeType, b.AssetPath, index, b.ManifestPath));
            RectFields(id, t as RectTransform);
            var text = b.GetComponent<TextMeshProUGUI>();
            var image = b.GetComponent<Image>();
            if (text)
            {
                Add(id, "text", text.text, text, s => text.text = s);
                Add(id, "font", text.font, text, f => text.font = f);
                Add(id, "fontSize", text.fontSize, text, n => text.fontSize = n);
                Add(id, "color", text.color, text, c => text.color = c);
                Add(id, "style", text.fontStyle, text, v => text.fontStyle = v);
                Add(id, "align", text.alignment, text, v => text.alignment = v);
                Add(id, "wrap", text.enableWordWrapping, text, v => text.enableWordWrapping = v);
                Add(id, "spacing", text.characterSpacing, text, v => text.characterSpacing = v);
                Add(id, "lineSpacing", text.lineSpacing, text, v => text.lineSpacing = v);
                Add(id, "raycast", text.raycastTarget, text, v => text.raycastTarget = v);
                return;
            }
            if (!image) throw new InvalidDataException("Missing graphic: " + id);
            var fx = b.GetComponent<FigmaLayerEffect>();
            if (fx)
            {
                Add(id, "effectEnabled", fx.enabled, fx, v => fx.enabled = v);
                Add(id, "blendMode", fx.BlendMode, fx, v => fx.Configure(v, fx.BlurRadius, fx.CoverageAlpha));
                Add(id, "blurRadius", fx.BlurRadius, fx, v => fx.Configure(fx.BlendMode, v, fx.CoverageAlpha));
                Add(id, "coverageAlpha", fx.CoverageAlpha, fx, v => fx.Configure(fx.BlendMode, fx.BlurRadius, v));
            }
            // 动态嵌套图层没有生成模糊资源，同步参数时还需刷新检查器和遮罩使用的边界。
            if (nested && b.HasBlurInfo)
            {
                Add(id, "blurInfo", b.BlurInfo, b, v => b.SetBlurInfo(v, b.BlurMode));
                Add(id, "blurMode", b.BlurMode, b, b.SetBlurMode);
            }
            var source = b.GetComponent<FigmaOpacitySource>();
            if (source)
            {
                Add(id, "compositeSource", source.enabled, source, v => source.enabled = v);
                // 蒙版变为普通图层会改变后续兄弟层的作用域，需要结构审查。
                if (source.MaskMode != FigmaMaskMode.None)
                    Add(id, "maskType", source.MaskMode, source, v => source.MaskMode = v);
            }
            Add(id, "raycast", image.raycastTarget, image, v => image.raycastTarget = v);
            Add(id, "sprite", image.sprite, image, v => image.sprite = v);
            var button = b.GetComponent<Button>();
            var slider = b.GetComponent<Slider>();
            var toggle = b.GetComponent<Toggle>();
            var scroll = b.GetComponent<ScrollRect>();
            var selectable = b.GetComponent<Selectable>();
            if (selectable && selectable.targetGraphic != image)
                throw new InvalidDataException("Changed control target: " + id);
            if (button)
            {
                Add(id, "transition", button.transition, button, v => button.transition = v);
                Add(id, "hover", button.spriteState.highlightedSprite, button, v => { var state = button.spriteState; state.highlightedSprite = v; button.spriteState = state; });
                Add(id, "pressed", button.spriteState.pressedSprite, button, v => { var state = button.spriteState; state.pressedSprite = v; button.spriteState = state; });
                Add(id, "selected", button.spriteState.selectedSprite, button, v => { var state = button.spriteState; state.selectedSprite = v; button.spriteState = state; });
            }
            if (slider)
            {
                if (!slider.fillRect || slider.fillRect != t.Find("Fill Area/Fill") ||
                    slider.handleRect != t.Find("Fill Area/Handle"))
                    throw new InvalidDataException("Invalid slider: " + id);
                var fill = slider.fillRect.GetComponent<Image>();
                var track = (RectTransform)slider.fillRect.parent;
                if (!fill) throw new InvalidDataException("Missing slider fill: " + id);
                Add(id, "handle", slider.handleRect != null);
                Add(id, "track", track.sizeDelta, track, v => track.sizeDelta = v);
                Add(id, "fill", fill.sprite, fill, v => fill.sprite = v);
                Add(id, "value", slider.value, slider, slider.SetValueWithoutNotify);
                Add(id, "fillAmount", fill.fillAmount, fill, v => fill.fillAmount = v);
            }
            if (toggle)
            {
                var swap = b.GetComponent<FigmaToggleSprite>();
                if (!swap || toggle.group && toggle.group.transform.parent != container)
                    throw new InvalidDataException("Invalid toggle: " + id);
                Add(id, "group", toggle.group ? toggle.group.name : "");
                Add(id, "isOn", toggle.isOn, toggle, toggle.SetIsOnWithoutNotify);
                Add(id, "normal", swap.normal, swap, v => swap.normal = v);
                Add(id, "active", swap.selected, swap, v => swap.selected = v);
            }
            if (scroll)
            {
                if (!scroll.content || !scroll.viewport || scroll.viewport != t.Find("Viewport") || scroll.content != t.Find("Viewport/Content"))
                    throw new InvalidDataException("Invalid scroll: " + id);
                var content = scroll.content.GetComponent<Image>();
                Add(id, "content", content.sprite, content, v => content.sprite = v);
                Add(id, "contentSize", scroll.content.sizeDelta, scroll.content, v => scroll.content.sizeDelta = v);
            }
        }

        // 校验字段和控件的实际引用，禁止静默重绑业务入口。
        private string Bindings(GameObject go)
        {
            var bindings = go.GetComponent<FigmaScreenBindings>();
            if (!bindings) return "";
            var entries = new SerializedObject(bindings).FindProperty("entries");
            var list = new SortedDictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < entries.arraySize; i++)
            {
                var entry = entries.GetArrayElementAtIndex(i);
                var target = entry.FindPropertyRelative("target").objectReferenceValue as GameObject;
                var source = entry.FindPropertyRelative("percentSource").objectReferenceValue as Slider;
                if (!target || !target.transform.IsChildOf(root) || source && !source.transform.IsChildOf(root))
                    throw new InvalidDataException("Invalid field target.");
                string key = entry.FindPropertyRelative("key").stringValue;
                // PNG 回退仍允许导入，由业务容器拒绝不可写的百分比。
                if (source && target.GetComponent<TMP_Text>() && bindings.GetPercentSource(key) != source)
                    throw new InvalidDataException("Invalid percentage field: " + key);
                list.Add(key, Node(target.transform) + (source ? "=" + Node(source) : ""));
            }
            return string.Join("|", list.Select(p => p.Key + "=" + p.Value));
        }

        // v1 的组尚未保存来源 ID。只有整份产物通过旧基线校验后，才按子图的原始父链恢复身份。
        [Serializable]
        private sealed class OldManifest
        {
            public OldLayer[] layers;
        }

        [Serializable]
        private sealed class OldLayer
        {
            public string nodeId;
            public FigmaCompositeGroup[] compositeGroups;
        }

        internal static Dictionary<string, string[]> ReadGroupPaths(string path)
        {
            var data = JsonUtility.FromJson<OldManifest>(File.ReadAllText(path));
            if (data?.layers == null) throw new InvalidDataException("Missing nested manifest.");
            return data.layers.ToDictionary(l => l.nodeId, l =>
                (l.compositeGroups ?? Array.Empty<FigmaCompositeGroup>()).Select(g => g.id).ToArray());
        }

        private void Groups(Dictionary<string, string[]> legacy)
        {
            var found = container.GetComponentsInChildren<FigmaOpacityGroup>(true);
            if (legacy != null)
            {
                foreach (var b in container.GetComponentsInChildren<FigmaLayerBinding>(true))
                {
                    if (!legacy.TryGetValue(b.NodeId, out var path)) throw new InvalidDataException("Missing legacy layer.");
                    var t = b.transform.parent;
                    for (int i = path.Length - 1; i >= 0; i--)
                    {
                        var group = t && t != container ? t.GetComponent<FigmaOpacityGroup>() : null;
                        if (!group || string.IsNullOrEmpty(path[i]) ||
                            !string.IsNullOrEmpty(group.SourceId) && group.SourceId != path[i] ||
                            MissingIds.TryGetValue(group, out var previous) && previous != path[i])
                            throw new InvalidDataException("Inconsistent legacy group path.");
                        if (string.IsNullOrEmpty(group.SourceId)) MissingIds[group] = path[i];
                        t = t.parent;
                    }
                    if (t != container) throw new InvalidDataException("Inconsistent group depth.");
                }
            }
            // 父组先于子组注册，名称和同级位置均不参与身份匹配。
            foreach (var group in found)
            {
                if (group.transform == container) continue;
                var raw = MissingIds.TryGetValue(group, out var old) ? old : group.SourceId;
                var id = "group:" + Escape(raw);
                if (string.IsNullOrEmpty(raw) || Members.ContainsKey(id) || group.GetComponent<FigmaLayerBinding>())
                    throw new InvalidDataException("Duplicate or missing group ID: " + id);
                var rect = group.rectTransform;
                var opacity = group.GetComponent<CanvasGroup>();
                if (!opacity) throw new InvalidDataException("Missing CanvasGroup: " + id);
                Members.Add(id, rect);
                groupKeys.Add(rect, id);
                Add(id, "parent", Parent(rect));
                Add(id, "name", group.name, group, value => group.gameObject.name = value);
                Add(id, "opacity", opacity.alpha, opacity, value => opacity.alpha = value);
                Add(id, "passThrough", group.PassThrough, group, value => group.PassThrough = value);
                Add(id, "blendMode", group.BlendMode, group, value => group.BlendMode = value);
                Add(id, "composite", group.enabled, group, value => group.enabled = value);
                RectFields(id, rect);
            }
        }

        internal FigmaLayerSnapshot(GameObject go, FigmaPreviewAssets preview = null,
            Dictionary<string, string[]> legacy = null)
        {
            this.preview = preview;
            root = go.transform;
            container = root.Find("Layers");
            if (!container || root.Cast<Transform>().Count(c => c.name == "Layers") != 1 ||
                root.Cast<Transform>().Count(c => c.name == "Reference") > 1)
                throw new InvalidDataException("Missing or duplicate generated container.");
            RectFields("@root", root as RectTransform);
            RectFields("@layers", container as RectTransform);
            // 新增或移除组件沿用结构冲突保护。已有组的透明度参与属性级合并。
            var layerGroup = container.GetComponent<CanvasGroup>();
            if (layerGroup) Add("@layers", "opacity", layerGroup.alpha, layerGroup, v => layerGroup.alpha = v);
            var compositor = container.GetComponent<FigmaOpacityGroup>();
            if (compositor) Add("@layers", "composite", compositor.enabled, compositor, v => compositor.enabled = v);
            Add("@root", "mask", go.GetComponent<RectMask2D>() != null);
            Add("@root", "bindings", Bindings(go));
            var reference = root.Find("Reference/DesignReference");
            if (reference)
            {
                RectFields("@reference", reference as RectTransform);
                RectFields("@referenceGroup", reference.parent as RectTransform);
                var raw = reference.GetComponent<RawImage>();
                var group = reference.GetComponent<CanvasGroup>();
                Add("@reference", "alpha", group.alpha, group, v => group.alpha = v);
                if (raw)
                {
                    Add("@reference", "texture", raw.texture, raw, v => raw.texture = v);
                    Add("@reference", "uv", raw.uvRect, raw, v => raw.uvRect = v);
                }
                else
                {
                    var image = reference.GetComponent<Image>();
                    Add("@reference", "sprite", image.sprite, image, v => image.sprite = v);
                }
            }
            Groups(legacy);
            nested = groupKeys.Count > 0 || container.GetComponentsInChildren<FigmaOpacitySource>(true)
                .Any(s => s.MaskMode != FigmaMaskMode.None);
            foreach (var b in go.GetComponentsInChildren<FigmaLayerBinding>(true)) Layer(b);
        }

        internal List<FigmaSyncEntry> Record() => Fields.Select(p => new FigmaSyncEntry(p.Key, p.Value.Hash)).ToList();
        internal string[] Order()
        {
            if (groupKeys.Count == 0) return root.GetComponentsInChildren<FigmaLayerBinding>(true).Select(Id).ToArray();
            var keys = Members.ToDictionary(p => p.Value, p => p.Key);
            return root.GetComponentsInChildren<Transform>(true).Where(keys.ContainsKey).Select(t => keys[t]).ToArray();
        }
    }
}
