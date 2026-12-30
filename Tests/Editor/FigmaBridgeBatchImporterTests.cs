using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace FigmaUiImporter.Editor.Tests
{
    /// <summary>用独立的附加场景验证桥的真实预检、场景和资源写入路径。</summary>
    public sealed class FigmaBridgeBatchImporterTests
    {
        private Scene _scene;
        private Scene _previous;
        private Canvas _canvas;
        private string _folder;
        private string _source;
        private Figma2UnityImportPayload _payload;
        private bool _hadMapping;
        private UnityEngine.Object _selection;

        [SetUp]
        public void SetUp()
        {
            _previous = SceneManager.GetActiveScene();
            _selection = Selection.activeObject;
            _hadMapping = File.Exists(FigmaPathUtility.ToFullPath(FigmaFontMappingService.GlobalMappingAssetPath));
            string id = Guid.NewGuid().ToString("N");
            _folder = "Assets/BridgeTests_" + id;
            _source = Path.Combine(Path.GetTempPath(), "F2U_" + id);
            Directory.CreateDirectory(_source);
            AssetDatabase.CreateFolder("Assets", "BridgeTests_" + id);
            // 独立批处理测试可替换默认启动场景；交互编辑器保留原场景。
            bool untitled = string.IsNullOrEmpty(_previous.path);
            if (untitled && !Application.isBatchMode)
            {
                Assert.Ignore("请先在编辑器打开已保存的场景，Unity 无法向未命名场景追加测试场景。");
            }
            _scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                untitled ? NewSceneMode.Single : NewSceneMode.Additive);
            SceneManager.SetActiveScene(_scene);
            _canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene, _folder + "/Scene_" + id + ".unity"));
            _payload = new Figma2UnityImportPayload
            {
                packages = new[] { WritePackage("1:1"), WritePackage("1:2"), WritePackage("1:3") },
                jobId = id,
                settings = new Figma2UnityImportSettings
                {
                    targetCanvasPath = _scene.name + ":Canvas",
                    outputFolder = _folder + "/Imports",
                    prefabFolder = _folder + "/Prefabs",
                    savePrefab = true,
                    createReference = true,
                    referenceAlpha = 0f,
                    disableRaycastTarget = true
                }
            };
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = _selection;
            if (_previous.IsValid()) SceneManager.SetActiveScene(_previous);
            if (_scene.IsValid())
            {
                if (SceneManager.sceneCount == 1) EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                else EditorSceneManager.CloseScene(_scene, true);
            }
            AssetDatabase.DeleteAsset(_folder);
            // 只清理测试在空项目里新增的映射，保留已有工程资源。
            if (!_hadMapping) AssetDatabase.DeleteAsset(FigmaFontMappingService.GlobalMappingAssetPath);
            if (Directory.Exists(_source)) Directory.Delete(_source, true);
        }

        // 协议样例由 Bridge 和 Unity 各自签入，单独检出时也能进行回归。
        private static string ContractSample()
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Figma2UnitySetup.Script()),
                "../../Contracts/sample.figdesign.json"));
        }

        [Test]
        public void ImportWindowAcceptsOnlySingleExistingJsonDrop()
        {
            var sample = ContractSample();
            Assert.AreEqual(sample, FigmaUiImporterWindow.DroppedPackage(new[] { sample }));
            Assert.AreEqual(_payload.packages[0], FigmaUiImporterWindow.DroppedPackage(new[] { _payload.packages[0] }));
            Assert.IsNull(FigmaUiImporterWindow.DroppedPackage(null));
            Assert.IsNull(FigmaUiImporterWindow.DroppedPackage(Array.Empty<string>()));
            Assert.IsNull(FigmaUiImporterWindow.DroppedPackage(new[] { sample, sample }));
            Assert.IsNull(FigmaUiImporterWindow.DroppedPackage(new[] { Path.Combine(_source, "missing.json") }));
            Assert.IsNull(FigmaUiImporterWindow.DroppedPackage(new[] { _source }));
            Assert.IsNull(FigmaUiImporterWindow.DroppedPackage(new[] { Figma2UnitySetup.Script() }));
            AssertNoWrites();
        }

        // 变量和样式只作设计元数据，预检、几何及重复导入与原包一致。
        [TestCase("sample.figdesign.json")]
        [TestCase("styles.figdesign.json")]
        public void DesignPackageImportsIntoPrefabWithNativeCoordinates(string file)
        {
            _payload.packages = new[] { Path.Combine(Path.GetDirectoryName(ContractSample()), file) };
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.dryRun = true;
            var preview = Run().results.Single();
            Assert.IsTrue(preview.success, preview.error);
            Assert.AreEqual(1, preview.decodedImageCount);
            AssertNoWrites();

            _payload.settings.dryRun = false;
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
            var tile = (RectTransform)prefab.transform.Find("Layers/Tile");
            Assert.AreEqual(new Vector2(-2, 0), tile.anchoredPosition);
            Assert.AreEqual(new Vector2(2, 2), tile.sizeDelta);
            Assert.AreEqual(4, tile.GetComponent<Image>().sprite.texture.width);
            StringAssert.Contains("demo-source", File.ReadAllText(result.manifestPath));
            _payload.settings.dryRun = true;
            var repeat = Run().results.Single();
            Assert.IsTrue(repeat.success, repeat.error);
            Assert.AreEqual("unchanged", repeat.syncStatus);
        }

        [Test]
        public void CompositePathsRetainOrderAndReuseUnchangedBranches()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("合成测试需要图形设备。");
            var path = Path.Combine(_source, "nested.figdesign.json");
            var json = File.ReadAllText(Path.Combine(Path.GetDirectoryName(ContractSample()), "nested.figdesign.json"));
            File.WriteAllText(path, json);
            _payload.packages = new[] { path };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
            var root = UnityEngine.Object.Instantiate(prefab, _canvas.transform);
            var stack = root.transform.Find("Layers").GetComponent<FigmaOpacityGroup>();
            var left = stack.transform.Find("Left").GetComponent<FigmaOpacityGroup>();
            var inner = left.transform.Find("Inner").GetComponent<FigmaOpacityGroup>();
            var right = stack.transform.Find("Right").GetComponent<FigmaOpacityGroup>();
            Assert.AreEqual(5, stack.GetComponentsInChildren<FigmaOpacitySource>().Length);
            Assert.AreEqual(FigmaBlendMode.Screen, inner.BlendMode);
            Assert.AreEqual(0, stack.transform.Find("Black").GetSiblingIndex());
            var blue = inner.transform.Find("Blue").GetComponent<Image>();
            var readback = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            Color Pixel()
            {
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(stack.IsCompositing);
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = (RenderTexture)stack.mainTexture;
                    readback.ReadPixels(new Rect(28, 32, 1, 1), 0, 0);
                    readback.Apply();
                    return readback.GetPixel(0, 0);
                }
                finally { RenderTexture.active = old; }
            }
            try
            {
                var first = Pixel();
                var red = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.GammaToLinearSpace(200f/255) : 200f/255;
                Assert.AreEqual(red * .5f, first.r, .015f);
                Assert.AreEqual(0, first.g, .015f);
                Assert.AreEqual(red * .25f, first.b, .015f);
                int topRev = stack.Revision, otherRev = right.Revision, innerRev = inner.Revision;
                Pixel();
                Assert.AreEqual(topRev, stack.Revision);
                blue.gameObject.SetActive(false);
                Assert.AreEqual(red * .25f, Pixel().g, .015f);
                Assert.Greater(inner.Revision, innerRev);
                Assert.Greater(stack.Revision, topRev);
                Assert.AreEqual(otherRev, right.Revision);
                innerRev = inner.Revision;
                inner.GetComponent<CanvasGroup>().alpha = .25f;
                Assert.AreEqual(red * .125f, Pixel().g, .015f);
                Assert.AreEqual(innerRev, inner.Revision);
                left.enabled = false;
                Canvas.ForceUpdateCanvases();
                Assert.IsFalse(stack.IsCompositing);
                Assert.IsTrue(inner.IsCompositing);
                left.enabled = true;
                Pixel();
            }
            finally { UnityEngine.Object.DestroyImmediate(readback); }

            _payload.settings.dryRun = true;
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
            File.WriteAllText(path, json.Replace("\"SCREEN\"", "\"MULTIPLY\""));
            _payload.settings.overwrite = true;
            var changed = Run().results.Single();
            Assert.IsTrue(changed.success, changed.error);
            CollectionAssert.Contains(changed.mergedProperties, "group:1:5/blendMode");
            _payload.settings.dryRun = false;
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            var imported = AssetDatabase.LoadAssetAtPath<GameObject>(saved.prefabPath);
            Assert.AreEqual(FigmaBlendMode.Multiply, imported.transform.Find("Layers/Left/Inner").GetComponent<FigmaOpacityGroup>().BlendMode);
        }

        [Test]
        public void CompositeInvalidAncestorIsRejectedBeforeImport()
        {
            var path = Path.Combine(_source, "invalid.figdesign.json");
            var json = File.ReadAllText(Path.Combine(Path.GetDirectoryName(ContractSample()), "nested.figdesign.json"));
            File.WriteAllText(path, json.Replace("\"parentId\": \"1:5\"", "\"parentId\": \"1:1\""));
            _payload.packages = new[] { path };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var item = Run().results.Single();
            Assert.IsFalse(item.success);
            StringAssert.Contains("composite", item.error);
            Assert.IsFalse(AssetDatabase.IsValidFolder(_payload.settings.outputFolder));
        }

        [Test]
        public void CompositeGlassSamplesMovingLowerLayersAndPreservesMask()
        {
            if (!FigmaLayerEffect.SupportsBackdrop) Assert.Ignore("需要内置管线或 URP 和图形设备。");
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            texture.SetPixel(0, 0, Color.white);
            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0, 0, 1, 1), Vector2.one * .5f);
            // 玻璃的透光率来自 PNG。Image.color.a 只用作整层淡入淡出。
            var pane = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            pane.SetPixel(0, 0, new Color(0, 0, 0, .2f));
            pane.Apply();
            var paneSprite = Sprite.Create(pane, new Rect(0, 0, 1, 1), Vector2.one * .5f);
            var owner = new GameObject("Composite", typeof(RectTransform));
            owner.transform.SetParent(_canvas.transform, false);
            ((RectTransform)owner.transform).sizeDelta = new Vector2(64, 24);
            var stack = owner.AddComponent<FigmaOpacityGroup>();
            var readback = new Texture2D(64, 24, TextureFormat.RGBA32, false, true);
            Image AddImage(Transform parent, int width, int x, Color tint)
            {
                var obj = new GameObject("Slice", typeof(RectTransform), typeof(Image), typeof(FigmaOpacitySource));
                obj.transform.SetParent(parent, false);
                var image = obj.GetComponent<Image>();
                image.raycastTarget = false;
                image.rectTransform.sizeDelta = new Vector2(width, 24);
                image.rectTransform.anchoredPosition = new Vector2(x, 0);
                image.sprite = sprite;
                image.color = tint;
                return image;
            }
            void Render()
            {
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(stack.IsCompositing);
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = (RenderTexture)stack.mainTexture;
                    readback.ReadPixels(new Rect(0, 0, 64, 24), 0, 0);
                    readback.Apply();
                }
                finally { RenderTexture.active = old; }
            }
            try
            {
                AddImage(owner.transform, 64, 0, Color.black);
                var line = AddImage(owner.transform, 8, 4, Color.red);
                var panel = new GameObject("Panel", typeof(RectTransform), typeof(FigmaOpacityGroup));
                panel.transform.SetParent(owner.transform, false);
                ((RectTransform)panel.transform).sizeDelta = new Vector2(48, 24);
                var card = AddImage(panel.transform, 16, 0, Color.white);
                card.sprite = paneSprite;
                bool previousEffects = FigmaLayerEffect.HasActiveEffects;
                var fx = card.gameObject.AddComponent<FigmaLayerEffect>();
                fx.Configure(FigmaBlendMode.Normal, 12, .2f);
                Render();
                // 玻璃从右侧色块读取红色。面板左侧透明区不能因模糊溢色。
                float on = readback.GetPixel(31, 12).r;
                Assert.Greater(on, .1f);
                Assert.Less(readback.GetPixel(23, 12).r, .01f);
                Assert.AreEqual(previousEffects, FigmaLayerEffect.HasActiveEffects);
                int cached = stack.Revision;
                Render();
                Assert.AreEqual(cached, stack.Revision);
                line.rectTransform.anchoredPosition = new Vector2(24, 0);
                Render();
                Assert.Less(readback.GetPixel(31, 12).r, .01f);
                line.rectTransform.anchoredPosition = new Vector2(4, 0);
                fx.enabled = false;
                Render();
                Assert.Less(readback.GetPixel(31, 12).r, .01f);
                fx.enabled = true;
                fx.Quality = FigmaBlurQuality.High;
                Render();
                Assert.Greater(readback.GetPixel(31, 12).r, .1f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
                UnityEngine.Object.DestroyImmediate(paneSprite);
                UnityEngine.Object.DestroyImmediate(pane);
                UnityEngine.Object.DestroyImmediate(sprite);
                UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        [Test]
        public void CompositePassThroughIncludesBackdropAndMultipliesNestedMaskCoverageOnce()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("需要图形设备。");
            _payload.packages = new[] { Path.Combine(Path.GetDirectoryName(ContractSample()), "gates.figdesign.json") };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            var root = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath), _canvas.transform);
            var stack = root.transform.Find("Layers").GetComponent<FigmaOpacityGroup>();
            var pass = stack.transform.Find("Pass").GetComponent<FigmaOpacityGroup>();
            Assert.IsTrue(pass.PassThrough);
            var gate = stack.transform.Find("Masked/Soft").GetComponent<FigmaOpacitySource>();
            Assert.AreEqual(FigmaMaskMode.Alpha, gate.MaskMode);
            var readback = new Texture2D(96, 64, TextureFormat.RGBA32, false, true);
            void Render()
            {
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(stack.IsCompositing);
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = (RenderTexture)stack.mainTexture;
                    readback.ReadPixels(new Rect(0, 0, 96, 64), 0, 0);
                    readback.Apply();
                }
                finally { RenderTexture.active = old; }
            }
            float Value(int v) => QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.GammaToLinearSpace(v/255f) : v/255f;
            try
            {
                Render();
                var both = readback.GetPixel(22, 32);
                Assert.AreEqual(Value(160), both.r, .012f, "穿透底色");
                Assert.AreEqual((1 + Value(120)) * .5f, both.g, .012f);
                Assert.AreEqual(Value(80) * .5f, both.b, .012f);
                Assert.AreEqual(Value(160), readback.GetPixel(88, 32).r, .012f, "外部不得漏色");
                Assert.AreEqual((Value(160)+Value(240))*.5f, readback.GetPixel(56, 32).r, .012f);
                Assert.AreEqual(Value(80)*.5f+Value(240)*.25f, readback.GetPixel(66, 32).b, .012f, "嵌套亮度");
                var maskRect = (RectTransform)gate.transform;
                var initial = maskRect.anchoredPosition;
                maskRect.anchoredPosition += Vector2.right * 24;
                Render();
                Assert.AreEqual(Value(160), readback.GetPixel(56, 32).r, .012f);
                Assert.AreEqual(Value(80)*.5f+Value(240)*.25f, readback.GetPixel(88, 32).b, .012f, "移动后恢复完整内容");
                maskRect.anchoredPosition = initial;
                pass.PassThrough = false;
                gate.GetComponent<Image>().color = new Color(1, 1, 1, 0);
                Render();
                Assert.AreEqual((1 + Value(160)) * .5f, readback.GetPixel(22, 32).r, .012f, "隔离底色");
                Assert.AreEqual(Value(160), readback.GetPixel(66, 32).r, .012f);
                pass.PassThrough = true;
                stack.transform.Find("Base").GetComponent<Image>().color = Color.green;
                Render();
                Assert.Less(readback.GetPixel(22, 32).r, .012f, "下层变化重新混合");
            }
            finally { UnityEngine.Object.DestroyImmediate(readback); }
        }

        [Test]
        public void OpacityStackTracksMotionVisibilityAndFallsBackWithNestedContent()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("整组渲染测试需要图形设备。");
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            texture.SetPixels(Enumerable.Repeat(Color.white, 4).ToArray());
            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0, 0, 2, 2), Vector2.one * .5f);
            var owner = new GameObject("Stack", typeof(RectTransform));
            owner.transform.SetParent(_canvas.transform, false);
            ((RectTransform)owner.transform).sizeDelta = new Vector2(8, 6);
            var stack = owner.AddComponent<FigmaOpacityGroup>();
            stack.raycastTarget = false;
            var readback = new Texture2D(8, 6, TextureFormat.RGBA32, false);
            Color Pixel(int x)
            {
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(stack.IsCompositing);
                var old = RenderTexture.active;
                try
                {
                    RenderTexture.active = (RenderTexture)stack.mainTexture;
                    readback.ReadPixels(new Rect(0, 0, 8, 6), 0, 0);
                    readback.Apply();
                    return readback.GetPixel(x, 3);
                }
                finally { RenderTexture.active = old; }
            }
            Image AddImage(Color color, int width)
            {
                var image = new GameObject("Image", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                image.transform.SetParent(owner.transform, false);
                image.sprite = sprite;
                image.raycastTarget = false;
                image.color = color;
                image.rectTransform.sizeDelta = new Vector2(width, 6);
                image.gameObject.AddComponent<FigmaOpacitySource>();
                return image;
            }
            try
            {
                AddImage(Color.red, 8);
                var top = AddImage(Color.blue, 2);
                Assert.Greater(Pixel(3).b, .95f);
                var cached = stack.mainTexture;
                top.rectTransform.anchoredPosition = new Vector2(2, 0);
                Assert.Greater(Pixel(3).r, .95f);
                Assert.Greater(Pixel(5).b, .95f);
                Assert.AreSame(cached, stack.mainTexture);
                top.gameObject.SetActive(false);
                Assert.Greater(Pixel(5).r, .95f);
                top.gameObject.SetActive(true);
                top.color = Color.green;
                Assert.Greater(Pixel(5).g, .95f);
                // 绿色正片叠底红色应为黑，改为滤色则为黄。计算采用上一层的实际像素。
                var fx = top.gameObject.AddComponent<FigmaLayerEffect>();
                fx.Configure(FigmaBlendMode.Multiply, 0);
                Assert.Less(Pixel(5).g, .02f);
                Assert.Less(Pixel(5).r, .02f);
                Assert.Greater(Pixel(3).r, .98f);
                fx.Configure(FigmaBlendMode.Screen, 0);
                Assert.Greater(Pixel(5).r, .98f);
                Assert.Greater(Pixel(5).g, .98f);
                fx.enabled = false;
                var extra = new GameObject("Nested", typeof(RectTransform));
                extra.transform.SetParent(top.transform, false);
                Canvas.ForceUpdateCanvases();
                Assert.IsFalse(stack.IsCompositing);
                UnityEngine.Object.DestroyImmediate(extra);
                Assert.Greater(Pixel(5).g, .95f);
                stack.enabled = false;
                Assert.IsFalse(stack.IsCompositing);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
                UnityEngine.Object.DestroyImmediate(sprite);
                UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        [Test]
        public void EffectContractRetainsIndependentSpritesAndPremultipliedCoverage()
        {
            if (!FigmaLayerEffect.SupportsBackdrop) Assert.Ignore("需要内置管线和图形设备。");
            _payload.packages = new[] { Path.Combine(Path.GetDirectoryName(ContractSample()), "effects.figdesign.json") };
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.backgroundBlurMode = "Dynamic";
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
            var root = UnityEngine.Object.Instantiate(prefab, _canvas.transform);
            var group = root.GetComponentInChildren<FigmaOpacityGroup>();
            Assert.AreEqual(.5f, group.GetComponent<CanvasGroup>().alpha);
            var fx = group.GetComponentsInChildren<FigmaLayerEffect>();
            Assert.AreEqual(2, fx.Length);
            Assert.AreEqual(12,fx[0].BlurRadius);
            Assert.AreEqual(FigmaBlendMode.Multiply,fx[1].BlendMode);
            Canvas.ForceUpdateCanvases();
            Assert.IsTrue(group.IsCompositing);
            var saved = RenderTexture.active;
            var readback = new Texture2D(80,48,TextureFormat.RGBA32,false,true);
            try
            {
                RenderTexture.active = (RenderTexture)group.mainTexture;
                readback.ReadPixels(new Rect(0,0,80,48),0,0);
                readback.Apply();
                // 半透明白底覆盖 1/4，再加 1/2 绿色。预乘覆盖率应为 5/8，恢复直通红色约为 1/5。
                var mixed = readback.GetPixel(24,30);
                Assert.AreEqual(.625f, mixed.a,.012f);
                Assert.AreEqual(.2f, mixed.r,.015f);
                Assert.AreEqual(1, mixed.g,.01f);
                Assert.AreEqual(.25f,readback.GetPixel(24,10).a,.01f);
            }
            finally
            {
                RenderTexture.active = saved;
                UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        [Test]
        public void DynamicGlassNeedsNoBakedBackdropAndCanBeSwitchedPerLayer()
        {
            if (!FigmaLayerEffect.SupportsBackdrop) Assert.Ignore("需要内置管线和图形设备。");
            var path = Path.Combine(_source, "live.figdesign.json");
            var json = File.ReadAllText(ContractSample()).Replace("\"kind\": \"image\"",
                "\"kind\":\"image\",\"blendMode\":\"SCREEN\",\"backdrop\":\"separate\"," +
                "\"backgroundBlur\":{\"radius\":12,\"coverageAlpha\":0.25,\"backdropNodeId\":\"1:1\"}");
            File.WriteAllText(path, json);
            _payload.packages = new[] { path };
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.backgroundBlurMode = "Dynamic";
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            Assert.IsFalse(Directory.Exists(result.outputFolder + "/generated"));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
            var layer = UnityEngine.Object.Instantiate(prefab, _canvas.transform).GetComponentInChildren<FigmaLayerBinding>();
            var effect = layer.GetComponent<FigmaLayerEffect>();
            Assert.AreEqual(FigmaBlurMode.Dynamic, layer.BlurMode);
            Assert.IsNull(layer.BlurComponent);
            Assert.AreEqual(FigmaBlendMode.Screen, effect.BlendMode);
            Assert.AreEqual(12, effect.BlurRadius);
            Assert.AreEqual(.25f, effect.CoverageAlpha);
            Assert.IsTrue(FigmaBlurHierarchyService.SwitchMode(layer, FigmaBlurMode.None));
            Assert.AreEqual(FigmaBlendMode.Screen, effect.BlendMode);
            Assert.AreEqual(0, effect.BlurRadius);
            Assert.IsTrue(FigmaBlurHierarchyService.SwitchMode(layer, FigmaBlurMode.Dynamic));
            Assert.AreEqual(12, effect.BlurRadius);
            _payload.settings.dryRun = true;
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
        }

        [TestCase("\"blendMode\":\"UNKNOWN\"")]
        [TestCase("\"backdrop\":\"capture\",\"backgroundBlur\":{\"radius\":12}")]
        [TestCase("\"backdrop\":\"capture\",\"blendMode\":\"OVERLAY\"")]
        [TestCase("\"backgroundBlur\":{\"radius\":12,\"coverageAlpha\":1.5}")]
        public void InvalidCompositionDoesNotWriteAssets(string invalid)
        {
            var path = Path.Combine(_source, "fx.figdesign.json");
            File.WriteAllText(path, File.ReadAllText(ContractSample()).Replace("\"kind\": \"image\"", "\"kind\":\"image\"," + invalid));
            _payload.packages = new[] { path };
            Assert.IsFalse(Run().results.Single().success);
            AssertNoWrites();
        }

#if UNITY_2021_1_OR_NEWER
        [Test]
        public void FrameBackgroundKeepsSolidEdgesAndObeysMovingAndNestedMasks()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("遮罩边缘回归需要图形设备。");
            _canvas.renderMode = RenderMode.WorldSpace;
            ((RectTransform)_canvas.transform).sizeDelta = new Vector2(64, 32);
            // 白色底图与画框重合。普通子图层越过右边界，始终要被裁掉。
            var root = new FigmaSceneBuilder().BuildSceneObjects(new FigmaImportSettings { TargetCanvas = _canvas },
                new FigmaNodeInfo { Id = "frame", Name = "Frame", Type = "FRAME", AbsoluteBounds = new Rect(0,0,32,16) }, "",
                new[] {
                    new ImportedLayerInfo { NodeId = "frame", NodeName = "Fill", NodeType = "FRAME", AssetPath = "",
                        SizeDelta = new Vector2(32,16) },
                    new ImportedLayerInfo { NodeId = "tile", NodeName = "Tile", NodeType = "RECTANGLE", AssetPath = "",
                        SizeDelta = new Vector2(16,8), AnchoredPosition = new Vector2(16,0) }
                });
            var frame = root.GetComponent<RectMask2D>();
            var images = root.GetComponentsInChildren<Image>();
            var fill = images[0];
            images[1].color = Color.green;
            Assert.AreEqual(typeof(Image), images[1].GetType());
            Assert.IsTrue(fill.maskable);
            var parent = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            parent.SetParent(_canvas.transform, false);
            parent.sizeDelta = new Vector2(48, 24);
            root.transform.SetParent(parent, false);
            var camera = new GameObject("Preview", typeof(Camera)).GetComponent<Camera>();
            var rt = new RenderTexture(64, 32, 24);
            var tex = new Texture2D(64, 32, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            bool asyncShaders = ShaderUtil.allowAsyncCompilation;
            void Render()
            {
                Canvas.ForceUpdateCanvases();
                camera.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, 64, 32), 0, 0);
                tex.Apply();
            }
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                camera.enabled = false;
                camera.scene = _scene;
                camera.orthographic = true;
                camera.orthographicSize = 16;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.transform.position = new Vector3(0, 0, -10);
                camera.targetTexture = rt;
                _canvas.worldCamera = camera;
                Render();
                Assert.Greater(tex.GetPixel(16, 8).r, .98f, "背景角点不得重复淡化");
                Assert.Greater(tex.GetPixel(47, 23).r, .98f);
                Assert.Greater(tex.GetPixel(45, 16).g, .98f);
                Assert.Less(tex.GetPixel(48, 16).g, .01f, "普通图层不得溢出");
                // 裁剪矩形不动，仅改变图层位置，仍需立即恢复原生裁剪。
                fill.rectTransform.anchoredPosition = new Vector2(6,0);
                Render();
                Assert.Less(tex.GetPixel(49, 10).r, .01f);
                Assert.Greater(tex.GetPixel(44, 10).r, .98f);
                fill.rectTransform.anchoredPosition = Vector2.zero;
                fill.rectTransform.localRotation = Quaternion.Euler(0, 0, 90);
                Render();
                Assert.Less(tex.GetPixel(32, 5).r, .01f, "旋转后的角点不能越过边界");
                Assert.Greater(tex.GetPixel(32, 11).r, .98f);
                fill.rectTransform.localRotation = Quaternion.identity;
                parent.sizeDelta = new Vector2(16,24);
                Render();
                Assert.Less(tex.GetPixel(21, 16).r, .01f, "保留外层滚动窗口");
                Assert.Greater(tex.GetPixel(27, 16).r, .98f);
                parent.sizeDelta = new Vector2(48,24);
                frame.softness = new Vector2Int(4,0);
                Render();
                Assert.Less(tex.GetPixel(16, 16).r, .8f, "尊重显式软边");
                frame.softness = Vector2Int.zero;
                Render();
                Assert.Greater(tex.GetPixel(16, 16).r, .98f);
                var shadow = fill.gameObject.AddComponent<Shadow>();
                shadow.effectColor = Color.white;
                shadow.effectDistance = new Vector2(-6, 0);
                Render();
                Assert.Less(tex.GetPixel(13, 16).r, .01f, "扩张网格仍须裁剪");
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asyncShaders;
                RenderTexture.active = previous;
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(camera.gameObject);
                UnityEngine.Object.DestroyImmediate(tex);
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }
#endif

        [Test]
        public void TranslucentSpritesRenderOnceOnBothBackgrounds()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("整组渲染测试需要图形设备。");
            // 从同一透明背景上的两张重叠白色切图开始。逐图淡化会得到 75% 而非 50%。
            var json = File.ReadAllText(ContractSample()).Replace("\"type\": \"FRAME\"", "\"type\": \"FRAME\", \"opacity\": 0.5");
            int start = json.IndexOf("{", json.IndexOf("\"layers\"", StringComparison.Ordinal), StringComparison.Ordinal);
            int end = json.IndexOf("]", start, StringComparison.Ordinal);
            json = json.Insert(end, "," + json.Substring(start, end - start).Replace("1:2", "1:3"));
            int after = json.IndexOf("]", json.IndexOf("\"nodes\"", StringComparison.Ordinal), StringComparison.Ordinal);
            json = json.Insert(after, ",{\"id\":\"1:3\",\"type\":\"RECTANGLE\",\"name\":\"Top\",\"parentId\":\"1:1\",\"visible\":true}");
            var path = Path.Combine(_source, "stack.figdesign.json");
            File.WriteAllText(path, json);
            _payload.packages = new[] { path };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath);
            Assert.IsTrue(prefab.GetComponentInChildren<FigmaOpacityGroup>());
            Assert.AreEqual(2, prefab.GetComponentsInChildren<FigmaOpacitySource>().Length);
            var payload = "{\"dualBackground\":true,\"prefabPath\":\"" + page.prefabPath + "\"}";
            var result = JsonUtility.FromJson<FigmaPrefabInspection.Result>(FigmaPrefabInspection.Execute(payload, true));
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(result.path)));
                float expected = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.LinearToGammaSpace(.5f) : .5f;
                Assert.AreEqual(expected, tex.GetPixel(1, 2).r, .02f);
                Assert.AreEqual(0f, tex.GetPixel(5, 2).r, .02f);
                Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(result.whitePath)));
                Assert.AreEqual(1f, tex.GetPixel(1, 2).r, .02f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
                File.Delete(result.path);
                File.Delete(result.whitePath);
            }
            _payload.settings.dryRun = true;
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
        }

        [Test]
        public void DesignPackagePreservesTranslucentRootAndDetectsLocalAlphaChanges()
        {
            string file = Path.Combine(_source, "alpha.figdesign.json");
            var json = File.ReadAllText(ContractSample()).Replace("\"type\": \"FRAME\"", "\"type\": \"FRAME\", \"opacity\": 0.5");
            File.WriteAllText(file, json);
            _payload.packages = new[] { file };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var item = Run().results.Single();
            Assert.IsTrue(item.success, item.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath);
            var group = prefab.transform.Find("Layers").GetComponent<CanvasGroup>();
            Assert.IsNotNull(group);
            Assert.AreEqual(.5f, group.alpha);
            _payload.settings.dryRun = true;
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
            var instance = PrefabUtility.LoadPrefabContents(item.prefabPath);
            try
            {
                instance.transform.Find("Layers").GetComponent<CanvasGroup>().alpha = .7f;
                PrefabUtility.SaveAsPrefabAsset(instance, item.prefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(instance); }
            File.WriteAllText(file, json.Replace("0.5", "0.3"));
            var update = Run().results.Single();
            Assert.IsFalse(update.success);
            CollectionAssert.Contains(update.mergeConflicts, "@layers/opacity");
        }

        [TestCase(true, "0.5", .5f)]
        [TestCase(true, "0", 0f)]
        [TestCase(false, "0.5", 1f)]
        public void DesignPackageDistinguishesBakedAndSeparateOpacity(bool separate, string alpha, float expected)
        {
            var json = File.ReadAllText(ContractSample())
                .Replace("\"type\": \"FRAME\"", "\"type\": \"FRAME\", \"opacity\": " + alpha)
                .Replace("\"nodeId\": \"1:2\"", "\"nodeId\": \"1:1\"")
                .Replace("\"version\": 1", "\"version\": 1, \"applyRootOpacity\": " + (separate ? "true" : "false"));
            string file = Path.Combine(_source, "root.figdesign.json");
            File.WriteAllText(file, json);
            _payload.packages = new[] { file };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(result.prefabPath);
            var group = prefab.transform.Find("Layers").GetComponent<CanvasGroup>();
            Assert.AreEqual(expected, group ? group.alpha : 1f);
        }

        [Test]
        public void ProgressContractKeepsEditableBindingsAndMarginsAtThreeSizes()
        {
            const string template = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";
            if (!File.Exists(template)) Assert.Ignore("TMP Essentials not installed.");
            _payload.packages = new[] { Path.Combine(Path.GetDirectoryName(ContractSample()), "progress.figdesign.json") };
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.textImportMode = "Verified";
            _payload.settings.dryRun = true;
            var plan = Run().results.Single();
            Assert.IsTrue(plan.success, plan.error);
            Assert.AreEqual(4, plan.textLayerCount);
            Assert.AreEqual(4, plan.fontChecks.Count);
            AssertNoWrites();
            _payload.settings.dryRun = false;
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var instance = PrefabUtility.LoadPrefabContents(page.prefabPath);
            try
            {
                var fields = instance.GetComponent<FigmaScreenBindings>();
                Assert.AreEqual(3, instance.GetComponentsInChildren<TMPro.TMP_Text>(true).Length, string.Join(", ", page.fontChecks));
                Assert.IsTrue(fields.SetText("title", "Update 2"));
                Assert.AreEqual("Update 2", fields.Get<TMPro.TMP_Text>("title").text);
                // 未知字体回退为 PNG，联动百分比只允许通过进度更新。
                Assert.IsNotNull(fields.Get<Image>("edition"));
                Assert.IsFalse(fields.SetText("edition", "wrong"));
                Assert.IsFalse(fields.SetText("percent", "wrong"));
                Assert.AreSame(fields.Get<Slider>("progress"), fields.GetPercentSource("percent"));
                Assert.IsTrue(fields.SetProgress("progress", .75f));
                Assert.AreEqual("75%", fields.Get<TMPro.TMP_Text>("percent").text);
                var button = fields.Get<Button>("action");
                Assert.AreSame(button.transform, fields.Get<TMPro.TMP_Text>("actionLabel").transform.parent);
                int clicks = 0;
                button.onClick.AddListener(() => clicks++);
                button.onClick.Invoke();
                Assert.AreEqual(1, clicks);

                var root = (RectTransform)instance.transform;
                var action = (RectTransform)button.transform;
                var bar = (RectTransform)fields.Get<Slider>("progress").transform;
                foreach (var size in new[] {new Vector2(360,200), new Vector2(640,360), new Vector2(320,568)})
                {
                    root.sizeDelta = size;
                    Assert.AreEqual(size.x - 48, bar.rect.width, .01f);
                    Assert.AreEqual(size.x / 2 - 80, action.localPosition.x, .01f);
                    Assert.AreEqual(-size.y / 2 + 52, action.localPosition.y, .01f);
                    Assert.AreEqual(size, fields.Get<Image>("surface").rectTransform.rect.size);
                }
            }
            finally { PrefabUtility.UnloadPrefabContents(instance); }
            Assert.AreEqual("unchanged", Run().results.Single().state);
            Assert.IsFalse(_scene.isDirty);
        }

        [Test]
        public void DesignPackageMapsButtonAndIgnoresSuppliedEngineGeometry()
        {
            string file = Path.Combine(_source, "button.json");
            File.WriteAllText(file, File.ReadAllText(ContractSample()).Replace("\"kind\": \"image\"",
                "\"kind\":\"image\",\"unity\":{\"anchoredPosition\":{\"x\":999}},\"ui\":{\"role\":\"button\"}"));
            _payload.packages = new[] { file };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var item = Run().results.Single();
            Assert.IsTrue(item.success, item.error);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath);
            var tile = (RectTransform)prefab.transform.Find("Layers/Tile");
            Assert.IsNotNull(tile.GetComponent<Button>());
            Assert.AreEqual(-2f, tile.anchoredPosition.x);
        }

        [TestCase("\"version\": 1", "\"version\": 2")]
        [TestCase("\"version\": 1", "\"version\": 1,\"schemaVersion\":2")]
        [TestCase("\"parentId\": \"1:1\"", "\"parentId\":\"1:2\"")]
        [TestCase("\"nodeId\": \"1:2\"", "\"nodeId\":\"missing\"")]
        [TestCase("\"imageScale\": 2", "\"imageScale\": 0")]
        [TestCase("\"type\": \"RECTANGLE\"", "\"type\": \"RECTANGLE\", \"opacity\": 1.1")]
        [TestCase("layers/1_2.png", "../tile.png")]
        [TestCase("\"kind\": \"image\"", "\"ui\":{\"role\":\"Button\"}")]
        [TestCase("\"kind\": \"image\"", "\"ui\":{\"role\":\"image\",\"fallbackFontGuid\":\"foreign\"}")]
        public void InvalidDesignIsRejectedBeforeWriting(string before, string after)
        {
            string file = Path.Combine(_source, "invalid.figdesign.json");
            string original = File.ReadAllText(ContractSample());
            StringAssert.Contains(before, original);
            File.WriteAllText(file, original.Replace(before, after));
            _payload.packages = new[] { file };
            Assert.IsFalse(Run().results.Single().success);
            AssertNoWrites();
        }

        [Test]
        public void ConnectionCenterFindsInstalledToolsAndReadsClientStatus()
        {
            string script = Figma2UnitySetup.Script();
            Assert.IsTrue(File.Exists(script));
            Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(script), "server.js")));
            var data = JsonUtility.FromJson<Figma2UnitySetup.Result>(
                "{\"ok\":true,\"bridge\":{\"sessions\":2},\"unityClients\":[{\"projectName\":\"SampleEditor\",\"connected\":true}]}");
            Assert.AreEqual(2, data.bridge.sessions);
            Assert.IsTrue(data.unityClients[0].connected);
            Assert.AreEqual("SampleEditor", data.unityClients[0].projectName);
            Assert.Throws<ArgumentException>(() => Figma2UnitySetup.Execute("unused", script, "--unknown"));
        }

        [Test]
        public void PreflightThenBuildThreePrefabsInOneCleanScene()
        {
            string first = _payload.packages[0];
            File.WriteAllText(first, File.ReadAllText(first).Replace("\"manifest\":{", "\"manifest\":{\"sourcePageId\":\"0:7\","));
            _payload.settings.dryRun = true;
            var preview = Run();
            Assert.AreEqual(3, preview.results.Count);
            foreach (var item in preview.results)
            {
                Assert.IsTrue(item.success, item.error);
                Assert.AreEqual("validated", item.state);
                Assert.IsFalse(File.Exists(FigmaPathUtility.ToFullPath(item.prefabPath)));
            }
            AssertNoWrites();

            _payload.settings.dryRun = false;
            var applied = Run();
            Assert.AreEqual(3, _canvas.transform.childCount);
            Assert.IsTrue(_scene.isDirty);
            for (int i = 0; i < applied.results.Count; i++)
            {
                var item = applied.results[i];
                Assert.IsTrue(item.success, item.error);
                Assert.AreEqual("imported", item.state);
                Assert.AreEqual(_folder + "/Imports/localFile/1_" + (i + 1), item.outputFolder);
                Assert.AreEqual(preview.results[i].prefabPath, item.prefabPath);
                Assert.IsTrue(File.Exists(FigmaPathUtility.ToFullPath(item.diagnosticReportPath)));
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath);
                Assert.IsNotNull(prefab);
                Assert.IsNotNull(prefab.transform.Find("Layers/Icon").GetComponent<Image>().sprite);
                Assert.AreEqual(0f, prefab.transform.Find("Reference/DesignReference").GetComponent<CanvasGroup>().alpha);
            }

            // 后续新批次仍然受脏场景保护，授权检查后应逐项报告重导入冲突。
            AssertTargetRejected();
            _payload.settings.allowDirtyScene = true;
            _payload.settings.dryRun = true;
            foreach (var item in Run().results)
            {
                Assert.IsFalse(item.success);
                Assert.IsTrue(item.existingOutput && item.existingRoot && item.existingPrefab);
            }
            var imported = FigmaBridgeBatchImporter.ListImported(_payload.settings.outputFolder);
            Assert.AreEqual(3, imported.items.Count);
            Assert.AreEqual("localFile", imported.items[0].fileKey);
            Assert.AreEqual("1:1", imported.items[0].selectedNodeId);
            Assert.AreEqual("0:7", imported.items[0].sourcePageId);
            Assert.IsTrue(string.IsNullOrEmpty(imported.items[1].sourcePageId));
            Assert.AreEqual(0, imported.unreadable.Count);
            _payload.settings.overwrite = true;
            foreach (var item in Run().results) Assert.IsTrue(item.success, item.error);

            // 名称、节点 ID 都相同也不能覆盖来自另一文件的场景根和 Prefab。
            string packagePath = _payload.packages[0];
            File.WriteAllText(packagePath, File.ReadAllText(packagePath).Replace("localFile", "otherFile"));
            Assert.IsFalse(Run().results[0].success);
            Assert.AreEqual(3, _canvas.transform.childCount);
        }

        [Test]
        public void PrefabOnlyPreservesSceneSelectionAndGlobalMapping()
        {
            _payload.settings.targetCanvasPath = Figma2UnityBridgeClient.PrefabOnlyTarget;
            _payload.settings.textImportMode = "Image";
            Selection.activeObject = _canvas.gameObject;
            int previews = EditorSceneManager.previewSceneCount;
            string mapping = FigmaPathUtility.ToFullPath(FigmaFontMappingService.GlobalMappingAssetPath);
            string before = File.Exists(mapping) ? File.ReadAllText(mapping) : null;
            // 即使使用文字切图，也要提示原设计缺少的映射，且不能追加条目。
            string path = _payload.packages[0];
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"type\":\"RECTANGLE\"",
                "\"type\":\"TEXT\",\"text\":{\"characters\":\"测试\",\"fontFamily\":\"F2U_Unmapped\",\"fontSize\":18}"));
            _payload.settings.dryRun = true;
            var preview = Run().results[0];
            Assert.IsTrue(preview.success, preview.error);
            Assert.AreEqual(1, preview.textLayerCount);
            Assert.AreEqual(0, preview.imageLayerCount);
            Assert.AreEqual(2, preview.decodedImageCount);
            CollectionAssert.Contains(preview.unmappedFonts, "F2U_Unmapped");
            AssertNoWrites();
            _payload.settings.dryRun = false;
            foreach (var item in Run().results)
            {
                Assert.IsTrue(item.success, item.error);
                Assert.IsTrue(string.IsNullOrEmpty(item.rootObjectPath));
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath);
                Assert.IsNotNull(prefab.transform.Find("Layers/Icon").GetComponent<Image>().sprite);
            }
            Assert.AreEqual(previews, EditorSceneManager.previewSceneCount);
            Assert.AreEqual(_scene, SceneManager.GetActiveScene());
            Assert.AreEqual(_canvas.gameObject, Selection.activeObject);
            Assert.AreEqual(0, _canvas.transform.childCount);
            Assert.AreEqual(1, _scene.rootCount);
            Assert.IsFalse(_scene.isDirty);
            Assert.AreEqual(before, File.Exists(mapping) ? File.ReadAllText(mapping) : null);
        }

        [Test]
        public void PrefabOnlyRequiresSavePrefab()
        {
            _payload.settings.targetCanvasPath = Figma2UnityBridgeClient.PrefabOnlyTarget;
            _payload.settings.savePrefab = false;
            AssertTargetRejected();
            AssertNoWrites();
        }

        [Test]
        public void DecoderRejectsPngWithValidHeaderButMissingPixels()
        {
            // 保留完整的 IHDR，之前仅检查文件头时会漏过。
            byte[] data = Convert.FromBase64String(FigmaPluginPackageImporterTests.PngBase64);
            string header = Convert.ToBase64String(data, 0, 33);
            File.WriteAllText(_payload.packages[2], FigmaPluginPackageImporterTests.CreatePackageJson(layerBase64: header));
            var items = Run().results;
            Assert.AreEqual("invalid", items[2].state);
            Assert.AreEqual("skipped", items[0].state);
            AssertNoWrites();
        }

        [Test]
        public void TransparentImageReportsWarningWithoutDeletingIt()
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixel(0, 0, Color.clear);
                texture.Apply();
                var png = Convert.ToBase64String(texture.EncodeToPNG());
                _payload.packages = new[] { _payload.packages[0] };
                File.WriteAllText(_payload.packages[0], FigmaPluginPackageImporterTests.CreatePackageJson(layerBase64: png));
                _payload.settings.dryRun = true;
                var item = Run().results[0];
                Assert.IsTrue(item.success, item.error);
                CollectionAssert.Contains(item.transparentImages, "layers/3_4.png");
                Assert.IsNotEmpty(item.warnings);
                Assert.AreEqual(1, item.imageLayerCount);
                AssertNoWrites();
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }

        [Test]
        public void DuplicateTargetsBlockTheWholeBatchEvenWithOverwrite()
        {
            _payload.settings.overwrite = true;
            _payload.packages[1] = _payload.packages[0];
            var results = Run().results;
            Assert.AreEqual("skipped", results[0].state);
            Assert.AreEqual("invalid", results[1].state);
            Assert.AreEqual("skipped", results[2].state);
            AssertNoWrites();
        }

        [Test]
        public void CorruptLastPackageCannotLeaveEarlierAssets()
        {
            File.WriteAllText(_payload.packages[2],
                FigmaPluginPackageImporterTests.CreatePackageJson(layerBase64: "invalid!"));
            var result = Run();
            Assert.AreEqual("invalid", result.results[2].state);
            AssertNoWrites();
        }

        [Test]
        public void OutOfScopeAssetFolderIsRejected()
        {
            _payload.settings.outputFolder = "Assets/../NotAssets";
            foreach (var item in Run().results)
            {
                Assert.AreEqual("invalid", item.state);
                Assert.IsFalse(item.success);
            }
            Assert.IsFalse(_scene.isDirty);
        }

        [Test]
        public void RecoveryKeepsCompletedPrefabAndRechecksEveryPendingPackage()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.recoveryVersion = 1;
            _payload.jobId = Guid.NewGuid().ToString("D");
            var settings = Figma2UnityBridgeClient.PrepareImportSettings(_payload.settings);
            var preview = FigmaBridgeBatchImporter.Run(_payload.packages, settings, true, _payload.jobId);
            var journal = FigmaImportJournal.Open(_payload, settings, 3);
            for (int i = 0; i < 3; i++) journal.Check(i, preview.results[i]);
            journal.Begin();
            var original = FigmaImportJournal.FileFor(_payload.jobId);
            _payload.resumeJobId = _payload.jobId;
            _payload.jobId = Guid.NewGuid().ToString("D");
            var next = FigmaImportJournal.FileFor(_payload.jobId);
            try
            {
                // 模拟第一包成功后断开，第二包未落盘，第三包尚未执行。
                journal.Mark(0, "unconfirmed");
                var first = FigmaBridgeBatchImporter.Run(_payload.packages.Take(1).ToArray(), settings, false, null).results.Single();
                Assert.AreEqual("imported", first.state, first.error);
                var stamp = File.GetLastWriteTimeUtc(first.prefabPath);
                journal.Mark(0, "imported", first);
                journal.Mark(1, "unconfirmed");
                var checkpoint = File.ReadAllText(original);
                _payload.settings.dryRun = true;
                var check = Run().results;
                Assert.IsTrue(check.All(r => r.success), string.Join(",", check.Select(r => r.error)));
                CollectionAssert.AreEqual(new[] {"imported", "unconfirmed", "pending"}, check.Select(r => r.previousState));
                Assert.AreEqual("unchanged", check[0].syncStatus);
                Assert.IsFalse(File.Exists(next));
                Assert.AreEqual(checkpoint, File.ReadAllText(original));

                _payload.settings.dryRun = false;
                _payload.settings.referenceAlpha = 0.2f;
                Assert.IsTrue(Run().results.All(r => !r.success));
                _payload.settings.referenceAlpha = 0;
                Array.Reverse(_payload.packages);
                Assert.IsTrue(Run().results.All(r => !r.success));
                Array.Reverse(_payload.packages);
                var source = _payload.packages[2];
                string prior = File.ReadAllText(source);
                File.AppendAllText(source, " ");
                Assert.IsTrue(Run().results.All(r => !r.success));
                File.WriteAllText(source, prior);
                Assert.IsFalse(File.Exists(next));
                Assert.IsFalse(File.Exists(preview.results[1].prefabPath));
                var resumed = Run().results;
                CollectionAssert.AreEqual(new[] {"unchanged", "imported", "imported"}, resumed.Select(r => r.state));
                Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(first.prefabPath));
                Assert.AreEqual(checkpoint, File.ReadAllText(original));
                Assert.IsTrue(File.Exists(next));
                Assert.IsFalse(_scene.isDirty);
            }
            finally { File.Delete(original); File.Delete(next); }
        }

        [Test]
        public void RecoveryVerifiesLostReceiptAndBlocksPartialFiles()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.recoveryVersion = 1;
            _payload.jobId = Guid.NewGuid().ToString("D");
            var settings = Figma2UnityBridgeClient.PrepareImportSettings(_payload.settings);
            var plan = FigmaBridgeBatchImporter.Run(_payload.packages, settings, true, null).results;
            var journal = FigmaImportJournal.Open(_payload, settings, plan.Count);
            for (int i = 0; i < plan.Count; i++) journal.Check(i, plan[i]);
            journal.Begin();
            string checkpoint = FigmaImportJournal.FileFor(_payload.jobId);
            try
            {
                journal.Mark(0, "unconfirmed");
                var first = FigmaBridgeBatchImporter.Run(_payload.packages.Take(1).ToArray(), settings, false, null).results.Single();
                Assert.AreEqual("imported", first.state, first.error);
                _payload.resumeJobId = _payload.jobId;
                _payload.jobId = Guid.NewGuid().ToString("D");
                _payload.settings.dryRun = true;
                var preview = Run().results;
                Assert.AreEqual("unchanged", preview[0].syncStatus, preview[0].error);
                Assert.IsTrue(preview.All(item => item.success));
                // 第二包在写清单之前中断，不能覆盖残留文件或清理首包使用的共享资源。
                journal.Mark(0, "imported", first);
                journal.Mark(1, "unconfirmed");
                string residue = plan[1].outputFolder + "/partial.png";
                Directory.CreateDirectory(plan[1].outputFolder);
                File.WriteAllText(residue, "partial");
                string[] sprites = Directory.GetFiles(first.sharedFolder, "*.png", SearchOption.AllDirectories);
                Assert.IsNotEmpty(sprites);
                var before = sprites.Select(FigmaSharedAssets.Digest).ToArray();
                _payload.settings.dryRun = false;
                Assert.IsTrue(Run().results.All(r => !r.success));
                Assert.AreEqual("partial", File.ReadAllText(residue));
                CollectionAssert.AreEqual(before, sprites.Select(FigmaSharedAssets.Digest));
                Assert.IsFalse(File.Exists(plan[2].manifestPath));
            }
            finally { File.Delete(checkpoint); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RecoveryRejectsLostSceneRootAndDoesNotReplayCompletedScene(bool prefab)
        {
            _payload.recoveryVersion = 1;
            _payload.jobId = Guid.NewGuid().ToString("D");
            _payload.settings.savePrefab = prefab;
            var original = FigmaImportJournal.FileFor(_payload.jobId);
            try
            {
                var initial = Run().results;
                Assert.IsTrue(initial.All(r => r.success), string.Join(",", initial.Select(r => r.error)));
                _payload.resumeJobId = _payload.jobId;
                _payload.jobId = Guid.NewGuid().ToString("D");
                _payload.settings.dryRun = true;
                Assert.IsTrue(Run().results.All(r => !r.success));
                _payload.settings.allowDirtyScene = true;
                var verified = Run().results;
                Assert.IsTrue(verified.All(r => r.success && r.syncStatus == "unchanged"),
                    string.Join(",", verified.Select(r => r.error)));
                UnityEngine.Object.DestroyImmediate(_canvas.transform.GetChild(0).gameObject);
                Assert.IsTrue(Run().results.Any(r => !r.success));
                Assert.AreEqual(2, _canvas.transform.childCount);
                File.WriteAllText(original, "{}");
                Assert.IsTrue(Run().results.All(r => !r.success));
            }
            finally { File.Delete(original); }
        }

        [Test]
        public void CancellationMarkerSkipsPendingImports()
        {
            string marker = FigmaPathUtility.ToFullPath("Library/Figma2Unity/Cancel/" + Guid.Parse(_payload.jobId).ToString("D"));
            Directory.CreateDirectory(Path.GetDirectoryName(marker));
            File.WriteAllText(marker, "");
            try
            {
                foreach (var item in Run().results)
                {
                    Assert.AreEqual("skipped", item.state);
                    Assert.IsFalse(item.success);
                }
                AssertNoWrites();
            }
            finally
            {
                File.Delete(marker);
            }
        }

        [Test]
        public void DirtyOrAmbiguousCanvasIsRejected()
        {
            EditorSceneManager.MarkSceneDirty(_scene);
            AssertTargetRejected();
            _payload.settings.allowDirtyScene = true;
            new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            AssertTargetRejected();
            Assert.AreEqual(0, _canvas.transform.childCount);
        }

        // 目标在导入前被拒绝，CLI 需要能按原路径区分确定失败和网络超时。
        private void AssertTargetRejected()
        {
            var results = Run().results;
            Assert.AreEqual(_payload.packages.Length, results.Count);
            for (int i = 0; i < results.Count; i++)
            {
                Assert.AreEqual(_payload.packages[i], results[i].packagePath);
                Assert.AreEqual("invalid", results[i].state);
                Assert.IsFalse(results[i].success);
                Assert.IsNotEmpty(results[i].error);
            }
        }

        [Test]
        public void MissingCanvasReturnsExplicitSinglePackageRejection()
        {
            _payload.settings.targetCanvasPath = "Unknown:NoSuchCanvas";
            _payload.settings.dryRun = true;
            _payload.packagePath = _payload.packages[0];
            string json = Figma2UnityBridgeClient.ExecuteImportPackage(JsonUtility.ToJson(_payload), false);
            var result = JsonUtility.FromJson<Figma2UnityImportPackageResult>(json);
            Assert.AreEqual("invalid", result.state);
            Assert.IsFalse(result.success);
            Assert.IsTrue(result.dryRun);
            Assert.AreEqual(_payload.packagePath, result.packagePath);
            AssertNoWrites();
        }

        [Test]
        public void WindowsPairingIgnoresExitedServerAndAcceptsLegacyInfo()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) Assert.Ignore("只用于 Windows 进程检查。");
            using (var current = System.Diagnostics.Process.GetCurrentProcess())
            {
                Assert.IsTrue(Figma2UnityBridgeClient.BridgeProcessAvailable(current.Id));
            }
            Assert.IsTrue(Figma2UnityBridgeClient.BridgeProcessAvailable(0));
            // Windows 不会分配此 PID，避免测试依赖外部进程的退出时机。
            Assert.IsFalse(Figma2UnityBridgeClient.BridgeProcessAvailable(int.MaxValue));
        }

        [Test]
        public void LegacySinglePackageStillReturnsOneResult()
        {
            _payload.settings.dryRun = true;
            _payload.packagePath = _payload.packages[0];
            var json = Figma2UnityBridgeClient.ExecuteImportPackage(JsonUtility.ToJson(_payload), false);
            var result = JsonUtility.FromJson<Figma2UnityImportPackageResult>(json);
            Assert.IsTrue(result.success, result.error);
            Assert.AreEqual("1:1", result.nodeId);
            AssertNoWrites();
        }

        [Test]
        public void MissingStateOrParentBlocksWrites()
        {
            string path = _payload.packages[0];
            string json = File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,");
            foreach (string ui in new[] {
                "{\"role\":\"Toggle\",\"stateId\":\"4:5\",\"stateImage\":\"states/missing.png\"}",
                "{\"role\":\"Image\",\"parentId\":\"missing\"}",
                "{\"role\":\"Slider\",\"value\":0.4}" })
            {
                File.WriteAllText(path, json.Replace("\"layers\":[{", "\"layers\":[{\"ui\":" + ui + ","));
                var item = Run().results[0];
                Assert.IsFalse(item.success);
                Assert.AreEqual("invalid", item.state);
                AssertNoWrites();
            }
        }

        [Test]
        public void CatalogGroupsByAssetAndComponentSetAcrossPages()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            int i = 0;
            foreach (var path in _payload.packages)
            {
                var origin = "{\"componentName\":\"Same\",\"componentId\":\"c" + i +
                    "\",\"setId\":\"" + (i == 2 ? "another" : "one") +
                    "\",\"properties\":[{\"name\":\"Size\",\"value\":\"S" + i++ + "\"}]}";
                File.WriteAllText(path, File.ReadAllText(path).Replace("\"layers\":[{", "\"layers\":[{\"origin\":" + origin + ","));
            }
            foreach (var item in Run().results) Assert.IsTrue(item.success, item.error);
            FigmaAssetCatalog.Result Find(string kind, string query = "") =>
                JsonUtility.FromJson<FigmaAssetCatalog.Result>(FigmaAssetCatalog.Execute(
                    "{\"outputFolder\":\"" + _payload.settings.outputFolder + "\",\"offset\":0,\"limit\":10,\"kind\":\"" +
                    kind + "\",\"query\":\"" + query + "\"}"));
            var families = Find("family");
            Assert.AreEqual(3, families.pages, string.Join(",", families.unreadable));
            Assert.AreEqual(2, families.total);
            Assert.AreEqual(2, families.items.Single(e => e.family.EndsWith(":one")).count);
            Assert.AreEqual(1, Find("family", "S2").items.Single().count);
            Assert.AreEqual(3, Find("sprite").items.Single().count);
            Assert.IsFalse(_scene.isDirty);
        }

        [Test]
        public void CatalogIsolatesMismatchedSourcesAndLocalLayerCopies()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            var pages = Run().results;
            foreach (var page in pages) Assert.IsTrue(page.success, page.error);
            File.WriteAllText(pages[0].manifestPath, File.ReadAllText(pages[0].manifestPath).Replace("localFile", "otherFile"));
            EditPage(pages[1].prefabPath, root =>
            {
                var layer = root.GetComponentInChildren<FigmaLayerBinding>();
                UnityEngine.Object.Instantiate(layer.gameObject, layer.transform.parent, false);
            });
            var report = JsonUtility.FromJson<FigmaAssetCatalog.Result>(FigmaAssetCatalog.Execute(
                "{\"outputFolder\":\"" + _payload.settings.outputFolder + "\",\"kind\":\"sprite\",\"limit\":25}"));
            CollectionAssert.AreEquivalent(new[] { pages[0].manifestPath, pages[1].manifestPath }, report.unreadable);
            Assert.AreEqual(1, report.pages);
            Assert.AreEqual(1, report.items.Single().count);
            Assert.AreEqual(pages[2].prefabPath, report.items.Single().uses.Single().prefabPath);
            Assert.IsFalse(_scene.isDirty);
        }

        [TestCase("MAX","MIN", 50, 20, 0, 0)]
        [TestCase("MIN","MAX", -50, -20, 0, 0)]
        [TestCase("STRETCH","STRETCH", 0, 0, 100, 40)]
        [TestCase("SCALE","SCALE", -30, 8, 20, 12)]
        public void ResponsiveLayoutKeepsDesignAndResizesBothAxes(string x, string y, float dx, float dy, float dw, float dh)
        {
            var path = SinglePage();
            // 指定实际导出边界，避免单像素测试图片触发旧版推断。
            var source = File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"responsive\":true,")
                .Replace("\"layers\":[{", "\"layers\":[{\"anchorX\":\"" + x + "\",\"anchorY\":\"" + y +
                    "\",\"exportBounds\":{\"x\":10,\"y\":12,\"width\":20,\"height\":24},\"exportBoundsExact\":true,");
            File.WriteAllText(path, source);
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var instance = PrefabUtility.LoadPrefabContents(page.prefabPath);
            try
            {
                var layer = (RectTransform)instance.GetComponentInChildren<FigmaLayerBinding>().transform;
                Assert.AreEqual(-30f, layer.localPosition.x, .01f);
                Assert.AreEqual(16f, layer.localPosition.y, .01f);
                var root = (RectTransform)instance.transform;
                root.sizeDelta = new Vector2(200, 120);
                Assert.AreEqual(-30 + dx, layer.localPosition.x, .01f);
                Assert.AreEqual(16 + dy, layer.localPosition.y, .01f);
                Assert.AreEqual(20 + dw, layer.rect.width, .01f);
                Assert.AreEqual(24 + dh, layer.rect.height, .01f);
            }
            finally { PrefabUtility.UnloadPrefabContents(instance); }
            Assert.AreEqual("unchanged", Run().results.Single().state);
        }

        [Test]
        public void PreviewLayerBoundsMatchRenderedPixelsAtDesignAndWiderSizes()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("截图测试需要图形设备。");
            string path = SinglePage();
            var tex = new Texture2D(20, 24, TextureFormat.RGBA32, false);
            try
            {
                tex.SetPixels(Enumerable.Repeat(Color.white, 20 * 24).ToArray());
                tex.Apply();
                var json = FigmaPluginPackageImporterTests.CreatePackageJson(layerBase64: Convert.ToBase64String(tex.EncodeToPNG()))
                    .Replace("\"manifest\":{", "\"manifest\":{\"responsive\":true,")
                    .Replace("\"layers\":[{", "\"layers\":[{\"anchorX\":\"MAX\",\"anchorY\":\"MIN\"," +
                        "\"exportBounds\":{\"x\":10,\"y\":12,\"width\":20,\"height\":24},\"exportBoundsExact\":true,");
                File.WriteAllText(path, json);
                var page = Run().results.Single();
                Assert.IsTrue(page.success, page.error);
                var before = File.ReadAllBytes(page.prefabPath);
                foreach (var size in new[] { new Vector2Int(100, 80), new Vector2Int(200, 120) })
                {
                    var payload = "{\"dualBackground\":true,\"prefabPath\":\"" + page.prefabPath + "\",\"width\":" + size.x + ",\"height\":" + size.y + "}";
                    var result = JsonUtility.FromJson<FigmaPrefabInspection.Result>(FigmaPrefabInspection.Execute(payload, true));
                    try
                    {
                        var layer = result.visualLayers.Single();
                        Assert.AreEqual("3:4", layer.nodeId);
                        Assert.IsTrue(result.referenceDisabled && layer.visible && !layer.clipped && !layer.missing);
                        Assert.AreEqual(size.x - 90, layer.x, .01f);
                        Assert.AreEqual(12, layer.y, .01f);
                        Assert.AreEqual(20, layer.width, .01f);
                        Assert.AreEqual(24, layer.height, .01f);
                        Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(result.path)));
                        Assert.AreEqual(size.x, tex.width);
                        Assert.AreEqual(size.y, tex.height);
                        // Unity 读图从左下开始，报告与 Figma 的坐标从左上开始。
                        Assert.AreEqual(480, tex.GetPixels32().Count(pixel => pixel.r > 127));
                        Assert.Greater(tex.GetPixel(size.x - 90, size.y - 13).r, .5f);
                        Assert.Greater(tex.GetPixel(size.x - 71, size.y - 36).r, .5f);
                        // 白色控件在白底上应与背景融为一体，黑底仍保留原始面积。
                        Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(result.whitePath)));
                        Assert.IsTrue(tex.GetPixels32().All(pixel => pixel.r > 250));
                    }
                    finally
                    {
                        File.Delete(result.path);
                        if (!string.IsNullOrEmpty(result.whitePath)) File.Delete(result.whitePath);
                    }
                }
                CollectionAssert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
                Assert.IsFalse(_scene.isDirty);
            }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        [Test]
        public void SharedButtonKeepsStateAndLocalListenerWhenUpgradingLegacyAnchorsAcrossPages()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.createReference = false;
            foreach (var path in _payload.packages)
            {
                var json = File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                    .Replace("reference.png", "states/hover.png")
                    .Replace("\"layers\":[{", "\"layers\":[{\"exportBounds\":{\"x\":10,\"y\":12,\"width\":20,\"height\":24}," +
                        "\"exportBoundsExact\":true,\"ui\":{\"role\":\"Button\",\"shared\":true,\"sourceId\":\"a\"," +
                        "\"stateId\":\"b\",\"stateImage\":\"states/hover.png\"},");
                File.WriteAllText(path, json);
            }
            var pages = Run().results;
            foreach (var page in pages)
            {
                Assert.IsTrue(page.success, page.error);
                // 模拟尚未记录锚点的 v2 基线。
                var old = FigmaPrefabSync.Read(page.outputFolder);
                old.properties.RemoveAll(p => p.id.EndsWith("/anchorMin") || p.id.EndsWith("/anchorMax"));
                File.WriteAllText(page.outputFolder + "/sync.json", JsonUtility.ToJson(old));
            }
            var source = Reusable(pages[0].prefabPath).items.Single().componentPath;
            var original = File.ReadAllBytes(source);
            EditPage(pages[0].prefabPath, root =>
            {
                var button = root.GetComponentInChildren<Button>();
                button.gameObject.AddComponent<LayoutElement>().minWidth = 12;
                UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(button.onClick, root.SetActive, false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(button);
            });
            for (int i = 0; i < _payload.packages.Length; i++)
            {
                string path = _payload.packages[i];
                File.WriteAllText(path, File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"responsive\":true,")
                    .Replace("\"layers\":[{", "\"layers\":[{\"anchorX\":\"" + (i == 0 ? "MAX" : "MIN") + "\",\"anchorY\":\"MIN\","));
            }
            _payload.settings.overwrite = _payload.settings.dryRun = true;
            foreach (var page in Run().results) Assert.IsTrue(page.success, page.error);
            _payload.settings.dryRun = false;
            var updated = Run().results;
            for (int i = 0; i < updated.Count; i++)
            {
                var page = updated[i];
                Assert.IsTrue(page.success, page.error);
                Assert.AreEqual(source, Reusable(page.prefabPath).items.Single().componentPath);
                Assert.IsTrue(FigmaPrefabSync.Read(page.outputFolder).properties.Any(p => p.id == "node:3:4/anchorMin"));
                var root = PrefabUtility.LoadPrefabContents(page.prefabPath);
                try
                {
                    var button = root.GetComponentInChildren<Button>();
                    var rect = (RectTransform)button.transform;
                    Assert.AreEqual(-30f, rect.localPosition.x, .01f);
                    ((RectTransform)root.transform).sizeDelta = new Vector2(200, 120);
                    Assert.AreEqual(i == 0 ? 20 : -80, rect.localPosition.x, .01f);
                    Assert.AreEqual(36, rect.localPosition.y, .01f);
                    Assert.IsNotNull(button.spriteState.highlightedSprite);
                    Assert.AreEqual(i == 0 ? 1 : 0, button.onClick.GetPersistentEventCount());
                    if (i == 0)
                    {
                        Assert.AreSame(root, button.onClick.GetPersistentTarget(0));
                        Assert.AreEqual(12, button.GetComponent<LayoutElement>().minWidth);
                    }
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
            foreach (var page in Run().results) Assert.AreEqual("unchanged", page.state, page.error);
            Assert.IsFalse(_scene.isDirty);
        }

        private string CompositePage()
        {
            string path = SinglePage();
            var extra = "{\"nodeId\":\"4:5\",\"type\":\"FRAME\",\"nodeName\":\"Card\",\"image\":\"layers/3_4.png\"," +
                "\"ui\":{\"role\":\"Button\",\"bindingKey\":\"card\"},\"bounds\":{\"x\":0,\"y\":0,\"width\":80,\"height\":60}},";
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                .Replace("\"layers\":[{", "\"layers\":[" + extra + "{\"ui\":{\"role\":\"Image\",\"bindingKey\":\"icon\",\"parentId\":\"4:5\"},"));
            return path;
        }

        [Test]
        public void ExtractedCardKeepsChildAnchorsAtOtherSizes()
        {
            string path = CompositePage();
            File.WriteAllText(path, File.ReadAllText(path)
                .Replace("\"manifest\":{", "\"manifest\":{\"responsive\":true,")
                .Replace("\"nodeId\":\"4:5\"", "\"anchorX\":\"STRETCH\",\"exportBounds\":{\"x\":0,\"y\":0,\"width\":80,\"height\":60},\"nodeId\":\"4:5\"")
                .Replace("\"nodeId\":\"3:4\"", "\"anchorX\":\"MAX\",\"anchorY\":\"MIN\",\"exportBounds\":{\"x\":10,\"y\":12,\"width\":20,\"height\":24},\"nodeId\":\"3:4\""));
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var request = "{\"prefabPath\":\"" + page.prefabPath + "\",\"nodeId\":\"4:5\"";
            var plan = JsonUtility.FromJson<FigmaComposite.Result>(FigmaComposite.Execute(request + "}"));
            FigmaComposite.Execute(request + ",\"apply\":true,\"version\":\"" + plan.version + "\"}");
            var instance = PrefabUtility.LoadPrefabContents(plan.path);
            try
            {
                var card = (RectTransform)instance.transform;
                var icon = instance.GetComponent<FigmaScreenBindings>().Get<Image>("icon").rectTransform;
                Assert.AreEqual(new Vector2(80, 60), card.rect.size);
                Assert.AreEqual(new Vector2(1, 1), icon.anchorMin);
                Assert.AreEqual(-20, icon.localPosition.x, .01f);
                card.sizeDelta = new Vector2(180, 90);
                Assert.AreEqual(30, icon.localPosition.x, .01f);
                Assert.AreEqual(21, icon.localPosition.y, .01f);
                Assert.AreEqual(new Vector2(20, 24), icon.rect.size);
            }
            finally { PrefabUtility.UnloadPrefabContents(instance); }
            Assert.AreEqual("unchanged", Run().results.Single().state);
        }

        [Test]
        public void CompositeExtractsOnlySelectedFieldsAndRefusesStaleOrExternalReferences()
        {
            CompositePage();
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var original = File.ReadAllBytes(page.prefabPath);
            FigmaComposite.Result Extract(string version = null) =>
                JsonUtility.FromJson<FigmaComposite.Result>(FigmaComposite.Execute("{\"prefabPath\":\"" + page.prefabPath +
                    "\",\"nodeId\":\"4:5\",\"apply\":" + (version == null ? "false" : "true") + ",\"version\":\"" + version + "\"}"));
            var plan = Extract();
            StringAssert.IsMatch(@"^Composite_[a-f0-9]{16}\.prefab$", Path.GetFileName(plan.path));
            Assert.AreEqual(2, plan.nodes.Length);
            Assert.IsFalse(File.Exists(plan.path));
            Assert.Throws<InvalidDataException>(() => Extract("invalid"));
            Assert.IsTrue(Extract(plan.version).created);
            var copy = AssetDatabase.LoadAssetAtPath<GameObject>(plan.path);
            var keys = copy.GetComponent<FigmaScreenBindings>();
            Assert.AreSame(copy.GetComponent<Button>(), keys.Get<Button>("card"));
            Assert.IsTrue(keys.Get<Image>("icon").transform.IsChildOf(copy.transform));
            Assert.IsTrue(Extract(plan.version).exists);
            Assert.IsFalse(Extract(plan.version).created);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(page.prefabPath));
            var index = FigmaAssetCatalog.Execute("{\"outputFolder\":\"" + _payload.settings.outputFolder +
                "\",\"kind\":\"component\",\"limit\":25}");
            StringAssert.Contains(plan.path, index);
            EditPage(page.prefabPath, root => UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(
                root.GetComponentInChildren<Button>().onClick, root.SetActive, false));
            Assert.Throws<InvalidDataException>(() => Extract());
            Assert.IsFalse(_scene.isDirty);
        }

        private static FigmaReusableAssets.Result Reusable(string prefabPath, int offset = 0, int limit = 50)
        {
            string payload = "{\"prefabPath\":\"" + prefabPath + "\",\"offset\":" + offset + ",\"limit\":" + limit + "}";
            return JsonUtility.FromJson<FigmaReusableAssets.Result>(FigmaReusableAssets.Execute(payload));
        }

        [Test]
        public void ReusableAssetsReadOnlyGeneratedLayersAndValidateRange()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            var item = Run().results[0];
            Assert.IsTrue(item.success, item.error);
            var path = item.prefabPath;
            var before = File.ReadAllBytes(path);
            var report = Reusable(path);
            Assert.AreEqual(path, report.prefabPath);
            Assert.AreEqual(1, report.total);
            var layer = report.items.Single();
            Assert.AreEqual("3:4", layer.nodeId);
            Assert.AreEqual("Image", layer.role);
            Assert.IsTrue(string.IsNullOrEmpty(layer.componentPath));
            Assert.AreEqual("normal", layer.sprites.Single().slot);
            StringAssert.Contains("/Shared/Sprites/", layer.sprites.Single().path);
            Assert.Greater(layer.sprites.Single().width, 0);
            Assert.IsEmpty(Reusable(path, int.MaxValue).items);
            Assert.Throws<ArgumentException>(() => Reusable(path, -1));
            Assert.Throws<ArgumentException>(() => Reusable(path, 0, 101));
            Assert.Throws<ArgumentException>(() => Reusable("Assets/../Other.prefab"));
            Assert.Throws<ArgumentException>(() => Reusable(_folder + "/Missing.prefab"));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.IsFalse(_scene.isDirty);
        }

        [Test]
        public void ShortSpritesKeepFullDigestAndRejectTamperedFiles()
        {
            SinglePage();
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var shared = _payload.settings.outputFolder + "/Shared";
            var sprite = Directory.GetFiles(shared + "/Sprites", "*.png").Single().Replace('\\', '/');
            var hash = FigmaSharedAssets.Digest(sprite);
            var name = "u_" + hash.Substring(0, 16) + ".png";
            Assert.AreEqual(name, Path.GetFileName(sprite));
            Assert.AreEqual(hash, File.ReadAllText(sprite + ".sha256~"));
            Assert.AreEqual(name, FigmaPrefabSync.Read(page.outputFolder).sprites.Single());
            Assert.AreEqual(sprite, FigmaSharedAssets.Resolve(page.outputFolder, "@shared/" + name));
            Assert.AreEqual("unchanged", Run().results.Single().state);
            // 构造同前缀的第二个摘要，预检占位和已落盘的碰撞必须选择同一个备用名。
            var collision = hash.Substring(0, 16) + new string('0', 48);
            var mode = TextureImporterCompressionMode.None;
            Assert.AreEqual("None_" + collision + ".png", FigmaSharedAssets.SpriteName(shared, mode, collision));
            var reserved = new System.Collections.Generic.Dictionary<string, string> { [_folder + "/" + name] = hash };
            Assert.AreEqual("None_" + collision + ".png", FigmaSharedAssets.SpriteName(_folder, mode, collision, reserved));
            Assert.AreEqual("c_" + hash.Substring(0, 16) + ".png",
                FigmaSharedAssets.SpriteName(shared, TextureImporterCompressionMode.Normal, hash));
            File.WriteAllText(sprite + ".sha256~", collision);
            Assert.IsFalse(Run().results.Single().success);
            Assert.Throws<InvalidDataException>(() => FigmaSharedAssets.Resolve(page.outputFolder, "@shared/" + name));
            Assert.AreNotEqual("verified", FigmaSharedAudit.Scan(_payload.settings.outputFolder).items.Single().integrity);
            File.WriteAllText(sprite + ".sha256~", hash);
            File.AppendAllText(sprite, "changed");
            Assert.IsFalse(Run().results.Single().success);
        }

        [Test]
        public void LegacySpriteKeepsGuidAndIsReusedAcrossImports()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.compressionMode = "Normal";
            var folder = _payload.settings.outputFolder + "/Shared/Sprites";
            Directory.CreateDirectory(folder);
            var bytes = Convert.FromBase64String(FigmaPluginPackageImporterTests.PngBase64);
            var name = "Normal_" + FigmaSharedAssets.Hash(bytes) + ".png";
            string path = folder + "/" + name;
            File.WriteAllBytes(path, bytes);
            new UnitySpriteAssetImporter().ImportSprites(new[] {path}, TextureImporterCompressionMode.None);
            var guid = AssetDatabase.AssetPathToGUID(path);
            Assert.IsNotEmpty(guid);
            foreach (var page in Run().results)
            {
                Assert.IsTrue(page.success, page.error);
                Assert.AreEqual(path, new FigmaImportManifestService().LoadForRebuild(page.manifestPath).Layers.Single().AssetPath);
                Assert.AreEqual(name, FigmaPrefabSync.Read(page.outputFolder).sprites.Single());
            }
            Assert.IsTrue(Run().results.All(item => item.state == "unchanged"));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(path));
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.png").Length);
            Assert.AreEqual("verified", FigmaSharedAudit.Scan(_payload.settings.outputFolder).items.Single().integrity);
        }

        [Test]
        public void ModulesReuseActualSpritesAndNestedPrefabsButKeepIndependentPages()
        {
            string package = SinglePage();
            File.WriteAllText(package, File.ReadAllText(package)
                .Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                .Replace("reference.png", "states/hover.png")
                .Replace("\"layers\":[{", "\"layers\":[{\"ui\":{\"role\":\"Button\",\"shared\":true,\"sourceId\":\"a\",\"stateId\":\"b\",\"stateImage\":\"states/hover.png\"},"));
            string root = _folder + "/FigmaImports";
            Figma2UnityImportPackageResult Import(string module, bool preview = false)
            {
                _payload.settings.outputFolder = root + "/" + module;
                _payload.settings.prefabFolder = _payload.settings.outputFolder + "/Prefabs";
                _payload.settings.dryRun = preview;
                var item = Run().results.Single();
                Assert.IsTrue(item.success, item.error);
                Assert.AreEqual(root + "/Shared", item.sharedFolder);
                return item;
            }
            var planned = Import("A", true);
            Assert.AreEqual(1, planned.newSprites);
            Assert.IsFalse(Directory.Exists(root));
            var first = Import("A");
            Assert.AreEqual(planned.prefabPath, first.prefabPath);
            Assert.AreEqual("UI_Root_1_1.prefab", Path.GetFileName(first.prefabPath));
            var beside = Import("B", true);
            Assert.AreEqual(0, beside.newSprites);
            Assert.AreEqual(1, beside.reusedSprites);
            Assert.IsFalse(Directory.Exists(root + "/B"));
            var second = Import("B");
            Assert.AreNotEqual(first.prefabPath, second.prefabPath);
            var a = Reusable(first.prefabPath).items.Single();
            var b = Reusable(second.prefabPath).items.Single();
            Assert.AreEqual(a.componentPath, b.componentPath);
            StringAssert.IsMatch(@"^Button_[a-f0-9]{16}\.prefab$", Path.GetFileName(a.componentPath));
            Assert.AreEqual(1, Directory.GetFiles(root, "*.png", SearchOption.AllDirectories).Length);
            Assert.AreEqual(3, Directory.GetFiles(root, "*.prefab", SearchOption.AllDirectories).Length);
            var data = new FigmaImportManifestService().LoadForRebuild(second.manifestPath);
            Assert.AreEqual(data.ReferenceAssetPath, data.Layers.Single().StateAssetPath);
            Assert.AreEqual(data.ReferenceAssetPath, data.Layers.Single().AssetPath);
            StringAssert.StartsWith(root + "/Shared/Sprites/", data.ReferenceAssetPath);
            Assert.IsTrue(FigmaPrefabSync.Read(second.outputFolder).commonLibrary);
            Assert.AreEqual("unchanged", Import("B").state);
            var scan = FigmaSharedAudit.Scan(root);
            Assert.IsFalse(scan.incomplete, string.Join(", ", scan.unreadable));
            Assert.AreEqual(4, scan.items.Single(e => e.path == data.ReferenceAssetPath).recordCount);
            Assert.AreEqual(2, FigmaSharedAudit.Scan(root + "/A").total);
            // 单独更新 A 不应改动 B，清理 B 时也不能顺带移走公共资源。
            File.WriteAllText(package, File.ReadAllText(package).Replace("Icon", "Changed"));
            _payload.settings.overwrite = true;
            Assert.AreEqual("modified", Import("A").syncStatus);
            _payload.settings.outputFolder = root + "/B";
            var pages = new[] {second.manifestPath};
            var plan = Cleanup(pages);
            AssertReady(plan, 1);
            Cleanup(pages, version: plan.version);
            Assert.IsTrue(File.Exists(a.componentPath));
            Assert.AreEqual("unchanged", Import("A").state);
            _payload.settings.outputFolder = root;
            AssertReady(Cleanup(), 0);
            Assert.IsFalse(_scene.isDirty);
        }

        [Test]
        public void ModuleAuditProtectsReferenceOnlySpritesAndNeverCleansAcrossRoots()
        {
            var package = SinglePage();
            string root = _folder + "/FigmaImports";
            _payload.settings.outputFolder = root + "/Module";
            _payload.settings.createReference = false;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            string alternate = Convert.ToBase64String(texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            File.WriteAllText(package, FigmaPluginPackageImporterTests.CreatePackageJson(referenceBase64: alternate));
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var path = new FigmaImportManifestService().LoadForRebuild(page.manifestPath).ReferenceAssetPath;
            var reference = FigmaSharedAudit.Scan(root).items.Single(e => e.path == path);
            Assert.AreEqual(0, reference.directCount);
            Assert.AreEqual(2, reference.recordCount);
            Assert.AreEqual("referenced", reference.status);
            string[] selected = {Path.GetFileName(path)};
            Assert.AreEqual(1, Cleanup(names: selected).protectedItems.Count);
            _payload.settings.outputFolder = root;
            AssertReady(Cleanup(), 0);
            File.WriteAllText(page.manifestPath, "{}");
            Assert.IsTrue(FigmaSharedAudit.Scan(root).incomplete);
            Assert.IsNotEmpty(Cleanup().blockers);
            Assert.Throws<InvalidDataException>(() => FigmaSharedAssets.SpritePath(page.outputFolder, "@shared/common/../" + selected[0]));
            Assert.Throws<InvalidDataException>(() => FigmaSharedAssets.SpritePath(_folder + "/Other/doc/id", "@shared/common/" + selected[0]));
        }

        [Test]
        public void LegacyPageStaysLocalAndNewPagesInTheSameBatchUseCommonLibrary()
        {
            string root = _folder + "/FigmaImports";
            string module = root + "/Module";
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.outputFolder = module;
            var packages = _payload.packages;
            _payload.packages = packages.Take(1).ToArray();
            // 用旧格式的本地库构造受保护页面，模拟升级后混合批次。
            var previous = new FigmaImportSettings
            {
                OutputFolder = module, SharedFolder = module + "/Shared", TargetCanvas = _canvas,
                PrefabFolder = _payload.settings.prefabFolder, SavePrefab = true, PrefabOnly = true, ReferenceAlpha = 0
            };
            var importer = new FigmaPluginPackageImporter();
            var progress = new FigmaBridgeBatchImporter();
            var manifest = importer.ImportPackage(packages[0], previous, progress);
            Assert.AreEqual(module + "/Shared", FigmaSharedAssets.ImportFolder(module, "localFile", "1:1"));
            Assert.AreEqual(root + "/Shared", FigmaSharedAssets.ImportFolder(module, "localFile", "1:2"));
            var layer = new FigmaImportManifestService().LoadForRebuild(manifest).Layers.Single();
            StringAssert.StartsWith(module + "/Shared/", layer.AssetPath);
            var built = new FigmaOfflineSceneRebuilder().Rebuild(previous, manifest, progress);
            var legacy = FigmaPathUtility.BuildPrefabAssetPath(previous.PrefabFolder, "Root", "1:1");
            Assert.IsEmpty(AssetDatabase.MoveAsset(built.PrefabPath, legacy));
            previous.OutputFolder = module;
            var info = importer.ReadPackageInfo(packages[0], true, false, previous);
            var saved = new Figma2UnityImportPackageResult
            {
                outputFolder = built.OutputFolder, fileKey = info.FileKey, nodeId = info.SelectedNodeId,
                manifestPath = manifest, prefabPath = legacy
            };
            FigmaPrefabSync.Prepare(saved, info, previous);
            FigmaPrefabSync.Save(saved);
            string guid = AssetDatabase.AssetPathToGUID(legacy);
            File.WriteAllText(packages[0], File.ReadAllText(packages[0]).Replace("Icon", "Updated"));
            _payload.settings.overwrite = true;
            _payload.packages = packages;
            var batch = Run().results;
            foreach (var item in batch) Assert.IsTrue(item.success, item.error);
            Assert.AreEqual("modified", batch[0].syncStatus);
            Assert.AreEqual(legacy, batch[0].prefabPath);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(legacy));
            Assert.AreEqual(module + "/Shared", batch[0].sharedFolder);
            Assert.AreEqual(root + "/Shared", batch[1].sharedFolder);
            Assert.AreEqual(1, batch[1].newSprites);
            Assert.AreEqual(1, batch[2].reusedSprites);
            Assert.IsTrue(Run().results.All(item => item.state == "unchanged"));
            var audit = FigmaSharedAudit.Scan(root);
            Assert.IsFalse(audit.incomplete, string.Join(", ", audit.unreadable));
            Assert.AreEqual(1, audit.duplicateGroups);
            Assert.AreEqual(new FileInfo(layer.AssetPath).Length, audit.duplicateBytes);
            Assert.AreEqual(2, audit.total);
            foreach (var entry in audit.items)
            {
                Assert.AreEqual("referenced", entry.status);
                Assert.AreEqual(audit.items.Single(other => other != entry).path, entry.identicalPaths.Single());
            }
            Assert.AreEqual(1, FigmaSharedAudit.Scan(root, true).total);
            Assert.AreEqual(_folder + "/Other/Shared", FigmaSharedAssets.ImportFolder(_folder + "/Other", "localFile", "1:1"));
        }

        [Test]
        public void CompactKeysPreserveLegacyPathsAndRejectChangedStamps()
        {
            var folder = _folder + "/Shared/Prefabs";
            Directory.CreateDirectory(folder);
            string key = new string('a', 32);
            string collision = key.Substring(0, 16) + new string('b', 16);
            string PathFor(string id) => FigmaSharedAssets.GeneratedPath(folder, "Image", id, "Image_" + id + ".prefab");
            var compact = PathFor(key);
            Assert.AreEqual("Image_" + key.Substring(0, 16) + ".prefab", Path.GetFileName(compact));
            File.WriteAllText(compact, "prefab");
            File.WriteAllText(compact + ".meta", "metadata");
            FigmaSharedAssets.Stamp(compact + ".meta");
            FigmaSharedAssets.Stamp(compact, key);
            Assert.AreEqual(compact, PathFor(key));
            var legacy = folder + "/Image_" + collision + ".prefab";
            Assert.AreEqual(legacy, PathFor(collision));
            File.WriteAllText(legacy, "older");
            FigmaSharedAssets.Stamp(legacy);
            Assert.AreEqual(legacy, PathFor(collision));
            File.WriteAllText(compact + ".sha256~", File.ReadAllText(compact + ".sha256~").Replace(key, collision));
            Assert.Throws<InvalidDataException>(() => PathFor(key));
            FigmaSharedAssets.Stamp(compact, key);
            File.AppendAllText(compact + ".meta", "modified");
            Assert.Throws<InvalidDataException>(() => PathFor(key));
        }

        [Test]
        public void SharedButtonUsesOneNestedPrefabAndReportsState()
        {
            foreach (string path in _payload.packages)
            {
                string json = File.ReadAllText(path)
                    .Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                    .Replace("reference.png", "states/hover.png")
                    .Replace("\"layers\":[{", "\"layers\":[{\"ui\":{\"role\":\"Button\",\"shared\":true,\"sourceId\":\"a\",\"stateId\":\"b\",\"stateImage\":\"states/hover.png\"},");
                File.WriteAllText(path, json);
            }
            _payload.settings.targetCanvasPath = "@prefab-only";
            foreach (var item in Run().results)
            {
                Assert.IsTrue(item.success, item.error);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(item.prefabPath);
                var button = prefab.GetComponentInChildren<Button>();
                Assert.AreEqual(Selectable.Transition.SpriteSwap, button.transition);
                Assert.IsTrue(button.targetGraphic.raycastTarget);
                Assert.IsNotNull(button.spriteState.highlightedSprite);
                Assert.IsTrue(PrefabUtility.IsAnyPrefabInstanceRoot(button.gameObject));
                var report = FigmaPrefabInspection.Execute(JsonUtility.ToJson(item), false);
                StringAssert.Contains("\"spriteStates\":1", report);
                StringAssert.Contains("\"nestedPrefabs\":1", report);
            }
            string folder = _payload.settings.outputFolder;
            Assert.AreEqual(1, Directory.GetFiles(folder + "/Shared/Prefabs", "*.prefab").Length);
            Assert.AreEqual(1, Directory.GetFiles(folder + "/Shared/Sprites", "*.png").Length);
            Assert.AreEqual(0, Directory.GetFiles(folder + "/localFile", "*.png", SearchOption.AllDirectories).Length);
            Assert.IsTrue(AssetDatabase.DeleteAsset(folder + "/localFile/1_1"));
            var data = new FigmaImportManifestService().LoadForRebuild(folder + "/localFile/1_2/manifest.json");
            var second = AssetDatabase.LoadAssetAtPath<GameObject>(
                FigmaPathUtility.BuildPrefabAssetPath(_payload.settings.prefabFolder, "Root", "1:2", true));
            Assert.AreEqual(data.Layers[0].StateAssetPath, AssetDatabase.GetAssetPath(second.GetComponentInChildren<Button>().spriteState.highlightedSprite));
            Assert.IsNotNull(second.GetComponentInChildren<Button>().image.sprite);
            Assert.AreEqual(data.ManifestPath, second.GetComponentInChildren<FigmaLayerBinding>().ManifestPath);
            Assert.Throws<InvalidDataException>(() => FigmaSharedAssets.Resolve(data.OutputFolder, "@shared/../bad.png"));
            Assert.IsFalse(_scene.isDirty);
        }

        [Test]
        public void BuildsGroupedSelectionSliderAndMaskedScrollContent()
        {
            var result = Run().results[0];
            Assert.IsTrue(result.success, result.error);
            var data = new FigmaImportManifestService().LoadForRebuild(result.manifestPath);
            string normal = data.Layers[0].AssetPath;
            string state = data.ReferenceAssetPath;
            var settings = new FigmaImportSettings { TargetCanvas = _canvas };
            var layers = new System.Collections.Generic.List<ImportedLayerInfo>();
            void Add(string id, FigmaLayerUi ui, bool hasState)
            {
                layers.Add(new ImportedLayerInfo { NodeId = id, NodeName = id, NodeType = "FRAME", AssetPath = normal,
                    StateAssetPath = hasState ? state : null, Ui = ui, HasExportBounds = true, ExportBounds = new Rect(0,0,100,200) });
            }
            Add("normal", new FigmaLayerUi { role = "Toggle", group = "choices" }, true);
            Add("selected", new FigmaLayerUi { role = "Toggle", group = "choices", selected = true }, true);
            Add("progress", new FigmaLayerUi { role = "Slider", value = .4f }, true);
            Add("spark", new FigmaLayerUi { role = "Image", followSlider = "progress" }, false);
            Add("body", new FigmaLayerUi { role = "ScrollRect", viewportHeight = 75 }, false);
            var root = new FigmaSceneBuilder().BuildSceneObjects(settings,
                new FigmaNodeInfo { Id = "demo", Name = "UI", AbsoluteBounds = new Rect(0,0,200,300) }, "", layers);
            var options = root.GetComponentsInChildren<Toggle>();
            Assert.AreSame(options[0].group, options[1].group);
            Assert.IsFalse(options[0].isOn);
            Assert.IsTrue(options[1].isOn);
            var swap = options[0].GetComponent<FigmaToggleSprite>();
            Assert.AreEqual(swap.normal, swap.GetComponent<Image>().sprite);
            // 编辑器不执行普通 MonoBehaviour 的启用回调，单独验证显示与组内互斥。
            swap.Apply(true);
            Assert.AreEqual(swap.selected, swap.GetComponent<Image>().sprite);
            options[0].isOn = true;
            Assert.IsFalse(options[1].isOn);
            var progress = root.GetComponentInChildren<Slider>();
            Assert.AreEqual(.4f, progress.value, .001f);
            var spark = progress.handleRect.Find("spark");
            float oldX = spark.position.x;
            progress.value = .8f;
            Assert.Greater(spark.position.x, oldX);
            Assert.AreEqual(.8f, progress.fillRect.GetComponent<Image>().fillAmount, .001f);
            var scroll = root.GetComponentInChildren<ScrollRect>();
            Assert.IsNotNull(scroll.viewport.GetComponent<RectMask2D>());
            Assert.AreEqual(75, scroll.viewport.rect.height);
            Assert.AreEqual(200, scroll.content.rect.height);
            Assert.IsNotNull(scroll.content.GetComponent<Image>().sprite);

            // 分页后仍能追溯控件内部图槽，进度装饰层保留自己的节点身份。
            var path = _folder + "/Mixed.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            var first = Reusable(path, 0, 2);
            Assert.IsTrue(first.hasMore);
            Assert.AreEqual(2, first.nextOffset);
            var last = Reusable(path, first.nextOffset, 3);
            Assert.IsFalse(last.hasMore);
            Assert.AreEqual(5, last.total);
            var indexed = first.items.Concat(last.items).ToDictionary(i => i.nodeId);
            Assert.AreEqual(state, indexed["selected"].sprites.Single(s => s.slot == "selected").path);
            Assert.AreEqual(normal, indexed["selected"].sprites.Single(s => s.slot == "normal").path);
            Assert.AreEqual(state, indexed["progress"].sprites.Single(s => s.slot == "fill").path);
            Assert.AreEqual("content", indexed["body"].sprites.Single().slot);
            Assert.AreEqual("Image", indexed["spark"].role);
        }

        [Test]
        public void VerifiedModeKeepsUnsupportedAndUnknownFontsAsPng()
        {
            var fonts = new FigmaVerifiedFonts(null);
            var style = new FigmaTextStyleInfo { FontFamily = "NoSuchFamily", FontStyleName = "Regular",
                FontSize = 18, Characters = "中文", HasMixedStyles = true };
            Assert.IsNull(fonts.Resolve(style, null, out var reason));
            StringAssert.Contains("mixed", reason);
            style.HasMixedStyles = false;
            Assert.IsNull(fonts.Resolve(style, null, out reason));
            StringAssert.Contains("no matching font", reason);
            AssertNoWrites();
        }

        [Test]
        public void StructuralAuditDistinguishesImportedGlyphTextureFromUnwrittenAssets()
        {
            const string source = "Assets/TextMesh Pro/Fonts/LiberationSans.ttf";
            if (!File.Exists(source)) Assert.Ignore("TMP Essentials not installed.");
            // 只在测试目录内标记对象，不能改变工程字体和现有贴图的保存状态。
            string fontPath = _folder + "/Probe.ttf", texturePath = _folder + "/Texture.asset";
            Assert.IsTrue(AssetDatabase.CopyAsset(source, fontPath));
            var font = AssetDatabase.LoadAssetAtPath<Font>(fontPath);
            var glyphs = font.material.mainTexture as Texture2D;
            Assert.IsTrue(glyphs && AssetDatabase.IsSubAsset(glyphs));
            var texture = new Texture2D(4, 4);
            AssetDatabase.CreateAsset(texture, texturePath);
            EditorUtility.SetDirty(glyphs);
            EditorUtility.SetDirty(texture);
            Assert.IsTrue(EditorUtility.IsDirty(glyphs));

            var result = new FigmaImportCleanup.Result();
            FigmaImportCleanup.CheckEditor(result);
            CollectionAssert.DoesNotContain(result.blockers, "Unsaved asset: " + fontPath);
            CollectionAssert.Contains(result.blockers, "Unsaved asset: " + texturePath);
            Assert.IsTrue(EditorUtility.IsDirty(texture));
            // 只有导入器的字形缓存可忽略，字体对象自身仍受保护。
            EditorUtility.SetDirty(font);
            result = new FigmaImportCleanup.Result();
            FigmaImportCleanup.CheckEditor(result);
            CollectionAssert.Contains(result.blockers, "Unsaved asset: " + fontPath);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DynamicCopyLeavesUnrelatedDirtyAssetAndOriginalFileAlone(bool shared)
        {
            // 使用本地 TMP 示例资源，空工程缺少示例时保留其余测试。
            string template = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF - Fallback.asset";
            var sample = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(template);
            if (!sample || !sample.sourceFontFile) Assert.Ignore("TMP Essentials not installed.");
            // Unity 字形查询可能标记源 TTF 为脏。让本次测试的字形缓存和源文件都随临时目录释放。
            string ttf = AssetDatabase.GetAssetPath(sample.sourceFontFile);
            string local = _folder + "/Sample.ttf", path = _folder + "/Sample.asset";
            Assert.IsTrue(AssetDatabase.CopyAsset(ttf, local));
            File.WriteAllText(path, File.ReadAllText(template).Replace(AssetDatabase.AssetPathToGUID(ttf), AssetDatabase.AssetPathToGUID(local)));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var font = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(path);
            Assert.AreEqual(local, AssetDatabase.GetAssetPath(font.sourceFontFile));
            byte[] original = File.ReadAllBytes(path);
            var mapping = ScriptableObject.CreateInstance<FigmaFontMappingAsset>();
            string unrelated = _folder + "/Unsaved.asset";
            AssetDatabase.CreateAsset(mapping, unrelated);
            byte[] snapshot = File.ReadAllBytes(unrelated);
            mapping.Entries.Add(new FigmaFontMappingAsset.Entry { FigmaFontFamily = "Test", FontAsset = font });
            EditorUtility.SetDirty(mapping);
            string first = _folder + "/FigmaImports/A", second = _folder + "/FigmaImports/B";
            string library = shared ? FigmaSharedAssets.ImportFolder(first, "doc", "1:1") : null;
            var resolver = new FigmaVerifiedFonts(mapping, library);
            var style = new FigmaTextStyleInfo { FontFamily = "Test", FontSize = 20, Characters = "abc" };
            var copyFolder = shared ? library + "/Fonts" : first + "/VerifiedFonts";
            if (shared)
            {
                // 模拟首次生成最后一步无法写入印记，解除阻塞后同一解析器应能重试。
                var candidate = FigmaVerifiedFonts.CopyPath(copyFolder, path, out _);
                Directory.CreateDirectory(candidate + ".sha256~");
                Assert.IsNull(resolver.Resolve(style, first, out var failure), failure);
                Assert.IsFalse(File.Exists(candidate) || File.Exists(candidate + ".meta") || File.Exists(candidate + ".meta.sha256~"));
                Directory.Delete(candidate + ".sha256~");
            }
            var verified = resolver.Resolve(style, first, out var reason);
            Assert.IsNotNull(verified, reason);
            Assert.AreNotSame(font, verified);
            Assert.AreSame(verified, resolver.Resolve(style, first, out reason), reason);
            Assert.IsTrue(verified.HasCharacter((int)'a'));
            var copy = AssetDatabase.GetAssetPath(verified);
            StringAssert.IsMatch(@"^Font_[a-f0-9]{16}\.asset$", Path.GetFileName(copy));
            style.Characters = "d";
            // 另一模块补字后仍指向同一份字体，旧字形保留且来源键不变。
            var other = shared ? FigmaSharedAssets.ImportFolder(second, "doc", "1:2") : null;
            if (shared)
            {
                // 模拟补字已保存但校验文件被占用，检查原始字节、GUID 和旧字形均未丢失。
                var before = FigmaSharedAssets.Digest(copy);
                var guid = AssetDatabase.AssetPathToGUID(copy);
                // 使用真实的单图集容量限制，覆盖 TMP 追加了一部分字形后返回失败的情况。
                if (!verified.isMultiAtlasTexturesEnabled)
                {
                    var count = verified.characterTable.Count;
                    var pixels = FigmaSharedAssets.Hash(verified.atlasTexture.GetRawTextureData());
                    style.Characters = new string(Enumerable.Range(33, 1024).Select(i => (char)i)
                        .Where(c => !char.IsControl(c) && font.sourceFontFile.HasCharacter(c)).ToArray());
                    Assert.IsNull(resolver.Resolve(style, second, out reason), reason);
                    StringAssert.Contains("atlas incomplete", reason);
                    Assert.AreEqual(before, FigmaSharedAssets.Digest(copy));
                    var restored = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(copy);
                    Assert.AreEqual(count, restored.characterTable.Count);
                    Assert.AreEqual(pixels, FigmaSharedAssets.Hash(restored.atlasTexture.GetRawTextureData()));
                    style.Characters = "d";
                }
                using (File.Open(copy + ".sha256~", FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.IsNull(resolver.Resolve(style, second, out reason), reason);
                StringAssert.Contains(".sha256~", reason);
                Assert.AreEqual(before, FigmaSharedAssets.Digest(copy));
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(copy));
                FigmaSharedAssets.VerifyStamp(copy);
                verified = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(copy);
                Assert.IsTrue(verified.HasCharacter((int)'a'));
                Assert.IsFalse(verified.HasCharacter((int)'d'));
            }
            Assert.AreSame(verified, new FigmaVerifiedFonts(mapping, other).Resolve(style, shared ? second : first, out reason), reason);
            Assert.IsTrue(verified.HasCharacter((int)'a') && verified.HasCharacter((int)'d'));
            Assert.AreEqual(copy, FigmaVerifiedFonts.CopyPath(copyFolder, path, out string sourceKey));
            Assert.AreEqual(sourceKey, FigmaSharedAssets.VerifyStamp(copy));
            Assert.AreEqual(1, Directory.GetFiles(_folder + "/FigmaImports", "*.asset", SearchOption.AllDirectories).Length);
            Assert.AreEqual(original, File.ReadAllBytes(path));
            Assert.AreEqual(snapshot, File.ReadAllBytes(unrelated));
            Assert.IsTrue(EditorUtility.IsDirty(mapping));
        }

        [Test]
        public void ProgressDrivesPercentageAndControlsUseStableKeys()
        {
            var fields = _canvas.gameObject.AddComponent<FigmaScreenBindings>();
            var slider = _canvas.gameObject.AddComponent<Slider>();
            // 此处只测绑定，不触发 TMP 默认字体加载和全局字形缓存写入。
            var label = new GameObject("label", typeof(RectTransform));
            label.SetActive(false);
            label.transform.SetParent(_canvas.transform);
            var text = label.AddComponent<TMPro.TextMeshProUGUI>();
            fields.Register("load", slider.gameObject, null);
            fields.Register("percent", label, slider);
            Assert.IsTrue(fields.SetProgress("load", .686f));
            Assert.AreEqual("69%", text.text);
            Assert.IsFalse(fields.SetText("percent", "bad"));
            Assert.AreSame(slider, fields.GetPercentSource("percent"));
            Assert.IsNull(fields.GetPercentSource("load"));
            Assert.IsNull(fields.GetPercentSource("missing"));
            Assert.IsFalse(fields.SetProgress("load", float.NaN));
            Assert.IsTrue(fields.SetProgress("load", 1.2f));
            Assert.AreEqual("100%", text.text);
            Assert.Throws<ArgumentException>(() => fields.Register("load", label, null));
            Assert.IsNull(fields.Get<Button>("load"));
            Assert.IsFalse(fields.SetText("missing", "value"));
        }

        [Test]
        public void IncrementalSyncSkipsTimestampsBacksUpAndRestoresUpdates()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            string path = _payload.packages[0];
            _payload.packages = new[] { path };
            var first = Run().results[0];
            Assert.IsTrue(first.success, first.error);
            Assert.AreEqual("new", first.syncStatus);
            var original = File.ReadAllBytes(first.prefabPath);
            var baseline = File.ReadAllText(first.manifestPath);
            var guid = AssetDatabase.AssetPathToGUID(first.prefabPath);
            File.WriteAllText(path, File.ReadAllText(path).Replace("2026-07-01", "2026-11-02"));
            var repeat = Run().results[0];
            Assert.IsTrue(repeat.success, repeat.error);
            Assert.AreEqual("unchanged", repeat.state);
            Assert.AreEqual(1, repeat.unchangedLayers);
            Assert.AreEqual(baseline, File.ReadAllText(first.manifestPath));
            File.WriteAllText(path, File.ReadAllText(path).Replace("Icon", "Changed"));
            var denied = Run().results[0];
            Assert.IsFalse(denied.success);
            Assert.AreEqual("modified", denied.syncStatus);
            CollectionAssert.Contains(denied.changedLayers, "3:4");
            _payload.settings.overwrite = true;
            _payload.settings.dryRun = true;
            Assert.IsTrue(Run().results[0].success);
            Assert.AreEqual(original, File.ReadAllBytes(first.prefabPath));
            _payload.settings.dryRun = false;
            var update = Run().results[0];
            Assert.IsTrue(update.success, update.error);
            Assert.AreEqual("modified", update.syncStatus);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(update.prefabPath));
            Assert.AreEqual(original, File.ReadAllBytes(update.backupPath + "/" + update.prefabPath));
            Assert.AreEqual("unchanged", Run().results[0].state);
            FigmaPrefabSync.Restore(update);
            Assert.AreEqual(original, File.ReadAllBytes(first.prefabPath));
            Assert.AreEqual(baseline, File.ReadAllText(first.manifestPath));
            Assert.AreEqual("modified", Run().results[0].syncStatus);
        }

        [Test]
        public void ManualChangesOnVersionOneAndMissingBaselinesAreBlocked()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            var initial = Run().results;
            foreach (var item in initial) Assert.IsTrue(item.success, item.error);
            string prefab = initial[0].prefabPath;
            DowngradeBaseline(initial[0]);
            var root = PrefabUtility.LoadPrefabContents(prefab);
            try
            {
                new GameObject("Business", typeof(Button)).transform.SetParent(root.transform, false);
                PrefabUtility.SaveAsPrefabAsset(root, prefab);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            var modified = File.ReadAllBytes(prefab);
            AssetDatabase.DeleteAsset(initial[1].outputFolder + "/sync.json");
            var path = _payload.packages[2];
            File.WriteAllText(path, File.ReadAllText(path).Replace("3:4", "3:9"));
            _payload.settings.overwrite = true;
            var results = Run().results;
            foreach (var item in results)
            {
                Assert.IsFalse(item.success);
                Assert.AreEqual("conflict", item.syncStatus);
            }
            StringAssert.Contains("Manual change", results[0].error);
            StringAssert.Contains("baseline", results[1].error);
            CollectionAssert.Contains(results[2].removedLayers, "3:4");
            Assert.IsTrue(results[2].structureReview.Any(c => c.kind == "removed" && c.node == "node:3:4"));
            CollectionAssert.Contains(results[2].addedLayers, "3:9");
            Assert.AreEqual(modified, File.ReadAllBytes(prefab));
        }

        private static void DowngradeBaseline(Figma2UnityImportPackageResult item)
        {
            var old = FigmaPrefabSync.Read(item.outputFolder);
            old.version = 1;
            old.properties = null;
            old.order = null;
            File.WriteAllText(item.outputFolder + "/sync.json", JsonUtility.ToJson(old));
        }

        private static void EditPage(string path, Action<GameObject> edit)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                edit(root);
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(root, path));
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        private string NestedSource(string name, out string path)
        {
            path = Path.Combine(_source, "change.figdesign.json");
            _payload.packages = new[] { path };
            _payload.settings.targetCanvasPath = "@prefab-only";
            var json = File.ReadAllText(Path.Combine(Path.GetDirectoryName(ContractSample()), name + ".figdesign.json"));
            File.WriteAllText(path, json);
            return json;
        }

        [Test]
        public void NestedSyncMergesOverridesAndProtectsConflictsAndParentChanges()
        {
            var json = NestedSource("nested", out var path);
            var first = Run().results.Single();
            Assert.IsTrue(first.success, first.error);
            Assert.IsTrue(FigmaPrefabSync.Read(first.outputFolder).nested);
            Assert.AreEqual(2, FigmaPrefabSync.Read(first.outputFolder).version);
            FigmaOpacityGroup Load() => AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath)
                .transform.Find("Layers/Left/Inner").GetComponent<FigmaOpacityGroup>();
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Load(), out var guid, out long fileId));
            EditPage(first.prefabPath, root =>
            {
                var inner = root.transform.Find("Layers/Left/Inner");
                inner.GetComponent<CanvasGroup>().alpha = .7f;
                inner.gameObject.AddComponent<LayoutElement>().minWidth = 32;
                inner.Find("Blue").name = "Local";
            });
            var changed = json.Replace("\"SCREEN\"", "\"MULTIPLY\"").Replace("\"Green\"", "\"Updated\"");
            File.WriteAllText(path, changed);
            var bytes = File.ReadAllBytes(first.prefabPath);
            _payload.settings.dryRun = _payload.settings.overwrite = true;
            var preview = Run().results.Single();
            Assert.IsTrue(preview.success, preview.error);
            Assert.AreEqual(bytes, File.ReadAllBytes(first.prefabPath));
            CollectionAssert.Contains(preview.preservedProperties, "group:1:5/opacity");
            CollectionAssert.Contains(preview.preservedProperties, "node:1:7/name");
            _payload.settings.dryRun = false;
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Load(), out var newGuid, out long newId));
            Assert.AreEqual(guid, newGuid);
            Assert.AreEqual(fileId, newId);
            Assert.AreEqual(.7f, Load().GetComponent<CanvasGroup>().alpha);
            Assert.AreEqual(32, Load().GetComponent<LayoutElement>().minWidth);
            Assert.IsNotNull(Load().transform.Find("Local"));
            Assert.IsNotNull(Load().transform.Find("Updated"));
            Assert.AreEqual(FigmaBlendMode.Multiply, Load().BlendMode);
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
            bytes = File.ReadAllBytes(first.prefabPath);
            var baseline = File.ReadAllBytes(first.outputFolder + "/sync.json");
            File.WriteAllText(path, changed.Replace("\"opacity\": 0.5", "\"opacity\": 0.3"));
            var conflict = Run().results.Single();
            Assert.IsFalse(conflict.success);
            CollectionAssert.Contains(conflict.mergeConflicts, "group:1:5/opacity");
            Assert.AreEqual(bytes, File.ReadAllBytes(first.prefabPath));
            Assert.AreEqual(baseline, File.ReadAllBytes(first.outputFolder + "/sync.json"));
            File.WriteAllText(path, changed);
            EditPage(first.prefabPath, root =>
            {
                var left = root.transform.Find("Layers/Left");
                left.Find("Inner/Local").SetParent(left, false);
            });
            var moved = Run().results.Single();
            Assert.IsFalse(moved.success);
            CollectionAssert.Contains(moved.mergeConflicts, "node:1:7/parent");
        }

        // 让 Blue 移出 Inner。第二种输入同时移出 Green，原组消失。
        private static string MoveToLeft(string json, bool both)
        {
            json = json.Replace("\r\n", "\n");
            var ids = both ? new[] { "1:6", "1:7" } : new[] { "1:7" };
            foreach (var id in ids)
            {
                var parent = json.IndexOf("\"parentId\": \"1:5\"", json.IndexOf("\"id\": \"" + id + "\"", StringComparison.Ordinal), StringComparison.Ordinal);
                json = json.Remove(parent, "\"parentId\": \"1:5\"".Length).Insert(parent, "\"parentId\": \"1:3\"");
                var group = json.IndexOf(",\n          \"1:5\"", json.IndexOf("\"nodeId\": \"" + id + "\"", StringComparison.Ordinal), StringComparison.Ordinal);
                json = json.Remove(group, ",\n          \"1:5\"".Length);
            }
            return json;
        }

        private static string StructureApproval(Figma2UnityImportPackageResult item)
        {
            Assert.IsFalse(item.success);
            Assert.IsNotEmpty(item.structureVersion, item.error + " " + string.Join(", ", item.structureReview.Select(r => r.detail)));
            Assert.IsTrue(string.IsNullOrEmpty(item.reorderVersion));
            return item.structureVersion;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StructureMovesExistingLeavesAndPreservesTheirIds(bool both)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            Transform Left() => AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath).transform.Find("Layers/Left");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Left().Find("Inner/Blue"), out var guid, out long id));
            var before = File.ReadAllBytes(page.prefabPath);
            _payload.settings.overwrite = true;
            var moved = MoveToLeft(json, both);
            File.WriteAllText(path, moved);
            var review = Run().results.Single();
            var version = StructureApproval(review);
            Assert.IsTrue(review.structureReview.Any(r => r.node == "node:1:7" && r.kind == "parent" &&
                r.detail.Contains("group:1:5") && r.detail.Contains("group:1:3")));
            _payload.settings.approvedReorder = version;
            Assert.IsFalse(Run().results.Single().success);
            _payload.settings.approvedReorder = null;
            _payload.settings.approvedStructure = version;
            // 同一授权不适用于修改过的包。
            File.WriteAllText(path, moved.Replace("\"Blue\"", "\"Changed\""));
            Assert.IsFalse(Run().results.Single().success);
            File.WriteAllText(path, moved);
            _payload.settings.dryRun = true;
            var dry = Run().results.Single();
            Assert.IsTrue(dry.success, dry.error);
            Assert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
            _payload.settings.dryRun = false;
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            Assert.AreEqual(both, !Left().Find("Inner"));
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Left().Find("Blue"), out var nextGuid, out long nextId));
            Assert.AreEqual(guid, nextGuid);
            Assert.AreEqual(id, nextId);
            Assert.IsFalse(Run().results.Single().success, "审批在基线更新后应失效。");
            _payload.settings.approvedStructure = null;
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
            // 反向同步到原父级，覆盖创建新组接收旧节点的路径。
            File.WriteAllText(path, json);
            _payload.settings.approvedStructure = StructureApproval(Run().results.Single());
            result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Left().Find("Inner/Blue"), out _, out nextId));
            Assert.AreEqual(id, nextId);
        }

        [Test]
        public void StructureRequiresMaskReviewWhenOrderMovesContentOutsideScope()
        {
            var json = NestedSource("gates", out var path);
            var first = Run().results.Single();
            Assert.IsTrue(first.success, first.error);
            // Red 越过同级 Soft 蒙版，不允许低风险的同级重排审批单独放行。
            int Start(string id) => json.LastIndexOf('{', json.IndexOf("\"nodeId\": \"" + id + "\"", StringComparison.Ordinal));
            int mask = Start("1:8"), red = Start("1:9"), next = Start("1:11");
            var swapped = json.Substring(0, mask) + json.Substring(red, next - red) +
                json.Substring(mask, red - mask) + json.Substring(next);
            File.WriteAllText(path, swapped);
            _payload.settings.overwrite = true;
            var preview = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(preview);
            Assert.IsTrue(preview.structureReview.Any(r => r.kind == "maskedBy" && r.node == "node:1:9" &&
                r.detail == "node:1:8 -> None"));
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            var parent = AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath).transform.Find("Layers/Masked");
            Assert.AreEqual("Red", parent.GetChild(0).name);
            Assert.AreEqual("Soft", parent.GetChild(1).name);
        }

        [Test]
        public void StructureRemovesFlatLayerOnlyAfterApprovalAndKeepsSibling()
        {
            var path = SinglePage();
            var original = File.ReadAllText(path);
            var extra = "{\"nodeId\":\"4:5\",\"type\":\"RECTANGLE\",\"nodeName\":\"Extra\",\"image\":\"layers/3_4.png\",\"bounds\":{\"x\":0,\"y\":0,\"width\":12,\"height\":12}}";
            File.WriteAllText(path, original.Replace("\"layers\":[", "\"layers\":[" + extra + ","));
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            Transform Parent() => AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath).transform.Find("Layers");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Parent().GetChild(1), out _, out long id));
            File.WriteAllText(path, original);
            _payload.settings.overwrite = true;
            var review = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(review);
            Assert.AreEqual(2, Parent().childCount);
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            Assert.AreEqual(1, Parent().childCount);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Parent().GetChild(0), out _, out long after));
            Assert.AreEqual(id, after);
        }

        private static Button EventButton(Transform parent, GameObject target)
        {
            var button = new GameObject("Business", typeof(RectTransform), typeof(Button)).GetComponent<Button>();
            button.transform.SetParent(parent, false);
            UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(button.onClick, target.SetActive, false);
            return button;
        }

        [Test]
        public void StructurePreservesSceneInstanceAndLocalCallbacksAcrossMove()
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            GameObject Prefab() => AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath);
            EditPage(page.prefabPath, root =>
            {
                var blue = root.transform.Find("Layers/Left/Inner/Blue");
                blue.gameObject.AddComponent<LayoutElement>().minWidth = 23;
                EventButton(root.transform, blue.gameObject);
            });
            File.WriteAllText(path, MoveToLeft(json, false));
            _payload.settings.overwrite = true;
            var first = Run().results.Single();
            var oldApproval = StructureApproval(first);
            Assert.IsTrue(first.structureReview.Any(r => r.kind == "referenceKept" && r.source == "local" &&
                r.node == "node:1:7" && r.detail.Contains("m_Target")));
            var before = File.ReadAllBytes(page.prefabPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Prefab(), _scene);
            var outside = EventButton(_canvas.transform, instance.transform.Find("Layers/Left/Inner/Blue").gameObject);
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            var sceneBytes = File.ReadAllBytes(_scene.path);
            _payload.settings.approvedStructure = oldApproval;
            var review = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(review);
            Assert.AreNotEqual(oldApproval, review.structureVersion);
            Assert.IsTrue(review.structureReview.Any(r => r.kind == "referenceKept" && r.source == "external" &&
                r.node == "node:1:7"), string.Join("; ",review.structureReview.Select(r => r.detail)));
            Assert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            var moved = Prefab().transform.Find("Layers/Left/Blue");
            Assert.AreEqual(23, moved.GetComponent<LayoutElement>().minWidth);
            Assert.AreEqual(moved.gameObject, Prefab().transform.Find("Business").GetComponent<Button>().onClick.GetPersistentTarget(0));
            Assert.AreEqual(instance.transform.Find("Layers/Left/Blue").gameObject, outside.onClick.GetPersistentTarget(0));
            Assert.AreEqual(sceneBytes, File.ReadAllBytes(_scene.path));
            Assert.IsFalse(_scene.isDirty);
        }

