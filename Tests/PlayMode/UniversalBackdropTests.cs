#if FIGMA_URP
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace FigmaUiImporter.Tests
{
    /// <summary>需要 URP 测试工程启用 FigmaBackdropFeature，关闭全局不透明纹理也应能读取相机。</summary>
    public sealed class UniversalBackdropTests
    {
        private GameObject root;
        private Camera camera;
        private Canvas canvas;
        private Image panel;
        private FigmaLayerEffect effect;
        private RenderTexture target;
        private Texture2D pixels, glass;
        private Sprite sprite;
        private Material surface;
        private Mesh quad;

        [SetUp]
        public void Setup()
        {
            if (!FigmaLayerEffect.IsUniversal || !FigmaLayerEffect.SupportsBackdrop) Assert.Ignore("需要 URP 与图形设备。");
            root = new GameObject("URP test");
            camera = new GameObject("Test camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.orthographic = true;
            camera.orthographicSize = 32;
            camera.transform.position = new Vector3(0, 0, -20);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowMSAA = camera.allowHDR = false;
            target = new RenderTexture(128,64,24,RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            canvas = new GameObject("Canvas",typeof(RectTransform),typeof(Canvas)).GetComponent<Canvas>();
            canvas.transform.SetParent(root.transform,false);
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            ((RectTransform)canvas.transform).sizeDelta = new Vector2(128,64);
            panel = Add("Glass",0,64);
            glass = new Texture2D(2,2,TextureFormat.RGBA32,false);
            var c = new Color(1,1,1,.25f);
            glass.SetPixels(new[]{c,c,c,c});
            glass.Apply();
            sprite = Sprite.Create(glass,new Rect(0,0,2,2),Vector2.one*.5f);
            panel.sprite = sprite;
            effect = panel.gameObject.AddComponent<FigmaLayerEffect>();
            effect.Configure(FigmaBlendMode.Normal,12,.25f);
            pixels = new Texture2D(128,64,TextureFormat.RGBA32,false);
        }

        private Image Add(string name,float x,float width)
        {
            var image = new GameObject(name,typeof(RectTransform),typeof(Image)).GetComponent<Image>();
            image.transform.SetParent(canvas.transform,false);
            image.rectTransform.sizeDelta = new Vector2(width,64);
            image.rectTransform.anchoredPosition = new Vector2(x,0);
            image.raycastTarget = false;
            return image;
        }

        // 使用不透明物体而非另一张透明 UI，明确验证 URP 颜色复制的时机和 Y 方向。
        private Transform AddSurface()
        {
            var go = new GameObject("Geometry",typeof(MeshFilter),typeof(MeshRenderer));
            go.transform.SetParent(root.transform,false);
            go.transform.localPosition = new Vector3(0,16,2);
            quad = new Mesh();
            quad.vertices = new[]{new Vector3(-64,-16), new Vector3(-64,16), new Vector3(64,16), new Vector3(64,-16)};
            quad.triangles = new[]{0,1,2,0,2,3};
            go.GetComponent<MeshFilter>().sharedMesh = quad;
            surface = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            surface.SetColor("_BaseColor",Color.white);
            go.GetComponent<MeshRenderer>().sharedMaterial = surface;
            return go.transform;
        }

        private void Read()
        {
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0,0,128,64),0,0);
            pixels.Apply();
            RenderTexture.active = previous;
        }

        [UnityTest]
        public IEnumerator JointGlassUsesCameraAndPartialLowerUiInOneFrame()
        {
            var scene = AddSurface();
            var group = new GameObject("Stack", typeof(RectTransform), typeof(FigmaOpacityGroup));
            group.transform.SetParent(canvas.transform,false);
            var stack = group.GetComponent<FigmaOpacityGroup>();
            stack.rectTransform.sizeDelta = new Vector2(64,64);
            var tint = Add("Lower",0,64);
            tint.transform.SetParent(group.transform,false);
            // 使用与玻璃相同的透明切图，实际覆盖率为 1/4。
            tint.sprite = sprite;
            tint.color = Color.red;
            tint.gameObject.AddComponent<FigmaOpacitySource>();
            panel.transform.SetParent(group.transform,false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            yield return null;
            Read();
            Assert.IsTrue(stack.UsesJointSampling);
            Assert.IsTrue(FigmaLayerEffect.HasActiveEffects);
            int revision = stack.Revision;
            var edge = pixels.GetPixel(64,30);
            Assert.That(edge.g,Is.InRange(.32f,.80f));
            Assert.Greater(edge.r,edge.g+.13f);
            scene.localPosition = new Vector3(0,-16,2);
            yield return null;
            Read();
            Assert.Greater(pixels.GetPixel(64,12).g,.7f);
            Assert.Less(pixels.GetPixel(64,52).g,.3f);
            Assert.AreEqual(revision,stack.Revision);
            long bytes = stack.CachedBytes;
            stack.Resolution = FigmaCompositeResolution.Half;
            effect.Quality = FigmaBlurQuality.Fast;
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(bytes/4,stack.CachedBytes);
            Assert.IsTrue(stack.materialForRendering.IsKeywordEnabled("FIGMA_FAST"));
            Assert.Greater(pixels.GetPixel(64,12).g,.7f);
            Assert.Less(pixels.GetPixel(64,52).g,.3f);
            effect.enabled = false;
            yield return null;
            Assert.IsFalse(stack.UsesJointSampling);
        }

        [UnityTest]
        public IEnumerator StackedGlassReadsCurrentCameraThroughBothLayers()
        {
            var scene = AddSurface();
            var group = new GameObject("Stack",typeof(RectTransform),typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform,false);
            group.rectTransform.sizeDelta = new Vector2(64,64);
            panel.transform.SetParent(group.transform,false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            effect.Configure(FigmaBlendMode.Normal,3,.25f);
            var upper = Add("Upper",0,64);
            upper.transform.SetParent(group.transform,false);
            upper.sprite = sprite;
            upper.color = Color.black;
            upper.gameObject.AddComponent<FigmaOpacitySource>();
            var fx = upper.gameObject.AddComponent<FigmaLayerEffect>();
            fx.Configure(FigmaBlendMode.Normal,28,.25f);
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(2,group.CameraGlassCount);
            Assert.That(pixels.GetPixel(64,24).g,Is.InRange(.07f,.29f));
            var revision = group.Revision;
            scene.localPosition = new Vector3(0,-16,2);
            yield return null;
            Read();
            Assert.Greater(pixels.GetPixel(64,24).g,.30f);
            Assert.Less(pixels.GetPixel(64,48).g,.23f);
            Assert.AreEqual(revision,group.Revision);
            fx.enabled = false;
            yield return null;
            Read();
            Assert.Less(pixels.GetPixel(64,40).g,.015f);
            Assert.AreEqual(1,group.CameraGlassCount);
        }

        [UnityTest]
        public IEnumerator RangeMaskTracksOpaqueMotionAndLeavesOtherUiIntact()
        {
            var scene = AddSurface();
            // 先画一块绿色 UI，蒙版外不能被相机的不透明颜色覆盖。
            var prior = Add("Prior", 16, 32);
            prior.color = Color.green;
            prior.transform.SetAsFirstSibling();
            var group = new GameObject("Masked", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            var gate = Add("Alpha", -16, 32);
            gate.transform.SetParent(group.transform, false);
            gate.sprite = sprite;
            gate.gameObject.AddComponent<FigmaOpacitySource>().MaskMode = FigmaMaskMode.Alpha;
            panel.transform.SetParent(group.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            effect.Configure(FigmaBlendMode.Normal, 24, .25f);
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(1, group.CameraGlassCount);
            Assert.IsTrue(group.UsesJointSampling);
            Assert.Greater(pixels.GetPixel(56, 26).g, .02f);
            Assert.Greater(pixels.GetPixel(72, 26).g, .98f);
            Assert.Less(pixels.GetPixel(72, 45).r, .02f);
            Assert.Greater(pixels.GetPixel(56, 42).g, .8f);
            var revision = group.Revision;
            scene.localPosition = new Vector3(0, -16, 2);
            yield return null;
            Read();
            // 背景移到下半区后，暗侧只剩相邻白色几何体模糊进来的少量亮度。
            Assert.That(pixels.GetPixel(56, 42).g, Is.InRange(.015f, .08f));
            Assert.Greater(pixels.GetPixel(72, 42).g, .98f);
            Assert.AreEqual(revision, group.Revision);
        }

        [UnityTest]
        public IEnumerator ChangingTopBlendLeavesPixelsBeyondOpaqueEdgeUnchanged()
        {
            AddSurface();
            var group = new GameObject("Edge", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            panel.transform.SetParent(group.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            var top = Add("Opaque", 0, 34);
            top.transform.SetParent(group.transform, false);
            top.color = new Color(.75f, .4f, .3f);
            // 使用奇数边界，边缘处同一像素四元组同时包含不透明和透明像素。
            var tile = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 2, 2), Vector2.one * .5f);
            top.sprite = tile;
            top.gameObject.AddComponent<FigmaOpacitySource>();
            var fx = top.gameObject.AddComponent<FigmaLayerEffect>();
            fx.Configure(FigmaBlendMode.Normal, 18, 1);
            try
            {
                yield return null;
                yield return null;
                Read();
                var before = pixels.GetPixels32();
                fx.Configure(FigmaBlendMode.Multiply, 18, 1);
                yield return null;
                Read();
                Assert.AreEqual(2, group.CameraGlassCount);
                Assert.IsTrue(group.UsesLiveBlend);
                var after = pixels.GetPixels32();
                Assert.Greater(before[16 * 128 + 64].r - after[16 * 128 + 64].r, 50);
                for (int y = 0; y < 64; y++)
                    foreach (int x in new[] { 46, 81 })
                        Assert.AreEqual(before[y * 128 + x].r, after[y * 128 + x].r, 3, x + "," + y);
            }
            finally { Object.Destroy(tile); }
        }

        [UnityTest]
        public IEnumerator IsolatedGroupBlendsOnceOverPassthroughGlass()
        {
            var scene = AddSurface();
            FigmaOpacityGroup Group(Transform parent)
            {
                var child = new GameObject("Group", typeof(RectTransform), typeof(FigmaOpacityGroup))
                    .GetComponent<FigmaOpacityGroup>();
                child.transform.SetParent(parent, false);
                child.rectTransform.sizeDelta = new Vector2(64, 64);
                return child;
            }
            var rootGroup = Group(canvas.transform);
            var lower = Group(rootGroup.transform);
            lower.PassThrough = true;
            panel.transform.SetParent(lower.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            effect.Configure(FigmaBlendMode.Multiply, 4, .25f);
            var upper = Group(rootGroup.transform);
            upper.BlendMode = FigmaBlendMode.Screen;
            var image = Add("Foreground", 0, 64);
            image.transform.SetParent(upper.transform, false);
            image.sprite = sprite;
            image.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(1, rootGroup.CameraGlassCount);
            Assert.AreEqual(2, rootGroup.LiveBlendLayerCount);
            Assert.AreEqual(.8125f, pixels.GetPixel(64, 48).r, .02f);
            Assert.AreEqual(.25f, pixels.GetPixel(64, 16).r, .02f);
            int revision = rootGroup.Revision;
            scene.localPosition = new Vector3(0, -16, 2);
            yield return null;
            Read();
            Assert.AreEqual(.8125f, pixels.GetPixel(64, 16).r, .02f);
            Assert.AreEqual(.25f, pixels.GetPixel(64, 48).r, .02f);
            Assert.AreEqual(revision, rootGroup.Revision);
        }

        [UnityTest]
        public IEnumerator DifferentMaskedBlendModesFollowSceneIndependently()
        {
            var scene = AddSurface();
            var group = new GameObject("Two spans", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            Image Place(float x, float width, FigmaMaskMode mask)
            {
                var image = Add("Layer", x, width);
                image.transform.SetParent(group.transform, false);
                image.sprite = sprite;
                image.gameObject.AddComponent<FigmaOpacitySource>().MaskMode = mask;
                return image;
            }
            Place(-16, 32, FigmaMaskMode.Alpha);
            panel.transform.SetParent(group.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            effect.Configure(FigmaBlendMode.Multiply, 4, .25f);
            Place(16, 32, FigmaMaskMode.Vector);
            var top = Place(0, 64, FigmaMaskMode.None);
            top.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Screen, 4, .25f);
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(2, group.LiveBlendLayerCount);
            Assert.AreEqual(.9375f, pixels.GetPixel(48, 48).r, .013f);
            Assert.AreEqual(.0625f, pixels.GetPixel(80, 16).r, .013f);
            Assert.Less(pixels.GetPixel(48, 16).r, .01f);
            Assert.Greater(pixels.GetPixel(80, 48).r, .99f);
            int revision = group.Revision;
            scene.localPosition = new Vector3(0, -16, 2);
            yield return null;
            Read();
            Assert.AreEqual(.9375f, pixels.GetPixel(48, 16).r, .013f);
            Assert.AreEqual(.0625f, pixels.GetPixel(80, 48).r, .013f);
            Assert.AreEqual(revision, group.Revision);
        }

        [UnityTest]
        public IEnumerator OrderedBlendsShareSceneWithTwoDifferentPanelRects()
        {
            var scene = AddSurface();
            var group = new GameObject("Live chain", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            panel.transform.SetParent(group.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            effect.Configure(FigmaBlendMode.Multiply, 4, .25f);
            var second = Add("Second", 8, 40);
            second.transform.SetParent(group.transform, false);
            second.sprite = sprite;
            second.color = Color.white;
            second.gameObject.AddComponent<FigmaOpacitySource>();
            second.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Screen, 6, .25f);
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(2, group.LiveBlendLayerCount);
            Assert.AreEqual(.8125f, pixels.GetPixel(64, 48).r, .02f);
            Assert.AreEqual(.75f, pixels.GetPixel(42, 48).r, .02f);
            Assert.AreEqual(.25f, pixels.GetPixel(64, 16).r, .02f);
            int revision = group.Revision;
            scene.localPosition = new Vector3(0, -16, 2);
            yield return null;
            Read();
            Assert.AreEqual(.8125f, pixels.GetPixel(64, 16).r, .02f);
            Assert.AreEqual(.25f, pixels.GetPixel(64, 48).r, .02f);
            Assert.AreEqual(revision, group.Revision);
        }

        [UnityTest]
        public IEnumerator MaskedBlendAppliesToOneQuarterOfSceneAndFollowsGeometry()
        {
            var scene = AddSurface();
            var group = new GameObject("Masked blend", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            var gate = Add("Gate", -16, 32);
            gate.transform.SetParent(group.transform, false);
            gate.sprite = sprite;
            gate.gameObject.AddComponent<FigmaOpacitySource>().MaskMode = FigmaMaskMode.Alpha;
            panel.transform.SetParent(group.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            effect.Configure(FigmaBlendMode.Screen, 4, .25f);
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual(1, group.LiveBlendLayerCount);
            // 白色滤色玻璃在黑底上为 1/4，再乘一次 1/4 蒙版。在白底上不改变亮度。
            Assert.AreEqual(.0625f, pixels.GetPixel(48, 16).r, .012f);
            Assert.Less(pixels.GetPixel(80, 16).r, .01f);
            Assert.Greater(pixels.GetPixel(48, 48).r, .99f);
            int revision = group.Revision;
            scene.localPosition = new Vector3(0, -16, 2);
            yield return null;
            Read();
            Assert.Greater(pixels.GetPixel(48, 16).r, .99f);
            Assert.AreEqual(.0625f, pixels.GetPixel(48, 48).r, .012f);
            Assert.AreEqual(revision, group.Revision);
        }

        [UnityTest]
        public IEnumerator NonNormalGlassFollowsOpaqueSceneBehindLocalTint()
        {
            var scene = AddSurface();
            var group = new GameObject("Mixed", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            var lower = Add("Lower", 0, 64);
            lower.transform.SetParent(group.transform, false);
            lower.sprite = sprite;
            lower.color = Color.black;
            lower.gameObject.AddComponent<FigmaOpacitySource>();
            panel.transform.SetParent(group.transform, false);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            panel.color = Color.black;
            effect.Configure(FigmaBlendMode.Screen, 10, .25f);
            yield return null;
            yield return null;
            Read();
            Assert.IsTrue(group.UsesLiveBlend);
            Assert.AreEqual(.75f, pixels.GetPixel(64, 48).r, .035f);
            Assert.Greater(pixels.GetPixel(64, 30).r, .12f);
            var revision = group.Revision;
            scene.localPosition = new Vector3(0, -16, 2);
            yield return null;
            Read();
            Assert.Less(pixels.GetPixel(64, 48).r, .02f);
            Assert.AreEqual(.75f, pixels.GetPixel(64, 16).r, .035f);
            Assert.AreEqual(revision, group.Revision);
        }

        [UnityTest]
        public IEnumerator OpaqueSceneMovesAndFrontUiIsExcluded()
        {
            var lower = AddSurface();
            yield return null;
            yield return null;
            Read();
            Assert.AreEqual("Hidden/FigmaBridge/UniversalBackdrop", panel.materialForRendering.shader.name);
            Assert.Greater(Shader.GetGlobalFloat("_FigmaSceneReady"),.5f,"请在当前 Renderer 添加 FigmaBackdropFeature");
            Assert.Greater(pixels.GetPixel(64,51).r,.97f);
            Assert.Less(pixels.GetPixel(64,12).r,.56f);
            float edge = pixels.GetPixel(64,30).r;
            Assert.That(edge,Is.InRange(.32f,.92f));
            Add("Front",0,2).color=Color.red;
            yield return null;
            Read();
            Assert.Less(pixels.GetPixel(64,30).g,.02f);
            Assert.AreEqual(edge,pixels.GetPixel(61,30).r,.03f);
            lower.localPosition = new Vector3(0,-16,2);
            yield return null;
            Read();
            Assert.Greater(pixels.GetPixel(60,12).r,.97f);
            Assert.Less(pixels.GetPixel(60,51).r,.56f);
        }

        [UnityTest]
        public IEnumerator SharedCameraBackdropAndQualitySwitch()
        {
            camera.backgroundColor = Color.red;
            var b = Add("Screen",38,28);
            b.color = Color.green;
            b.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Screen,0);
            yield return null;
            foreach (var quality in new[]{FigmaBlurQuality.High,FigmaBlurQuality.Balanced,FigmaBlurQuality.Fast})
            {
                effect.Quality = quality;
                yield return null;
                Read();
                Assert.Greater(pixels.GetPixel(100,30).r,.97f);
                Assert.Greater(pixels.GetPixel(100,30).g,.97f);
                Assert.Greater(pixels.GetPixel(60,30).r,.97f);
                Assert.Less(pixels.GetPixel(60,30).g,.56f);
            }
        }

        [UnityTest]
        public IEnumerator OverlayRetainsCameraColorAfterCleanup()
        {
            if (Application.isBatchMode) Assert.Ignore("批处理不渲染屏幕目标，Overlay 请使用非批处理的 Play Mode。");
            camera.targetTexture = null;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            camera.backgroundColor = Color.green;
            yield return null;
            yield return null;
            Assert.IsTrue(FigmaLayerEffect.HasOverlayEffects);
            Assert.Greater(Shader.GetGlobalFloat("_FigmaOverlayReady"),.5f);
            var rt = Shader.GetGlobalTexture("_FigmaOverlayTex") as RenderTexture;
            Assert.IsTrue(rt && rt.IsCreated());
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            pixels.ReadPixels(new Rect(rt.width/2,rt.height/2,1,1),0,0);
            pixels.Apply();
            RenderTexture.active = previous;
            Assert.Greater(pixels.GetPixel(0,0).g,.96f);
        }

        [TearDown]
        public void TearDown()
        {
            if (camera) camera.targetTexture = null;
            if (target) target.Release();
            foreach (var o in new Object[]{root, target, pixels, sprite, glass, surface, quad})
                if (o) Object.Destroy(o);
        }
    }
}
#endif
