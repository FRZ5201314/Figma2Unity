using UnityEngine;

namespace FigmaUiImporter
{
    /// <summary>缓存每道玻璃的透射率和覆盖率。相机运动时只在最后一次 UI 绘制中追踪采样点。</summary>
    internal sealed class FigmaGlassStack
    {
        internal const int Limit = 4;
        internal readonly FigmaLiveBlend Blend = new FigmaLiveBlend();
        private readonly RenderTexture[] maps = new RenderTexture[Limit];
        private static readonly int[] textures = {
            Shader.PropertyToID("_Pane0"), Shader.PropertyToID("_Pane1"),
            Shader.PropertyToID("_Pane2"), Shader.PropertyToID("_Pane3")
        };
        // 每个通道保存一段玻璃的条件透射率，嵌套范围完全重合时可复用同一通道。
        private RenderTexture ranges;
        private RenderTextureFormat rangeFormat;
        private Vector4 starts, ends;
        private int slots;
        private Vector4 sigmas;
        private int pairs;
        internal int Count { get; private set; }
        internal bool Enabled => maps[0] != null;
        internal bool CanCapture => Count < Limit && maps[Count];
        internal long Bytes => Enabled ? (long)Count * maps[0].width * maps[0].height * 4 + MaskBytes(ranges) : 0;

