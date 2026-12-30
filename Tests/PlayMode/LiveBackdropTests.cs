using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FigmaUiImporter.Tests
{
    /// <summary>在图形设备上逐帧读回 UGUI，检查画序、颜色和玻璃轮廓随背景变化。</summary>
    public sealed class LiveBackdropTests
    {
        private GameObject root;
        private Canvas canvas;
        private Camera camera;
        private RenderTexture target;
        private Texture2D pixels, white, glass;
        private Sprite tile, pane;
        private RenderTexture saved;

        [SetUp]
        public void SetUp()
        {
            if (FigmaLayerEffect.IsUniversal || !FigmaLayerEffect.SupportsBackdrop) Assert.Ignore("需要内置管线和图形设备。");
            saved = RenderTexture.active;
            root = new GameObject("Live backdrop test");
            var cam = new GameObject("Test camera", typeof(Camera));
            cam.transform.SetParent(root.transform, false);
            camera = cam.GetComponent<Camera>();
            camera.enabled = false;
            camera.orthographic = true;
            camera.orthographicSize = 32;
            camera.transform.position = new Vector3(0, 0, -20);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowMSAA = camera.allowHDR = false;
            target = new RenderTexture(128, 64, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            pixels = new Texture2D(128, 64, TextureFormat.RGBA32, false);
            canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            canvas.transform.SetParent(root.transform, false);
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            ((RectTransform)canvas.transform).sizeDelta = new Vector2(128, 64);
            tile = Make(1, out white);
            pane = Make(.25f, out glass);
        }

        private static Sprite Make(float alpha, out Texture2D texture)
        {
            texture = new Texture2D(8, 8, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            for (int y = 0; y < 8; ++y)
                for (int x = 0; x < 8; ++x)
                    texture.SetPixel(x,y, new Color(1,1,1, x == 0 && alpha < 1 ? 0 : alpha));
            texture.Apply();
            return Sprite.Create(texture, new Rect(0,0,8,8), new Vector2(.5f,.5f), 100, 0, SpriteMeshType.FullRect);
        }

        private Image Add(Color tint, int x, int width = 64, Transform parent = null)
        {
            var image = new GameObject("Slice", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            image.transform.SetParent(parent ? parent : canvas.transform, false);
            image.sprite = tile;
            image.raycastTarget = false;
            image.rectTransform.sizeDelta = new Vector2(width,64);
            image.rectTransform.anchoredPosition = new Vector2(x,0);
            image.color = tint;
            return image;
        }

        private void Render()
        {
            Canvas.ForceUpdateCanvases();
            camera.Render();
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0,0,128,64), 0,0);
            pixels.Apply();
            RenderTexture.active = saved;
        }

        private float Red(int x) => pixels.GetPixel(x,32).r;

        [UnityTest]
        public IEnumerator GlassSeesMovingUiButExcludesLaterGraphics()
        {
            var lower = Add(Color.white, -32);
            var panel = Add(Color.white, 0);
            panel.sprite = pane;
            var fx = panel.gameObject.AddComponent<FigmaLayerEffect>();
            fx.Configure(FigmaBlendMode.Normal, 12, .25f);
            yield return null;
            Render();
            Assert.AreEqual("Hidden/FigmaBridge/LiveBackdrop", panel.materialForRendering.shader.name);
            Assert.That(Red(62), Is.InRange(.56f,.97f), "边缘亮侧被柔化");
            Assert.That(Red(65), Is.InRange(.33f,.90f), "边缘暗侧能收到背景光");
            Assert.Greater(Red(50),.98f);
            // 同一帧移动背景，读取结果不能残留上帧颜色。
            lower.rectTransform.anchoredPosition = new Vector2(32,0);
            Render();
            Assert.Less(Red(34),.03f, "透明轮廓不得覆盖背景");
            Assert.Greater(Red(78),.98f);
            Assert.Less(Red(50),.56f);
            float edge = Red(62);
            var top = Add(Color.red,0,2);
            Render();
            Assert.AreEqual(edge, Red(62),.01f, "上层 UI 不应串入模糊");
            Assert.Less(pixels.GetPixel(64,32).g,.02f);
            top.enabled = false;
            fx.enabled = false;
            Render();
            Assert.Greater(Red(64),.98f);
            Assert.Less(Red(62),edge-.05f);
        }

        [UnityTest]
        public IEnumerator MovingPaneTracksScreenCoordinatesAndStencil()
        {
            var lower = Add(Color.white,0,128);
            lower.rectTransform.sizeDelta = new Vector2(128,32);
            lower.rectTransform.anchoredPosition = new Vector2(0,16);
            var mask = Add(Color.white,0,56);
            mask.gameObject.AddComponent<Mask>().showMaskGraphic = false;
            var panel = Add(Color.white,0,64,mask.transform);
            panel.sprite = pane;
            panel.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Normal,12,.25f);
            yield return null;
            Render();
            float edge = pixels.GetPixel(64,30).r;
            Assert.That(edge, Is.InRange(.33f,.90f));
            Assert.Greater(pixels.GetPixel(64,52).r,.98f);
            Assert.Less(pixels.GetPixel(94,30).r,.02f);
            mask.rectTransform.anchoredPosition = new Vector2(12,-10);
            Render();
            Assert.AreEqual(edge, pixels.GetPixel(64,30).r,.025f);
            Assert.AreEqual(edge, pixels.GetPixel(94,30).r,.025f);
            Assert.Less(pixels.GetPixel(42,30).r,.02f);
        }

        [UnityTest]
        public IEnumerator GlassStackRegrabsAndHonorsParentClip()
        {
            Add(Color.white, -32);
            var first = Add(Color.white,0);
            first.sprite = pane;
            first.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Normal,12,.25f);
            var second = Add(Color.white,0);
            second.sprite = pane;
            second.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Normal,12,.25f);
            yield return null;
            Render();
            float brighter = Red(68);
            second.gameObject.SetActive(false);
            Render();
            Assert.Greater(brighter,Red(68)+.05f, "第二块玻璃应采样已经绘制的第一块");
            var clip = new GameObject("Clip",typeof(RectTransform),typeof(RectMask2D));
            clip.transform.SetParent(canvas.transform,false);
            ((RectTransform)clip.transform).sizeDelta = new Vector2(16,64);
            first.transform.SetParent(clip.transform,false);
            Render();
            Assert.Less(Red(73),.01f);
            Assert.Greater(Red(65),.33f);
        }

        [UnityTest]
        public IEnumerator JointGlassWeightsScenePerTapWithoutRebuildingTheGroup()
        {
            var stripe = Add(Color.white, -32);
            var obj = new GameObject("Composite",typeof(RectTransform),typeof(FigmaOpacityGroup));
            obj.transform.SetParent(canvas.transform,false);
            var stack = obj.GetComponent<FigmaOpacityGroup>();
            stack.rectTransform.sizeDelta = new Vector2(64,64);
            var local = Add(new Color(1,0,0,.5f),0,64,obj.transform);
            local.gameObject.AddComponent<FigmaOpacitySource>();
            var panel = Add(Color.white,0,64,obj.transform);
            panel.sprite = pane;
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            var fx = panel.gameObject.AddComponent<FigmaLayerEffect>();
            fx.Configure(FigmaBlendMode.Normal,12,.25f);
            yield return null;
            Render();
            Assert.IsTrue(stack.UsesJointSampling);
            Assert.IsTrue(stack.materialForRendering.IsKeywordEnabled("FIGMA_JOINT"));
            var edge = pixels.GetPixel(65,32);
            Assert.That(edge.g,Is.InRange(.31f,.58f),"暗侧透过半透明底图看见邻近背景");
            Assert.Greater(edge.r,edge.g+.26f);
            long bytes = stack.CachedBytes;
            Assert.GreaterOrEqual(bytes,64*64*5);
            stack.Resolution = FigmaCompositeResolution.Half;
            Render();
            Assert.AreEqual(32,stack.mainTexture.width);
            Assert.AreEqual(bytes/4,stack.CachedBytes);
            Assert.That(pixels.GetPixel(65,32).g,Is.EqualTo(edge.g).Within(.045f));
            int revision = stack.Revision;
            stripe.gameObject.SetActive(false);
            Render();
            Assert.Less(pixels.GetPixel(65,32).g,edge.g-.05f);
            Assert.AreEqual(revision,stack.Revision);
            // 亮区恰好被黑色不透明图层挡住。先模糊相机再混合会在右侧漏光。
            stripe.gameObject.SetActive(true);
            local.color = Color.black;
            local.rectTransform.sizeDelta = new Vector2(32,64);
            local.rectTransform.anchoredPosition = new Vector2(-16,0);
            Render();
            Assert.Less(Red(65),.32f);
            local.gameObject.SetActive(false);
            Render();
            Assert.IsFalse(stack.UsesJointSampling);
            Assert.Greater(Red(65),.35f);
            fx.enabled = false;
            Render();
            Assert.IsFalse(stack.materialForRendering.IsKeywordEnabled("FIGMA_JOINT"));
            Assert.AreEqual(32*32*4,stack.CachedBytes);
            stack.Resolution = FigmaCompositeResolution.Full;
            Render();
            Assert.AreEqual(64*64*4,stack.CachedBytes);
            stack.enabled = false;
            Assert.AreEqual(0,stack.CachedBytes);
        }

        [UnityTest]
        public IEnumerator StackedGlassRefractsTwiceAndKeepsOcclusionAndForeground()
        {
            var stripe = Add(Color.white,-32);
            var group = new GameObject("Stack",typeof(RectTransform),typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform,false);
            group.rectTransform.sizeDelta = new Vector2(64,64);
            var local = Add(new Color(1,0,0,.3f),0,64,group.transform);
            local.gameObject.AddComponent<FigmaOpacitySource>();
            var lower = Glass(group.transform,3);
            var upper = Glass(group.transform,28);
            yield return null;
            Render();
            Assert.AreEqual(2,group.CameraGlassCount);
            Assert.IsTrue(group.materialForRendering.IsKeywordEnabled("FIGMA_STACK"));
            float edge = pixels.GetPixel(71,32).g;
            Assert.That(edge, Is.InRange(.045f,.21f), "上层大半径应把亮侧带到下层模糊触及不到的地方");
            int revision = group.Revision;
            stripe.gameObject.SetActive(false);
            Render();
            Assert.Less(pixels.GetPixel(71,32).g,.015f);
            Assert.AreEqual(revision,group.Revision);
            stripe.gameObject.SetActive(true);
            upper.enabled = false;
            Render();
            Assert.AreEqual(1,group.CameraGlassCount);
            Assert.IsFalse(group.materialForRendering.IsKeywordEnabled("FIGMA_STACK"));
            Assert.Less(pixels.GetPixel(71,32).g,.015f);
            upper.enabled = true;
            // 先让亮侧被下层遮住，再改为夹在两块玻璃之间，不能穿过不透明色块取色。
            local.color = Color.black;
            local.rectTransform.sizeDelta = new Vector2(32,64);
            local.rectTransform.anchoredPosition = new Vector2(-16,0);
            Render();
            Assert.Less(Red(68),.015f);
            lower.Configure(FigmaBlendMode.Normal, .1f, .25f);
            local.transform.SetSiblingIndex(1);
            Render();
            Assert.Less(Red(68),.02f);
            var top = Add(Color.green,6,2,group.transform);
            top.gameObject.AddComponent<FigmaOpacitySource>();
            Render();
            Assert.Greater(pixels.GetPixel(70,32).g,.98f);
            Assert.Less(pixels.GetPixel(68,32).g,.03f);
        }

        private FigmaLayerEffect Glass(Transform parent, float radius)
        {
            var image = Add(Color.black,0,64,parent);
            image.sprite = pane;
            image.gameObject.AddComponent<FigmaOpacitySource>();
            var fx = image.gameObject.AddComponent<FigmaLayerEffect>();
            fx.Configure(FigmaBlendMode.Normal,radius,.25f);
            return fx;
        }

        private FigmaOpacityGroup MaskGroup(Transform parent)
        {
            var group = new GameObject("Masked glass", typeof(RectTransform), typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(parent, false);
            group.rectTransform.sizeDelta = new Vector2(64, 64);
            return group;
        }

        private Image Gate(Transform parent, int y, FigmaMaskMode mode)
        {
            var image = Add(Color.white, 0, 64, parent);
            image.rectTransform.sizeDelta = new Vector2(64, 32);
            image.rectTransform.anchoredPosition = new Vector2(0, y);
            image.gameObject.AddComponent<FigmaOpacitySource>().MaskMode = mode;
            return image;
        }

        [UnityTest]
        public IEnumerator RangeMaskAppliesOnceToBothPanesAndReleasesItsMap()
        {
            var stripe = Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            var gate = Gate(group.transform, 16, FigmaMaskMode.Alpha);
            Glass(group.transform, 6);
            var upper = Glass(group.transform, 14);
            yield return null;
            Render();
            Assert.AreEqual(2, group.CameraGlassCount);
            int maskBytes = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) ? 1 : 4;
#if UNITY_2021_2_OR_NEWER
            if (maskBytes == 4 && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16)) maskBytes = 2;
