using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Sprites;
using UnityEngine.UI;

namespace FigmaUiImporter
{
    /// <summary>合成缓存的分辨率。移动端可单独降档，不改变布局和设计模糊半径。</summary>
    public enum FigmaCompositeResolution { Full, Half, HalfOnMobile }

    /// <summary>按原始切图顺序自底向上绘制独立图层组，让 CanvasGroup 对最终颜色应用一次透明度。</summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(CanvasGroup), typeof(CanvasRenderer))]
    public sealed class FigmaOpacityGroup : MaskableGraphic
    {
        private struct Slice
        {
            public Texture texture;
            public Rect rect, uv;
            public Color tint;
            public FigmaBlendMode blend;
            public FigmaLayerEffect glass;
            public float radius, coverage;
            public FigmaBlurQuality quality;

            public int revision;
            public FigmaMaskMode channel;
            public FigmaOpacityGroup through;
            public Texture mask;
            public Vector4 maskUV;
            public Rect maskRect;
            public float maskOpacity;

            public Rect MaskInParent(RenderTexture target) =>
                new Rect((rect.x + maskRect.x * rect.width) / target.width,
                    1 - (rect.yMax - maskRect.y * rect.height) / target.height,
                    maskRect.width * rect.width / target.width, maskRect.height * rect.height);

            public bool Same(Slice other) => texture == other.texture && rect == other.rect &&
                uv == other.uv && tint == other.tint && blend == other.blend && glass == other.glass &&
                radius == other.radius && coverage == other.coverage && quality == other.quality &&
                revision == other.revision && channel == other.channel && through == other.through &&
                mask == other.mask && maskRect == other.maskRect &&
                maskUV == other.maskUV && maskOpacity == other.maskOpacity;
        }

        private readonly List<Slice> current = new List<Slice>();
        private readonly List<Slice> previous = new List<Slice>();
        private RenderTexture output, transmission;
        private Slice cameraSlice;
        private readonly FigmaGlassStack stack = new FigmaGlassStack();
        private bool renderRoot, normalContent;
        private int blendIndex = -1, blendEnd;

        /// <summary>根组是否按画序在实时相机背景上计算玻璃及其上方图层的混合。</summary>
        public bool UsesLiveBlend => LiveBlendLayerCount > 0;

        /// <summary>自首个实时混合层起，按序计算颜色的图层数。包括中间的普通图层、独立组和分段时的前景。</summary>
        public int LiveBlendLayerCount => IsCompositing ? stack.Blend.Count : 0;

        /// <summary>当前合成是否按下层的逐像素透射率联合采样相机与组内背景。</summary>
        public bool UsesJointSampling => IsCompositing && cameraSlice.glass && (transmission || stack.Count > 0);

        /// <summary>当前沿相机路径处理的玻璃层数。超过四层的后续玻璃保留组内模糊。</summary>
        public int CameraGlassCount => IsCompositing && cameraSlice.glass ? Mathf.Max(1, stack.Count) : 0;
        private Material blender;
        private bool ready, empty;
        [SerializeField] private FigmaBlendMode blendMode;
        [SerializeField, HideInInspector] private string sourceId;
        [SerializeField] private bool passThrough;
        private bool dependsOnBackdrop;
        [SerializeField] private FigmaCompositeResolution resolution;

        /// <summary>半分辨率沿子树生效，子组可单独降档。</summary>
        public FigmaCompositeResolution Resolution { get => resolution; set => resolution = value; }

        /// <summary>当前组常驻颜色、透射率和蒙版权重纹理的估算字节数，不含子组、对齐和临时缓冲。</summary>
        public long CachedBytes => (output && output.IsCreated() ? 4L * output.width * output.height : 0L) +
            (transmission && transmission.IsCreated() ? (transmission.format == RenderTextureFormat.R8 ? 1L : 4L)
                * transmission.width * transmission.height : 0L) + stack.Bytes + stack.Blend.Bytes;

        /// <summary>设计组 ID。与同节点的底色切图使用不同的同步键。</summary>
        public string SourceId { get => sourceId; set => sourceId = value; }

        /// <summary>允许子层在父合成组已有的底色上混合，仅适用于普通组混合模式。</summary>
        public bool PassThrough { get => passThrough; set => passThrough = value; }

