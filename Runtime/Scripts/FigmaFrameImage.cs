using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter
{
    /// <summary>画框自身的底图。完全位于硬裁剪区时避免 UGUI 重复淡化边缘。</summary>
    [AddComponentMenu("")]
    public sealed class FigmaFrameImage : Image
    {
#if UNITY_2021_1_OR_NEWER
        private Rect clip;
        private bool hasClip;
        private bool bypassed;

        /// <summary>保留 UGUI 计算出的多层遮罩交集，移除遮罩时清空状态。</summary>
        public override void SetClipRect(Rect clipRect, bool validRect)
        {
            clip = clipRect;
            hasClip = validRect;
            bypassed = false;
            base.SetClipRect(clipRect, validRect);
        }

        /// <summary>矩形未变时底图也可能移动。跟随每次裁剪更新，保留软边、滚动和扩张网格的裁剪。</summary>
        public override void SetClipSoftness(Vector2 clipSoftness)
        {
            base.SetClipSoftness(clipSoftness);
            if (!hasClip) return;
            bool skip = clipSoftness == Vector2.zero && !canvasRenderer.cull && InsideClip();
            if (bypassed == skip) return;
            bypassed = skip;
            base.SetClipRect(clip, !skip);
        }

        private bool InsideClip()
        {
            if (!canvas || type != Type.Simple || useSpriteMesh || material != defaultMaterial ||
                GetComponent(typeof(IMeshModifier)) != null) return false;
            // 与 RectMask2D 一致，使用根画布空间。像素对齐后四个角都在交集内才可跳过。
            var matrix = canvas.rootCanvas.transform.worldToLocalMatrix * rectTransform.localToWorldMatrix;
            var rect = GetPixelAdjustedRect();
            return Contains(matrix.MultiplyPoint3x4(rect.min)) && Contains(matrix.MultiplyPoint3x4(rect.max)) &&
                   Contains(matrix.MultiplyPoint3x4(new Vector2(rect.xMin, rect.yMax))) &&
                   Contains(matrix.MultiplyPoint3x4(new Vector2(rect.xMax, rect.yMin)));
        }

        private bool Contains(Vector3 p)
        {
            return p.x >= clip.xMin && p.x <= clip.xMax && p.y >= clip.yMin && p.y <= clip.yMax;
        }
#endif
    }
}