#if UNITY_2021_2_OR_NEWER
        [Test]
        public void StructureIndexIgnoresDamagedHintsAndChangedAssets()
        {
            string path = _folder + "/Unlinked.txt", moved = _folder + "/Moved.txt";
            File.WriteAllText(path, "first");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.IsEmpty(AssetDatabase.GetDependencies(path, false));
            var paths = new[] { path };
            var hints = new FigmaDependencyHints(paths, null);
            Assert.IsFalse(hints.TryReuse(path, out var token));
            Assert.IsNotEmpty(token);
            hints.Record(token);
            var data = hints.Encode();
            StringAssert.DoesNotContain(path, data);
            StringAssert.DoesNotContain(AssetDatabase.AssetPathToGUID(path), data);
            Assert.IsTrue(new FigmaDependencyHints(paths, data).TryReuse(path, out _));
            foreach (var damaged in new[] { "", data.Substring(1), data + "x", data.Substring(0, data.Length - 1) })
                Assert.IsFalse(new FigmaDependencyHints(paths, damaged).TryReuse(path, out _));

            // 对恢复的 Prefab、已移动和内容已变的文件，原有的空依赖结论不能复用。
            var page = Run().results.First();
            var changed = new FigmaDependencyHints(new[] { path, page.prefabPath }, data);
            Assert.IsFalse(changed.TryReuse(path, out _));
            Assert.IsFalse(changed.TryReuse(page.prefabPath, out var prefabToken));
            Assert.IsNull(prefabToken);
            Assert.IsEmpty(AssetDatabase.MoveAsset(path, moved));
            Assert.IsFalse(new FigmaDependencyHints(paths, data).TryReuse(moved, out _));
            Assert.IsEmpty(AssetDatabase.MoveAsset(moved, path));
            File.WriteAllText(path, "second");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.IsFalse(new FigmaDependencyHints(paths, data).TryReuse(path, out _));
        }
