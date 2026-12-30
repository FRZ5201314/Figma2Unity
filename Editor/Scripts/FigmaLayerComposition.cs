using System;
using System.IO;

namespace FigmaUiImporter.Editor
{
    /// <summary>设计包中可执行的图层效果只接受约定的模式，不加载外部材质。</summary>
    internal static class FigmaLayerComposition
    {
        private static readonly string[] Modes = {
            "NORMAL", "MULTIPLY", "SCREEN", "OVERLAY", "DARKEN", "LIGHTEN", "HARD_LIGHT",
            "SOFT_LIGHT", "DIFFERENCE", "EXCLUSION", "COLOR_DODGE", "COLOR_BURN", "LINEAR_BURN", "LINEAR_DODGE"
        };

        internal static FigmaBlendMode Parse(string mode)
        {
            if (string.IsNullOrEmpty(mode) || mode == "PASS_THROUGH") return FigmaBlendMode.Normal;
            int index = Array.IndexOf(Modes, mode);
            if (index < 0) throw new InvalidDataException("Unsupported Figma layer blend mode.");
            return (FigmaBlendMode)index;
        }

        internal static FigmaMaskMode Mask(string type)
        {
            switch (type)
            {
                case null: case "": return FigmaMaskMode.None;
                case "ALPHA": return FigmaMaskMode.Alpha;
                case "VECTOR": return FigmaMaskMode.Vector;
                case "LUMINANCE": return FigmaMaskMode.Luminance;
                default: throw new InvalidDataException("Unsupported composite mask type.");
            }
        }

        internal static bool UseLive(FigmaImportSettings settings) =>
            settings.BackgroundBlurMode == FigmaBackgroundBlurMode.Dynamic && FigmaLayerEffect.SupportsBackdrop;
    }
}
