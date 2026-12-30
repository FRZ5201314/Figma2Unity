#include "UnityCG.cginc"
#include "UnityUI.cginc"
#include "FigmaBlend.cginc"
sampler2D _MainTex, _GlassTex;
#ifdef FIGMA_URP
sampler2D _CameraOpaqueTexture, _FigmaOverlayTex;
float _FigmaIsOverlay, _FigmaSceneReady, _FigmaOverlayReady;
#else
sampler2D _GrabTexture;
#endif

float3 ReadBackground(float2 uv)
{
    float4 coord = float4(saturate(uv),0,0);
    #ifdef FIGMA_URP
    // 单一出口保留按相机类型分支，避免移动端展开高斯循环后误判返回值未初始化。
    float3 background = 0;
    UNITY_BRANCH if (_FigmaIsOverlay > .5) background = tex2Dlod(_FigmaOverlayTex,coord).rgb;
    else background = tex2Dlod(_CameraOpaqueTexture,coord).rgb;
    return background;
    #else
    return tex2Dlod(_GrabTexture,coord).rgb;
    #endif
}
float4 _Color, _ClipRect, _LiveParams, _GlassRect, _GlassUV, _GlassClip;
float _GlassOpacity;
struct Varyings
{
    float4 pos : SV_POSITION;
    float4 screen : TEXCOORD0;
    float2 uv : TEXCOORD1;
    float2 local : TEXCOORD2;
    float4 tint : COLOR;
};

Varyings vert(appdata_full v)
{
    Varyings o;
    o.pos = UnityObjectToClipPos(v.vertex);
    #ifdef FIGMA_URP
    o.screen = ComputeScreenPos(o.pos);
    #else
    o.screen = ComputeGrabScreenPos(o.pos);
    #endif
    o.local = v.vertex.xy;
    o.uv = v.texcoord.xy;
    o.tint = v.color * _Color;
    return o;
}

#ifdef FIGMA_STACK
#include "FigmaGlassStack.cginc"
#elif defined(FIGMA_JOINT)
sampler2D _Transmission;
float2 _GroupSize;
#define FIGMA_SAMPLE_TYPE float4
#else
#define FIGMA_SAMPLE_TYPE float3
#endif
#ifndef FIGMA_STACK
#include "FigmaGaussian.cginc"
#endif

float4 frag(Varyings i) : SV_Target
{
    float2 screen = i.screen.xy / i.screen.w;
    float4 front = tex2D(_MainTex, i.uv);
    float2 unit = float2(length(ddx(i.local)), length(ddy(i.local)));
    float2 stepSize = abs(float2(ddx(screen.x),ddy(screen.y))) / max(unit,.00001) * (_LiveParams.x*.5);
    #if defined(FIGMA_JOINT) || defined(FIGMA_STACK)
    float2 du = ddx(i.uv), dv = ddy(i.uv);
    float det = du.x*dv.y-du.y*dv.x;
    float inv = abs(det) > 1e-12 ? 1/det : 0;
    float2 axisX = (ddx(screen)*dv.y - ddy(screen)*du.y)*inv;
    float2 axisY = (ddy(screen)*du.x - ddx(screen)*dv.x)*inv;
    #endif
    float alpha = i.tint.a;
    #ifdef UNITY_UI_CLIP_RECT
    alpha *= UnityGet2DClipping(i.local, _ClipRect);
    #endif
    float coverage = 0;
    #ifdef FIGMA_URP
    // 缺少该相机的颜色输入时只画原图，避免贴黑、跨相机串色或重用过期画面。
    if ((_FigmaIsOverlay > .5 ? _FigmaOverlayReady : _FigmaSceneReady) < .5)
        return float4(front.rgb*i.tint.rgb, 1) * (alpha*front.a);
    #endif
    #ifdef FIGMA_STACK
    // 不能按前景 Alpha 分流相邻像素。玻璃实边两侧需要一致的屏幕导数，空白区域由路径图跳过。
    float visible = 0;
    float4 weights = 1;
    UNITY_BRANCH if (_BlendCount > 0)
    {
        weights = tex2Dlod(_BlendCover,float4(i.uv,0,0));
        visible = _BlendSplit != 0 ? 1 : 1-weights.r;
    }
    float4 inner, above;
    float4 sampled = SampleStack(screen,i.uv,axisX,axisY,visible,weights,inner,above);
    float3 behind = sampled.rgb;
    coverage = sampled.a;
    #else
    float3 behind = ReadBackground(screen);
    if (_LiveParams.x > 0)
    {
        float maskAlpha = front.a;
        float2 p = (i.uv-_GlassUV.xy) / max(_GlassUV.zw-_GlassUV.xy,.00001);
        if (_LiveParams.w > .5)
        {
            // 组模式只用玻璃图层本身定义轮廓，文字和图标不能扩大模糊区域。
            p = (i.uv-_GlassRect.xy) / max(_GlassRect.zw,.00001);
            maskAlpha = tex2D(_GlassTex, lerp(_GlassUV.xy,_GlassUV.zw,saturate(p))).a;
        }
        float2 margin = min(p-_GlassClip.xy, _GlassClip.zw-p);
        coverage = saturate(maskAlpha / (_LiveParams.y > 0 ? _LiveParams.y : .03125)) * step(0,min(margin.x,margin.y));
        // 已缓存的前景包含淡化后的 Alpha。从剩余透射量中扣去淡出部分，避免关掉图片后残留模糊。
        if (_GlassOpacity < 1)
            coverage *= _GlassOpacity*(1-maskAlpha) / max(1-_GlassOpacity*maskAlpha,.00001);
        UNITY_BRANCH if (coverage > 0 && (front.a < 1 || _LiveParams.z > 0))
        {
            #if defined(FIGMA_JOINT)
            float4 scene = SampleGlass(screen,(_LiveParams.x*.5)/max(_GroupSize,1),i.uv,axisX,axisY);
            // 前景中已包含模糊后的组内预乘色。只替换剩余透射量，覆盖率边缘不重复淡化。
            float t0 = tex2Dlod(_Transmission,float4(i.uv,0,0)).r;
            float residual = lerp(t0,scene.a,coverage);
            coverage = saturate(coverage*scene.a/max(residual,1e-5));
            behind = scene.rgb/max(scene.a,1e-5);
            #else
            behind = SampleGlass(screen,stepSize);
            #endif
        }
    }
    #endif
    // 先混合底色，再用图层本身覆盖率合成，CanvasGroup 只应用于最终结果。
    float3 color = FigmaBlend(behind, front.rgb*i.tint.rgb, (int)_LiveParams.z);
    float glass = coverage*(1-front.a);
    float4 result = float4(color*front.a + behind*glass, front.a+glass)*alpha;
    #ifdef FIGMA_STACK
    UNITY_BRANCH if (visible > 0)
        result.rgb += LiveBlendDelta(i.uv,screen,inner,weights,above)*i.tint.rgb*(alpha*visible);
    #endif
    #ifdef UNITY_UI_ALPHACLIP
    clip(result.a-.001);
    #endif
    return result;
}
