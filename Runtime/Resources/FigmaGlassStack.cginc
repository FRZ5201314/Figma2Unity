// 每个采样点从最上层向下走一条路径，直到相机。每增加一层只增加局部查表，不递归展开高斯核。
sampler2D _Pane0, _Pane1, _Pane2, _Pane3, _RangeData;
float4 _RangeStarts, _RangeEnds, _FullRange;
float4 _Offsets[48], _Sigmas;
int _PairCount;
sampler2D _BlendUnder, _BlendCover;
sampler2D _BlendSource0, _BlendSource1, _BlendSource2, _BlendSource3;
float4 _BlendRegions[4], _BlendUVs[4], _BlendTints[4], _BlendModes, _BlendGrid;
int _BlendCount, _BlendStart, _BlendBypass, _BlendSplit;
float4 _BlendSpans, _BlendPaneStarts, _BlendPaneLimits, _BlendCells;

// 把上一层的颜色差值送进下一层的混合算子，最后再扣除普通前景遮挡。每层只取一次源图和底色。
float3 ApplyLiveBlend(sampler2D source, int i, float2 uv, float3 camera, float3 delta)
{
    float4 rect = _BlendRegions[i];
    float2 p = (uv-rect.xy)/max(rect.zw,.000001);
    float2 margin = min(p,1-p);
    if (min(margin.x,margin.y) < 0) return delta;
    float4 s = tex2Dlod(source,float4(_BlendUVs[i].xy+saturate(p)*_BlendUVs[i].zw,0,0))*_BlendTints[i];
    int mode = (int)_BlendModes[i];
    if (mode == 0) return delta*(1-s.a);
    // 缩小及双线性过滤时，限制在本层格子的半个纹素内，防止图集相邻底色串入。
    float index = _BlendCells[i];
    float row = floor(index/_BlendGrid.x);
    float2 cell = float2(index-row*_BlendGrid.x,row);
    float2 pointUV = (cell+clamp(uv,_BlendGrid.zw,1-_BlendGrid.zw))/_BlendGrid.xy;
    float4 b = tex2Dlod(_BlendUnder,float4(pointUV,0,0));
    float3 local = lerp(s.rgb,FigmaBlend(b.rgb/max(b.a,.00001),s.rgb,mode),b.a);
    float3 mixed = FigmaBlend(saturate(b.rgb+(1-b.a)*camera+delta),s.rgb,mode);
    return lerp(delta,mixed-local,s.a);
}

// 范围按内层到外层结算。区间编号与 CPU 相同，不存在的区间返回完整覆盖。
float SpanWeight(float4 weights, float code)
{
    return 1-dot(1-weights,1-step(.5,abs(_BlendSpans-code)));
}

float3 LiveBlendDelta(float2 uv, float2 screen, float4 sampled, float4 weights, float4 above)
{
    float3 camera = lerp(ReadBackground(screen),sampled.rgb,sampled.a);
    // 每道边界保留进入下一层之前的颜色差，蒙版关掉时回到该差值而不是黑色。
    float3 d1 = ApplyLiveBlend(_BlendSource0,0,uv,camera,0);
    if (_BlendSplit != 0) d1 *= SpanWeight(weights,0);
    float3 d2 = d1;
    if (_BlendCount > 1)
    {
        d2 = ApplyLiveBlend(_BlendSource1,1,uv,above.a < 1 ? above.rgb : camera,d1);
        if (_BlendSplit != 0) d2 = lerp(d1,d2,SpanWeight(weights,5))*SpanWeight(weights,4);
    }
    float3 d3 = d2;
    if (_BlendCount > 2)
    {
        d3 = ApplyLiveBlend(_BlendSource2,2,uv,above.a < 2 ? above.rgb : camera,d2);
        if (_BlendSplit != 0)
        {
            d3 = lerp(d2,d3,SpanWeight(weights,10));
            d3 = lerp(d1,d3,SpanWeight(weights,9))*SpanWeight(weights,8);
        }
    }
    float3 result = d3;
    if (_BlendCount > 3)
    {
        result = ApplyLiveBlend(_BlendSource3,3,uv,above.a < 3 ? above.rgb : camera,d3);
        if (_BlendSplit != 0)
        {
            result = lerp(d3,result,SpanWeight(weights,15));
            result = lerp(d2,result,SpanWeight(weights,14));
            result = lerp(d1,result,SpanWeight(weights,13))*SpanWeight(weights,12);
        }
    }
    return result;
}
float2 _GroupSize;