#endif

        [Test]
        public void StructureIndexMatchesDirectQueriesAndRefreshesOnAssetChanges()
        {
            NestedSource("nested", out _);
            var page = Run().results.Single();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath);
            var wrapper = Wrap(prefab, "Wrapped");
            var host = Wrap(wrapper, "Host");
            string a = AssetDatabase.GetAssetPath(wrapper), b = AssetDatabase.GetAssetPath(host);
            var fixture = ScriptableObject.CreateInstance<FigmaReferenceFixture>();
            fixture.target = prefab;
            string path = _folder + "/Widget.asset", moved = _folder + "/Relocated.asset";

            // 同一批次至少覆盖普通资产、Prefab 嵌套以及新增和移除依赖。
            var original = FigmaHostIndex.Rebuild();
            CollectionAssert.Contains(original[page.prefabPath], a);
            CollectionAssert.Contains(original[a], b);
#if UNITY_2021_2_OR_NEWER
            Assert.AreSame(original, FigmaHostIndex.Dependents());
#endif
            AssetDatabase.CreateAsset(fixture, path);
            var added = FigmaHostIndex.Dependents();
            CollectionAssert.Contains(added[page.prefabPath], path);
            CollectionAssert.DoesNotContain(original[page.prefabPath], path);
#if UNITY_2021_2_OR_NEWER
            fixture.target = wrapper;
            EditorUtility.SetDirty(fixture);
            AssetDatabase.SaveAssetIfDirty(fixture);
            var replaced = FigmaHostIndex.Dependents();
            CollectionAssert.Contains(replaced[a], path);
            CollectionAssert.DoesNotContain(replaced[page.prefabPath], path);
            Assert.IsEmpty(AssetDatabase.MoveAsset(path, moved));
            var relocated = FigmaHostIndex.Dependents();
            CollectionAssert.Contains(relocated[a], moved);
            CollectionAssert.DoesNotContain(relocated[a], path);
            Assert.IsTrue(AssetDatabase.DeleteAsset(moved));
            CollectionAssert.DoesNotContain(FigmaHostIndex.Dependents()[a], moved);
