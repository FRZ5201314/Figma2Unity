using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter.Editor
{
    /// <summary>仅为导出计划明确的控件搭建 UGUI。业务回调由项目配置。</summary>
    internal sealed class FigmaControlBuilder
    {
        private readonly FigmaImportSettings settings;
        private readonly Transform root;
        private readonly Dictionary<string, ToggleGroup> groups = new Dictionary<string, ToggleGroup>();

        internal FigmaControlBuilder(FigmaImportSettings settings, Transform root)
        {
            this.settings = settings;
            this.root = root;
        }

        private static RectTransform Child(string name, Transform parent)
        {
            var rect = (RectTransform)FigmaSceneBuilder.CreateRectObject(name, parent).transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        internal GameObject Build(GameObject go, ImportedLayerInfo layer)
        {
            var ui = layer.Ui;
            var image = go.GetComponent<Image>();
            Sprite state = null;
            if (!string.IsNullOrEmpty(layer.StateAssetPath))
            {
                state = settings.Preview != null ? settings.Preview.SpriteFor(layer.StateAssetPath) : AssetDatabase.LoadAssetAtPath<Sprite>(layer.StateAssetPath);
                if (state == null) throw new InvalidOperationException("Missing state sprite " + layer.StateAssetPath);
            }
            if (ui.role != "Image") image.raycastTarget = true;
            switch (ui.role)
            {
                case "Button":
                    var button = go.AddComponent<Button>();
                    button.targetGraphic = image;
                    if (state != null)
                    {
                        button.spriteState = new SpriteState { highlightedSprite = state, pressedSprite = state, selectedSprite = state };
                        button.transition = Selectable.Transition.SpriteSwap;
                    }
                    break;
                case "Toggle":
                    var toggle = go.AddComponent<Toggle>();
                    toggle.targetGraphic = image;
                    toggle.transition = Selectable.Transition.None;
                    toggle.SetIsOnWithoutNotify(ui.selected);
                    if (!string.IsNullOrEmpty(ui.group))
                    {
                        if (!groups.TryGetValue(ui.group, out var group))
                        {
                            group = Child("Group_" + FigmaPathUtility.SafeObjectName(ui.group), root).gameObject.AddComponent<ToggleGroup>();
                            groups.Add(ui.group, group);
                        }
                        toggle.group = group;
                    }
                    var swap = go.AddComponent<FigmaToggleSprite>();
                    swap.normal = image.sprite;
                    swap.selected = state;
                    swap.Apply(ui.selected);
                    break;
                case "Slider":
                    var track = Child("Fill Area", go.transform);
                    // 素材包含内边距时保持轨道和填充的原始比例。
                    var ratio = state.rect.size / image.sprite.rect.size;
                    track.sizeDelta = ((RectTransform)go.transform).sizeDelta * (Vector2.Min(ratio, Vector2.one) - Vector2.one);
                    var fill = Child("Fill", track);
                    var fillImage = fill.gameObject.AddComponent<Image>();
                    fillImage.sprite = state;
                    fillImage.raycastTarget = false;
                    fillImage.type = Image.Type.Filled;
                    fillImage.fillMethod = Image.FillMethod.Horizontal;
                    fillImage.fillOrigin = 0;
                    var slider = go.AddComponent<Slider>();
                    slider.transition = Selectable.Transition.None;
                    slider.targetGraphic = image;
                    slider.fillRect = fill;
                    slider.value = ui.value;
                    fillImage.fillAmount = ui.value;
                    break;
                case "ScrollRect":
                    var viewport = Child("Viewport", go.transform);
                    viewport.gameObject.AddComponent<RectMask2D>();
                    var content = Child("Content", viewport);
                    content.anchorMin = new Vector2(0, 1);
                    content.pivot = new Vector2(.5f, 1);
                    var size = ((RectTransform)go.transform).sizeDelta;
                    content.sizeDelta = new Vector2(0, size.y);
                    content.anchoredPosition = Vector2.zero;
                    if (ui.viewportHeight > 0 && ui.viewportHeight < size.y)
                    {
                        var rect = (RectTransform)go.transform;
                        rect.anchoredPosition += Vector2.up * ((size.y - ui.viewportHeight) / 2);
                        rect.sizeDelta = new Vector2(size.x, ui.viewportHeight);
                    }
                    content.gameObject.AddComponent<Image>().sprite = image.sprite;
                    image.sprite = null;
                    image.color = Color.clear;
                    var scroll = go.AddComponent<ScrollRect>();
                    scroll.horizontal = false;
                    scroll.viewport = viewport;
                    scroll.content = content;
                    break;
            }
            if (ui.shared && settings.SavePrefab && settings.Preview == null && (ui.role == "Button" || ui.role == "Image"))
                return MakeShared(go, layer);
            return go;
        }

        // 新清单以纹理文件名区分内容和压缩参数，避免搬动整个输出目录后组件键改变。
        internal static string ComponentPath(FigmaImportSettings settings, string fileKey, FigmaLayerUi ui,
            string normal, string state, out string key)
        {
            bool shared = !string.IsNullOrEmpty(settings.SharedFolder);
            string Identity(string path) => string.IsNullOrEmpty(path) ? "" :
                shared ? Path.GetFileName(path) : path + "|" + FigmaSharedAssets.Digest(path);
            key = Hash128.Compute(fileKey + "|" + ui.role + "|" + ui.sourceId + "|" +
                Identity(normal) + "|" + Identity(state) + "|" + settings.DisableRaycastTarget).ToString();
            string folder = shared ? settings.SharedFolder + "/Prefabs"
                : FigmaPathUtility.CombineAssetPath(settings.PrefabFolder, "Components");
            var name = ui.role + "_" + key + ".prefab";
            return shared ? FigmaSharedAssets.GeneratedPath(folder, ui.role, key, name) : folder + "/" + name;
        }

        private GameObject MakeShared(GameObject go, ImportedLayerInfo layer)
        {
            var ui = layer.Ui;
            string path = ComponentPath(settings, settings.FileKey, ui, layer.AssetPath, layer.StateAssetPath, out string key);
            FigmaPathUtility.EnsureAssetFolder(Path.GetDirectoryName(path));
            GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var rect = (RectTransform)go.transform;
            Vector2 position = rect.anchoredPosition;
            if (asset == null)
            {
                if (File.Exists(FigmaPathUtility.ToFullPath(path))) throw new IOException("Occupied component path " + path);
                rect.anchoredPosition = Vector2.zero;
                asset = PrefabUtility.SaveAsPrefabAsset(go, path);
                if (asset != null && !string.IsNullOrEmpty(settings.SharedFolder))
                {
                    FigmaSharedAssets.Stamp(path, key);
                    // 清理时也要确认 GUID、标签和导入设置仍是生成时的版本。
                    FigmaSharedAssets.Stamp(path + ".meta");
                }
            }
            if (asset == null || !asset.GetComponent<Image>() || asset.GetComponent<Image>().sprite != go.GetComponent<Image>().sprite
                || ui.role == "Button" && (!asset.GetComponent<Button>() || asset.GetComponent<Button>().spriteState.highlightedSprite != go.GetComponent<Button>().spriteState.highlightedSprite))
                throw new InvalidOperationException("Invalid component: " + path);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset, go.scene);
            instance.name = go.name;
            var target = (RectTransform)instance.transform;
            target.SetParent(rect.parent, false);
            target.SetSiblingIndex(rect.GetSiblingIndex());
            target.anchoredPosition = position;
            target.sizeDelta = rect.sizeDelta;
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            layer.ComponentPath = path;
            if (settings.PrefabOnly) UnityEngine.Object.DestroyImmediate(go);
            else
            {
                Undo.RegisterCreatedObjectUndo(instance, "Create UI instance");
                Undo.DestroyObjectImmediate(go);
            }
            return instance;
        }
    }
}
