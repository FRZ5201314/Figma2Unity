using UnityEngine;
using UnityEngine.Rendering;

namespace FigmaUiImporter
{
    /// <summary>按画序记录玻璃与独立图层混合前的预乘底色。所有底色共用图集，普通前景只需一张遮挡率图。</summary>
    internal sealed class FigmaLiveBlend
    {
        private const int Limit = FigmaGlassStack.Limit;
        private static readonly int[] sourceIds = {
            Shader.PropertyToID("_BlendSource0"), Shader.PropertyToID("_BlendSource1"),
            Shader.PropertyToID("_BlendSource2"), Shader.PropertyToID("_BlendSource3")
        };
        private readonly Texture[] sources = new Texture[Limit];
        private readonly Vector4[] rects = new Vector4[Limit], uvs = new Vector4[Limit], tints = new Vector4[Limit];
        private RenderTexture under, cover;
        private Vector4 modes, cells, spans, paneStarts, paneLimits;
        private int spanCount;
        internal bool Split { get; private set; }
        internal bool Overflow => spanCount > Limit;
        private int columns, rows, start, used;

        internal int Count { get; private set; }
        internal bool Active => Count > 0;
        internal bool Valid => !Active || under && under.IsCreated() && (!cover || cover.IsCreated());
        internal long Bytes => (under ? (long)under.width * under.height * 4 : 0) +
            FigmaGlassStack.MaskBytes(cover);

        private static void Free(ref RenderTexture target)
        {
            if (!target) return;
            target.Release();
            if (Application.isPlaying) Object.Destroy(target);
            else Object.DestroyImmediate(target);
            target = null;
        }

        internal void Release()
        {
            Free(ref under);
            Free(ref cover);
            System.Array.Clear(sources, 0, Limit);
            Count = spanCount = 0;
            Split = false;
        }

        private static bool Ensure(ref RenderTexture rt, int width, int height, RenderTextureFormat format)
        {
            if (rt && (rt.width != width || rt.height != height || rt.format != format)) Free(ref rt);
            if (!rt) rt = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "Figma live blend", hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            return rt.IsCreated() || rt.Create();
        }