        // 每个范围只占一个 8 位通道。不支持窄格式时保持完整 RGBA，不能丢失后两段。
        internal static RenderTextureFormat MaskFormat(int channels)
        {
            if (channels == 1 && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8))
                return RenderTextureFormat.R8;
#if UNITY_2021_2_OR_NEWER
            if (channels <= 2 && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16))
                return RenderTextureFormat.RG16;
#endif
            return RenderTextureFormat.ARGB32;
        }

        internal static long MaskBytes(RenderTexture mask)
        {
            if (!mask || !mask.IsCreated()) return 0;
            long pixels = (long)mask.width * mask.height;
            if (mask.format == RenderTextureFormat.R8) return pixels;
#if UNITY_2021_2_OR_NEWER
            if (mask.format == RenderTextureFormat.RG16) return pixels * 2;
#endif
            return pixels * 4;
        }

        internal bool Valid
        {
            get
            {
                for (int i = 0; i < Count; i++)
                    if (!maps[i] || !maps[i].IsCreated()) return false;
                return Blend.Valid && (slots == 0 || ranges && ranges.IsCreated());
            }
        }

        internal void Release(int start = 0)
        {
            for (int i = start; i < Limit; i++)
            {
                var target = maps[i];
                if (!target) continue;
                maps[i] = null;
                target.Release();
                if (Application.isPlaying) Object.Destroy(target);
                else Object.DestroyImmediate(target);
            }
            Count = Mathf.Min(start, Count);
            if (start == 0)
            {
                Blend.Release();
                slots = 0;
            }
            if (slots == 0 && ranges)
            {
                ranges.Release();
                if (Application.isPlaying) Object.Destroy(ranges);
                else Object.DestroyImmediate(ranges);
                ranges = null;
            }
        }

        internal void Begin(int count, int w, int h, int scopes, bool mixed)
        {
            if (count < 2 && scopes == 0 && !mixed) count = 0;
            // 按整棵树的范围上界预留通道，避免绘制一半才扩容和复制旧通道。
            rangeFormat = scopes > 0 ? MaskFormat(scopes) : RenderTextureFormat.ARGB32;
            if (ranges && ranges.format != rangeFormat) slots = 0;
            Release(count);
            Count = pairs = slots = 0;
            sigmas = starts = Vector4.zero;
            ends = -Vector4.one;
            if (count == 0) return;
            for (int i = 0; i < count; i++)
            {
                if (maps[i] && maps[i].IsCreated()) continue;
                if (maps[i]) Release(i);
                var rt = maps[i] = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    name = "Figma glass path", hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
                };
                if (!rt.Create()) { Release(); return; }
            }
        }

        internal void Capture(Material material, RenderTexture lower, RenderTexture after, Texture source,
            float radius, FigmaBlurQuality quality)
        {
            material.SetTexture("_After", after);
            material.SetTexture("_PaneSource", source);
            Graphics.Blit(lower, maps[Count], material, 5);
            RenderTexture.active = after;
            sigmas[Count++] = radius * .5f;
            pairs = Mathf.Max(pairs, quality == FigmaBlurQuality.High ? 24 : quality == FigmaBlurQuality.Fast ? 6 : 12);
        }

        // lower 已保存整段未加蒙版的结果，可临时借用目标纹理周转旧通道，不再分配整幅临时图。
        internal void CaptureRange(Material material, RenderTexture lower, RenderTexture target, int first)
        {
            if (first >= Count || slots > Limit) return;
            int channel = 0;
            while (channel < slots && (starts[channel] != first || ends[channel] != Count - 1)) channel++;
            if (channel == Limit) { slots = Limit + 1; return; }
            if (!ranges || !ranges.IsCreated())
            {
                if (!ranges) ranges = new RenderTexture(lower.width, lower.height, 0, rangeFormat, RenderTextureReadWrite.Linear) {
                    name = "Figma glass ranges", hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
                };
                if (!ranges.Create()) { slots = Limit + 1; return; }
            }
            if (slots > 0) Graphics.Blit(ranges, target);
            var write = Vector4.zero;
            write[channel] = 1;
            material.SetVector("_RangeWrite", write);
            material.SetTexture("_RangeData", slots > 0 ? (Texture)target : Texture2D.whiteTexture);
            Graphics.Blit(lower, ranges, material, 3);
            material.SetTexture("_RangeData", null);
            material.SetVector("_RangeWrite", Vector4.zero);
            starts[channel] = first;
            ends[channel] = Count - 1;
            slots = Mathf.Max(slots, channel + 1);
        }

        // 无法完整表示范围时整组保留局部模糊，不能漏用部分蒙版。
        internal void Finish() => Release(slots > Limit || Blend.Overflow ? 0 : Count);

        // 各层复用原高斯核。带符号的索引是三组低相关排列，防止相同方向叠加导致半径线性放大。
        private static readonly Vector4[] fast = Directions(6,
            5, -6, -4, -2, 1, -3,
            6, 2, 5, -4, 3, -1,
            -1, -4, 2, 3, -6, 5);
        private static readonly Vector4[] balanced = Directions(12,
            8, -2, 9, 7, -4, -5, -3, 10, 1, 12, -11, -6,
            9, 7, 12, 8, 2, -5, -3, -11, 10, 1, 6, 4,
            11, -7, 5, -9, 10, 12, 3, -1, -2, -4, 8, -6);
        private static readonly Vector4[] high = Directions(24,
            -13, -21, -14, 5, -16, 11, 24, 17, -12, 15, 2, 19, 3, 4, 10, -9, -6, -18, 20, 23, -22, -1, 8, -7,
            -1, -23, -3, 7, 15, 11, -4, -22, 21, -6, -2, -12, 18, -8, 16, 14, -5, 17, 24, -10, 13, 20, 19, 9,
            18, -1, 10, 6, 21, 8, -9, -3, 13, 14, -22, 24, 19, -23, -11, -4, 5, -12, 16, -20, -15, -7, 17, -2);

        private static Vector4[] Directions(int n, params int[] indices)
        {
            // Unity 首次设置材质数组后不能扩容，三档都按最大长度分配。
            var result = new Vector4[48];
            for (int i = 0; i < 4 * n; i++)
            {
                int key = i < n ? i + 1 : indices[i - n];
                int k = Mathf.Abs(key) - 1;
                float a = k * 2.39996323f + .31f;
                float r = Mathf.Sqrt(-2 * Mathf.Log(1 - (k + .5f) / n)) * Mathf.Sign(key);
                int index = i % n * 2 + i / (2 * n), axis = i / n % 2 * 2;
                result[index][axis] = Mathf.Cos(a) * r;
                result[index][axis + 1] = Mathf.Sin(a) * r;
            }
            return result;
        }

        internal void Bind(Material material, Vector2 size)
        {
            for (int i = 0; i < Limit; i++) material.SetTexture(textures[i], i < Count ? maps[i] : null);
            material.SetVector("_GroupSize", new Vector4(size.x, size.y, 0, 0));
            var full = Vector4.zero;
            var partial = ends;
            int bypass = 0, outer = -1;
            for (int i = 0; i < slots; i++)
                // 只有最外层范围可移到循环外。分段的内部蒙版在当前采样位置决定是否进入。
                if (ends[i] == Count - 1 && (starts[i] == 0 || Blend.Active && !Blend.Split) &&
                    (outer < 0 || starts[i] < starts[outer])) outer = i;
            if (outer >= 0)
            {
                bypass = (int)starts[outer];
                full[outer] = 1;
                partial[outer] = -1;
            }
            material.SetTexture("_RangeData", ranges);
            material.SetVector("_RangeStarts", starts);
            material.SetVector("_RangeEnds", partial);
            material.SetVector("_FullRange", full);
            material.SetInt("_BlendBypass", bypass);
            Blend.Bind(material);
            material.SetVector("_Sigmas", sigmas);
            material.SetInt("_PairCount", pairs);
            material.SetVectorArray("_Offsets", pairs == 24 ? high : pairs == 6 ? fast : balanced);
        }
    }
}