#endif
            Assert.AreEqual(64 * 64 * (12 + maskBytes), group.CachedBytes);
            float full = pixels.GetPixel(65, 40).r;
            Assert.Greater(full, .09f);
            Assert.Less(pixels.GetPixel(65, 20).r, .01f);
            Assert.Greater(pixels.GetPixel(50, 20).r, .99f);
            var revision = group.Revision;
            stripe.rectTransform.anchoredPosition = new Vector2(-64, 0);
            Render();
            Assert.Less(pixels.GetPixel(65, 40).r, .01f);
            Assert.AreEqual(revision, group.Revision);
            stripe.rectTransform.anchoredPosition = new Vector2(-32, 0);
            gate.color = new Color(1, 1, 1, .5f);
            Render();
            Assert.AreEqual(.5f * full, pixels.GetPixel(65, 40).r, .014f, "交叠部分只应用一次蒙版");
            gate.rectTransform.anchoredPosition = new Vector2(0, -16);
            Render();
            Assert.Less(pixels.GetPixel(65, 40).r, .01f);
            Assert.Greater(pixels.GetPixel(65, 20).r, .04f);
            upper.gameObject.SetActive(false);
            Render();
            Assert.AreEqual(1, group.CameraGlassCount);
            Assert.AreEqual(64 * 64 * (8 + maskBytes), group.CachedBytes);
            Assert.Greater(pixels.GetPixel(65, 20).r, .04f);
            group.Resolution = FigmaCompositeResolution.Half;
            Render();
            Assert.AreEqual(32 * 32 * (8 + maskBytes), group.CachedBytes);
            Assert.Less(pixels.GetPixel(65, 40).r, .01f);
            gate.gameObject.SetActive(false);
            Render();
            Assert.AreEqual(32 * 32 * 4, group.CachedBytes);
            Assert.Greater(pixels.GetPixel(65, 40).r, .04f);
        }

        [UnityTest]
        public IEnumerator SeparateRangesEndAtNextMaskAndRespectLuminance()
        {
            Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            var luminance = Gate(group.transform, 16, FigmaMaskMode.Luminance);
            Glass(group.transform, 6);
            Gate(group.transform, -16, FigmaMaskMode.Vector);
            Glass(group.transform, 14);
            yield return null;
            Render();
            Assert.AreEqual(2, group.CameraGlassCount);
            Assert.Greater(pixels.GetPixel(65, 40).r, .08f);
            Assert.Less(pixels.GetPixel(71, 40).r, .01f);
            // 离开分界线一个完整采样半径，以免下方玻璃合法读取临近的上半区。
            float lower = pixels.GetPixel(69, 11).r;
            Assert.Greater(lower, .06f);
            luminance.color = Color.black;
            Render();
            Assert.Less(pixels.GetPixel(65, 40).r, .01f);
            Assert.AreEqual(lower, pixels.GetPixel(69, 11).r, .01f);
        }

        [UnityTest]
        public IEnumerator NestedHalfOpacityAndMaskMultiplyOncePerRange()
        {
            Add(Color.white, -32);
            var outer = MaskGroup(canvas.transform);
            var gate = Gate(outer.transform, 16, FigmaMaskMode.Alpha);
            var inner = MaskGroup(outer.transform);
            inner.PassThrough = true;
            Glass(inner.transform, 6);
            Glass(inner.transform, 14);
            yield return null;
            Render();
            float full = pixels.GetPixel(65, 40).r;
            Assert.Greater(full, .09f);
            inner.GetComponent<CanvasGroup>().alpha = .5f;
            gate.color = new Color(1, 1, 1, .5f);
            Render();
            Assert.AreEqual(2, outer.CameraGlassCount);
            Assert.AreEqual(.25f * full, pixels.GetPixel(65, 40).r, .012f);
            Assert.Less(pixels.GetPixel(65, 20).r, .01f);
        }

        [UnityTest]
        public IEnumerator ExcessRangesKeepLocalBlurAndRecoverWithoutLeaking()
        {
            Add(Color.white, -32);
            var outer = MaskGroup(canvas.transform);
            var inner = MaskGroup(outer.transform);
            inner.PassThrough = true;
            var alpha = inner.GetComponent<CanvasGroup>();
            alpha.alpha = .5f;
            // 四个独立蒙版再加一层组淡出，共五个不同范围，不能静默漏掉最外层。
            for (int i = 0; i < 4; i++)
            {
                Gate(inner.transform, 16, FigmaMaskMode.Alpha);
                Glass(inner.transform, 8);
            }
            yield return null;
            Render();
            Assert.IsTrue(outer.IsCompositing);
            Assert.AreEqual(0, outer.CameraGlassCount);
            Assert.AreEqual(64 * 64 * 4, outer.CachedBytes);
            Assert.Less(pixels.GetPixel(65, 40).r, .01f);
            alpha.alpha = 1;
            Render();
            Assert.AreEqual(4, outer.CameraGlassCount);
            Assert.Greater(pixels.GetPixel(65, 40).r, .05f);
            Assert.Less(pixels.GetPixel(65, 20).r, .01f);
            outer.enabled = false;
            Assert.AreEqual(0, outer.CachedBytes);
        }

        [UnityTest]
        public IEnumerator NestedPassThroughGlassKeepsGroupOpacityAndTinyPanelsStayVisible()
        {
            Add(Color.white,-32);
            FigmaOpacityGroup Group(Transform parent)
            {
                var g = new GameObject("Stack",typeof(RectTransform),typeof(FigmaOpacityGroup))
                    .GetComponent<FigmaOpacityGroup>();
                g.transform.SetParent(parent,false);
                g.rectTransform.sizeDelta = new Vector2(64,64);
                return g;
            }
            var outer = Group(canvas.transform);
            var inner = Group(outer.transform);
            inner.PassThrough = true;
            var first = Glass(inner.transform,6);
            var second = Glass(inner.transform,12);
            yield return null;
            Render();
            Assert.AreEqual(2,outer.CameraGlassCount);
            float edge = Red(65);
            Assert.Greater(edge,.05f);
            outer.GetComponent<CanvasGroup>().alpha = .5f;
            Render();
            Assert.AreEqual(edge*.5f,Red(65),.02f);
            // 所有采样都落在画布外时必须退回本像素，不能让玻璃变成黑块。
            outer.GetComponent<CanvasGroup>().alpha = 1;
            first.Configure(FigmaBlendMode.Normal,1024,.25f);
            second.Configure(FigmaBlendMode.Normal,1024,.25f);
            Render();
            Assert.That(Red(50),Is.InRange(.53f,.59f));
        }

        [UnityTest]
        public IEnumerator FourGlassLayersReuseAndReleaseCachedPaths()
        {
            Add(Color.white,-32);
            var group = new GameObject("Stack",typeof(RectTransform),typeof(FigmaOpacityGroup))
                .GetComponent<FigmaOpacityGroup>();
            group.transform.SetParent(canvas.transform,false);
            group.rectTransform.sizeDelta = new Vector2(64,64);
            var fx = new FigmaLayerEffect[5];
            for (int i = 0; i < fx.Length; i++) fx[i] = Glass(group.transform,8);
            yield return null;
            Render();
            Assert.AreEqual(4,group.CameraGlassCount);
            Assert.AreEqual(64*64*4*5,group.CachedBytes);
            Assert.That(Red(65),Is.InRange(.025f,.2f));
            group.Resolution = FigmaCompositeResolution.Half;
            fx[4].gameObject.SetActive(false);
            fx[3].gameObject.SetActive(false);
            foreach (var f in fx) f.Quality = FigmaBlurQuality.Fast;
            Render();
            Assert.AreEqual(3,group.CameraGlassCount);
            Assert.AreEqual(32*32*4*4,group.CachedBytes);
            Assert.Greater(Red(65),.025f);
            fx[0].Quality = FigmaBlurQuality.High;
            fx[2].gameObject.SetActive(false);
            Render();
            Assert.AreEqual(2,group.CameraGlassCount);
            Assert.AreEqual(32*32*4*3,group.CachedBytes);
            Assert.Greater(Red(65),.025f);
            fx[1].gameObject.SetActive(false);
            Render();
            Assert.AreEqual(32*32*4,group.CachedBytes);
            group.enabled = false;
            Assert.AreEqual(0,group.CachedBytes);
        }

        [UnityTest]
        public IEnumerator MobileProfileHalvesNestedCachesOnlyOnceAndRestoresFullSize()
        {
            FigmaOpacityGroup MakeGroup(Transform parent)
            {
                var group = new GameObject("Group",typeof(RectTransform),typeof(FigmaOpacityGroup))
                    .GetComponent<FigmaOpacityGroup>();
                group.transform.SetParent(parent,false);
                group.rectTransform.sizeDelta = new Vector2(63,63);
                return group;
            }
            var root = MakeGroup(canvas.transform);
            var child = MakeGroup(root.transform);
            var image = Add(Color.red,0,62,child.transform);
            image.rectTransform.sizeDelta = new Vector2(62,62);
            image.gameObject.AddComponent<FigmaOpacitySource>();
            root.Resolution = child.Resolution = FigmaCompositeResolution.Half;
            yield return null;
            Render();
            Assert.AreEqual(32,root.mainTexture.width);
            Assert.AreEqual(32,child.mainTexture.width);
            Assert.Greater(Red(64),.95f);
            child.Resolution = FigmaCompositeResolution.Full;
            root.Resolution = FigmaCompositeResolution.HalfOnMobile;
            Render();
            Assert.AreEqual(Application.isMobilePlatform ? 32 : 63,child.mainTexture.width);
            Assert.AreEqual(root.mainTexture.width,child.mainTexture.width);
        }

        [UnityTest]
        public IEnumerator GroupUsesLiveBackgroundAndAppliesAlphaOnce()
        {
            var stripe = Add(Color.white,-32);
            var group = new GameObject("Composite",typeof(RectTransform),typeof(FigmaOpacityGroup));
            group.transform.SetParent(canvas.transform,false);
            ((RectTransform)group.transform).sizeDelta = new Vector2(64,64);
            group.GetComponent<CanvasGroup>().alpha = .5f;
            var panel = Add(Color.white,0,64,group.transform);
            panel.sprite = pane;
            panel.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Normal,12,.25f);
            panel.gameObject.AddComponent<FigmaOpacitySource>();
            var icon = Add(Color.black,-12,4,group.transform);
            icon.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            Render();
            Assert.IsTrue(group.GetComponent<FigmaOpacityGroup>().IsCompositing);
            Assert.That(Red(52),Is.InRange(.47f,.76f));
            float on = Red(65);
            stripe.gameObject.SetActive(false);
            Render();
            Assert.Greater(on, Red(65)+.04f);
            var panelAlpha = Red(80);
            Assert.That(panelAlpha,Is.InRange(.10f,.43f));
            Assert.Less(Red(34),.01f);
            // 播放透明度动画时，背景效果与对应的 Image 一起淡出。
            stripe.gameObject.SetActive(true);
            panel.color = new Color(1,1,1,0);
            Render();
            Assert.Less(Red(65),.01f);
            panel.color = Color.white;
            Render();
            Assert.AreEqual(on, Red(65),.025f);
            Object.Destroy(panel.GetComponent<FigmaLayerEffect>());
            yield return null;
            Render();
            Assert.AreEqual(panelAlpha, Red(65),.025f);
        }

        [UnityTest]
        public IEnumerator PassthroughSiblingsShareGlassAcrossAnOrdinarySlice()
        {
            var scene = Add(new Color(.8f, 0, 0), 0, 128);
            var rootGroup = MaskGroup(canvas.transform);
            var lower = MaskGroup(rootGroup.transform);
            lower.PassThrough = true;
            Glass(lower.transform, 4).Configure(FigmaBlendMode.Multiply, 4, .25f);
            Add(new Color(.2f, 0, 0, .25f), 0, 64, rootGroup.transform).gameObject.AddComponent<FigmaOpacitySource>();
            var upper = MaskGroup(rootGroup.transform);
            upper.PassThrough = true;
            var top = Glass(upper.transform, 4);
            top.GetComponent<Image>().color = Color.white;
            top.Configure(FigmaBlendMode.Screen, 4, .25f);
            var icon = Add(Color.green, 10, 6, rootGroup.transform);
            icon.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            Render();
            Assert.AreEqual(2, rootGroup.CameraGlassCount);
            Assert.AreEqual(3, rootGroup.LiveBlendLayerCount);
            int revision = rootGroup.Revision;
            foreach (float red in new[] { .8f, .1f })
            {
                scene.color = new Color(red, 0, 0);
                Render();
                float middle = Mathf.Lerp(red * .75f, .2f, .25f);
                Assert.AreEqual(Mathf.Lerp(middle, 1, .25f), Red(64), .022f);
                Assert.AreEqual(0, Red(74), .012f);
                Assert.AreEqual(revision, rootGroup.Revision);
            }
            upper.PassThrough = false;
            Render();
            Assert.AreEqual(2, rootGroup.CameraGlassCount);
            Assert.IsFalse(upper.UsesLiveBlend);
            upper.gameObject.SetActive(false);
            Render();
            Assert.AreEqual(1, rootGroup.LiveBlendLayerCount);
            Assert.AreEqual(.10625f, Red(64), .017f);
        }

        [UnityTest]
        public IEnumerator IsolatedCompositeBlendsAsOneSourceAboveLiveGlass()
        {
            var scene = Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            Glass(group.transform, 10);
            var card = MaskGroup(group.transform);
            card.BlendMode = FigmaBlendMode.Screen;
            card.GetComponent<CanvasGroup>().alpha = .5f;
            Add(new Color(.6f, 0, 0), 0, 64, card.transform).gameObject.AddComponent<FigmaOpacitySource>();
            var shade = Add(new Color(.5f, 0, 0), 0, 64, card.transform);
            shade.gameObject.AddComponent<FigmaOpacitySource>();
            shade.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Multiply, 0);
            yield return null;
            Render();
            // 子组先在自身底色上得到 0.3，最后以 50% 滤色一次。切换父背景不能改变内部底色。
            Assert.AreEqual(1, group.CameraGlassCount);
            Assert.AreEqual(1, group.LiveBlendLayerCount);
            Assert.AreEqual(.7875f, Red(49), .02f);
            Assert.AreEqual(.15f, Red(80), .02f);
            int revision = card.Revision;
            scene.rectTransform.anchoredPosition = new Vector2(32, 0);
            Render();
            Assert.AreEqual(.15f, Red(49), .02f);
            Assert.AreEqual(.7875f, Red(80), .02f);
            Assert.AreEqual(revision, card.Revision);
            card.BlendMode = FigmaBlendMode.Normal;
            Render();
            Assert.AreEqual(0, group.LiveBlendLayerCount);
            Assert.AreEqual(.525f, Red(80), .02f);
        }

        [UnityTest]
        public IEnumerator IndependentBlendMasksRestoreEarlierGlassAndRespectLuminance()
        {
            var bg = Add(new Color(.8f, 0, 0), 0, 128);
            var group = MaskGroup(canvas.transform);
            var first = Gate(group.transform, 16, FigmaMaskMode.Alpha);
            first.color = new Color(1, 1, 1, .5f);
            Glass(group.transform, 4).Configure(FigmaBlendMode.Multiply, 4, .25f);
            var second = Gate(group.transform, -16, FigmaMaskMode.Luminance);
            var upper = Glass(group.transform, 4);
            upper.GetComponent<Image>().color = Color.white;
            upper.Configure(FigmaBlendMode.Screen, 4, .25f);
            yield return null;
            foreach (var scale in new[] { FigmaCompositeResolution.Full, FigmaCompositeResolution.Half })
            {
                group.Resolution = scale;
                bg.color = new Color(.8f, 0, 0);
                second.rectTransform.anchoredPosition = new Vector2(0, -16);
                second.color = Color.white;
                Render();
                Assert.AreEqual(2, group.LiveBlendLayerCount);
                Assert.AreEqual(2, group.CameraGlassCount);
                Assert.AreEqual(.7f, pixels.GetPixel(64, 48).r, .015f);
                Assert.AreEqual(.85f, pixels.GetPixel(64, 16).r, .015f);
                second.rectTransform.anchoredPosition = new Vector2(0, 16);
                second.color = new Color(.5f, .5f, .5f);
                Render();
                Assert.AreEqual(.7375f, pixels.GetPixel(64, 48).r, .016f);
                Assert.AreEqual(.8f, pixels.GetPixel(64, 16).r, .012f);
                int revision = group.Revision;
                bg.color = new Color(.2f, 0, 0);
                Render();
                Assert.AreEqual(.278125f, pixels.GetPixel(64, 48).r, .017f);
                Assert.AreEqual(revision, group.Revision);
                second.color = Color.black;
                Render();
                Assert.AreEqual(.175f, pixels.GetPixel(64, 48).r, .014f);
            }
        }

        [UnityTest]
        public IEnumerator NestedBlendSpansFadeAsAUnitAndProtectTheOuterForeground()
        {
            Add(new Color(.8f, 0, 0), 0, 128);
            var group = MaskGroup(canvas.transform);
            Glass(group.transform, 4).Configure(FigmaBlendMode.Multiply, 4, .25f);
            var sub = MaskGroup(group.transform);
            sub.PassThrough = true;
            var fade = sub.GetComponent<CanvasGroup>();
            fade.alpha = .5f;
            var middle = Glass(sub.transform, 4);
            middle.GetComponent<Image>().color = Color.white;
            middle.Configure(FigmaBlendMode.Screen, 4, .25f);
            var gate = Gate(sub.transform, 16, FigmaMaskMode.Vector);
            Glass(sub.transform, 4).Configure(FigmaBlendMode.Multiply, 4, .25f);
            var icon = Add(Color.green, 10, 6, group.transform);
            icon.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            Render();
            Assert.AreEqual(3, group.CameraGlassCount);
            Assert.AreEqual(4, group.LiveBlendLayerCount);
            // 底层得到 0.6。中间层滤色到 0.7，上半区再叠底至 0.525，最后全组只淡出一次。
            Assert.AreEqual(.5625f, pixels.GetPixel(64, 48).r, .019f);
            Assert.AreEqual(.65f, pixels.GetPixel(64, 16).r, .019f);
            Assert.Less(pixels.GetPixel(74, 48).r, .01f);
            gate.color = new Color(1, 1, 1, .5f);
            Render();
            Assert.AreEqual(.60625f, pixels.GetPixel(64, 48).r, .019f);
            fade.alpha = 0;
            Render();
            Assert.AreEqual(1, group.LiveBlendLayerCount);
            Assert.AreEqual(.6f, pixels.GetPixel(64, 48).r, .018f);
        }

        [UnityTest]
        public IEnumerator FourMaskedBlendsRecoverAfterFifthScopeIsRemoved()
        {
            Add(Color.white, 0, 128);
            var group = MaskGroup(canvas.transform);
            var sub = MaskGroup(group.transform);
            sub.PassThrough = true;
            for (int i = 0; i < 4; i++)
            {
                var gate = Gate(sub.transform, 16, FigmaMaskMode.Alpha);
                gate.color = new Color(1, 1, 1, .5f);
                Glass(sub.transform, 4).Configure(FigmaBlendMode.Multiply, 4, .25f);
            }
            yield return null;
            Render();
            Assert.AreEqual(4, group.LiveBlendLayerCount);
            Assert.AreEqual(Mathf.Pow(.875f, 4), pixels.GetPixel(64, 48).r, .022f);
            Assert.Greater(pixels.GetPixel(64, 16).r, .99f);
            var fade = sub.GetComponent<CanvasGroup>();
            fade.alpha = .5f;
            Render();
            Assert.AreEqual(0, group.CameraGlassCount);
            Assert.AreEqual(0, group.LiveBlendLayerCount);
            Assert.AreEqual(64 * 64 * 4, group.CachedBytes);
            fade.alpha = 1;
            Render();
            Assert.AreEqual(4, group.CameraGlassCount);
            Assert.AreEqual(Mathf.Pow(.875f, 4), pixels.GetPixel(64, 48).r, .022f);
        }

        [UnityTest]
        public IEnumerator InvisibleUpperSpanDoesNotChangeLowerSoftEdge()
        {
            Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            var lowerGate = Gate(group.transform, 16, FigmaMaskMode.Alpha);
            lowerGate.color = new Color(1, 1, 1, .45f);
            var lower = Glass(group.transform, 16);
            lower.GetComponent<Image>().color = new Color(.6f, .6f, .6f);
            lower.Configure(FigmaBlendMode.Multiply, 16, .25f);
            var upperGate = Gate(group.transform, -16, FigmaMaskMode.Vector);
            var upper = Glass(group.transform, 2);
            upper.Configure(FigmaBlendMode.Screen, 2, .25f);
            yield return null;
            Render();
            var original = pixels.GetPixels32();
            upper.enabled = false;
            Render();
            for (int y = 34; y < 60; y++)
                for (int x = 38; x < 90; x++)
                    Assert.AreEqual(original[y * 128 + x].r / 255f, pixels.GetPixel(x, y).r, .008f);
            // 下层不透明的正片叠底仍能响应动态背景，遮挡上层移入时也不能抹掉下层的大半径。
            lowerGate.color = Color.white;
            lower.GetComponent<Image>().sprite = tile;
            lower.Configure(FigmaBlendMode.Multiply, 16, 1);
            Render();
            float edge = pixels.GetPixel(65, 44).r;
            Assert.Greater(edge, .13f);
            upperGate.rectTransform.anchoredPosition = new Vector2(0, 16);
            upper.enabled = true;
            Render();
            Assert.Greater(pixels.GetPixel(65, 44).r, .13f);
            lowerGate.color = new Color(1, 1, 1, .5f);
            Render();
            Assert.AreEqual(.5f * edge, pixels.GetPixel(65, 44).r, .032f);
        }

        [UnityTest]
        public IEnumerator ResizingMaskChannelsAndBlendAtlasPreservesEveryLayer()
        {
            Add(new Color(.8f, 0, 0), 0, 128);
            var group = MaskGroup(canvas.transform);
            Gate(group.transform, 16, FigmaMaskMode.Alpha);
            Glass(group.transform, 4).Configure(FigmaBlendMode.Multiply, 4, .25f);
            var secondGate = Gate(group.transform, 16, FigmaMaskMode.Vector);
            var top = Glass(group.transform, 4);
            top.GetComponent<Image>().color = Color.white;
            top.Configure(FigmaBlendMode.Screen, 4, .25f);
            yield return null;
            int two = 4;
#if UNITY_2021_2_OR_NEWER
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16)) two = 2;
#endif
            int one = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) ? 1 : two;
            for (int i = 0; i < 2; i++)
            {
                // 两个玻璃层、输出、两格底色，再加独立的透射率和蒙版权重。
                secondGate.gameObject.SetActive(true);
                top.Configure(FigmaBlendMode.Screen, 4, .25f);
                Render();
                Assert.AreEqual(64 * 64 * (20 + two * 2), group.CachedBytes);
                Assert.AreEqual(.7f, pixels.GetPixel(64, 48).r, .02f);
                secondGate.gameObject.SetActive(false);
                top.Configure(FigmaBlendMode.Normal, 4, .25f);
                Render();
                Assert.AreEqual(64 * 64 * (16 + one * 2), group.CachedBytes);
                Assert.AreEqual(.7f, pixels.GetPixel(64, 48).r, .02f);
                Assert.AreEqual(.8f, pixels.GetPixel(64, 16).r, .015f);
            }
        }

        [UnityTest]
        public IEnumerator ExcessMixedPanesDoNotReplayAPartialBlend()
        {
            Add(Color.white, 0, 128);
            var group = MaskGroup(canvas.transform);
            FigmaLayerEffect top = null;
            for (int i = 0; i < 5; i++)
            {
                top = Glass(group.transform, 4);
                top.Configure(FigmaBlendMode.Multiply, 4, .25f);
            }
            yield return null;
            Render();
            Assert.AreEqual(0, group.LiveBlendLayerCount);
            Assert.AreEqual(0, group.CameraGlassCount);
            top.gameObject.SetActive(false);
            Render();
            Assert.AreEqual(4, group.LiveBlendLayerCount);
            Assert.AreEqual(Mathf.Pow(.75f, 4), Red(64), .02f);
        }

        [UnityTest]
        public IEnumerator MixedGlassChainUsesDrawingOrderAndReleasesAtlas()
        {
            var bg = Add(new Color(.8f, 0, 0), 0, 128);
            var group = MaskGroup(canvas.transform);
            Add(new Color(0, 0, 0, .25f), 0, 64, group.transform).gameObject.AddComponent<FigmaOpacitySource>();
            var modes = new[] { FigmaBlendMode.Multiply, FigmaBlendMode.Screen,
                FigmaBlendMode.Difference, FigmaBlendMode.Exclusion };
            var colors = new[] { .2f, .6f, .85f, .4f };
            var layers = new FigmaLayerEffect[4];
            for (int i = 0; i < 4; i++)
            {
                var fx = layers[i] = Glass(group.transform, 5);
                fx.GetComponent<Image>().color = new Color(colors[i], 0, 0);
                fx.Configure(modes[i], 5, .25f);
            }
            var icon = Add(Color.green, 9, 6, group.transform);
            icon.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            for (int n = 4; n >= 1; n--)
            {
                Render();
                Assert.AreEqual(n, group.LiveBlendLayerCount);
                Assert.AreEqual(n, group.CameraGlassCount);
                int revision = group.Revision;
                foreach (float red in new[] { .8f, .12f })
                {
                    bg.color = new Color(red, 0, 0);
                    Render();
                    float v = red * .75f;
                    v = Mathf.Lerp(v, v * colors[0], .25f);
                    if (n > 1) v = Mathf.Lerp(v, v + (1 - v) * colors[1], .25f);
                    if (n > 2) v = Mathf.Lerp(v, Mathf.Abs(v - colors[2]), .25f);
                    if (n > 3) v = Mathf.Lerp(v, v + colors[3] - 2 * v * colors[3], .25f);
                    Assert.AreEqual(v, Red(64), .022f, "panes " + n);
                    Assert.Less(Red(73), .01f);
                    Assert.AreEqual(revision, group.Revision);
                }
                long bytes = group.CachedBytes;
                layers[n - 1].gameObject.SetActive(false);
                Render();
                Assert.Less(group.CachedBytes, bytes);
            }
            Assert.AreEqual(0, group.LiveBlendLayerCount);
            Assert.AreEqual(64 * 64 * 4, group.CachedBytes);
        }

        [UnityTest]
        public IEnumerator MixedGlassKeepsOpaqueLowerResponseAndNormalTop()
        {
            var bg = Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            var lower = Glass(group.transform, 4);
            lower.GetComponent<Image>().sprite = tile;
            lower.GetComponent<Image>().color = new Color(.6f, .25f, .5f);
            lower.Configure(FigmaBlendMode.Multiply, 4, 1);
            var top = Glass(group.transform, 18);
            top.Configure(FigmaBlendMode.Screen, 18, .25f);
            yield return null;
            foreach (var scale in new[] { FigmaCompositeResolution.Full, FigmaCompositeResolution.Half })
            {
                group.Resolution = scale;
                Render();
                Assert.AreEqual(2, group.LiveBlendLayerCount);
                Assert.Greater(Red(65), .07f);
                Assert.Greater(Red(49), .48f);
                top.Configure(FigmaBlendMode.Normal, 18, .25f);
                Render();
                Assert.That(Red(49), Is.InRange(.34f, .48f));
                bg.rectTransform.anchoredPosition = new Vector2(-64, 0);
                Render();
                Assert.Less(Red(65), .015f);
                bg.rectTransform.anchoredPosition = new Vector2(-32, 0);
                top.Configure(FigmaBlendMode.Screen, 18, .25f);
            }
        }

        [UnityTest]
        public IEnumerator RangeWeightsMixedGlassOnceEvenWhenLowerIsOpaque()
        {
            var bg = Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            var gate = Gate(group.transform, 16, FigmaMaskMode.Alpha);
            var lower = Glass(group.transform, 5);
            lower.GetComponent<Image>().sprite = tile;
            lower.GetComponent<Image>().color = new Color(.6f, 0, 0);
            lower.Configure(FigmaBlendMode.Multiply, 5, 1);
            var upper = Glass(group.transform, 16);
            upper.GetComponent<Image>().color = Color.white;
            upper.Configure(FigmaBlendMode.Screen, 16, .25f);
            var icon = Add(Color.green, -10, 6, group.transform);
            icon.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            foreach (var scale in new[] { FigmaCompositeResolution.Full, FigmaCompositeResolution.Half })
            {
                group.Resolution = scale;
                gate.color = Color.white;
                Render();
                Assert.AreEqual(2, group.LiveBlendLayerCount);
                float edge = pixels.GetPixel(65, 44).r;
                Assert.Greater(edge, .34f, "不透明下层应保留模糊后的相机响应");
                Assert.Less(pixels.GetPixel(65, 18).r, .012f);
                Assert.Less(pixels.GetPixel(54, 44).r, .012f);
                gate.color = new Color(1, 1, 1, .5f);
                Render();
                Assert.AreEqual(edge * .5f, pixels.GetPixel(65, 44).r, .018f);
                Assert.AreEqual(.5f, pixels.GetPixel(54, 44).r, .016f);
                int revision = group.Revision;
                bg.rectTransform.anchoredPosition = new Vector2(-64, 0);
                Render();
                Assert.AreEqual(.125f, pixels.GetPixel(65, 44).r, .015f);
                Assert.AreEqual(revision, group.Revision);
                bg.rectTransform.anchoredPosition = new Vector2(-32, 0);
            }
        }

        [UnityTest]
        public IEnumerator MaskedBlendPreservesBlurBeforeRangeAndFollowsMaskMotion()
        {
            Add(Color.white, -32);
            var group = MaskGroup(canvas.transform);
            Glass(group.transform, 16);
            var gate = Gate(group.transform, 16, FigmaMaskMode.Luminance);
            var top = Glass(group.transform, 4);
            top.GetComponent<Image>().color = Color.white;
            top.Configure(FigmaBlendMode.Screen, 4, .25f);
            yield return null;
            Render();
            Assert.AreEqual(2, group.CameraGlassCount);
            Assert.AreEqual(1, group.LiveBlendLayerCount);
            float full = pixels.GetPixel(65, 44).r;
            Assert.AreEqual(.8125f, pixels.GetPixel(48, 44).r, .03f);
            gate.color = Color.black;
            Render();
            float below = pixels.GetPixel(65, 44).r;
            Assert.Greater(below, .12f, "未被选中的范围下仍有普通玻璃");
            Assert.Greater(full, below + .07f);
            gate.color = new Color(.5f, .5f, .5f);
            Render();
            Assert.AreEqual(.5f * (below + full), pixels.GetPixel(65, 44).r, .022f);
            gate.GetComponent<FigmaOpacitySource>().MaskMode = FigmaMaskMode.Vector;
            gate.rectTransform.anchoredPosition = new Vector2(0, -16);
            Render();
            Assert.AreEqual(below, pixels.GetPixel(65, 44).r, .01f);
            // 上下边界会截去不同方向的采样路径。移动后要和同一位置的无蒙版结果对照。
            float moved = pixels.GetPixel(65, 19).r;
            gate.gameObject.SetActive(false);
            Render();
            Assert.AreEqual(moved, pixels.GetPixel(65, 19).r, .012f);
            Assert.AreEqual(full, pixels.GetPixel(65, 44).r, .012f);
        }

        [UnityTest]
        public IEnumerator GlassBlendMatchesStandaloneForEveryModeAndOpaqueSource()
        {
            camera.backgroundColor = new Color(.62f, .38f, .8f);
            var group = MaskGroup(canvas.transform);
            group.rectTransform.anchoredPosition = new Vector2(32, 0);
            var glassFx = Glass(group.transform, 5);
            var image = glassFx.GetComponent<Image>();
            image.color = new Color(.38f, .62f, .43f);
            var reference = Add(image.color, -32);
            var standalone = reference.gameObject.AddComponent<FigmaLayerEffect>();
            yield return null;
            foreach (var sprite in new[] { pane, tile })
            {
                reference.sprite = image.sprite = sprite;
                foreach (FigmaBlendMode mode in Enum.GetValues(typeof(FigmaBlendMode)))
                {
                    if (mode == FigmaBlendMode.Normal) continue;
                    standalone.Configure(mode, 5, .25f);
                    glassFx.Configure(mode, 5, .25f);
                    Render();
                    Assert.IsTrue(group.UsesLiveBlend, mode.ToString());
                    var expected = pixels.GetPixel(32, 32);
                    var actual = pixels.GetPixel(96, 32);
                    for (int i = 0; i < 3; i++)
                        Assert.AreEqual(expected[i], actual[i], .022f, mode + " " + i);
                }
            }
        }

        [UnityTest]
        public IEnumerator LiveBlendRespectsLowerColorOcclusionAndGroupFade()
        {
            var bg = Add(new Color(.8f, 0, 0), 0, 128);
            var group = MaskGroup(canvas.transform);
            Add(new Color(0, 0, 0, .25f), 0, 64, group.transform).gameObject.AddComponent<FigmaOpacitySource>();
            var fx = Glass(group.transform, 8);
            fx.GetComponent<Image>().color = new Color(.5f, .5f, .5f);
            fx.Configure(FigmaBlendMode.Multiply, 8, .25f);
            var icon = Add(Color.green, 10, 6, group.transform);
            icon.gameObject.AddComponent<FigmaOpacitySource>();
            yield return null;
            Render();
            Assert.IsTrue(group.UsesLiveBlend);
            Assert.AreEqual(.8f * .75f * .875f, Red(64), .018f);
            Assert.Less(Red(74), .01f);
            int revision = group.Revision;
            bg.color = new Color(.4f, 0, 0);
            Render();
            Assert.AreEqual(.4f * .75f * .875f, Red(64), .018f);
            Assert.AreEqual(revision, group.Revision);
            fx.Configure(FigmaBlendMode.Screen, 8, .25f);
            icon.color = new Color(0, 1, 0, .5f);
            Render();
            float screen = .3f + .7f * .5f * .25f;
            Assert.AreEqual(screen, Red(64), .018f);
            Assert.AreEqual(screen * .5f, Red(74), .018f);
            group.GetComponent<CanvasGroup>().alpha = .5f;
            Render();
            Assert.AreEqual((screen + .4f) * .5f, Red(64), .02f);
            fx.Configure(FigmaBlendMode.Normal, 8, .25f);
            Render();
            Assert.IsFalse(group.UsesLiveBlend);
            Assert.LessOrEqual(group.CachedBytes, 64 * 64 * 8);
        }

        [UnityTest]
        public IEnumerator IsolatedNormalGroupReplaysGlassButKeepsNestedBlendLocal()
        {
            var stripe = Add(Color.white, -32);
            var outer = MaskGroup(canvas.transform);
            var inner = MaskGroup(outer.transform);
            Add(new Color(0, 0, 0, .22f), 0, 64, inner.transform).gameObject.AddComponent<FigmaOpacitySource>();
            Glass(inner.transform, 6);
            Glass(inner.transform, 15);
            yield return null;
            Render();
            Assert.IsFalse(inner.PassThrough);
            Assert.AreEqual(2, outer.CameraGlassCount);
            float edge = Red(65);
            Assert.Greater(edge, .08f);
            var revision = outer.Revision;
            stripe.rectTransform.anchoredPosition = new Vector2(-64, 0);
            Render();
            Assert.Less(Red(65), .01f);
            Assert.AreEqual(revision, outer.Revision);
            stripe.rectTransform.anchoredPosition = new Vector2(-32, 0);
            inner.GetComponent<CanvasGroup>().alpha = .5f;
            Render();
            Assert.AreEqual(edge * .5f, Red(65), .025f);
            // 内部新增非普通混合后恢复隔离，不能将它直接混入父背景。
            var top = Add(Color.white, 0, 64, inner.transform);
            top.gameObject.AddComponent<FigmaOpacitySource>();
            top.gameObject.AddComponent<FigmaLayerEffect>().Configure(FigmaBlendMode.Multiply, 0);
            Render();
            Assert.AreEqual(0, outer.CameraGlassCount);
            Assert.IsTrue(outer.IsCompositing);
        }

        [UnityTest]
        public IEnumerator BlendModesReadEarlierLayersAndDetachCleanly()
        {
            var lower = Add(Color.red,0);
            var upper = Add(Color.green,0);
            var fx = upper.gameObject.AddComponent<FigmaLayerEffect>();
            yield return null;
            foreach (FigmaBlendMode mode in Enum.GetValues(typeof(FigmaBlendMode)))
            {
                fx.Configure(mode,0);
                Render();
                var rgb = pixels.GetPixel(64,32);
                bool red = mode == FigmaBlendMode.Screen || mode == FigmaBlendMode.Overlay ||
                    mode == FigmaBlendMode.Lighten || mode == FigmaBlendMode.SoftLight ||
                    mode == FigmaBlendMode.Difference || mode == FigmaBlendMode.Exclusion ||
                    mode == FigmaBlendMode.ColorDodge || mode == FigmaBlendMode.ColorBurn || mode == FigmaBlendMode.LinearDodge;
                bool green = mode == FigmaBlendMode.Normal || mode == FigmaBlendMode.Screen ||
                    mode == FigmaBlendMode.Lighten || mode == FigmaBlendMode.HardLight ||
                    mode == FigmaBlendMode.Difference || mode == FigmaBlendMode.Exclusion || mode == FigmaBlendMode.LinearDodge;
                Assert.AreEqual(red ? 1 : 0, rgb.r,.02f,mode.ToString());
                Assert.AreEqual(green ? 1 : 0, rgb.g,.02f,mode.ToString());
                Assert.Less(rgb.b,.02f,mode.ToString());
            }
            fx.Configure(FigmaBlendMode.Multiply,0);
            lower.color = Color.white;
            Render();
            Assert.Greater(pixels.GetPixel(64,32).g,.98f);
            fx.enabled = false;
            Assert.AreEqual(upper.defaultMaterial,upper.materialForRendering);
        }

        [TearDown]
        public void TearDown()
        {
            if (camera) camera.targetTexture = null;
            if (target) { RenderTexture.active = saved; target.Release(); }
            foreach (var obj in new Object[] { root, target, pixels, tile, pane, white, glass })
                if (obj) Object.Destroy(obj);
        }
    }
}