        internal bool Begin(RenderTexture target, int count, int scopes, bool hasForeground, bool split)
        {
            Count = spanCount = used = 0;
            hasForeground |= scopes > 0;
            Split = split;
            spans = paneStarts = paneLimits = -Vector4.one;
            System.Array.Clear(sources, 0, Limit);
            if (!hasForeground) Free(ref cover);
            int w = target.width, h = target.height, max = SystemInfo.maxTextureSize;
            // 优先用最少的格子，超长条面板可换方向排布。不能完整缓存时退回局部混合。
            columns = count <= max / w ? count : count <= max / h ? 1 : 2;
            rows = (count + columns - 1) / columns;
            if (columns * w > max || rows * h > max || count > 1 &&
                (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0) return false;
            var channel = FigmaGlassStack.MaskFormat(split ? scopes : 1);
            if (!Ensure(ref under, w * columns, h * rows, RenderTextureFormat.ARGB32) ||
                hasForeground && !Ensure(ref cover, w, h, channel)) return false;
            if (cover)
            {
                RenderTexture.active = cover;
                GL.Clear(false, true, split ? Color.white : Color.clear);
                RenderTexture.active = target;
            }
            return true;
        }

        // 先只模糊下层，再照常绘制切图。没有实时相机时主缓存仍是完整的本地预览。
        internal void Capture(Material material, FigmaGlassStack stack, RenderTexture lower, RenderTexture target,
            Texture image, Rect area, Rect region, Color color, FigmaBlendMode blend, float radius, FigmaBlurQuality quality)
        {
            if (Count == 0) start = stack.Count;
            int i = Count++, w = target.width, h = target.height;
            modes[i] = (int)blend;
            sources[i] = image;
            rects[i] = new Vector4(area.x / w, 1 - area.yMax / h, area.width / w, area.height / h);
            uvs[i] = new Vector4(region.x, region.y, region.width, region.height);
            tints[i] = color;
            if (radius > 0)
            {
                material.SetVector("_Tint", Color.clear);
                Graphics.DrawTexture(area, image, region, 0, 0, 0, 0, Color.white, material, 2);
                stack.Capture(material, lower, target, image, radius, quality);
            }
            // 普通夹层无需图集格子。普通玻璃保留单独的模糊底色，避免从已叠加的 Alpha 反推导致舍入误差。
            if (blend == FigmaBlendMode.Normal)
            {
                if (radius > 0)
                {
                    Graphics.Blit(target, lower);
                    RenderTexture.active = target;
                    material.SetTexture("_Lower", lower);
                    material.SetVector("_Tint", color);
                    material.SetVector("_Blur", Vector4.zero);
                }
                return;
            }
            int cell = used++;
            cells[i] = cell;
            int x = cell % columns, y = cell / columns;
            if (columns * rows == 1) Graphics.Blit(target, under);
            else Graphics.CopyTexture(target, 0, 0, 0, 0, w, h, under, 0, 0, x * w, y * h);
            // 静态合成直接读刚写入的格子，每个混合层少一次全组回拷。
            RenderTexture.active = target;
            material.SetTexture("_Lower", under);
            material.SetVector("_LowerTile", new Vector4((float)x / columns, (float)y / rows, 1f / columns, 1f / rows));
            material.SetVector("_Tint", color);
            material.SetVector("_Blur", Vector4.zero);
        }

        // 即使玻璃本身不透明，也要单独排除位于它上方的图标。
        internal void Occlude(Material material, RenderTexture target, Texture image, Rect area, Rect region)
        {
            RenderTexture.active = cover;
            Graphics.DrawTexture(area, image, region, 0, 0, 0, 0, Color.white, material, 6);
            RenderTexture.active = target;
        }

        // 相机透射率为零时混合颜色仍然可见。对最终色差使用原始蒙版权重，不用条件透射率替代。
        internal void ApplyGate(Material material, RenderTexture target, int first, int paneStart, int paneLimit)
        {
            if (Overflow) return;
            if (Split)
            {
                // 编号 = 末层 × 4 + 首层。完全重合的蒙版与组透明度共用同一通道。
                int code = (Count - 1) * Limit + first, slot = 0;
                while (slot < spanCount && spans[slot] != code) slot++;
                if (slot == Limit) { spanCount = Limit + 1; return; }
                spans[slot] = code;
                paneStarts[slot] = paneStart;
                paneLimits[slot] = paneLimit;
                spanCount = Mathf.Max(slot + 1, spanCount);
                var write = Vector4.zero;
                write[slot] = 1;
                material.SetVector("_RangeWrite", write);
            }
            // 组内结果已由调用方存入 lower，复用目标纹理周转旧遮挡率。
            Graphics.Blit(cover, target);
            material.SetInt("_WriteVisibility", Split ? 2 : 1);
            Graphics.Blit(target, cover, material, 3);
            material.SetInt("_WriteVisibility", 0);
            if (Split) material.SetVector("_RangeWrite", Vector4.zero);
        }

        internal void Bind(Material material)
        {
            material.SetInt("_BlendCount", Count);
            material.SetInt("_BlendSplit", Active && Split ? 1 : 0);
            if (Active && Split)
            {
                material.SetVector("_BlendSpans", spans);
                material.SetVector("_BlendPaneStarts", paneStarts);
                material.SetVector("_BlendPaneLimits", paneLimits);
            }
            if (!Active) return;
            material.SetInt("_BlendStart", start);
            material.SetTexture("_BlendUnder", under);
            material.SetTexture("_BlendCover", cover ? (Texture)cover : Texture2D.blackTexture);
            material.SetVector("_BlendGrid", new Vector4(columns, rows, .5f * columns / under.width, .5f * rows / under.height));
            for (int i = 0; i < Limit; i++) material.SetTexture(sourceIds[i], sources[i]);
            material.SetVectorArray("_BlendRegions", rects);
            material.SetVectorArray("_BlendUVs", uvs);
            material.SetVectorArray("_BlendTints", tints);
            material.SetVector("_BlendModes", modes);
            material.SetVector("_BlendCells", cells);
        }
    }
}
