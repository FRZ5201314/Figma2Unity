using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FigmaUiImporter.Universal
{
    /// <summary>在 URP Renderer 中添加一次。场景共享不透明纹理，Overlay 可额外读取透明物体绘制后的画面。</summary>
    public sealed class FigmaBackdropFeature : ScriptableRendererFeature
    {
        [SerializeField, Tooltip("Overlay 画布使用的画面缩小倍率。不会降低前景 UI 分辨率。")]
        [Range(1, 4)] private int overlayDownsample = 2;
        private ScenePass scene;
        private OverlayPass overlay;

        /// <summary>初始化两个采样时机，未使用玻璃的相机不排入额外绘制。</summary>
        public override void Create()
        {
            overlay?.Release();
            scene = new ScenePass { renderPassEvent = RenderPassEvent.BeforeRenderingTransparents - 1 };
            overlay = new OverlayPass { renderPassEvent = RenderPassEvent.AfterRenderingTransparents };
        }

        /// <summary>对游戏相机按需请求颜色纹理，避免为每个面板再绘制一次相机。</summary>
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData data)
        {
            if (data.cameraData.cameraType != CameraType.Game || data.cameraData.camera.stereoEnabled ||
                !FigmaLayerEffect.HasActiveEffects) return;
            // 由 URP 管理 MSAA 解析和颜色复制。开启此功能无需更改工程的 Opaque Texture 开关。
            scene.ConfigureInput(ScriptableRenderPassInput.Color);
            renderer.EnqueuePass(scene);
            if (data.cameraData.resolveFinalTarget && !data.cameraData.camera.targetTexture &&
                FigmaLayerEffect.HasOverlayEffects)
            {
                overlay.downsample = Mathf.Clamp(overlayDownsample, 1, 4);
                renderer.EnqueuePass(overlay);
            }
        }

        protected override void Dispose(bool disposing)
        {
            overlay?.Release();
            base.Dispose(disposing);
        }

        private sealed class ScenePass : ScriptableRenderPass
        {
            public override void Execute(ScriptableRenderContext context, ref RenderingData data)
            {
                var cmd = CommandBufferPool.Get("Figma scene backdrop");
                cmd.SetGlobalFloat("_FigmaSceneReady", 1);
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }
        }

        // 相机结束后 URP 会回收临时颜色缓冲。屏幕叠加 UI 必须使用有效期跨过相机清理的纹理。
        private sealed class OverlayPass : ScriptableRenderPass
        {
            internal int downsample;
            private RenderTexture texture;

            internal void Release()
            {
                if (!texture) return;
                texture.Release();
                CoreUtils.Destroy(texture);
                texture = null;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData data)
            {
                var d = data.cameraData.cameraTargetDescriptor;
                d.width = Mathf.Max(1, d.width / downsample);
                d.height = Mathf.Max(1, d.height / downsample);
                d.depthBufferBits = 0;
                d.msaaSamples = 1;
                d.bindMS = false;
                d.useMipMap = false;
                d.autoGenerateMips = false;
                if (!texture || texture.width != d.width || texture.height != d.height ||
                    texture.graphicsFormat != d.graphicsFormat || !texture.IsCreated())
                {
                    Release();
                    texture = new RenderTexture(d) {
                        name = "Figma Overlay", hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                    };
                    if (!texture.Create()) { Release(); return; }
                }
                var cmd = CommandBufferPool.Get("Figma overlay backdrop");
#if FIGMA_URP_RT_HANDLES
                var source = data.cameraData.renderer.cameraColorTargetHandle.nameID;
#else
                var source = data.cameraData.renderer.cameraColorTarget;
#endif
                cmd.Blit(source, texture);
                cmd.SetGlobalTexture("_FigmaOverlayTex", texture);
                cmd.SetGlobalFloat("_FigmaOverlayReady", 1);
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }
        }
    }
}
