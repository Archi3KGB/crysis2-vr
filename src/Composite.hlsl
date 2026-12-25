Texture2D<float4> enhanced : register(t0);
Texture2D<float4> reference : register(t1);
Texture2D<float4> finalScene : register(t2);
SamplerState linearClamp : register(s0);
struct Vertex { float4 position:SV_Position; float2 uv:TEXCOORD0; };
Vertex Fullscreen(uint id:SV_VertexID) {
    Vertex v;
    v.uv=float2((id<<1)&2,id&2);
    v.position=float4(v.uv*float2(2,-2)+float2(-1,1),0,1);
    return v;
}
// Preserve late effects from the engine and HUD, applied after native tone mapping.
float4 Composite(Vertex v):SV_Target {
    float4 hi=enhanced.SampleLevel(linearClamp,v.uv,0);
    float4 ref=reference.SampleLevel(linearClamp,v.uv,0);
    float4 final=finalScene.SampleLevel(linearClamp,v.uv,0);
    float3 delta=final.rgb-ref.rgb;
    float coverage=smoothstep(.04,.44,max(abs(delta.r),max(abs(delta.g),abs(delta.b))));
#ifdef QUALITY_DETAIL
    // Work on the tone-mapped scene only. The later effects and HUD are composited below.
    const float3 luma = float3(.2126,.7152,.0722);
    float c = dot(hi.rgb,luma);
    float4 p = float4(dot(enhanced.SampleLevel(linearClamp,v.uv,0,int2(-1,0)).rgb,luma),
                      dot(enhanced.SampleLevel(linearClamp,v.uv,0,int2(1,0)).rgb,luma),
                      dot(enhanced.SampleLevel(linearClamp,v.uv,0,int2(0,-1)).rgb,luma),
                      dot(enhanced.SampleLevel(linearClamp,v.uv,0,int2(0,1)).rgb,luma));
    float lo = min(min(p.x,p.y),min(p.z,p.w));
    float high = max(max(p.x,p.y),max(p.z,p.w));
    float span = max(high,c)-min(lo,c);
    // Suppress flat-area noise and large luminance steps. Limit halo amplitude.
    float strength = smoothstep(.105,.30,span)*(1-smoothstep(.55,.92,span));
    float change = clamp((c-dot(p,.25))*0.32,-.032,.032);
    hi.rgb = saturate(hi.rgb + change*strength*(1-coverage));
#endif
    return float4(saturate(lerp(hi.rgb+delta,final.rgb,coverage)),final.a);
}