        /// <summary>在父合成组中使用的混合模式，应用于整个子组。</summary>
        public FigmaBlendMode BlendMode { get => blendMode; set => blendMode = value; }

        /// <summary>每次实际重绘才递增。父级据此识别同一纹理上的内容更新。</summary>
        public int Revision { get; private set; }
        private readonly FigmaLiveMaterial live = new FigmaLiveMaterial();

        /// <summary>复用预乘的组内计算，在实际 UI 绘制时补入同一帧的相机贡献。</summary>
        public override Material GetModifiedMaterial(Material original)
        {
            var material = base.GetModifiedMaterial(original);
            if (!IsCompositing || !cameraSlice.glass) return material;
            return live.Build(material, cameraSlice.glass, cameraSlice.mask, cameraSlice.maskUV,
                cameraSlice.MaskInParent(output), true, cameraSlice.maskOpacity, transmission,
                rectTransform.rect.size, stack);
        }

        /// <summary>只在合成图有效时隐藏子图。预检、资源失效或不支持的布局继续由原始 Image 绘制。</summary>
        public bool IsCompositing => ready && isActiveAndEnabled && output && output.IsCreated();

        // 内层玻璃如果已在祖先的纹理中处理，URP 无须为它再复制相机背景。
        internal bool SamplesCamera(FigmaLayerEffect effect)
        {
            if (!IsCompositing) return true;
            var parent = transform.parent ? transform.parent.GetComponent<FigmaOpacityGroup>() : null;
            return parent && parent.IsCompositing ? parent.SamplesCamera(effect) : cameraSlice.glass == effect;
        }

        /// <summary>使用正常 UI 材质绘制合成结果，保留父级裁剪和透明度。</summary>
        // Unity 2019 的编译器无法从返回值推断两个纹理分支的公共类型。
        public override Texture mainTexture => output ? (Texture)output : Texture2D.whiteTexture;

        protected override void OnEnable()
        {
            base.OnEnable();
#if UNITY_2021_1_OR_NEWER
            Canvas.preWillRenderCanvases += Refresh;
#else
            Canvas.willRenderCanvases += Refresh;
#endif
        }

        protected override void OnDisable()
        {
#if UNITY_2021_1_OR_NEWER
            Canvas.preWillRenderCanvases -= Refresh;
#else
            Canvas.willRenderCanvases -= Refresh;
#endif
            ResetOutput();
            live.Release();
            if (blender) DestroyTemporary(blender);
            blender = null;
            base.OnDisable();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            var parent = transform.parent ? transform.parent.GetComponent<FigmaOpacityGroup>() : null;
            if (IsCompositing && (!parent || !parent.IsCompositing)) base.OnPopulateMesh(vh);
            else vh.Clear();
        }

        private static void DestroyTemporary(Object item)
        {
            if (Application.isPlaying) Destroy(item);
            else DestroyImmediate(item);
        }

        private void SetReady(bool active)
        {
            if (ready == active) return;
            ready = active;
            SetAllDirty();
            for (int i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i).GetComponent<FigmaOpacityGroup>();
                if (child) child.SetVerticesDirty();
            }
            foreach (var layer in GetComponentsInChildren<FigmaOpacitySource>(true))
                layer.GetComponent<Image>().SetVerticesDirty();
        }

        private void ReleaseTransmission()
        {
            if (!transmission) return;
            transmission.Release();
            DestroyTemporary(transmission);
            transmission = null;
        }

        // 只保留玻璃下方的透射率，不缓存相机画面。相机移动无需重绘静态合成树。
        private void CaptureTransmission(RenderTexture lower, Slice glass)
        {
            if (!transmission || !transmission.IsCreated())
            {
                ReleaseTransmission();
                var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                    ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
                transmission = new RenderTexture(lower.width, lower.height, 0, format, RenderTextureReadWrite.Linear)
                {
                    name = "Figma transmission", hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
                };
                if (!transmission.Create()) { ReleaseTransmission(); return; }
            }
            Graphics.Blit(lower, transmission, blender, 4);
            cameraSlice = glass;
        }

