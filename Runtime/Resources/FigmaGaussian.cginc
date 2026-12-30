// 固定点数的二维高斯近似。偏移从局部坐标导数换算，Canvas 缩放不改变设计半径。
#if defined(FIGMA_JOINT)
float4 SampleGlass(float2 screen, float2 delta, float2 uv, float2 axisX, float2 axisY)
#else
FIGMA_SAMPLE_TYPE SampleGlass(float2 screen, float2 delta)
#endif
{
    // 按二维高斯的径向分位数成对取样，避免大半径时出现规则的水平或垂直重影。
    FIGMA_SAMPLE_TYPE sum = 0;
    float count = 0;
    #if defined(FIGMA_HIGH)
    #define PAIRS 24
    #elif defined(FIGMA_FAST)
    #define PAIRS 6
    #else
    #define PAIRS 12
    #endif
    [unroll] for (int k = 0; k < PAIRS; k++)
    {
        float angle = k * 2.39996323 + .31;
        float2 d = delta * float2(cos(angle),sin(angle)) * sqrt(-2*log(1-(k+.5)/PAIRS));
        [unroll] for (int side = -1; side <= 1; side += 2)
        {
            #if defined(FIGMA_JOINT)
            // 先按组内坐标选相同的高斯采样点，再投影到相机，保留上下翻转及旋转。
            float2 q = uv + d*side;
            float2 p = screen + (axisX*d.x + axisY*d.y)*side;
            float valid = step(0,min(q.x,q.y)) * step(max(q.x,q.y),1);
            float t = tex2Dlod(_Transmission,float4(saturate(q),0,0)).r;
            sum += float4(ReadBackground(p),1) * (valid*t);
            #else
            float2 p = screen + d*side;
            // 越界采样不能重复最边上的像素，否则透明边缘会被拉成色带。
            float valid = step(0,min(p.x,p.y)) * step(max(p.x,p.y),1);
            sum += ReadBackground(p) * valid;
            #endif
            count += valid;
        }
    }
    #if defined(FIGMA_JOINT)
    return sum / max(count,1);
    #else
    return count > 0 ? sum / max(count,1) : ReadBackground(screen);
    #endif
}
#undef PAIRS
#undef FIGMA_SAMPLE_TYPE