// 在范围的最上一层决定整段是否参与。跳过外层范围时不再检查被包裹的内层。
void TracePane(sampler2D plane, float index, float2 delta, float threshold, float4 samples,
    inout float2 uv, inout float weight, inout float skip)
{
    if (index >= skip) return;
    float4 atEnd = 1-step(.5,abs(_RangeEnds-index));
    UNITY_BRANCH if (any(atEnd))
    {
        float4 chance = tex2Dlod(_RangeData,float4(uv,0,0));
        float4 jump = lerp(4,_RangeStarts,atEnd*step(chance,samples));
        skip = min(skip,min(min(jump.x,jump.y),min(jump.z,jump.w)));
        if (index >= skip) return;
    }
    float3 state = tex2Dlod(plane,float4(uv,0,0)).rgb;
    UNITY_BRANCH if (state.g > 0)
    {
        // 淡出和抗锯齿边缘按覆盖率分配直通、模糊两类样本。用当前层的剩余透射率归一化。
        float t = state.r;
        if (state.g > threshold)
        {
            uv += delta;
            float valid = step(0,min(uv.x,uv.y)) * step(max(uv.x,uv.y),1);
            t = tex2Dlod(plane,float4(uv,0,0)).r * valid;
        }
        // 不透明的非普通下层可保留相机响应。此时透射率为零，仍要把偏移传给该层。
        if (_BlendCount > 1 && index > _BlendStart && state.b < .5/255.0) return;
        weight *= t / max(state.b,1.0/255.0);
    }
}

float4 SamplePanes(float2 screen, float2 center, float2 axisX, float2 axisY, float limit, float4 ignoreRanges)
{
    float coverage = tex2Dlod(_Pane0,float4(center,0,0)).g;
    if (limit > 1 && _Sigmas.y > 0) coverage += tex2Dlod(_Pane1,float4(center,0,0)).g;
    if (limit > 2 && _Sigmas.z > 0) coverage += tex2Dlod(_Pane2,float4(center,0,0)).g;
    if (limit > 3 && _Sigmas.w > 0) coverage += tex2Dlod(_Pane3,float4(center,0,0)).g;
    if (coverage <= 0) return 0;
    float4 sum = 0;
    float total = 0;
    [loop] for (int k = 0; k < _PairCount; k++)
    {
        float4 d01 = _Offsets[2*k] * _Sigmas.xxyy;
        float4 d23 = _Offsets[2*k+1] * _Sigmas.zzww;
        [unroll] for (int side = -1; side <= 1; side += 2)
        {
            float2 uv = center;
            float2 unit = side / max(_GroupSize,1);
            float w = 1;
            float u = (k + .5) / _PairCount;
            float skip = limit;
            float4 choices = frac(u*float4(1,5,7,11)+float4(.14,.31,.48,.65))-ignoreRanges;
            if (_Sigmas.w > 0) TracePane(_Pane3,3,d23.zw*unit,frac(u*7+.27),choices,uv,w,skip);
            if (_Sigmas.z > 0) TracePane(_Pane2,2,d23.xy*unit,frac(u*5+.43),choices,uv,w,skip);
            if (_Sigmas.y > 0) TracePane(_Pane1,1,d01.zw*unit,frac(u*11+.61),choices,uv,w,skip);
            TracePane(_Pane0,0,d01.xy*unit,frac(u*5),choices,uv,w,skip);
            float2 offset = uv - center;
            total += w;
            // 完全直通的路径交给原有帧缓冲，避免在蒙版外用相机画面盖住已有 UI。
            if (any(offset)) sum += float4(ReadBackground(screen + offset.x*axisX + offset.y*axisY),1) * w;
        }
    }
    // 极小面板或半径远大于面板时，所有路径可能越界，此时保留原背景。
    if (sum.a <= .00001) return 0;
    return float4(sum.rgb / sum.a,saturate(sum.a/max(total,.00001)));
}