        // 只有能证明覆盖整组时才跳过相机采样。单色可读纹理也可精确判断。
        private static bool CoversCanvas(Slice layer, int w, int h)
        {
            if (layer.tint.a < 1 || layer.rect.xMin > 0 || layer.rect.yMin > 0 ||
                layer.rect.xMax < w || layer.rect.yMax < h || !(layer.texture is Texture2D image)) return false;
            return image.format == TextureFormat.RGB24 || image.format == TextureFormat.RGB565 ||
                image.isReadable && image.width == 1 && image.height == 1 && image.GetPixel(0, 0).a >= 1;
        }

        private void ResetOutput()
        {
            SetReady(false);
            previous.Clear();
            cameraSlice = default;
            stack.Release();
            ReleaseTransmission();
            if (!output) return;
            output.Release();
            DestroyTemporary(output);
            output = null;
        }

        // 只接受已标记切图或独立子组，其余结构交还 UGUI，防止吞掉后来添加的内容。
        private bool Collect(Rect area, int width, int height)
        {
            current.Clear();
            dependsOnBackdrop = false;
            normalContent = true;
            bool clipped = transform.parent && transform.parent.GetComponent<RectMask2D>();
            for (int i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i) as RectTransform;
                if (!child) return false;
                if (!child.gameObject.activeInHierarchy) continue;
                if (child.localRotation != Quaternion.identity || child.localScale != Vector3.one ||
                    child.GetComponent<Shadow>() || child.GetComponent<Mask>() || child.GetComponent<RectMask2D>()) return false;
                Rect r = child.rect;
                r.position += (Vector2)child.localPosition;
                if (r.width <= 0 || r.height <= 0) continue;
                // 蒙版只用于采样。即使移出组外也可裁剪计算，不能使整组退回无蒙版绘制。
                var source = child.GetComponent<FigmaOpacitySource>();
                if ((!source || source.MaskMode == FigmaMaskMode.None) && !clipped && (r.xMin < area.xMin - .01f || r.xMax > area.xMax + .01f ||
                    r.yMin < area.yMin - .01f || r.yMax > area.yMax + .01f)) return false;

                var slice = new Slice {
                    rect = new Rect((r.xMin - area.xMin) * width / area.width, (area.yMax - r.yMax) * height / area.height,
                        r.width * width / area.width, r.height * height / area.height)
                };
                var group = child.GetComponent<FigmaOpacityGroup>();
                if (group)
                {
                    if (group.isActiveAndEnabled && group.empty) continue;
                    if (!group.IsCompositing || group.material != group.defaultMaterial) return false;
                    var opacity = child.GetComponent<CanvasGroup>();
                    if (!opacity || !opacity.enabled || opacity.ignoreParentGroups) return false;
                    slice.texture = group.output;
                    slice.uv = new Rect(0, 0, 1, 1);
                    slice.tint = group.color * group.canvasRenderer.GetColor();
                    slice.tint.a *= opacity.alpha;
                    slice.blend = group.BlendMode;
                    slice.revision = group.Revision;
                    // 仅普通覆盖可安全结合。独立组内有混合算子时必须保留透明起点，不可把算子施加于父组。
                    if (group.dependsOnBackdrop && group.BlendMode == FigmaBlendMode.Normal &&
                        (group.PassThrough || group.normalContent))
                        slice.through = group;
                    // 最底层玻璃要继续透过祖先读取背景，轮廓只取最初的玻璃 PNG。
                    var bottom = group.previous[0];
                    if (bottom.glass)
                    {
                        slice.glass = bottom.glass;
                        slice.mask = bottom.mask;
                        slice.maskRect = bottom.MaskInParent(group.output);
                        slice.maskUV = bottom.maskUV;
                        slice.maskOpacity = bottom.maskOpacity * slice.tint.a;
                    }
                }
                else
                {
                    var image = child.GetComponent<Image>();
                    if (!source || !source.isActiveAndEnabled || !image || child.childCount != 0 ||
                        image.type != Image.Type.Simple || image.preserveAspect || image.useSpriteMesh ||
                        image.material != image.defaultMaterial || child.GetComponent<CanvasGroup>()) return false;
                    if (!image.isActiveAndEnabled) continue;
                    var sprite = image.overrideSprite;
                    if (!sprite || !sprite.texture || sprite.packed && sprite.packingRotation != SpritePackingRotation.None)
                        return false;
                    var effect = child.GetComponent<FigmaLayerEffect>();
                    if (effect && !effect.isActiveAndEnabled) effect = null;
                    var uv = DataUtility.GetOuterUV(sprite);
                    slice.channel = source.MaskMode;
                    slice.texture = sprite.texture;
                    slice.blend = effect ? effect.BlendMode : FigmaBlendMode.Normal;
                    slice.uv = Rect.MinMaxRect(uv.x, uv.y, uv.z, uv.w);
                    slice.tint = image.color * image.canvasRenderer.GetColor();
                    if (effect && effect.BlurRadius > 0)
                    {
                        slice.glass = effect;
                        slice.mask = sprite.texture;
                        slice.maskRect = new Rect(0, 0, 1, 1);
                        slice.maskUV = uv;
                        slice.maskOpacity = slice.tint.a;
                    }
                }
                if (slice.glass)
                {
                    slice.quality = slice.glass.EffectiveQuality;
                    slice.radius = slice.glass.BlurRadius;
                    slice.coverage = slice.glass.CoverageAlpha;
                }
                if (slice.blend != FigmaBlendMode.Normal || slice.through && !slice.through.normalContent)
                    normalContent = false;
                dependsOnBackdrop |= NeedsBackdrop(slice);
                current.Add(slice);
            }
            empty = current.Count == 0;
            // 首图是独立混合玻璃且无法延后混合时，保留原来的逐图渲染方式。
            if (!empty && current[0].texture is Texture2D && current[0].blend != FigmaBlendMode.Normal &&
                (!transform.parent || !transform.parent.GetComponent<FigmaOpacityGroup>()) && !current[0].glass)
                return false;
            return !empty;
        }

        private static bool NeedsBackdrop(Slice slice) =>
            slice.through || slice.blend != FigmaBlendMode.Normal || slice.radius > 0;

        // 范围蒙版与半透明穿透组都只在绘制完成后插值一次，避免交叠区域反复乘透明度。
        private static RenderTexture Capture(RenderTexture target)
        {
            var copy = RenderTexture.GetTemporary(target.descriptor);
            Graphics.Blit(target, copy);
            RenderTexture.active = target;
            return copy;
        }

        private static Rect Project(Rect rect, Rect space)
        {
            return new Rect(space.x + rect.x * space.width, space.y + rect.y * space.height,
                rect.width * space.width, rect.height * space.height);
        }

        private void ResolveRange(RenderTexture target, ref RenderTexture lower, RenderTexture before, Slice gate,
            int first, int firstBlend)
        {
            if (!lower) lower = RenderTexture.GetTemporary(target.descriptor);
            Graphics.Blit(target, lower);
            blender.SetTexture("_Previous", before);
            blender.SetInt("_GateMode", (int)gate.channel);
            blender.SetVector("_Tint", gate.tint);
            if (gate.channel != FigmaMaskMode.None)
            {
                var r = gate.rect;
                blender.SetTexture("_Gate", gate.texture);
                blender.SetVector("_SourceUV", new Vector4(gate.uv.x, gate.uv.y, gate.uv.width, gate.uv.height));
                blender.SetVector("_Region", new Vector4(r.x / target.width, 1 - r.yMax / target.height,
                    r.width / target.width, r.height / target.height));
            }
            stack.CaptureRange(blender, lower, target, first);
            // 颜色操作还包括静态混合组，范围起点不能直接使用相机玻璃序号。
            if (firstBlend < stack.Blend.Count) stack.Blend.ApplyGate(blender, target, firstBlend, first, stack.Count);
            Graphics.Blit(lower, target, blender, 3);
            RenderTexture.active = target;
        }

        private static bool CanReplay(Slice layer) => layer.through && layer.tint.r == 1 &&
            layer.tint.g == 1 && layer.tint.b == 1 && layer.tint.a > 0;

        // 与 Paint 共用同一画序。纯穿透层只改变坐标，独立组作为一张完整切图参与上一级混合。
        private enum Step { Image, Glass, Blend, BlendGlass }
        private readonly List<Step> steps = new List<Step>();
        private int position, boundary, trailingBoundary, normalPanes;
        private int scopeCount;
        private bool split;

        private void Scan(List<Slice> items)
        {
            bool mask = false;
            foreach (var slice in items)
            {
                if (slice.channel != FigmaMaskMode.None)
                {
                    mask = true;
                    scopeCount++;
                    boundary = steps.Count;
                    continue;
                }
                if (slice.through && slice.tint.a <= 0) continue;
                if (CanReplay(slice))
                {
                    if (slice.tint.a < 1)
                    {
                        scopeCount++;
                        boundary = steps.Count;
                    }
                    Scan(slice.through.previous);
                    if (slice.tint.a < 1 && steps.Count > 0) boundary = steps.Count;
                    continue;
                }
                trailingBoundary = boundary;
                bool normal = slice.blend == FigmaBlendMode.Normal;
                if (normal && slice.glass) normalPanes++;
                steps.Add(slice.glass ? normal ? Step.Glass : Step.BlendGlass : normal ? Step.Image : Step.Blend);
            }
            if (mask) boundary = steps.Count;
        }

        // 一个静态混合层只有在下方已有玻璃时才借用它的相机采样。
        private int FindLiveBlend(out int last, out int extra, int minimum = 0)
        {
            last = -1;
            extra = 0;
            int first = -1;
            bool seenGlass = false;
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                if (step == Step.Glass || step == Step.BlendGlass) seenGlass = true;
                if (i < minimum || !seenGlass || step == Step.Image) continue;
                last = i;
                if (step == Step.Glass) continue;
                if (first < 0) first = i;
                if (step == Step.BlendGlass) extra++;
            }
            if (first < 0) return -1;
            // 分段时把范围内的普通前景也列为颜色操作，以免将它的遮挡误用到范围外的图层。
            if (first < trailingBoundary)
            {
                if (steps.Count - first > FigmaGlassStack.Limit || extra + normalPanes > FigmaGlassStack.Limit)
                    return FindLiveBlend(out last, out extra, trailingBoundary);
                split = true;
                last = steps.Count - 1;
            }
            if (extra + normalPanes > FigmaGlassStack.Limit) return -1;
            if (last - first < FigmaGlassStack.Limit) return first;
            // 插入大量普通图层时，仍保留能完整表示的最上段连续玻璃。
            extra = 0;
            first = -1;
            for (int i = last; i >= trailingBoundary && (steps[i] == Step.Glass || steps[i] == Step.BlendGlass); i--)
                if (steps[i] == Step.BlendGlass) { first = i; extra++; }
            return first;
        }

        // 仅重放依赖底色且能保持混合边界的组，其他子组复用独立缓存。
        private void Paint(List<Slice> items, Rect space, bool inherited, RenderTexture temp, ref RenderTexture lower,
            bool allowCamera, bool opaque = false)
        {
            int w = temp.width, h = temp.height;
            var design = rectTransform.rect.size;
            RenderTexture before = null;
            Slice gate = default;
            int first = 0, firstBlend = 0;
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var slice = items[i];
                    slice.rect = Project(slice.rect, space);
                    if (slice.channel != FigmaMaskMode.None)
                    {
                        if (before)
                        {
                            ResolveRange(temp, ref lower, before, gate, first, firstBlend);
                            RenderTexture.ReleaseTemporary(before);
                            before = null;
                        }
                        gate = slice;
                        first = stack.Count;
                        firstBlend = stack.Blend.Count;
                        before = Capture(temp);
                        continue;
                    }
                    bool behind = inherited || i > 0;
                    if (slice.through && slice.tint.a <= 0) continue;
                    if ((behind || !slice.glass || stack.Enabled) && CanReplay(slice))
                    {
                        var sub = slice.through;
                        var r = slice.rect;
                        var mapping = new Rect(r.x, r.y, r.width / sub.output.width, r.height / sub.output.height);
                        int start = stack.Count, startBlend = stack.Blend.Count;
                        var saved = slice.tint.a < 1 ? Capture(temp) : null;
                        try
                        {
                            Paint(sub.previous, mapping, behind, temp, ref lower, allowCamera && (stack.Enabled || !before && !saved), opaque);
                            if (saved) ResolveRange(temp, ref lower, saved, slice, start, startBlend);
                        }
                        finally { if (saved) RenderTexture.ReleaseTemporary(saved); }
                        continue;
                    }
                    blender.SetVector("_Tint", slice.tint);
                    int pass = 0;
                    int index = position++;
                    bool deferred = blendIndex >= 0 && index >= blendIndex && index <= blendEnd;
                    bool path = stack.CanCapture && allowCamera &&
                        !opaque && slice.radius > 0 && (deferred || slice.blend == FigmaBlendMode.Normal);
                    bool blur = (behind || path) && slice.radius > 0;
                    // 紧凑单层路径没有范围信息，蒙版内只允许走具备范围缓存的多层路径。
                    bool joint = !stack.Enabled && allowCamera && !opaque && !before && !cameraSlice.glass &&
                        blur && slice.blend == FigmaBlendMode.Normal;
                    if (slice.blend != FigmaBlendMode.Normal || blur)
                    {
                        if (!lower) lower = RenderTexture.GetTemporary(temp.descriptor);
                        Graphics.Blit(temp, lower);
                        if (joint) CaptureTransmission(lower, slice);
                        RenderTexture.active = temp;
                        blender.SetTexture("_Lower", lower);
                        blender.SetVector("_LowerTile", new Vector4(0, 0, 1, 1));
                        blender.SetInt("_Mode", (int)slice.blend);
                        var r = slice.rect;
                        blender.SetVector("_Region", new Vector4(r.x / w, 1 - r.yMax / h, r.width / w, r.height / h));
                        blender.SetVector("_SourceUV", new Vector4(slice.uv.x, slice.uv.y, slice.uv.width, slice.uv.height));
                        // 非首层玻璃从本组已经合成的预乘颜色取样，静止时不重复抓图。
                        blender.SetVector("_Blur", blur ? new Vector4(behind ? slice.radius * .5f / design.x : 0,
                            slice.radius * .5f / design.y, slice.coverage, slice.maskOpacity) : Vector4.zero);
                        if (blur)
                        {
                            var mask = slice.maskRect;
                            blender.SetVector("_MaskRect", new Vector4(mask.x, mask.y, mask.width, mask.height));
                            blender.SetTexture("_MaskTex", slice.mask);
                            blender.SetVector("_MaskUV", slice.maskUV);
                            blender.SetVector("_MaskClip", FigmaLiveMaterial.GlassClip(slice.glass));
                            if (slice.quality == FigmaBlurQuality.High) blender.EnableKeyword("FIGMA_HIGH");
                            else blender.DisableKeyword("FIGMA_HIGH");
                            if (slice.quality == FigmaBlurQuality.Fast) blender.EnableKeyword("FIGMA_FAST");
                            else blender.DisableKeyword("FIGMA_FAST");
                        }
                        pass = 2;
                    }
                    // 普通切图或独立混合组可沿用下层相机结果，本身不增加模糊次数。
                    if (deferred && (path || !opaque && slice.radius <= 0 && stack.Count > 0))
                    {
                        if (stack.Count == 0) cameraSlice = slice;
                        stack.Blend.Capture(blender, stack, lower, temp, slice.texture, slice.rect, slice.uv,
                            slice.tint, slice.blend, slice.radius, slice.quality);
                    }
                    else if (stack.Blend.Active && index > blendEnd)
                        stack.Blend.Occlude(blender, temp, slice.texture, slice.rect, slice.uv);
                    // 混合玻璃即使 Alpha 为 1，结果也可能依赖背后的相机颜色。
                    if (!before && !deferred && CoversCanvas(slice, w, h)) opaque = true;
                    Graphics.DrawTexture(slice.rect, slice.texture, slice.uv, 0, 0, 0, 0, Color.white, blender, pass);
                    if (path && !deferred)
                    {
                        if (stack.Count == 0) cameraSlice = slice;
                        stack.Capture(blender, lower, temp, slice.texture, slice.radius, slice.quality);
                    }
                }
                if (before) ResolveRange(temp, ref lower, before, gate, first, firstBlend);
            }
            finally { if (before) RenderTexture.ReleaseTemporary(before); }
        }

        // 只有最外层响应事件。先刷新所有子组，即使父组回退也能独立显示。
        private void Refresh()
        {
            var parent = transform.parent ? transform.parent.GetComponent<FigmaOpacityGroup>() : null;
            if (parent && parent.isActiveAndEnabled) return;
            // 每棵树最多保留 64 MiB 的 ARGB32 输出，另有当前组复用的临时绘制缓冲。
            long budget = 16777216;
            RefreshTree(ref budget, true);
        }

        private void RefreshTree(ref long budget, bool isRoot = false, bool half = false)
        {
            // 只降一次，避免嵌套层数令小图不断缩小。
            half |= resolution == FigmaCompositeResolution.Half ||
                resolution == FigmaCompositeResolution.HalfOnMobile && Application.isMobilePlatform;
            for (int i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i).GetComponent<FigmaOpacityGroup>();
                if (child && child.isActiveAndEnabled) child.RefreshTree(ref budget, false, half);
            }
            empty = false;
            Rect area = rectTransform.rect;
            int w = Mathf.RoundToInt(area.width), h = Mathf.RoundToInt(area.height);
            if (half) { w = (w + 1) / 2; h = (h + 1) / 2; }
            if (!isActiveAndEnabled || !canvas || w < 1 || h < 1 || w > SystemInfo.maxTextureSize ||
                h > SystemInfo.maxTextureSize || (long)w * h > 4194304 || (long)w * h > budget || !Collect(area, w, h))
            {
                ResetOutput();
                return;
            }
            budget -= (long)w * h;
            bool rebuild = !output || !output.IsCreated() || output.width != w || output.height != h;
            if (!rebuild && ready && current.Count == previous.Count && renderRoot == isRoot &&
                stack.Valid && (!transmission || transmission.IsCreated()))
            {
                int i = 0;
                while (i < current.Count && current[i].Same(previous[i])) i++;
                if (i == current.Count) return;
            }

            if (!blender)
            {
                var shader = Resources.Load<Shader>("FigmaOpacityStack");
                if (!shader || !shader.isSupported) { ResetOutput(); return; }
                blender = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            if (rebuild)
            {
                ResetOutput();
                output = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
                };
                if (!output.Create()) { ResetOutput(); return; }
            }

            var saved = RenderTexture.active;
            var temp = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            RenderTexture lower = null;
            try
            {
                RenderTexture.active = temp;
                GL.Clear(false, true, Color.clear);
                GL.PushMatrix();
                try
                {
                    GL.LoadPixelMatrix(0, w, h, 0);
                    renderRoot = isRoot;
                    steps.Clear();
                    position = boundary = trailingBoundary = normalPanes = 0;
                    split = false;
                    scopeCount = 0;
                    if (isRoot) Scan(current);
                    int count = Mathf.Min(normalPanes, FigmaGlassStack.Limit);
                    int extra = 0;
                    blendIndex = isRoot ? FindLiveBlend(out blendEnd, out extra) : -1;
                    int tiles = 0;
                    if (blendIndex >= 0)
                    {
                        count += extra;
                        for (int i = blendIndex; i <= blendEnd; i++)
                            if (steps[i] == Step.Blend || steps[i] == Step.BlendGlass) tiles++;
                    }
                    stack.Begin(count, w, h, scopeCount, blendIndex >= 0);
                    if (blendIndex < 0 || !stack.Enabled ||
                        !stack.Blend.Begin(temp, tiles, scopeCount, blendEnd + 1 < steps.Count, split))
                    {
                        blendIndex = -1;
                        stack.Blend.Release();
                    }
                    cameraSlice = !stack.Enabled && current[0].glass && current[0].blend == FigmaBlendMode.Normal
                        ? current[0] : default;
                    Paint(current, new Rect(0, 0, 1, 1), false, temp, ref lower, isRoot);
                    if (stack.Enabled || !cameraSlice.glass || current[0].glass) ReleaseTransmission();
                    if (stack.Enabled)
                    {
                        if (!stack.Blend.Active) stack.Blend.Release();
                        stack.Finish();
                        if (stack.Count == 0) cameraSlice = default;
                    }
                }
                finally { GL.PopMatrix(); }
                Graphics.Blit(temp, output, blender, 1);
                // 移除效果组件后 Unity 对象会等于 null，仍须撤掉上一帧的实时材质。
                SetMaterialDirty();
                previous.Clear();
                previous.AddRange(current);
                Revision++;
                SetReady(true);
            }
            catch
            {
                // 图形设备或材质失效时恢复原图层，不留下隐藏状态。
                SetReady(false);
                throw;
            }
            finally
            {
                RenderTexture.active = saved;
                if (lower) RenderTexture.ReleaseTemporary(lower);
                RenderTexture.ReleaseTemporary(temp);
            }
        }
    }
}