#endif
        }

        [Test]
        public void StructureIndexAlwaysRechecksDependenciesBeforeSaving()
        {
            string json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            File.WriteAllText(path, MoveToLeft(json, true));
            _payload.settings.overwrite = true;
            var preview = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(preview);
            _payload.settings.dryRun = true;
            // JSON 响应没有内部合并计划，这里直接保留预检对象以模拟批准后、真正保存前的改动。
            var settings = Figma2UnityBridgeClient.PrepareImportSettings(_payload.settings);
            var ready = FigmaBridgeBatchImporter.Run(_payload.packages, settings, true, _payload.jobId).results.Single();
            Assert.IsTrue(ready.success, ready.error);
            Assert.NotNull(ready.merge);
            var before = File.ReadAllBytes(page.prefabPath);
            var fixture = ScriptableObject.CreateInstance<FigmaReferenceFixture>();
            fixture.target = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath)
                .transform.Find("Layers/Left/Inner").gameObject;
            AssetDatabase.CreateAsset(fixture, _folder + "/Late.asset");
            Assert.Throws<InvalidDataException>(() => ready.merge.VerifyUnchanged(true));
            _payload.settings.dryRun = false;
            var rejected = Run().results.Single();
            Assert.IsFalse(rejected.success);
            Assert.IsTrue(rejected.structureReview.Any(r => r.kind == "referenceBlocked"));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
        }

        [Test]
        public void StructureKeepsCrossAssetComponentAndDeletesOnlyVerifiedGroup()
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success,page.error);
            Transform Left() => AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath).transform.Find("Layers/Left");
            EditPage(page.prefabPath, root => EventButton(root.transform, root.transform.Find("Layers/Left/Inner/Blue").gameObject));
            var data = ScriptableObject.CreateInstance<FigmaReferenceFixture>();
            data.target = Left().Find("Inner/Blue").gameObject;
            data.view = data.target.GetComponent<Image>();
            var assetPath = _folder + "/Business.asset";
            AssetDatabase.CreateAsset(data,assetPath);
            File.WriteAllText(path, MoveToLeft(json, true));
            _payload.settings.overwrite = true;
            var result = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(result);
            Assert.IsTrue(result.structureReview.Any(r => r.kind == "referenceKept" && r.node == "node:1:7" &&
                r.detail.Contains(assetPath)));