float4 SampleStack(float2 screen, float2 center, float2 axisX, float2 axisY, float visible, float4 weights,
    out float4 inner, out float4 above)
{
    // 普通透射光按条件概率加权。非普通颜色差值在独立的遮挡图中乘一次实际蒙版权重。
    float p = 1;
    float limit = 4;
    float4 exact = 0, opaque = 0;
    above = float4(0,0,0,4);
    UNITY_BRANCH if (_BlendSplit != 0)
    {
        // 完全关闭的上段不应改变下段的采样方式。只依据原始权重裁掉尾段，不把不透明当成未覆盖。
        limit = 1+dot(step(.00001,_Sigmas.yzw),float3(1,1,1));
        [unroll] for (int j = 0; j < 4; j++)
        {
            float4 empty = (1-step(.00001,weights))*(1-step(.5,abs(_BlendPaneLimits-limit)));
            float4 cut = lerp(limit,_BlendPaneStarts,empty);
            limit = min(min(cut.x,cut.y),min(cut.z,cut.w));
        }
        // 最底段变成唯一可见范围时恢复中心点的精确权重，避免淡出区域出现随机亮度变化。
        exact = (1-step(.5,abs(_RangeStarts)))*(1-step(.5,abs(_RangeEnds+1-limit)))*step(.5,limit);
        float4 chances = tex2Dlod(_RangeData,float4(center,0,0));
        // 不透明叠底可能完全挡住透射光，却仍依赖模糊底色。只为这些颜色操作强制进入该段。
        float4 blocked = (1-step(.00001,chances))*(1-exact)*step(0,_RangeEnds)*step(_RangeEnds+.5,limit);
        [unroll] for (int k = 0; k < 4; k++)
        {
            float4 match = abs(_RangeStarts-_BlendPaneStarts[k])+abs(_RangeEnds+1-_BlendPaneLimits[k]);
            float4 active = (1-step(.5,match))*step(.00001,weights[k])*blocked;
            opaque = max(opaque,active);
            if (any(active)) above.a = min(above.a,floor(_BlendSpans[k]*.25));
        }
        if (any(exact)) p = dot(exact,chances);
        if (any(_FullRange)) p *= dot(_FullRange,chances);
    }
    else if (any(_FullRange)) p = dot(_FullRange,tex2Dlod(_RangeData,float4(center,0,0)));
    inner = 0;
    // 零覆盖区域跳过整段。完全不透明的混合层仍可能需要相机色。
    UNITY_BRANCH if (limit > 0 && (p > 0 || visible > 0))
        inner = SamplePanes(screen,center,axisX,axisY,limit,max(exact,opaque));
    // 先给出整叠结果，局部蒙版再覆盖。展开采样循环后也只有一个已赋值的返回出口。
    float4 result = float4(inner.rgb,inner.a*p);
    UNITY_BRANCH if ((_BlendBypass > 0 && p < 1) || any(opaque))
    {
        // 分离段的透射光仍按原概率计算。单段只需另算蒙版下方的玻璃。
        float4 below = SamplePanes(screen,center,axisX,axisY,_BlendSplit != 0 ? limit : _BlendBypass,exact);
        if (_BlendSplit != 0)
        {
            // 已淡出的不透明段上方只能再混合实际透射的底色，不能把段内模糊重新加到旁路。
            above.rgb = lerp(ReadBackground(screen),below.rgb,below.a);
            result = float4(below.rgb,below.a*p);
        }
        else
        {
            float2 mixWeights = float2((1-p)*below.a,p*inner.a);
            float a = mixWeights.x+mixWeights.y;
            result = float4((mixWeights.x*below.rgb+mixWeights.y*inner.rgb)/max(a,.00001),a);
        }
    }
    return result;
}
