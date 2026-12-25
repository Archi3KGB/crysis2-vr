cbuffer Settings : register(b0) { float4 metrics; float strength; float3 pad; };
#define SMAA_RT_METRICS metrics
#define SMAA_HLSL_4 1
#define SMAA_PRESET_HIGH 1
#include "SMAA.hlsl"
Texture2D inputTex : register(t0);
Texture2D aux : register(t1);
Texture2D search : register(t2);

float4 Triangle(uint id : SV_VertexID) : SV_Position {
    return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
}
float2 Edges(float4 p : SV_Position) : SV_Target {
    float2 uv = p.xy * metrics.xy;
    float4 offsets[3];
    SMAAEdgeDetectionVS(uv, offsets);
    return SMAALumaEdgeDetectionPS(uv, offsets, inputTex);
}
float4 Weights(float4 p : SV_Position) : SV_Target {
    float2 uv = p.xy * metrics.xy;
    float2 pixels; float4 offsets[3];
    SMAABlendingWeightCalculationVS(uv, pixels, offsets);
    return SMAABlendingWeightCalculationPS(uv, pixels, offsets, inputTex, aux, search, 0);
}
float4 Resolve(float4 p : SV_Position) : SV_Target {
    float2 uv = p.xy * metrics.xy;
    float4 offsets;
    SMAANeighborhoodBlendingVS(uv, offsets);
    float4 color = SMAANeighborhoodBlendingPS(uv, offsets, inputTex, aux);
    color.a = inputTex.Load(int3(p.xy,0)).a;
    return color;
}
float4 Sharpen(float4 p : SV_Position) : SV_Target {
    int2 at = int2(p.xy), last = int2(metrics.zw) - 1;
    float4 c = inputTex.Load(int3(at,0));
    float3 l = inputTex.Load(int3(max(at-int2(1,0),0),0)).rgb;
    float3 r = inputTex.Load(int3(min(at+int2(1,0),last),0)).rgb;
    float3 t = inputTex.Load(int3(max(at-int2(0,1),0),0)).rgb;
    float3 b = inputTex.Load(int3(min(at+int2(0,1),last),0)).rgb;
    float3 low = min(c.rgb,min(min(l,r),min(t,b))), high = max(c.rgb,max(max(l,r),max(t,b)));
    float3 span = high-low;
    float contrast = max(span.r,max(span.g,span.b));
    float atten = smoothstep(.016,.05,contrast)*(1-.82*smoothstep(.15,.65,contrast));
    float3 delta = strength*.42*atten*(c.rgb-.25*(l+r+t+b));
    return float4(saturate(clamp(c.rgb+clamp(delta,-.0314,.0314),low-.012,high+.012)),c.a);
}
