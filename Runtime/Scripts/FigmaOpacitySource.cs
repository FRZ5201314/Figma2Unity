using UnityEngine;
using UnityEngine.UI;

namespace FigmaUiImporter
{
    /// <summary>蒙版本身不显示，覆盖其后的同级内容，直到下一个蒙版。</summary>
    public enum FigmaMaskMode { None, Alpha, Luminance, Vector }

    /// <summary>整组渲染就绪时抑制单张切图的重复绘制，停用分组后恢复原始网格。</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Image))]
    public sealed class FigmaOpacitySource : BaseMeshEffect
    {
        [SerializeField] private FigmaMaskMode maskMode;

        /// <summary>矢量模式使用设计端输出的实心轮廓，亮度模式将颜色换算为覆盖率。</summary>
        public FigmaMaskMode MaskMode { get => maskMode; set { maskMode = value; graphic.SetVerticesDirty(); } }

        /// <summary>保留原始 Image 的资源和布局供编辑，分组失效时交回 UGUI。</summary>
        public override void ModifyMesh(VertexHelper vertices)
        {
            if (!IsActive() || !transform.parent) return;
            var group = transform.parent.GetComponent<FigmaOpacityGroup>();
            if (maskMode != FigmaMaskMode.None || group && group.IsCompositing) vertices.Clear();
        }
    }
}
