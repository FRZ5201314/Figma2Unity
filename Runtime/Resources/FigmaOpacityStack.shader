Shader "Hidden/FigmaBridge/OpacityStack"
{
    Properties { _MainTex ("Source", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        // 顺序叠加预乘颜色和覆盖率，子图间不应用组透明度。
        Pass
        {
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _Tint;
            float4 frag(v2f_img v) : SV_Target
            {
                float4 c = tex2D(_MainTex, v.uv) * _Tint;
                return float4(c.rgb * c.a, c.a);
            }
            ENDCG
        }
        // 恢复为普通 UI 材质期望的直通颜色，CanvasGroup 在最终绘制时只生效一次。
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 frag(v2f_img v) : SV_Target
            {
                float4 c = tex2D(_MainTex, v.uv);
                return float4(c.rgb / max(c.a, 1.0 / 65535.0), c.a);
            }
            ENDCG
        }
        // 对混合层和组内玻璃读取处理前的预乘底图，透明底不应使正片叠底变黑。
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ FIGMA_HIGH FIGMA_FAST
            #include "UnityCG.cginc"
            #include "FigmaBlend.cginc"
            sampler2D _MainTex, _Lower, _MaskTex;
            float4 _Blur, _MaskRect, _MaskUV, _MaskClip;
            float4 ReadBackground(float2 uv)
            {
                return tex2Dlod(_Lower,float4(saturate(uv),0,0));
            }
            #define FIGMA_SAMPLE_TYPE float4
            #include "FigmaGaussian.cginc"
            float4 _Tint, _SourceUV, _Region, _LowerTile;
            int _Mode;
            float4 frag(v2f_img v) : SV_Target
            {
                float4 s = tex2D(_MainTex,v.uv)*_Tint;
                float2 p = (v.uv-_SourceUV.xy)/max(_SourceUV.zw,.000001);
                float2 pos = _Region.xy+p*_Region.zw;
                float4 b = ReadBackground(_LowerTile.xy+pos*_LowerTile.zw);
                UNITY_BRANCH if (_Blur.x > 0 && s.a < 1)
                {
                    float2 q = (p-_MaskRect.xy) / max(_MaskRect.zw,.000001);
                    float2 margin = min(q-_MaskClip.xy,_MaskClip.zw-q);
                    float mask = tex2Dlod(_MaskTex,float4(lerp(_MaskUV.xy,_MaskUV.zw,saturate(q)),0,0)).a;
                    float coverage = saturate(mask/(_Blur.z > 0 ? _Blur.z : .03125))*step(0,min(margin.x,margin.y));
                    if (_Blur.w < 1)
                        coverage *= _Blur.w*(1-mask)/max(1-_Blur.w*mask,.00001);
                    UNITY_BRANCH if (coverage > 0)
                        b = lerp(b,SampleGlass(pos,_Blur.xy),coverage);
                }
                float3 mixed = FigmaBlend(b.rgb/max(b.a,.00001),s.rgb,_Mode);
                return float4(b.rgb*(1-s.a)+s.a*lerp(s.rgb,mixed,b.a), b.a+s.a*(1-b.a));
            }
            ENDCG
        }
        // 把蒙版或穿透组作用到合成前后的预乘像素，颜色和覆盖率同步插值。
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex, _Previous, _Gate, _RangeData;
            float4 _Tint, _SourceUV, _Region, _RangeWrite;
            int _GateMode, _WriteVisibility;
            float4 frag(v2f_img v) : SV_Target
            {
                float weight = _Tint.a;
                if (_GateMode != 0)
                {
                    float2 p = (v.uv-_Region.xy)/max(_Region.zw,.000001);
                    float2 margin = min(p,1-p);
                    float4 gate = tex2D(_Gate,_SourceUV.xy+saturate(p)*_SourceUV.zw);
                    weight *= gate.a * step(0,min(margin.x,margin.y));
                    if (_GateMode == 2)
                    {
                        float3 rgb = gate.rgb*_Tint.rgb;
                        #ifndef UNITY_COLORSPACE_GAMMA
                        rgb = LinearToGammaSpace(rgb);
                        #endif
                        weight *= dot(rgb,float3(.2126,.7152,.0722));
                    }
                }
                weight = saturate(weight);
                float4 after = tex2D(_MainTex,v.uv);
                // 混合层顶端的前景与范围蒙版共同决定最终可见比重。
                if (_WriteVisibility == 1) return 1 - (1-after.r)*weight;
                // 分离蒙版分别保留各自的原始权重，先前的混合结果可从旁路继续显示。
                if (_WriteVisibility == 2) return after*lerp(1,weight,_RangeWrite);
                float4 result = lerp(tex2D(_Previous,v.uv),after,weight);
                UNITY_BRANCH if (any(_RangeWrite))
                {
                    // 在最终透过的相机光中，只有这部分来自蒙版内整段。其余光线仍从范围前直通。
                    float probability = saturate(weight*(1-after.a)/max(1-result.a,.00001));
                    return tex2D(_RangeData,v.uv) * lerp(1,probability,_RangeWrite);
                }
                return result;
            }
            ENDCG
        }
        // 透射率独立缓存到单通道，避免每帧从整张 RGBA 取色并再次合成局部背景。
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 frag(v2f_img v) : SV_Target { return 1 - tex2D(_MainTex, v.uv).a; }
            ENDCG
        }
        // 记录玻璃前的透射率、可见覆盖和模糊后的透射率。玻璃自身颜色已由主合成缓存处理。
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex, _After, _PaneSource, _MaskTex;
            float4 _Tint, _SourceUV, _Region, _MaskRect, _MaskUV, _MaskClip, _Blur;
            float4 frag(v2f_img v) : SV_Target
            {
                float t = 1 - tex2D(_MainTex,v.uv).a;
                float2 p = (v.uv-_Region.xy)/max(_Region.zw,.000001);
                // 玻璃矩形外没有前景覆盖，不能用贴图边缘的 Alpha 反推这些像素的透射率。
                if (min(min(p.x,p.y),min(1-p.x,1-p.y)) < 0) return float4(t,0,t,1);
                float2 q = (p-_MaskRect.xy)/max(_MaskRect.zw,.000001);
                float2 margin = min(min(q-_MaskClip.xy,_MaskClip.zw-q),min(p,1-p));
                float mask = tex2D(_MaskTex,lerp(_MaskUV.xy,_MaskUV.zw,saturate(q))).a;
                float c = saturate(mask/(_Blur.z > 0 ? _Blur.z : .03125))*step(0,min(margin.x,margin.y));
                if (_Blur.w < 1) c *= _Blur.w*(1-mask)/max(1-_Blur.w*mask,.00001);
                float alpha = tex2D(_PaneSource,_SourceUV.xy+saturate(p)*_SourceUV.zw).a*_Tint.a;
                float residual = (1-tex2D(_After,v.uv).a)/max(1-alpha,1.0/255.0);
                return float4(t,c,saturate(residual),1);
            }
            ENDCG
        }
        // 只记录混合层上方普通前景的覆盖率，R8 目标取红通道。
        Pass
        {
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _Tint;
            float4 frag(v2f_img v) : SV_Target { return tex2D(_MainTex,v.uv).a*_Tint.a; }
            ENDCG
        }
    }
    Fallback Off
}
