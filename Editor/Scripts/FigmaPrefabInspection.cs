using System;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Editor
{
    /// <summary>从磁盘读取真实 Prefab，在独立预览场景中关闭参考层后渲染。</summary>
    internal static class FigmaPrefabInspection
    {
        [Serializable]
        private sealed class Request { public string prefabPath = ""; public int width = 0, height = 0; public bool dualBackground = false; }

        [Serializable]
        internal sealed class Result
        {
            public string prefabPath, manifestPath, diagnosticReportPath, path, whitePath, colorSpace;
            public int width, height, layers, images, missingSprites, texts, missingFonts, buttons, spriteStates;
            public int toggles, selectedToggles, toggleGroups, sliders, scrollRects, nestedPrefabs;
            public bool referenceDisabled, referenceOnly;
            public VisualLayer[] visualLayers;
        }

        /// <summary>诊断和复用查询共用同一套设计 Prefab 校验，不实例化到场景。</summary>
        internal static GameObject LoadDesign(string path, out FigmaLayerBinding[] bindings)
        {
            return LoadDesign(path, out bindings, out _);
        }

        private static GameObject LoadDesign(string path, out FigmaLayerBinding[] bindings, out string referenceManifest)
        {
            referenceManifest = null;
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Missing Prefab path.");
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Contains("..") || path.Contains("\\") ||
                path.Contains(":") || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected an Assets/ Prefab path.");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab || !(prefab.transform is RectTransform) || !prefab.transform.Find("Layers"))
                throw new ArgumentException("Missing imported Prefab: " + path);
            var layers = prefab.transform.Find("Layers");
            bindings = layers.GetComponentsInChildren<FigmaLayerBinding>(true);
            if (bindings.Length == 0)
            {
                // 不把丢失图层的普通页面当作纯参考图。独立核对基线、清单和实际纹理。
                var reference = prefab.transform.Find("Reference/DesignReference");
                var graphic = reference ? reference.GetComponent<Graphic>() : null;
                var folders = FigmaPrefabSync.FindFolders(path).Take(2).ToArray();
                if (folders.Length != 1 || !graphic || !graphic.mainTexture)
                    throw new InvalidOperationException("No imported layers or unique reference source.");
                string manifest = folders[0] + "/manifest.json";
                var record = FigmaPrefabSync.Read(folders[0]);
                var data = new FigmaImportManifestService().LoadForRebuild(manifest);
                if (record == null || record.prefabPath != path || record.layers.Count != 0 || data.Layers.Count != 0 ||
                    record.fileKey != data.FileKey || record.nodeId != data.RootNode.Id ||
                    record.files.Single(f => f.id == manifest).hash != FigmaSharedAssets.Digest(manifest) ||
                    string.IsNullOrEmpty(data.ReferenceAssetPath) || AssetDatabase.GetAssetPath(graphic.mainTexture) != data.ReferenceAssetPath)
                    throw new InvalidDataException("Reference does not match the original import.");
                referenceManifest = manifest;
            }
            return prefab;
        }

        internal static string Execute(string payload, bool render)
        {
            var request = JsonUtility.FromJson<Request>(payload);
            var path = request?.prefabPath ?? "";
            var prefab = LoadDesign(path, out var bindings, out var referenceManifest);
            var rect = (RectTransform)prefab.transform;
            var layers = prefab.transform.Find("Layers");
            var images = layers.GetComponentsInChildren<Image>(true);
            var texts = layers.GetComponentsInChildren<TextMeshProUGUI>(true);
            var toggles = layers.GetComponentsInChildren<Toggle>(true);
            var buttons = layers.GetComponentsInChildren<Button>(true);
            var result = new Result
            {
                prefabPath = path, width = Mathf.RoundToInt(rect.rect.width), height = Mathf.RoundToInt(rect.rect.height),
                colorSpace = QualitySettings.activeColorSpace.ToString(), layers = bindings.Length, images = images.Length,
                missingSprites = images.Count(i => !i.sprite && i.color.a > 0),
                texts = texts.Length, missingFonts = texts.Count(t => !t.font), buttons = buttons.Length,
                spriteStates = buttons.Count(b => b.spriteState.highlightedSprite != null),
                toggles = toggles.Length, selectedToggles = toggles.Count(t => t.isOn),
                toggleGroups = layers.GetComponentsInChildren<ToggleGroup>(true).Length,
                sliders = layers.GetComponentsInChildren<Slider>(true).Length,
                scrollRects = layers.GetComponentsInChildren<ScrollRect>(true).Length,
                nestedPrefabs = bindings.Count(b => PrefabUtility.IsAnyPrefabInstanceRoot(b.gameObject))
            };
            if (referenceManifest != null)
            {
                result.referenceOnly = true;
                result.manifestPath = referenceManifest;
                result.diagnosticReportPath = referenceManifest.Substring(0, referenceManifest.LastIndexOf('/')) + "/diagnostics.json";
            }
            foreach (var binding in bindings)
            {
                var folder = Path.GetDirectoryName(string.IsNullOrEmpty(binding.ManifestPath) ? binding.AssetPath : binding.ManifestPath)?.Replace('\\', '/');
                if (string.IsNullOrEmpty(folder)) continue;
                if (folder.EndsWith("/layers", StringComparison.Ordinal)) folder = folder.Substring(0, folder.Length - 7);
                if (!File.Exists(folder + "/manifest.json")) continue;
                result.manifestPath = folder + "/manifest.json";
                result.diagnosticReportPath = folder + "/diagnostics.json";
                break;
            }
            if (render)
            {
                if (request.width != 0 || request.height != 0)
                {
                    result.width = request.width;
                    result.height = request.height;
                }
                Capture(prefab, result, request.dualBackground && !result.referenceOnly);
            }
            return JsonUtility.ToJson(result);
        }

        [Serializable]
        internal sealed class VisualLayer
        {
            public string nodeId, sprite;
            public float x, y, width, height;
            public int lines;
            public bool clipped, overflow, missing, visible, isText;
        }

        // 使用渲染后的世界角点计算左上原点的像素范围，包含实际锚点、父级和手改偏移。
        private static VisualLayer Measure(FigmaLayerBinding binding, Camera camera, int height)
        {
            var corners = new Vector3[4];
            Rect Bounds(RectTransform rect)
            {
                rect.GetWorldCorners(corners);
                var points = corners.Select(p => camera.WorldToScreenPoint(p)).ToArray();
                return Rect.MinMaxRect(points.Min(p => p.x), height - points.Max(p => p.y),
                    points.Max(p => p.x), height - points.Min(p => p.y));
            }
            var box = Bounds((RectTransform)binding.transform);
            var image = binding.GetComponent<Image>();
            var text = binding.GetComponent<TextMeshProUGUI>();
            // 状态按钮和 Toggle 可显示覆盖图，按当前实际图槽判断重复绘制。
            var sprite = image ? image.overrideSprite : null;
            var layer = new VisualLayer
            {
                nodeId = binding.NodeId, x = box.x, y = box.y, width = box.width, height = box.height,
                visible = binding.gameObject.activeInHierarchy && (!image || image.enabled) && (!text || text.enabled),
                isText = text != null,
                lines = text ? text.textInfo?.lineCount ?? 0 : 0, overflow = text && text.isTextOverflowing,
                missing = (!image && !text) || (image && !sprite && image.color.a > 0) || (text && !text.font),
                sprite = sprite ? AssetDatabase.GetAssetPath(sprite) : ""
            };
            for (var parent = binding.transform.parent; parent; parent = parent.parent)
            {
                var clip = parent.GetComponent<RectMask2D>();
                var mask = parent.GetComponent<Mask>();
                if (!(clip && clip.isActiveAndEnabled || mask && mask.isActiveAndEnabled)) continue;
                var area = Bounds((RectTransform)parent);
                if (box.xMin < area.xMin - .5f || box.yMin < area.yMin - .5f ||
                    box.xMax > area.xMax + .5f || box.yMax > area.yMax + .5f) layer.clipped = true;
            }
            return layer;
        }

        private static void Capture(GameObject prefab, Result result, bool dualBackground)
        {
            int w = result.width, h = result.height;
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("Rendering requires a graphics device.");
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192 || (long)w * h > 16777216)
                throw new InvalidOperationException("Unsupported render size.");
            var previous = RenderTexture.active;
            bool asyncShaders = ShaderUtil.allowAsyncCompilation;
            var scene = EditorSceneManager.NewPreviewScene();
            RenderTexture rt = null;
            Texture2D texture = null;
            Camera camera = null;
            try
            {
                var holder = new GameObject("Preview", typeof(RectTransform), typeof(Canvas));
                SceneManager.MoveGameObjectToScene(holder, scene);
                var canvas = holder.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                ((RectTransform)holder.transform).sizeDelta = new Vector2(w, h);
                var instance = Object.Instantiate(prefab, holder.transform, false);
                var viewport = (RectTransform)instance.transform;
                viewport.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
                viewport.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, h);
                var reference = instance.transform.Find("Reference");
                // 纯参考页可预览，但不能拿参考图与自身比对。
                if (reference && !result.referenceOnly) reference.gameObject.SetActive(false);
                result.referenceDisabled = !result.referenceOnly;
                var cameraObject = new GameObject("Figma Camera");
                SceneManager.MoveGameObjectToScene(cameraObject, scene);
                camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = scene;
                camera.orthographic = true;
                camera.orthographicSize = h * 0.5f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.transform.position = new Vector3(0, 0, -10);
                rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                camera.targetTexture = rt;
                canvas.worldCamera = camera;
                ShaderUtil.allowAsyncCompilation = false;
                Canvas.ForceUpdateCanvases();
                camera.Render();
                camera.Render();
                result.visualLayers = instance.transform.Find("Layers").GetComponentsInChildren<FigmaLayerBinding>(true)
                    .Select(b => Measure(b, camera, h)).ToArray();
                RenderTexture.active = rt;
                texture = new Texture2D(w, h, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                texture.Apply();
                if (!dualBackground && !result.referenceOnly)
                {
                    var pixels = texture.GetPixels32();
                    if (pixels.All(c => c.r == pixels[0].r && c.g == pixels[0].g && c.b == pixels[0].b))
                        throw new InvalidOperationException("Uniform render. Check preview scene and graphics device.");
                }
                string folder = Path.GetFullPath("Library/Figma2Unity/Renders");
                Directory.CreateDirectory(folder);
                result.path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
                File.WriteAllBytes(result.path, texture.EncodeToPNG());
                if (dualBackground)
                {
                    // 同一帧仅切换相机底色，复用实例和读回缓冲，避免两次实例化引入状态差异。
                    camera.backgroundColor = Color.white;
                    camera.Render();
                    RenderTexture.active = rt;
                    texture.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    texture.Apply();
                    result.whitePath = Path.ChangeExtension(result.path, ".white.png");
                    File.WriteAllBytes(result.whitePath, texture.EncodeToPNG());
                }
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asyncShaders;
                RenderTexture.active = previous;
                if (camera) camera.targetTexture = null;
                if (texture) Object.DestroyImmediate(texture);
                if (rt) Object.DestroyImmediate(rt);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
