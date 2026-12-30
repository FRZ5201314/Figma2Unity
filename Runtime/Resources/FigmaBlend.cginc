#ifndef FIGMA_BLEND_INCLUDED
#define FIGMA_BLEND_INCLUDED
// 参数和返回值均为直通颜色。预乘、源覆盖率和组透明度由调用方分别处理。
float3 FigmaHardLight(float3 b, float3 s)
{
    return lerp(2*b*s, 1-2*(1-b)*(1-s), step(.5, s));
}

float3 FigmaBlend(float3 b, float3 s, int mode)
{
    if (mode == 1) return b*s;
    if (mode == 2) return b+s-b*s;
    if (mode == 3) return FigmaHardLight(s,b);
    if (mode == 4) return min(b,s);
    if (mode == 5) return max(b,s);
    if (mode == 6) return FigmaHardLight(b,s);
    if (mode == 7)
    {
        float3 d = lerp(((16*b-12)*b+4)*b, sqrt(max(0,b)), step(.25,b));
        return lerp(b-(1-2*s)*b*(1-b), b+(2*s-1)*(d-b), step(.5,s));
    }
    if (mode == 8) return abs(b-s);
    if (mode == 9) return b+s-2*b*s;
    if (mode == 10) return saturate(b/max(1-s,.00001));
    if (mode == 11) return 1-saturate((1-b)/max(s,.00001));
    if (mode == 12) return saturate(b+s-1);
    if (mode == 13) return saturate(b+s);
    return s;
}
#endif