#if UNITY_2021_2_OR_NEWER
            data.revision++;
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
#else
            var additional = ScriptableObject.CreateInstance<FigmaReferenceFixture>();
            additional.target = data.target;
            AssetDatabase.CreateAsset(additional, _folder + "/Additional.asset");
#endif
            var changed = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(changed);
            Assert.AreNotEqual(result.structureVersion,changed.structureVersion);
            var bytes = File.ReadAllBytes(assetPath);
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success,saved.error);
            Assert.IsNull(Left().Find("Inner"));
            Assert.AreEqual(bytes,File.ReadAllBytes(assetPath));
            Assert.AreEqual(Left().Find("Blue").gameObject,data.target);
            Assert.AreEqual(Left().Find("Blue").GetComponent<Image>(),data.view);
            _payload.settings.approvedStructure = null;
            Assert.AreEqual("unchanged",Run().results.Single().syncStatus);
        }

        [Test]
        public void StructureRetainsBoundButtonWithPersistentListenerWhenSiblingRetires()
        {
            var path = SinglePage();
            var package = File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                .Replace("\"layers\":[{", "\"layers\":[{\"ui\":{\"role\":\"Button\",\"bindingKey\":\"open\"},");
            var extra = "{\"nodeId\":\"4:5\",\"type\":\"RECTANGLE\",\"nodeName\":\"Extra\",\"image\":\"layers/3_4.png\",\"bounds\":{\"x\":0,\"y\":0,\"width\":12,\"height\":12}}";
            File.WriteAllText(path, package.Replace("\"layers\":[", "\"layers\":[" + extra + ","));
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            EditPage(page.prefabPath, root =>
            {
                var button = root.GetComponent<FigmaScreenBindings>().Get<Button>("open");
                var target = new GameObject("Business", typeof(RectTransform));
                target.transform.SetParent(button.transform, false);
                UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(button.onClick,target.SetActive,false);
            });
            _payload.settings.overwrite = true;
            File.WriteAllText(path, package);
            _payload.settings.approvedStructure = StructureApproval(Run().results.Single());
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success,saved.error);
            var bound = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath).GetComponent<FigmaScreenBindings>().Get<Button>("open");
            Assert.AreEqual(bound.transform.Find("Business").gameObject,bound.onClick.GetPersistentTarget(0));
            Assert.AreEqual("SetActive",bound.onClick.GetPersistentMethodName(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StructureDoesNotAdoptLocalChangesAfterUnrelatedUpdate(bool legacy)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success,page.error);
            if (legacy)
            {
                var old = FigmaPrefabSync.Read(page.outputFolder);
                old.memberHashes = null;
                File.WriteAllText(page.outputFolder + "/sync.json",JsonUtility.ToJson(old));
            }
            EditPage(page.prefabPath,root =>
            {
                if (legacy) EventButton(root.transform,root.transform.Find("Layers/Left/Inner/Blue").gameObject);
                else root.transform.Find("Layers/Left/Inner").gameObject.SetActive(false);
            });
            _payload.settings.overwrite = true;
            var updated = json.Replace("\"Blue\"","\"Azure\"");
            File.WriteAllText(path,updated);
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success,saved.error);
            File.WriteAllText(path,MoveToLeft(updated,true));
            var rejected = Run().results.Single();
            Assert.IsFalse(rejected.success);
            Assert.IsTrue(string.IsNullOrEmpty(rejected.structureVersion));
            Assert.IsTrue(rejected.structureReview.Any(r => r.kind == "protected" && r.detail.Contains("group:1:5")));
        }

        private GameObject Wrap(GameObject source, string name, int instances = 1)
        {
            var host = new GameObject(name);
            try
            {
                for (int i = 0; i < instances; i++)
                {
                    var nested = (GameObject)PrefabUtility.InstantiatePrefab(source,_scene);
                    nested.transform.SetParent(host.transform,false);
                }
                return PrefabUtility.SaveAsPrefabAsset(host,_folder + "/" + name + ".prefab");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

#if UNITY_2021_2_OR_NEWER
        // 仅使用支持单资产保存的测试环境，避免为制作动画样本保存用户的其他修改。
        // 曲线落盘后再挂到播放器，确保检查的是重新加载后的实际控制器与片段。
        private AnimationClip Animate(GameObject owner, string binding, bool reference = false, bool legacy = false)
        {
            var clip = new AnimationClip { legacy = legacy };
            if (reference)
                AnimationUtility.SetObjectReferenceCurve(clip, EditorCurveBinding.PPtrCurve(binding, typeof(Image), "m_Sprite"),
                    new[] { new ObjectReferenceKeyframe { time = 0, value = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd") } });
            else clip.SetCurve(binding, typeof(RectTransform), "m_AnchoredPosition.x", AnimationCurve.Linear(0, 0, 1, 80));
            AssetDatabase.CreateAsset(clip, _folder + "/Motion.anim");
            if (legacy)
            {
                var player = owner.AddComponent<Animation>();
                player.AddClip(clip, "Motion");
                player.clip = clip;
            }
            else
            {
                var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(
                    _folder + "/Motion.controller", clip);
                owner.AddComponent<Animator>().runtimeAnimatorController = controller;
                AssetDatabase.SaveAssetIfDirty(controller);
            }
            return clip;
        }

        [TestCase("move")]
        [TestCase("rename")]
        [TestCase("ancestor")]
        [TestCase("duplicate")]
        [TestCase("legacy")]
        [TestCase("sprite")]
        [TestCase("outer")]
        public void AnimationProtectsTargetPathsBeforeWriting(string change)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            string owner = page.prefabPath;
            if (change == "outer")
            {
                var first = Wrap(AssetDatabase.LoadAssetAtPath<GameObject>(owner), "InnerHost");
                owner = AssetDatabase.GetAssetPath(Wrap(first, "OuterHost"));
            }
            EditPage(owner, root =>
            {
                var source = change == "outer" ? root.transform.GetChild(0).GetChild(0) : root.transform;
                var target = source.Find("Layers/Left/Inner/Blue");
                Animate(root, AnimationUtility.CalculateTransformPath(target, root.transform), change == "sprite", change == "legacy");
            });
            var before = File.ReadAllBytes(page.prefabPath);
            _payload.settings.overwrite = true;
            string update = change == "rename" ? json.Replace("\"Blue\"", "\"Cyan\"") :
                change == "ancestor" ? json.Replace("\"Inner\"", "\"Changed\"") :
                change == "duplicate" ? json.Replace("\"Green\"", "\"Blue\"") : MoveToLeft(json, false);
            File.WriteAllText(path, update);
            var result = Run().results.Single();
            Assert.IsFalse(result.success, change);
            Assert.IsTrue(string.IsNullOrEmpty(result.structureVersion));
            Assert.IsTrue(result.structureReview.Any(r => r.kind == "animationBlocked" && r.detail.Contains("Inner/Blue")),
                result.error + " " + string.Join(", ", result.structureReview.Select(r => r.detail)));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
        }

        [Test]
        public void AnimationChecksNewAndSavedScenePlayersOnRename()
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath), _scene);
            instance.transform.SetParent(_canvas.transform, false);
            Animate(_canvas.gameObject, AnimationUtility.CalculateTransformPath(
                instance.transform.Find("Layers/Left/Inner/Blue"), _canvas.transform));
            _payload.settings.overwrite = true;
            File.WriteAllText(path, json.Replace("\"Blue\"", "\"Cyan\""));
            var dirty = Run().results.Single();
            Assert.IsFalse(dirty.success);
            Assert.IsTrue(dirty.structureReview.Any(r => r.kind == "animationBlocked"), dirty.error);
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            var saved = Run().results.Single();
            Assert.IsFalse(saved.success);
            Assert.IsTrue(saved.structureReview.Any(r => r.kind == "animationBlocked" && r.detail.Contains("Inner/Blue")), saved.error);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnimationKeepsRelativePathAndInvalidatesStaleApproval(bool onMovedNode)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            string binding = onMovedNode ? "" : "Layers/Left/Inner/Green";
            AnimationClip clip = null;
            EditPage(page.prefabPath, root => clip = Animate(onMovedNode ?
                root.transform.Find("Layers/Left/Inner/Blue").gameObject : root, binding));
            File.WriteAllText(path, MoveToLeft(json, false));
            _payload.settings.overwrite = true;
            var initial = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(initial);
            Assert.IsTrue(initial.structureReview.Any(r => r.kind == "animationKept"));
            clip.SetCurve(binding, typeof(RectTransform), "m_AnchoredPosition.x", AnimationCurve.Linear(0, 0, 1, 120));
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            var stale = Run().results.Single();
            Assert.AreNotEqual(_payload.settings.approvedStructure, StructureApproval(stale));
            _payload.settings.approvedStructure = stale.structureVersion;
            var result = Run().results.Single();
            Assert.IsTrue(result.success, result.error);
            var rootObject = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath);
            var player = rootObject.GetComponentInChildren<Animator>(true);
            Assert.AreEqual(onMovedNode ? rootObject.transform.Find("Layers/Left/Blue") : rootObject.transform, player.transform);
            Assert.AreEqual(clip, player.runtimeAnimatorController.animationClips.Single());
        }
