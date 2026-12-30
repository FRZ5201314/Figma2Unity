using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Sprites;
using UnityEngine.UI;

namespace FigmaUiImporter
{
    /// <summary>独立切图的节点混合模式，数值与 FigmaBlend.cginc 一致。</summary>
    public enum FigmaBlendMode
    {
        Normal = 0, Multiply, Screen, Overlay, Darken, Lighten, HardLight, SoftLight,
        Difference, Exclusion, ColorDodge, ColorBurn, LinearBurn, LinearDodge
    }

    /// <summary>均衡、精细、快速分别使用 24、48、12 个采样点。</summary>
    public enum FigmaBlurQuality { Balanced, High, Fast, FastOnMobile }

    /// <summary>内置管线按画序采样，URP 使用 Renderer Feature 提供的同帧背景。</summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(Image))]
    public sealed class FigmaLayerEffect : MonoBehaviour, IMaterialModifier
    {
        [SerializeField] private FigmaBlendMode blendMode;
        [SerializeField, Min(0)] private float blurRadius;
        [SerializeField, Range(0, 1)] private float coverageAlpha;
        private readonly FigmaLiveMaterial live = new FigmaLiveMaterial();

        [SerializeField] private FigmaBlurQuality quality;
        private static readonly HashSet<FigmaLayerEffect> active = new HashSet<FigmaLayerEffect>();

        /// <summary>只有安装受支持版本且已选用 URP 的工程才使用对应材质。</summary>
        public static bool IsUniversal
        {
            get
            {
#if FIGMA_URP
                var pipeline = GraphicsSettings.currentRenderPipeline;
                return pipeline && pipeline.GetType().FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset";
#else
                return false;
#endif
            }
        }

        /// <summary>本机是否支持内置画面抓取或 URP 背景采样。</summary>
        public static bool SupportsBackdrop => (!GraphicsSettings.currentRenderPipeline || IsUniversal) &&
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && SystemInfo.graphicsShaderLevel >= 30;

        /// <summary>运行时调整采样预算，不影响图层覆盖率和模糊半径。</summary>
        public FigmaBlurQuality Quality
        {
            get => quality;
            set { if (quality != value) { quality = value; Dirty(); } }
        }

        /// <summary>本机实际使用的采样档。移动端自动档在其他平台保留默认质量。</summary>
        public FigmaBlurQuality EffectiveQuality => quality != FigmaBlurQuality.FastOnMobile ? quality :
            Application.isMobilePlatform ? FigmaBlurQuality.Fast : FigmaBlurQuality.Balanced;

        /// <summary>Renderer Feature 在没有效果面板时跳过采样。</summary>
        public static bool HasActiveEffects
        {
            get
            {
                foreach (var effect in active)
                    if (effect && effect.NeedsCamera()) return true;
                return false;
            }
        }

        private bool NeedsCamera()
        {
            if (blurRadius <= 0 && blendMode == FigmaBlendMode.Normal) return false;
            var group = transform.parent ? transform.parent.GetComponent<FigmaOpacityGroup>() : null;
            return !group || group.SamplesCamera(this);
        }

        internal bool IsOverlay
        {
            get
            {
                var canvas = GetComponent<Image>().canvas;
                return canvas && canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay;
            }
        }

        /// <summary>只有屏幕叠加画布需要保存相机透明阶段的输出。</summary>
        public static bool HasOverlayEffects
        {
            get
            {
                foreach (var effect in active)
                    if (effect && effect.IsOverlay && effect.NeedsCamera()) return true;
                return false;
            }
        }

        /// <summary>混合在切图自身的透明度之前计算。</summary>
        public FigmaBlendMode BlendMode => blendMode;

        /// <summary>模糊半径以设计单位计，零表示仅混合颜色。</summary>
        public float BlurRadius => blurRadius;

        /// <summary>纯色玻璃覆盖像素的最大 Alpha。旧切图未知时从边缘近似。</summary>
        public float CoverageAlpha => coverageAlpha;

        /// <summary>设置切图效果。改变数值或启停时同步刷新 UI 材质。</summary>
        public void Configure(FigmaBlendMode mode, float radius, float alpha = 0f)
        {
            blendMode = mode;
            blurRadius = Mathf.Max(0, radius);
            coverageAlpha = Mathf.Clamp01(alpha);
            Dirty();
        }

        private void Dirty()
        {
            var image = GetComponent<Image>();
            if (image) image.SetMaterialDirty();
        }

        private static void ResetCamera(ScriptableRenderContext context, Camera camera)
        {
            // 未安装采样功能或不支持的相机不能读到其他相机或上一帧的背景。
            Shader.SetGlobalFloat("_FigmaSceneReady", 0f);
            if (camera.cameraType == CameraType.Game && !camera.targetTexture)
                Shader.SetGlobalFloat("_FigmaOverlayReady", 0f);
        }