#endif

#if FIGMA_TIMELINE && UNITY_2021_2_OR_NEWER
        // 不在测试程序集上强制引用 Timeline，安装包的工程才创建真实轨道和 Director。
        private AnimationClip BindTimeline(GameObject owner, Animator target, string binding, string mode)
        {
            var type = Type.GetType("UnityEngine.Timeline.TimelineAsset, Unity.Timeline", true);
            var anim = type.Assembly.GetType("UnityEngine.Timeline.AnimationTrack", true);
            var make = type.GetMethods().Single(m => m.Name == "CreateTrack" && !m.IsGenericMethod && m.GetParameters().Length == 3);
            var timeline = ScriptableObject.CreateInstance(type);
            AssetDatabase.CreateAsset(timeline, _folder + "/Sequence.playable");
            var track = (UnityEngine.Object)make.Invoke(timeline, new object[] { anim, null, "Motion" });
            var source = mode == "override" ?
                (UnityEngine.Object)make.Invoke(timeline, new object[] { anim, track, "Override" }) : track;
            AnimationClip clip;
            if (mode == "infinite")
            {
                anim.GetMethod("CreateInfiniteClip").Invoke(source, new object[] { "Infinite" });
                clip = (AnimationClip)anim.GetProperty("infiniteClip").GetValue(source);
            }
            else
            {
                clip = new AnimationClip();
                AssetDatabase.CreateAsset(clip, _folder + "/Position.anim");
            }
            clip.SetCurve(binding, typeof(RectTransform), "m_AnchoredPosition.x", AnimationCurve.Linear(0, 0, 1, 80));
            if (mode != "infinite")
                anim.GetMethods().Single(m => m.Name == "CreateClip" && !m.IsGenericMethod && m.GetParameters().Length == 1 &&
                    m.GetParameters()[0].ParameterType == typeof(AnimationClip)).Invoke(source, new object[] { clip });
            EditorUtility.SetDirty(clip);
            EditorUtility.SetDirty(source);
            EditorUtility.SetDirty(track);
            EditorUtility.SetDirty(timeline);
            AssetDatabase.SaveAssetIfDirty(clip);
            AssetDatabase.SaveAssetIfDirty(timeline);
            var director = owner.AddComponent<UnityEngine.Playables.PlayableDirector>();
            director.playableAsset = (UnityEngine.Playables.PlayableAsset)timeline;
            director.SetGenericBinding(track, target);
            return clip;
        }

        [TestCase("clip")]
        [TestCase("infinite")]
        [TestCase("override")]
        [TestCase("prefab")]
        public void TimelineChecksBoundAnimatorFromSceneAndPrefab(string mode)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            const string binding = "Layers/Left/Inner/Blue";
            if (mode == "prefab")
            {
                EditPage(page.prefabPath, root => BindTimeline(root, root.AddComponent<Animator>(), binding, mode));
            }
            else
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath), _scene);
                BindTimeline(_canvas.gameObject, instance.AddComponent<Animator>(), binding, mode);
                Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            }
            var before = File.ReadAllBytes(page.prefabPath);
            _payload.settings.overwrite = true;
            File.WriteAllText(path, MoveToLeft(json, false));
            var review = Run().results.Single();
            Assert.IsTrue(review.structureReview.Any(c => c.kind == "timelineBlocked" && c.detail.Contains(binding)),
                review.error + " " + string.Join(", ", review.structureReview.Select(r => r.detail)));
            Assert.IsFalse(review.success);
            Assert.IsTrue(string.IsNullOrEmpty(review.structureVersion));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TimelineProtectsExposedReferenceOnRemovedGroup(bool removed)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath), _scene);
            BindTimeline(_canvas.gameObject, instance.AddComponent<Animator>(), "Layers/Left", "clip");
            var director = _canvas.GetComponent<UnityEngine.Playables.PlayableDirector>();
            var target = instance.transform.Find(removed ? "Layers/Left/Inner" : "Layers/Left/Inner/Blue").gameObject;
            var key = new PropertyName("Widget");
            director.SetReferenceValue(key, target);
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            _payload.settings.overwrite = true;
            File.WriteAllText(path, MoveToLeft(json, true));
            var review = Run().results.Single();
            string kind = removed ? "timelineBlocked" : "timelineKept";
            Assert.IsTrue(review.structureReview.Any(c => c.kind == kind && c.detail.Contains("Exposed")),
                review.error + " " + string.Join(", ", review.structureReview.Select(r => r.detail)));
            if (removed)
            {
                Assert.IsTrue(string.IsNullOrEmpty(review.structureVersion));
                return;
            }
            _payload.settings.approvedStructure = StructureApproval(review);
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            Assert.AreEqual(instance.transform.Find("Layers/Left/Blue").gameObject, director.GetReferenceValue(key, out bool valid));
            Assert.IsTrue(valid);
        }

        [Test]
        public void TimelineKeepsBindingsAndRejectsStaleClip()
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath), _scene);
            const string binding = "Layers/Left/Inner/Green";
            var clip = BindTimeline(_canvas.gameObject, instance.AddComponent<Animator>(), binding, "clip");
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            var sceneBytes = File.ReadAllBytes(_scene.path);
            File.WriteAllText(path, MoveToLeft(json, false));
            _payload.settings.overwrite = true;
            var review = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(review);
            Assert.IsTrue(review.structureReview.Any(c => c.kind == "timelineKept" && c.detail.Contains(binding)));
            clip.SetCurve(binding, typeof(RectTransform), "m_AnchoredPosition.x", AnimationCurve.Linear(0, 0, 1, 140));
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            var stale = Run().results.Single();
            Assert.AreNotEqual(_payload.settings.approvedStructure, StructureApproval(stale));
            _payload.settings.approvedStructure = stale.structureVersion;
            var applied = Run().results.Single();
            Assert.IsTrue(applied.success, applied.error);
            CollectionAssert.AreEqual(sceneBytes, File.ReadAllBytes(_scene.path));
            var director = _canvas.GetComponent<UnityEngine.Playables.PlayableDirector>();
            var output = director.playableAsset.outputs.Single();
            Assert.AreEqual(instance.GetComponent<Animator>(), director.GetGenericBinding(output.sourceObject));
        }
#endif

        [TestCase(false)]
        [TestCase(true)]
        public void StructureResolvesRepeatedInstancesAcrossNestedHosts(bool targetsRemoval)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success,page.error);
            var first = Wrap(AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath),"Wrapper",2);
            var outer = Wrap(first,"Outer");
            var sceneRoot = (GameObject)PrefabUtility.InstantiatePrefab(outer,_scene);
            // 两个同名实例共用源页面。回调必须仍指向第二个实例，不能只按源键定位。
            var second = sceneRoot.transform.GetChild(0).GetChild(1);
            var inner = second.Find("Layers/Left/Inner");
            var target = targetsRemoval ? inner : inner.Find("Blue");
            var callback = EventButton(_canvas.transform,target.gameObject);
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            var sceneBytes = File.ReadAllBytes(_scene.path);
            var hostBytes = File.ReadAllBytes(_folder + "/Outer.prefab");
            var pageBytes = File.ReadAllBytes(page.prefabPath);
            _payload.settings.overwrite = true;
            File.WriteAllText(path,MoveToLeft(json,true));
            var review = Run().results.Single();
            var details = string.Join(" / ", review.structureReview.Select(r => r.kind + " " + r.node + " " + r.detail));
            Assert.IsFalse(review.success);
            if (targetsRemoval)
            {
                Assert.IsTrue(string.IsNullOrEmpty(review.structureVersion),details);
                Assert.IsTrue(review.structureReview.Any(r => r.kind == "referenceBlocked" &&
                    r.node == "group:1:5" && r.detail.Contains("Outer.prefab")),details);
                Assert.AreEqual(pageBytes,File.ReadAllBytes(page.prefabPath));
            }
            else
            {
                Assert.IsTrue(review.structureReview.Any(r => r.kind == "referenceKept" &&
                    r.node == "node:1:7" && r.detail.Contains("Outer.prefab")),details);
                _payload.settings.approvedStructure = StructureApproval(review);
                var saved = Run().results.Single();
                Assert.IsTrue(saved.success,saved.error);
                Assert.AreEqual(sceneRoot.transform.GetChild(0).GetChild(1).Find("Layers/Left/Blue").gameObject,
                    callback.onClick.GetPersistentTarget(0));
            }
            Assert.AreEqual(sceneBytes,File.ReadAllBytes(_scene.path));
            Assert.AreEqual(hostBytes,File.ReadAllBytes(_folder + "/Outer.prefab"));
        }

        [Test]
        public void StructureRechecksOuterAssetAndProtectsNestedOverrides()
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            var wrapper = Wrap(AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath),"Wrapper");
            var host = Wrap(wrapper,"Host");
            var data = ScriptableObject.CreateInstance<FigmaReferenceFixture>();
            var inner = host.transform.GetChild(0).GetChild(0).Find("Layers/Left/Inner");
            data.view = inner.Find("Blue").GetComponent<Image>();
            AssetDatabase.CreateAsset(data,_folder + "/Indirect.asset");
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            File.WriteAllText(path,MoveToLeft(json,true));
            _payload.settings.overwrite = true;
            var reviewed = Run().results.Single();
            _payload.settings.approvedStructure = StructureApproval(reviewed);
            Assert.IsTrue(reviewed.structureReview.Any(r => r.node == "node:1:7" && r.detail.Contains("Indirect.asset")));
            var bytes = File.ReadAllBytes(page.prefabPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(host,_scene);
            var group = instance.transform.GetChild(0).GetChild(0).Find("Layers/Left/Inner").GetComponent<CanvasGroup>();
            group.alpha = .123f;
            PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            var blocked = Run().results.Single();
            Assert.IsFalse(blocked.success);
            Assert.IsTrue(blocked.structureReview.Any(r => r.kind == "referenceBlocked" && r.node == "group:1:5"),
                string.Join(" / ",blocked.structureReview.Select(r => r.detail)));
            Assert.IsTrue(string.IsNullOrEmpty(blocked.structureVersion));
            Assert.AreEqual(bytes,File.ReadAllBytes(page.prefabPath));
        }

        [TestCase("event")]
        [TestCase("scene")]
        [TestCase("asset")]
        [TestCase("prefab")]
        [TestCase("edited")]
        [TestCase("child")]
        public void StructureBlocksReferencesAndEditsOnRemovedObjects(string kind)
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success,page.error);
            Transform Inner(GameObject go) => go.transform.Find("Layers/Left/Inner");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath);
            if (kind == "asset")
            {
                var data = ScriptableObject.CreateInstance<FigmaReferenceFixture>();
                data.view = Inner(prefab).GetComponent<FigmaOpacityGroup>();
                AssetDatabase.CreateAsset(data,_folder + "/Business.asset");
            }
            else if (kind == "scene")
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab,_scene);
                EventButton(_canvas.transform,Inner(instance).gameObject);
                Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            }
            else if (kind == "prefab")
            {
                var button = EventButton(_canvas.transform,Inner(prefab).gameObject);
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(button.gameObject,_folder + "/Host.prefab"));
                UnityEngine.Object.DestroyImmediate(button.gameObject);
                Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            }
            else EditPage(page.prefabPath,root =>
            {
                if (kind == "event") EventButton(root.transform,Inner(root).gameObject);
                else if (kind == "child") new GameObject("Business").transform.SetParent(Inner(root),false);
                else Inner(root).gameObject.SetActive(false);
            });
            var before = File.ReadAllBytes(page.prefabPath);
            var baseline = File.ReadAllBytes(page.outputFolder + "/sync.json");
            File.WriteAllText(path,MoveToLeft(json,true));
            _payload.settings.overwrite = true;
            var blocked = Run().results.Single();
            var detail = string.Join(" / ",blocked.structureReview.Select(r => r.detail));
            Assert.IsFalse(blocked.success,detail);
            Assert.IsTrue(string.IsNullOrEmpty(blocked.structureVersion),detail);
            if (kind == "child" || kind == "edited")
                Assert.IsTrue(blocked.structureReview.Any(r => r.kind == "protected"),detail);
            else Assert.IsTrue(blocked.structureReview.Any(r => r.kind == "referenceBlocked" && r.node == "group:1:5"),detail);
            Assert.AreEqual(before,File.ReadAllBytes(page.prefabPath));
            Assert.AreEqual(baseline,File.ReadAllBytes(page.outputFolder + "/sync.json"));
        }

        [Test]
        public void NestedSyncAddsSubtreeInSiblingOrderAndKeepsPreviousObjects()
        {
            var json = NestedSource("nested", out var path);
            var first = Run().results.Single();
            Assert.IsTrue(first.success, first.error);
            // 在左组红色切图之后、原有内组之前插入一个子组，复用已有图片。
            var nodes = "{\"id\":\"1:20\",\"name\":\"Extra\",\"type\":\"GROUP\",\"parentId\":\"1:3\",\"opacity\":0.6,\"visible\":true}," +
                "{\"id\":\"1:21\",\"name\":\"Child\",\"type\":\"RECTANGLE\",\"parentId\":\"1:20\",\"visible\":true},";
            var newLayer = "{\"nodeId\":\"1:21\",\"nodeName\":\"Child\",\"type\":\"RECTANGLE\",\"image\":\"layers/6.png\"," +
                "\"bounds\":{\"x\":12,\"y\":12,\"width\":32,\"height\":32},\"compositePath\":[\"1:3\",\"1:20\"]},";
            var added = json.Insert(json.LastIndexOf('{', json.IndexOf("\"id\": \"1:5\"", StringComparison.Ordinal)), nodes);
            added = added.Insert(added.LastIndexOf('{', added.IndexOf("\"nodeId\": \"1:6\"", StringComparison.Ordinal)), newLayer);
            File.WriteAllText(path, added);
            _payload.settings.overwrite = true;
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            var left = AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath).transform.Find("Layers/Left");
            Assert.AreEqual(3, left.childCount);
            Assert.AreEqual("Extra", left.GetChild(1).name);
            Assert.AreEqual("1:20", left.GetChild(1).GetComponent<FigmaOpacityGroup>().SourceId);
            Assert.AreEqual("1:21", left.GetChild(1).GetChild(0).GetComponent<FigmaLayerBinding>().NodeId);
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
            File.WriteAllText(path, json);
            var removed = Run().results.Single();
            Assert.IsFalse(removed.success);
            CollectionAssert.Contains(removed.removedLayers, "1:21");
            _payload.settings.approvedStructure = StructureApproval(removed);
            var deleted = Run().results.Single();
            Assert.IsTrue(deleted.success, deleted.error);
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath).transform.Find("Layers/Left/Extra"));
            _payload.settings.approvedStructure = null;
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
        }

        [Test]
        public void NestedSyncUpgradesVerifiedLegacyGroupsWithoutNames()
        {
            var json = NestedSource("nested", out var path);
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            // 模拟 F5 的实际落盘格式。每个组都没有 ID，两个同名组必须由子图父链区分。
            EditPage(page.prefabPath, root =>
            {
                foreach (var group in root.GetComponentsInChildren<FigmaOpacityGroup>())
                {
                    if (string.IsNullOrEmpty(group.SourceId)) continue;
                    group.SourceId = "";
                    group.name = "Legacy";
                }
            });
            var record = FigmaPrefabSync.Read(page.outputFolder);
            record.files.Single(f => f.id == page.prefabPath).hash = FigmaSharedAssets.Digest(page.prefabPath);
            record.version = 1;
            record.properties = null;
            record.order = null;
            File.WriteAllText(page.outputFolder + "/sync.json", JsonUtility.ToJson(record));
            File.WriteAllText(path, json.Replace("\"SCREEN\"", "\"OVERLAY\""));
            _payload.settings.overwrite = true;
            var saved = Run().results.Single();
            Assert.IsTrue(saved.success, saved.error);
            Assert.AreEqual(2, FigmaPrefabSync.Read(saved.outputFolder).version);
            var rootObject = AssetDatabase.LoadAssetAtPath<GameObject>(saved.prefabPath);
            Assert.AreEqual("1:5", rootObject.transform.Find("Layers/Left/Inner").GetComponent<FigmaOpacityGroup>().SourceId);
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
        }

        [Test]
        public void NestedSyncUpdatesGlassMetadataAndMaskModeButRejectsMaskRemoval()
        {
            if (!FigmaLayerEffect.SupportsBackdrop) Assert.Ignore("需要动态模糊支持。");
            var json = NestedSource("gates", out var path).Replace("\"image\": \"layers/5.png\"",
                "\"image\":\"layers/5.png\",\"backdrop\":\"separate\",\"backgroundBlur\":{\"radius\":8,\"coverageAlpha\":0.5}");
            _payload.settings.backgroundBlurMode = "Dynamic";
            File.WriteAllText(path, json);
            var first = Run().results.Single();
            Assert.IsTrue(first.success, first.error);
            Assert.AreEqual(2, FigmaPrefabSync.Read(first.outputFolder).version);
            var changed = json.Replace("\"radius\":8", "\"radius\":16").Replace("\"LUMINANCE\"", "\"ALPHA\"");
            File.WriteAllText(path, changed);
            _payload.settings.overwrite = true;
            var update = Run().results.Single();
            Assert.IsTrue(update.success, update.error);
            var layers = AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath).transform.Find("Layers");
            var glass = layers.Find("Pass/Inner/Multiply");
            Assert.AreEqual(16f, glass.GetComponent<FigmaLayerEffect>().BlurRadius);
            Assert.AreEqual(16f, glass.GetComponent<FigmaLayerBinding>().BlurInfo.radius);
            Assert.AreEqual(FigmaMaskMode.Alpha, layers.Find("Masked/Light/Grey").GetComponent<FigmaOpacitySource>().MaskMode);
            // 改为普通切图会影响后续所有同级层，预检必须阻止。
            var bytes = File.ReadAllBytes(first.prefabPath);
            File.WriteAllText(path, changed.Replace("\"isMask\": true", "\"isMask\": false")
                .Replace("\"maskType\": \"ALPHA\"", "\"unused\": \"ALPHA\""));
            var removal = Run().results.Single();
            Assert.IsFalse(removal.success);
            CollectionAssert.Contains(removal.mergeConflicts, "node:1:11/maskType");
            Assert.AreEqual(bytes, File.ReadAllBytes(first.prefabPath));
            Assert.IsTrue(removal.structureReview.Any(r => r.kind == "maskedBy" && r.node == "node:1:12" &&
                r.detail.Contains("node:1:11")));
            _payload.settings.approvedStructure = StructureApproval(removal);
            var applied = Run().results.Single();
            Assert.IsTrue(applied.success, applied.error);
            FigmaMaskMode Channel() => AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath)
                .transform.Find("Layers/Masked/Light/Grey").GetComponent<FigmaOpacitySource>().MaskMode;
            Assert.AreEqual(FigmaMaskMode.None, Channel());
            _payload.settings.approvedStructure = null;
            File.WriteAllText(path, changed);
            _payload.settings.approvedStructure = StructureApproval(Run().results.Single());
            applied = Run().results.Single();
            Assert.IsTrue(applied.success, applied.error);
            Assert.AreEqual(FigmaMaskMode.Alpha, Channel());
        }

        private string SinglePage()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            string path = _payload.packages[0];
            _payload.packages = new[] { path };
            return path;
        }

        [Test]
        public void MergeKeepsBusinessObjectsEventsLocalIdsAndIndependentOverrides()
        {
            var path = SinglePage();
            var package = File.ReadAllText(path).Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                .Replace("\"layers\":[{", "\"layers\":[{\"ui\":{\"role\":\"Button\",\"bindingKey\":\"open\"},");
            File.WriteAllText(path, package);
            var first = Run().results[0];
            Assert.IsTrue(first.success, first.error);
            Assert.AreEqual(2, FigmaPrefabSync.Read(first.outputFolder).version);
            EditPage(first.prefabPath, root =>
            {
                var button = root.GetComponent<FigmaScreenBindings>().Get<Button>("open");
                var child = new GameObject("Business", typeof(RectTransform), typeof(CanvasGroup));
                child.transform.SetParent(button.transform, false);
                button.gameObject.AddComponent<LayoutElement>().minWidth = 27;
                button.image.color = Color.green;
                button.interactable = false;
                button.name = "ProjectButton";
                UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(button.onClick, child.SetActive, false);
            });
            Button Load() => AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath).GetComponent<FigmaScreenBindings>().Get<Button>("open");
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Load(), out var guid, out long fileId));
            var original = File.ReadAllBytes(first.prefabPath);
            var skip = Run().results[0];
            Assert.AreEqual("unchanged", skip.state, skip.error);
            Assert.IsTrue(skip.localPrefabChanges);
            var moved = package.Replace("\"x\":-30", "\"x\":-15");
            File.WriteAllText(path, moved);
            _payload.settings.overwrite = _payload.settings.dryRun = true;
            var preview = Run().results[0];
            Assert.IsTrue(preview.success, preview.error);
            CollectionAssert.Contains(preview.preservedProperties, "node:3:4/name");
            CollectionAssert.Contains(preview.mergedProperties, "node:3:4/x");
            CollectionAssert.AreEqual(original, File.ReadAllBytes(first.prefabPath));
            Assert.IsFalse(_scene.isDirty);
            _payload.settings.dryRun = false;
            var result = Run().results[0];
            Assert.IsTrue(result.success, result.error);
            CollectionAssert.AreEquivalent(preview.mergedProperties, result.mergedProperties);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(result.backupPath + "/" + first.prefabPath));
            var saved = Load();
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(saved, out var savedGuid, out long savedId));
            Assert.AreEqual(guid, savedGuid);
            Assert.AreEqual(fileId, savedId);
            Assert.AreEqual(-15f, ((RectTransform)saved.transform).anchoredPosition.x);
            Assert.AreEqual("ProjectButton", saved.name);
            Assert.AreEqual(Color.green, saved.image.color);
            Assert.IsFalse(saved.interactable);
            Assert.AreEqual(27, saved.GetComponent<LayoutElement>().minWidth);
            Assert.AreEqual("SetActive", saved.onClick.GetPersistentMethodName(0));
            Assert.AreSame(saved.transform.Find("Business").gameObject, saved.onClick.GetPersistentTarget(0));
            Assert.AreEqual("unchanged", Run().results[0].state);

            // 下次设计也改名时，不能把刚保留的业务名称当成上次设计。
            var before = File.ReadAllBytes(first.prefabPath);
            File.WriteAllText(path, moved.Replace("Icon", "DesignButton"));
            var conflict = Run().results[0];
            Assert.AreEqual("conflict", conflict.syncStatus);
            CollectionAssert.Contains(conflict.mergeConflicts, "node:3:4/name");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(first.prefabPath));
        }

        [Test]
        public void CollidingEditsBlockWholeBatchAndConvergingEditsSucceed()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            var initial = Run().results;
            foreach (var item in initial) Assert.IsTrue(item.success, item.error);
            EditPage(initial[1].prefabPath, root => root.GetComponentInChildren<FigmaLayerBinding>().name = "Local");
            var before = initial.Select(r => File.ReadAllBytes(r.prefabPath)).ToArray();
            foreach (var path in _payload.packages)
                File.WriteAllText(path, File.ReadAllText(path).Replace("Icon", "Incoming"));
            _payload.settings.overwrite = true;
            var blocked = Run().results;
            Assert.AreEqual("skipped", blocked[0].state);
            Assert.AreEqual("conflict", blocked[1].syncStatus);
            Assert.AreEqual("skipped", blocked[2].state);
            for (int i = 0; i < 3; i++)
            {
                CollectionAssert.AreEqual(before[i], File.ReadAllBytes(initial[i].prefabPath));
                Assert.IsTrue(string.IsNullOrEmpty(blocked[i].backupPath));
            }
            string second = _payload.packages[1];
            File.WriteAllText(second, File.ReadAllText(second).Replace("Incoming", "Local"));
            foreach (var result in Run().results) Assert.IsTrue(result.success, result.error);
        }

        [Test]
        public void CleanLegacyPageUpgradesAndInsertsStandaloneLayerWithoutReplacingBusinessChildren()
        {
            string path = SinglePage();
            var page = Run().results[0];
            Assert.IsTrue(page.success, page.error);
            DowngradeBaseline(page);
            _payload.settings.overwrite = true;
            File.WriteAllText(path, File.ReadAllText(path).Replace("Icon", "Renamed"));
            var upgrade = Run().results[0];
            Assert.IsTrue(upgrade.success, upgrade.error);
            Assert.AreEqual(1, upgrade.baselineVersion);
            Assert.AreEqual(2, FigmaPrefabSync.Read(page.outputFolder).version);
            EditPage(page.prefabPath, root => new GameObject("Extra", typeof(RectTransform)).transform.SetParent(root.transform.Find("Layers"), false));
            var source = File.ReadAllText(path);
            var added = "{\"nodeId\":\"4:5\",\"type\":\"RECTANGLE\",\"nodeName\":\"New\",\"image\":\"layers/3_4.png\",\"bounds\":{\"x\":0,\"y\":0,\"width\":12,\"height\":12}},";
            File.WriteAllText(path, source.Replace("\"layers\":[", "\"layers\":[" + added));
            var updated = Run().results[0];
            Assert.IsTrue(updated.success, updated.error);
            CollectionAssert.Contains(updated.addedLayers, "4:5");
            var layers = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath).transform.Find("Layers");
            Assert.IsNotNull(layers.Find("Extra"));
            Assert.Less(layers.Find("New").GetSiblingIndex(), layers.Find("Renamed").GetSiblingIndex());
            Assert.AreEqual("unchanged", Run().results[0].state);
        }

        [Test]
        public void ReviewedReorderKeepsUserSlotsAndRejectsChangedSource()
        {
            var path = SinglePage();
            var original = File.ReadAllText(path);
            var added = "{\"nodeId\":\"4:5\",\"type\":\"RECTANGLE\",\"nodeName\":\"New\",\"image\":\"layers/3_4.png\",\"bounds\":{\"x\":0,\"y\":0,\"width\":12,\"height\":12}}";
            File.WriteAllText(path, original.Replace("\"layers\":[", "\"layers\":[" + added + ","));
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            EditPage(page.prefabPath, root =>
            {
                var parent = root.transform.Find("Layers");
                var extra = new GameObject("User", typeof(RectTransform), typeof(Button));
                extra.transform.SetParent(parent,false);
                extra.transform.SetSiblingIndex(1);
                UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(extra.GetComponent<Button>().onClick,
                    parent.GetChild(0).gameObject.SetActive,false);
            });
            var next = original.Replace("}]},\"assets\"", "}," + added + "]},\"assets\"");
            File.WriteAllText(path, next);
            _payload.settings.overwrite = true;
            _payload.settings.dryRun = true;
            var preview = Run().results.Single();
            Assert.IsFalse(preview.success);
            Assert.IsNotEmpty(preview.reorderVersion);
            _payload.settings.approvedReorder = preview.reorderVersion;
            Assert.IsTrue(Run().results.Single().success);
            var before = File.ReadAllBytes(page.prefabPath);
            File.WriteAllText(path, next.Replace("Icon","Other"));
            _payload.settings.dryRun = false;
            Assert.IsFalse(Run().results.Single().success);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
            File.WriteAllText(path,next);
            var updated = Run().results.Single();
            Assert.IsTrue(updated.success,updated.error);
            var layers = AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath).transform.Find("Layers");
            Assert.AreEqual("Icon",layers.GetChild(0).name);
            Assert.AreEqual("User",layers.GetChild(1).name);
            Assert.AreSame(layers.GetChild(2).gameObject,layers.GetChild(1).GetComponent<Button>().onClick.GetPersistentTarget(0));
            _payload.settings.approvedReorder = null;
            Assert.AreEqual("unchanged",Run().results.Single().state);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ReorderedLayersIdentifySideAndPositionsWithoutWriting(bool local)
        {
            var path = SinglePage();
            var original = File.ReadAllText(path);
            var extra = "{\"nodeId\":\"4:5\",\"type\":\"RECTANGLE\",\"nodeName\":\"New\",\"image\":\"layers/3_4.png\",\"bounds\":{\"x\":0,\"y\":0,\"width\":12,\"height\":12}}";
            File.WriteAllText(path, original.Replace("\"layers\":[", "\"layers\":[" + extra + ","));
            var page = Run().results[0];
            Assert.IsTrue(page.success, page.error);
            if (local)
                EditPage(page.prefabPath, root => root.transform.Find("Layers").GetChild(0).SetAsLastSibling());
            else
                File.WriteAllText(path, original.Replace("}]},\"assets\"", "}," + extra + "]},\"assets\""));
            _payload.settings.overwrite = true;
            var before = File.ReadAllBytes(page.prefabPath);
            var result = Run().results[0];
            Assert.IsFalse(result.success);
            var positions = result.structureReview.Where(c => c.kind == "reordered").ToArray();
            Assert.AreEqual(2, positions.Length, result.error);
            Assert.IsTrue(positions.All(c => c.source == (local ? "local" : "design")));
            Assert.IsTrue(positions.Any(c => c.before == 0 && c.after == 1 && c.node == "node:4:5"));
            Assert.AreEqual(before, File.ReadAllBytes(page.prefabPath));
        }

        [Test]
        public void MissingGeneratedNodeIsNotRecoveredOverLocalChanges()
        {
            SinglePage();
            var first = Run().results[0];
            EditPage(first.prefabPath, root => UnityEngine.Object.DestroyImmediate(root.GetComponentInChildren<FigmaLayerBinding>().gameObject));
            var result = Run().results[0];
            Assert.AreEqual("conflict", result.syncStatus);
            CollectionAssert.Contains(result.mergeConflicts, "@root/order");
            Assert.IsTrue(result.structureReview.Any(c => c.kind == "missingLocal" && c.node == "node:3:4"));
        }

        [Test]
        public void StateChangesCreateIndependentVersionsAndManualChangesBlockUpdates()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            _payload.settings.createReference = false;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            var alternate = Convert.ToBase64String(texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            string Rule(string json) => json.Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                .Replace("reference.png", "states/hover.png")
                .Replace("\"layers\":[{", "\"layers\":[{\"ui\":{\"bindingKey\":\"open\",\"role\":\"Button\",\"shared\":true,\"sourceId\":\"a\",\"stateId\":\"b\",\"stateImage\":\"states/hover.png\"},");
            string path = _payload.packages[0];
            File.WriteAllText(path, Rule(File.ReadAllText(path)));
            _payload.packages = new[] { path };
            var first = Run().results[0];
            Assert.IsTrue(first.success, first.error);
            var old = AssetDatabase.LoadAssetAtPath<GameObject>(first.prefabPath).GetComponent<FigmaScreenBindings>();
            string nested = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(old.Get<Button>("open").gameObject);
            Assert.IsNotEmpty(nested);
            string before = AssetDatabase.GetAssetPath(old.Get<Button>("open").spriteState.highlightedSprite);
            var bytes = File.ReadAllBytes(before);
            EditPage(first.prefabPath, page =>
            {
                var btn = page.GetComponentInChildren<Button>();
                UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(btn.onClick, page.SetActive, false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(btn);
            });
            string modified = Rule(FigmaPluginPackageImporterTests.CreatePackageJson(referenceBase64: alternate)).Replace("1:2", "1:1");
            File.WriteAllText(path, modified);
            _payload.settings.overwrite = true;
            var updated = Run().results[0];
            Assert.IsTrue(updated.success, updated.error);
            CollectionAssert.Contains(updated.changedLayers, "3:4");
            Assert.AreEqual(2, Directory.GetFiles(_payload.settings.outputFolder + "/Shared/Prefabs", "*.prefab").Length);
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(updated.prefabPath);
            Assert.AreEqual(nested, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root.GetComponentInChildren<Button>().gameObject));
            StringAssert.Contains(nested, File.ReadAllText(updated.diagnosticReportPath));
            Assert.AreSame(root, root.GetComponentInChildren<Button>().onClick.GetPersistentTarget(0));
            Assert.AreNotEqual(before, AssetDatabase.GetAssetPath(root.GetComponentInChildren<Button>().spriteState.highlightedSprite));
            Assert.AreEqual(bytes, File.ReadAllBytes(before));
            Assert.AreEqual("unchanged", Run().results[0].state);
            // 即使新页面覆盖状态图，原始嵌套控件仍依赖旧图。
            var buttonLayer = Reusable(updated.prefabPath).items.Single();
            Assert.AreEqual("Button", buttonLayer.role);
            Assert.AreEqual(nested, buttonLayer.componentPath);
            Assert.AreEqual(before, buttonLayer.componentSprites.Single(s => s.slot == "highlighted").path);
            Assert.AreEqual(AssetDatabase.GetAssetPath(root.GetComponentInChildren<Button>().spriteState.highlightedSprite),
                buttonLayer.sprites.Single(s => s.slot == "highlighted").path);
            var audit = FigmaSharedAudit.Scan(_payload.settings.outputFolder);
            var oldSprite = audit.items.Single(i => i.path == before);
            Assert.AreEqual("referenced", oldSprite.status);
            CollectionAssert.Contains(oldSprite.direct, nested);
            Assert.IsTrue(oldSprite.indirect.Contains(first.prefabPath) || oldSprite.direct.Contains(first.prefabPath));
            File.AppendAllText(before + ".meta", "\n");
            var conflict = Run().results[0];
            Assert.IsFalse(conflict.success);
            Assert.AreEqual("conflict", conflict.syncStatus);
        }

        [Test]
        public void AuditSeparatesRecordReferencesFromUnreferencedAndUnknownAssets()
        {
            SinglePage();
            var page = Run().results[0];
            Assert.IsTrue(page.success, page.error);
            var folder = _payload.settings.outputFolder;
            FigmaSharedAudit.Entry[] Scan() => FigmaSharedAudit.Scan(folder).items.ToArray();
            var items = Scan();
            Assert.IsTrue(items.Any(i => i.records.Contains(page.manifestPath) && i.records.Contains(page.outputFolder + "/sync.json")));
            var sprite = items.First(i => i.path.EndsWith(".png"));
            Assert.AreEqual("verified", sprite.integrity);
            Assert.AreEqual("referenced", sprite.status);
            // 保存一个独立的无引用版本，验证损坏清单不能产生可回收结论。
            var orphan = folder + "/Shared/Prefabs/Unused.prefab";
            Directory.CreateDirectory(Path.GetDirectoryName(orphan));
            File.Copy(page.prefabPath, orphan);
            FigmaSharedAssets.Stamp(orphan);
            AssetDatabase.ImportAsset(orphan);
            Assert.AreEqual("review", Scan().Single(i => i.path == orphan).status);
            File.WriteAllText(page.manifestPath, "{}");
            var broken = FigmaSharedAudit.Scan(folder);
            Assert.IsTrue(broken.incomplete);
            CollectionAssert.Contains(broken.unreadable, page.manifestPath);
            Assert.AreEqual("unknown", broken.items.Single(i => i.path == orphan).status);
            File.Delete(orphan + ".sha256~");
            Assert.AreEqual("modifiedOrUnverified", Scan().Single(i => i.path == orphan).integrity);
            Assert.IsTrue(File.Exists(orphan));
        }

        private FigmaImportCleanup.Result Cleanup(string[] manifests = null, string[] names = null, string version = null)
        {
            var request = new FigmaImportCleanup.Request
            {
                projectPath = Directory.GetParent(Application.dataPath).FullName,
                outputFolder = _payload.settings.outputFolder, manifestPaths = manifests, assetNames = names,
                version = version, apply = version != null
            };
            return JsonUtility.FromJson<FigmaImportCleanup.Result>(FigmaImportCleanup.Execute(JsonUtility.ToJson(request)));
        }

        private static void AssertReady(FigmaImportCleanup.Result plan, int count)
        {
            Assert.AreEqual(0, plan.blockers.Count, string.Join(", ", plan.blockers));
            Assert.AreEqual(count, plan.candidates.Count, string.Join(", ", plan.protectedItems));
            Assert.IsTrue(plan.dryRun);
            if (count == 0) return;
            Assert.AreEqual(64, plan.version.Length);
            Assert.Greater(plan.bytes, 0);
            Assert.IsTrue(plan.candidates.SelectMany(c => c.files).All(File.Exists));
        }

        [Test]
        public void CleanupQuarantinesOnlySelectedPagesThenRetiredSpritesAndPreservesGuids()
        {
            _payload.settings.targetCanvasPath = "@prefab-only";
            var pages = Run().results;
            Assert.IsTrue(pages.All(i => i.success));
            var names = FigmaPrefabSync.Read(pages[0].outputFolder).sprites.ToArray();
            var sprite = _payload.settings.outputFolder + "/Shared/Sprites/" + names.Single();
            var original = AssetDatabase.AssetPathToGUID(sprite);
            AssertReady(Cleanup(), 0);
            var first = new[] {pages[0].manifestPath};
            var plan = Cleanup(first);
            AssertReady(plan, 1);
            Assert.Throws<InvalidOperationException>(() => Cleanup(first, version: new string('0', 64)));
            Assert.Throws<InvalidOperationException>(() => Cleanup(new[] {pages[1].manifestPath}, version: plan.version));
            Assert.Throws<ArgumentException>(() => Cleanup(version: plan.version));
            var removed = Cleanup(first, version: plan.version);
            Assert.IsTrue(removed.applied);
            Assert.IsFalse(File.Exists(pages[0].prefabPath));
            Assert.IsTrue(File.Exists(pages[1].prefabPath));
            Assert.IsTrue(File.Exists(sprite));
            AssertReady(Cleanup(), 0);
            var remaining = pages.Skip(1).Select(i => i.manifestPath).ToArray();
            var next = Cleanup(remaining);
            AssertReady(next, 2);
            Cleanup(remaining, version: next.version);
            var orphan = Cleanup();
            AssertReady(orphan, 1);
            Assert.AreEqual(names.Single(), orphan.candidates.Single().target);
            var cleaned = Cleanup(names: names, version: orphan.version);
            Assert.IsFalse(File.Exists(sprite));
            Assert.Throws<InvalidOperationException>(() => Cleanup(names: names, version: orphan.version));
            // 用返回的目录恢复原始相对路径，验证 Prefab、引用和同步基线仍然匹配。
            foreach (var backup in new[] {cleaned, removed})
            foreach (var file in backup.candidates.SelectMany(c => c.files))
            {
                Assert.IsFalse(File.Exists(file));
                File.Copy(backup.backupPath + "/" + file, file);
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Assert.AreEqual(original, AssetDatabase.AssetPathToGUID(sprite));
            _payload.packages = _payload.packages.Take(1).ToArray();
            Assert.AreEqual("unchanged", Run().results.Single().state);
        }

        [Test]
        public void CleanupSeparatesUnreferencedNestedControlsFromTheirSprites()
        {
            var source = SinglePage();
            File.WriteAllText(source, File.ReadAllText(source)
                .Replace("\"manifest\":{", "\"manifest\":{\"recipeVersion\":1,")
                .Replace("\"layers\":[{", "\"layers\":[{\"ui\":{\"role\":\"Image\",\"shared\":true,\"sourceId\":\"img\"},"));
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var selected = new[] {page.manifestPath};
            var plan = Cleanup(selected);
            AssertReady(plan, 1);
            Cleanup(selected, version: plan.version);
            // 嵌套组件本身仍引用图片，必须等组件移出后重新审计才会列出切图。
            var controls = Cleanup();
            AssertReady(controls, 1);
            var component = controls.candidates.Single();
            StringAssert.EndsWith(".prefab", component.target);
            var names = new[] {component.target};
            Cleanup(names: names, version: controls.version);
            var sprites = Cleanup();
            AssertReady(sprites, 1);
            StringAssert.EndsWith(".png", sprites.candidates.Single().target);
        }

        [Test]
        public void CleanupRollsBackIfAFileIsLockedDuringTheMove()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) Assert.Ignore("Windows 文件共享锁测试。");
            SinglePage();
            var page = Run().results.Single();
            var selected = new[] {page.manifestPath};
            var plan = Cleanup(selected);
            AssertReady(plan, 1);
            var files = plan.candidates.Single().files;
            var hashes = files.Select(FigmaSharedAssets.Digest).ToArray();
            // 文件仍可读取核验，但是不能被移动。前面已经隔离的文件必须完整还原。
            using (File.Open(page.manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<IOException>(() => Cleanup(selected, version: plan.version));
            CollectionAssert.AreEqual(hashes, files.Select(FigmaSharedAssets.Digest).ToArray());
            Assert.AreEqual("unchanged", Run().results.Single().state);
        }

        [Test]
        public void CleanupRejectsDirtySceneAndNewSavedReferenceSincePreview()
        {
            SinglePage();
            var page = Run().results.Single();
            var targets = new[] { page.manifestPath };
            var plan = Cleanup(targets);
            AssertReady(plan, 1);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(page.prefabPath), _scene);
            EditorSceneManager.MarkSceneDirty(_scene);
            Assert.IsNotEmpty(Cleanup(targets).blockers);
            Assert.Throws<InvalidOperationException>(() => Cleanup(targets, version: plan.version));
            Assert.IsTrue(EditorSceneManager.SaveScene(_scene));
            Assert.IsNotEmpty(Cleanup(targets).protectedItems);
            Assert.Throws<InvalidOperationException>(() => Cleanup(targets, version: plan.version));
            Assert.IsTrue(instance && File.Exists(page.prefabPath));
        }

        [Test]
        public void CleanupProtectsDetachedBindingsAndKeepsManuallyExtractedControls()
        {
            SinglePage();
            var page = Run().results.Single();
            var targets = new[] {page.manifestPath};
            var plan = Cleanup(targets);
            AssertReady(plan, 1);
            var copy = _payload.settings.outputFolder + "/Shared/Prefabs/Composite_" + new string('a', 64) + ".prefab";
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            File.Copy(page.prefabPath, copy);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Assert.IsFalse(AssetDatabase.GetDependencies(copy).Contains(page.prefabPath));
            StringAssert.Contains(copy, Cleanup(targets).protectedItems.Single());
            AssertReady(Cleanup(), 0);
            Assert.Throws<InvalidOperationException>(() => Cleanup(targets, version: plan.version));
            Assert.IsTrue(File.Exists(copy));
        }

        [Test]
        public void CleanupRejectsUnknownTargetsEditsAndIncompleteRecords()
        {
            SinglePage();
            var page = Run().results.Single();
            var targets = new[] { page.manifestPath };
            var plan = Cleanup(targets);
            AssertReady(plan, 1);
            Assert.Throws<ArgumentException>(() => Cleanup(names: new[] { "../outside.png" }));
            Assert.Throws<ArgumentException>(() => Cleanup(names: new[] { "User.prefab" }));
            Assert.Throws<ArgumentException>(() => Cleanup(new[] { "Assets/Other/a/b/manifest.json" }));
            Assert.Throws<ArgumentException>(() => Cleanup(targets, new[] { "u_0123456789abcdef.png" }));
            Assert.Throws<ArgumentException>(() => FigmaImportCleanup.Execute("{}"));
            File.WriteAllText(page.outputFolder + "/Local.txt", "mine");
            Assert.IsNotEmpty(Cleanup(targets).protectedItems);
            File.Delete(page.outputFolder + "/Local.txt");
            EditPage(page.prefabPath, root => root.SetActive(false));
            Assert.Throws<InvalidOperationException>(() => Cleanup(targets, version: plan.version));
            Assert.IsNotEmpty(Cleanup(targets).protectedItems);
            File.WriteAllText(page.outputFolder + "/sync.json", "{}");
            Assert.IsNotEmpty(Cleanup().blockers);
            Assert.IsTrue(File.Exists(page.prefabPath));
        }

        [Test]
        public void CleanupRejectsChangedSpriteAndProtectsManifestOnlyReference()
        {
            SinglePage();
            var page = Run().results.Single();
            var root = _payload.settings.outputFolder;
            var shared = root + "/Shared";
            var bytes = Convert.FromBase64String(FigmaPluginPackageImporterTests.PngBase64);
            var token = FigmaSharedAssets.Store(shared, TextureImporterCompressionMode.Normal, bytes);
            var name = token.Substring(FigmaSharedAssets.Prefix.Length);
            var path = shared + "/Sprites/" + name;
            new UnitySpriteAssetImporter().ImportSprites(new[] {path}, TextureImporterCompressionMode.Normal);
            var plan = Cleanup();
            AssertReady(plan, 1);
            File.AppendAllText(path + ".meta", "\n");
            Assert.IsNotEmpty(Cleanup(names: new[] {name}).protectedItems);
            Assert.Throws<InvalidOperationException>(() => Cleanup(names: new[] {name}, version: plan.version));
            Assert.IsTrue(File.Exists(path));
            File.WriteAllText(page.manifestPath, "{\"selectedNodeId\":\"1:1\",\"referenceImage\":\"" + token + "\",\"layers\":[]}");
            var audit = FigmaSharedAudit.Scan(root);
            CollectionAssert.Contains(audit.items.Single(e => e.path == path).records, page.manifestPath);
            Assert.IsNotEmpty(Cleanup().blockers);
        }

        [Test]
        public void DesignRenamesKeepOldPathGuidAndCleanupIdentity()
        {
            var package = SinglePage();
            var first = Run().results.Single();
            Assert.IsTrue(first.success, first.error);
            var guid = AssetDatabase.AssetPathToGUID(first.prefabPath);
            var initial = File.ReadAllText(package);
            // 旧基线没有首次命名字段，第一次改名时从原清单恢复。
            var baseline = FigmaPrefabSync.Read(first.outputFolder);
            baseline.prefabSourceName = "";
            File.WriteAllText(first.outputFolder + "/sync.json", JsonUtility.ToJson(baseline));
            _payload.settings.overwrite = true;
            foreach (var name in new[] { "Renamed", "Final" })
            {
                File.WriteAllText(package, initial.Replace("Root", name));
                _payload.settings.dryRun = true;
                var dry = Run().results.Single();
                Assert.IsTrue(dry.success, dry.error);
                Assert.AreEqual(first.prefabPath, dry.prefabPath);
                _payload.settings.dryRun = false;
                var changed = Run().results.Single();
                Assert.IsTrue(changed.success, changed.error);
                Assert.AreEqual("modified", changed.syncStatus);
                Assert.AreEqual(first.prefabPath, changed.prefabPath);
                Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(first.prefabPath));
                Assert.AreEqual(name, FigmaBridgeBatchImporter.ListImported(_payload.settings.outputFolder).items.Single().selectedNodeName);
                Assert.AreEqual("unchanged", Run().results.Single().state);
            }
            AssertReady(Cleanup(new[] { first.manifestPath }), 1);
            var occupied = FigmaPathUtility.BuildPrefabAssetPath(_payload.settings.prefabFolder, "Taken", first.nodeId, true);
            Assert.IsTrue(AssetDatabase.CopyAsset(first.prefabPath, occupied));
            File.WriteAllText(package, initial.Replace("Root", "Taken"));
            _payload.settings.dryRun = true;
            Assert.AreEqual("conflict", Run().results.Single().syncStatus);
            _payload.settings.prefabFolder = _folder + "/Other";
            Assert.AreEqual("conflict", Run().results.Single().syncStatus);
        }

        [Test]
        public void ReferenceOnlySupportsDiagnosticsPreviewAndCleanupWithoutSelfComparison()
        {
            var package = SinglePage();
            var json = File.ReadAllText(package);
            int start = json.IndexOf("\"layers\":[", StringComparison.Ordinal) + "\"layers\":[".Length;
            File.WriteAllText(package, json.Remove(start, json.IndexOf(']', start) - start));
            _payload.settings.referenceAlpha = 1;
            var first = Run().results.Single();
            Assert.IsTrue(first.success, first.error);
            Assert.AreEqual(0, first.layerCount);
            var request = "{\"prefabPath\":\"" + first.prefabPath + "\"}";
            foreach (bool render in new[] { false, true })
            {
                var result = JsonUtility.FromJson<FigmaPrefabInspection.Result>(FigmaPrefabInspection.Execute(request, render));
                Assert.IsTrue(result.referenceOnly);
                Assert.IsFalse(result.referenceDisabled);
                Assert.AreEqual(first.manifestPath, result.manifestPath);
                Assert.IsTrue(File.Exists(result.diagnosticReportPath));
                if (render)
                {
                    Assert.IsTrue(File.Exists(result.path));
                    File.Delete(result.path);
                }
            }
            Assert.AreEqual("unchanged", Run().results.Single().state);
            AssertReady(Cleanup(new[] { first.manifestPath }), 1);
            // 无基线的普通副本不能借用相同的参考图片确认归属。
            var duplicate = _folder + "/Duplicate.prefab";
            Assert.IsTrue(AssetDatabase.CopyAsset(first.prefabPath, duplicate));
            Assert.Throws<InvalidOperationException>(() => FigmaPrefabInspection.LoadDesign(duplicate, out _));
        }

        [Test]
        public void ManualAndRestImportsCannotReplaceManagedOutputs()
        {
            string package = SinglePage();
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var settings = new FigmaImportSettings
            {
                FileKey = page.fileKey, TargetCanvas = _canvas, OutputFolder = _payload.settings.outputFolder,
                OverwriteExisting = true
            };
            var progress = new FigmaBridgeBatchImporter();
            var manifest = FigmaSharedAssets.Digest(page.manifestPath);
            var prefab = FigmaSharedAssets.Digest(page.prefabPath);
            var data = new FigmaImportManifestService().LoadForRebuild(page.manifestPath);
            Assert.Throws<InvalidOperationException>(() => new FigmaPluginPackageImporter().ImportPackage(package, settings, progress));
            // 即使没勾选覆盖，重建也会写回原诊断。
            settings.OverwriteExisting = false;
            Assert.Throws<InvalidOperationException>(() => new FigmaOfflineSceneRebuilder().Rebuild(settings, page.manifestPath, progress));
            settings.OverwriteExisting = true;
            var rest = new FigmaImportOrchestrator(new FigmaApiClient("", false));
            var failure = Assert.Throws<InvalidOperationException>(() => rest.ImportAsync(settings, data.RootNode,
                progress, System.Threading.CancellationToken.None).GetAwaiter().GetResult());
            StringAssert.Contains("AI Bridge", failure.Message);
            Assert.AreEqual(manifest, FigmaSharedAssets.Digest(page.manifestPath));
            Assert.AreEqual(prefab, FigmaSharedAssets.Digest(page.prefabPath));
            Assert.IsFalse(Directory.Exists(page.outputFolder + "/layers"));
            Assert.IsFalse(_scene.isDirty);
            Assert.AreEqual("unchanged", Run().results.Single().syncStatus);
        }

        [Test]
        public void SeparateManualOutputStillProtectsSceneAndPrefab()
        {
            _payload.packages = _payload.packages.Take(1).ToArray();
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            var root = _canvas.transform.GetChild(0);
            var settings = new FigmaImportSettings
            {
                OutputFolder = _folder + "/Manual", TargetCanvas = _canvas, OverwriteExisting = true,
                PrefabFolder = _payload.settings.prefabFolder
            };
            var importer = new FigmaPluginPackageImporter();
            var progress = new FigmaBridgeBatchImporter();
            Assert.Throws<InvalidOperationException>(() => importer.ImportPackage(_payload.packages[0], settings, progress));
            Assert.AreSame(root, _canvas.transform.GetChild(0));
            // 换 Canvas 后仅剩 Prefab 名称冲突，仍应在落盘之前拒绝。
            settings.TargetCanvas = new GameObject("Other", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            settings.SavePrefab = true;
            Assert.Throws<InvalidOperationException>(() => importer.ImportPackage(_payload.packages[0], settings, progress));
            Assert.IsFalse(Directory.Exists(settings.OutputFolder));
            settings.PrefabFolder = _folder + "/ManualPrefabs";
            string path = importer.ImportPackage(_payload.packages[0], settings, progress);
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(path, importer.ImportPackage(_payload.packages[0], settings, progress));
        }

        [Test]
        public void ManualOverlayChecksOnlyAssetFieldsOnPagesWithoutBaseline()
        {
            _payload.settings.savePrefab = false;
            _payload.packages = _payload.packages.Take(1).ToArray();
            var page = Run().results.Single();
            Assert.IsTrue(page.success, page.error);
            Assert.IsFalse(File.Exists(page.outputFolder + "/sync.json"));
            var settings = new FigmaImportSettings
            {
                OutputFolder = _payload.settings.outputFolder, OverwriteExisting = true,
                TargetCanvas = new GameObject("Other", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>()
            };
            Assert.Throws<InvalidOperationException>(() => new FigmaPluginPackageImporter().ImportPackage(
                _payload.packages[0], settings, new FigmaBridgeBatchImporter()));
            Assert.IsFalse(FigmaImportManifestService.UsesSharedImages("{\"layers\":[{\"nodeName\":\"@shared/title\",\"image\":\"layers/a.png\"}]}"));
            Assert.IsTrue(FigmaImportManifestService.UsesSharedImages("{\"layers\":[{\"ui\":{\"stateImage\":\"@shared/a.png\"}}]}"));
        }

        [Test]
        public void UpdatingFontMappingLeavesOtherDirtyAssetsUnsaved()
        {
            var other = ScriptableObject.CreateInstance<FigmaFontMappingAsset>();
            var path = _folder + "/Other.asset";
            AssetDatabase.CreateAsset(other, path);
            var initial = FigmaSharedAssets.Digest(path);
            other.Entries.Add(new FigmaFontMappingAsset.Entry { FigmaFontFamily = "Pending" });
            EditorUtility.SetDirty(other);
            if (!_hadMapping) FigmaFontMappingService.GetOrCreateGlobalMapping();
            var mapping = ScriptableObject.CreateInstance<FigmaFontMappingAsset>();
            AssetDatabase.CreateAsset(mapping, _folder + "/Mapping.asset");
            var style = new FigmaTextStyleInfo { FontFamily = "Sample", FontStyleName = "Regular" };
            Assert.AreEqual(1, FigmaFontMappingService.UpdateFromTextStyles(mapping, new[] { style }).AddedEntries);
#if UNITY_2021_2_OR_NEWER
            Assert.IsFalse(EditorUtility.IsDirty(mapping));
            StringAssert.Contains("Sample", File.ReadAllText(_folder + "/Mapping.asset"));
#else
            Assert.IsTrue(EditorUtility.IsDirty(mapping));
#endif
            Assert.IsTrue(EditorUtility.IsDirty(other));
            Assert.AreEqual(initial, FigmaSharedAssets.Digest(path));
        }

        [Test]
        public void RejectsSubstitutedPackageBeforeWriting()
        {
            var importer = new FigmaPluginPackageImporter();
            string path = _payload.packages[0];
            var preview = importer.ReadPackageInfo(path);
            File.WriteAllText(path, File.ReadAllText(path).Replace("Icon", "Other"));
            var settings = new FigmaImportSettings { OutputFolder = _payload.settings.outputFolder };
            Assert.Throws<InvalidDataException>(() => importer.ImportPackage(path, settings, new FigmaBridgeBatchImporter(), preview.PackageHash));
            AssertNoWrites();
        }

        private string WritePackage(string nodeId)
        {
            string path = Path.Combine(_source, nodeId.Replace(':', '_') + ".figma2unity.json");
            File.WriteAllText(path, FigmaPluginPackageImporterTests.CreatePackageJson().Replace("1:2", nodeId));
            return path;
        }

        private Figma2UnityBatchResult Run()
        {
            string json = Figma2UnityBridgeClient.ExecuteImportPackage(JsonUtility.ToJson(_payload), true);
            return JsonUtility.FromJson<Figma2UnityBatchResult>(json);
        }

        private void AssertNoWrites()
        {
            Assert.IsFalse(_scene.isDirty);
            Assert.IsFalse(Directory.Exists(FigmaPathUtility.ToFullPath(_payload.settings.outputFolder)));
            Assert.IsFalse(Directory.Exists(FigmaPathUtility.ToFullPath(_payload.settings.prefabFolder)));
            Assert.AreEqual(0, _canvas.transform.childCount);
        }
    }
}