        private void OnEnable()
        {
            if (active.Add(this) && active.Count == 1)
                RenderPipelineManager.beginCameraRendering += ResetCamera;
            Dirty();
        }

        private void OnCanvasHierarchyChanged() => Dirty();
        private void OnValidate() => Dirty();
        private void OnDidApplyAnimationProperties() => Dirty();
        private void OnDisable()
        {
            if (active.Remove(this) && active.Count == 0)
                RenderPipelineManager.beginCameraRendering -= ResetCamera;
            live.Release();
            Dirty();
        }

        /// <summary>保留 UGUI 遮罩产生的模板状态，禁用时原样返回原材质。</summary>
        public Material GetModifiedMaterial(Material original)
        {
            if (!isActiveAndEnabled || !SupportsBackdrop || (blurRadius <= 0 && blendMode == FigmaBlendMode.Normal))
                return original;
            var image = GetComponent<Image>();
            if (!image || image.material != image.defaultMaterial) return original;
            var sprite = image.overrideSprite;
            var uv = sprite ? DataUtility.GetOuterUV(sprite) : new Vector4(0, 0, 1, 1);
            var mask = new Rect(0, 0, 1, 1);
            return live.Build(original, this, image.mainTexture, uv, mask, false);
        }
    }

    /// <summary>每个绘制对象独立维护材质，避免共用模板材质的面板互相覆盖参数。</summary>
    internal sealed class FigmaLiveMaterial
    {
        private Material instance;
        private bool universal;

        internal Material Build(Material original, FigmaLayerEffect effect, Texture mask, Vector4 uv,
            Rect maskRect, bool group, float maskOpacity = 1f, Texture transmission = null,
            Vector2 groupSize = default, FigmaGlassStack stack = null)
        {
            if (!original || !effect || !FigmaLayerEffect.SupportsBackdrop) return original;
            if (instance && universal != FigmaLayerEffect.IsUniversal) Release();
            if (!instance)
            {
                universal = FigmaLayerEffect.IsUniversal;
                var shader = Resources.Load<Shader>(universal ? "FigmaUniversalBackdrop" : "FigmaLiveBackdrop");
                if (!shader || !shader.isSupported) return original;
                instance = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            instance.CopyPropertiesFromMaterial(original);
            if (effect.EffectiveQuality == FigmaBlurQuality.High) instance.EnableKeyword("FIGMA_HIGH");
            else instance.DisableKeyword("FIGMA_HIGH");
            if (effect.EffectiveQuality == FigmaBlurQuality.Fast) instance.EnableKeyword("FIGMA_FAST");
            else instance.DisableKeyword("FIGMA_FAST");
            instance.DisableKeyword("FIGMA_STACK");
            if (stack != null && stack.Count > 0)
            {
                instance.DisableKeyword("FIGMA_JOINT");
                instance.EnableKeyword("FIGMA_STACK");
                stack.Bind(instance, groupSize);
            }
            else if (transmission)
            {
                instance.EnableKeyword("FIGMA_JOINT");
                instance.SetTexture("_Transmission", transmission);
                instance.SetVector("_GroupSize", new Vector4(groupSize.x, groupSize.y, 0, 0));
            }
            else instance.DisableKeyword("FIGMA_JOINT");
            if (universal) instance.SetFloat("_FigmaIsOverlay", effect.IsOverlay ? 1 : 0);
            // PNG 可能包含阴影，模糊采样只覆盖效果的设计边界。
            var clip = GlassClip(effect);
            instance.SetFloat("_GlassOpacity", Mathf.Clamp01(maskOpacity));
            instance.SetVector("_GlassClip", clip);
            instance.SetTexture("_GlassTex", mask);
            instance.SetVector("_GlassUV", uv);
            instance.SetVector("_GlassRect", new Vector4(maskRect.x, maskRect.y, maskRect.width, maskRect.height));
            instance.SetVector("_LiveParams", new Vector4(effect.BlurRadius, effect.CoverageAlpha,
                group ? 0 : (int)effect.BlendMode, group ? 1 : 0));
            return instance;
        }

        internal static Vector4 GlassClip(FigmaLayerEffect effect)
        {
            var clip = new Vector4(0, 0, 1, 1);
            var binding = effect.GetComponent<FigmaLayerBinding>();
            if (binding && binding.HasBlurInfo)
            {
                var outer = binding.BlurInfo.exportBounds;
                var inner = binding.BlurInfo.bounds;
                if (outer.width > 0 && outer.height > 0 && inner.width > 0 && inner.height > 0)
                    clip = new Vector4((inner.xMin - outer.xMin) / outer.width, (outer.yMax - inner.yMax) / outer.height,
                        (inner.xMax - outer.xMin) / outer.width, (outer.yMax - inner.yMin) / outer.height);
            }
            return clip;
        }

        internal void Release()
        {
            if (!instance) return;
            if (Application.isPlaying) Object.Destroy(instance);
            else Object.DestroyImmediate(instance);
            instance = null;
        }
    }
}
