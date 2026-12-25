// Output-only local contrast recovery. Never feed the result back to NGX.
// The depth gate is in metres. Use the same kernel in both eyes and scale
// the support of the silhouette test to output pixels in both AA modes.
cbuffer Current : register(b0) { float4 V[10]; };
Texture2D<float4> resolved : register(t0);
Texture2D<float> depthLinear : register(t1);
Texture2D<float4> objects : register(t2);
RWTexture2D<float4> focused : register(u0);
float light(float3 rgb) {
    return sqrt(max(0., dot(rgb,float3(.2126,.7152,.0722))));
}
float4 neighbors(int2 p, int n) {
    return float4(light(resolved[p+int2(n,0)].rgb),light(resolved[p-int2(n,0)].rgb),
                  light(resolved[p+int2(0,n)].rgb),light(resolved[p-int2(0,n)].rgb));
}
// The engine mask can turn off as an actor comes to rest. Sample depth
// as well, then feather both signals on a shared, output-aligned grid.
// Each tile includes its neighbours, so weights are continuous at borders.
SamplerState filtered : register(s0);
Texture2D<float> previousWeight : register(t3);
Texture2D<float2> velocity : register(t4);
RWTexture2D<float> nextWeight : register(u1);
// Only the scalar strength is smoothed. Never blend scene colors across frames.
groupshared float mask[20][20];
[numthreads(8,8,1)]
void Weight(uint3 id:SV_DispatchThreadID,uint3 tid:SV_GroupThreadID,uint n:SV_GroupIndex) {
    uint w,h,iw,ih;
    resolved.GetDimensions(w,h);
    depthLinear.GetDimensions(iw,ih);
    float2 size=float2(w,h);
    for(uint i=n;i<400;i+=64) {
        uint2 g=uint2(i%20,i/20);
        float2 uv=(float2(id.xy-tid.xy)*4.+float2(g)*2.-3.)/size;
        float2 r=float2(10.,0.)/size;
        float d=depthLinear.SampleLevel(filtered,uv,0);
        float farZ=max(max(depthLinear.SampleLevel(filtered,uv+r.xy,0),
                           depthLinear.SampleLevel(filtered,uv-r.xy,0)),
                       max(depthLinear.SampleLevel(filtered,uv+float2(0,9./h),0),
                           depthLinear.SampleLevel(filtered,uv-float2(0,9./h),0)));
        float silhouette=smoothstep(.035,.12,(farZ-d)/max(d,1e-7));
        mask[g.y][g.x]=max(silhouette,objects.SampleLevel(filtered,uv,0).a);
    }
    GroupMemoryBarrierWithGroupSync();
    if(any(id.xy*4>=uint2(w,h)))return;
    float sum=0;
    [unroll] for(uint j=1;j<=4;++j)
        [unroll] for(uint i=1;i<=4;++i)
            sum+=mask[tid.y*2+j][tid.x*2+i];
    float amount=smoothstep(.055,.58,sum/16.);
    uint pw,ph;previousWeight.GetDimensions(pw,ph);
    if(pw && ph){
        float2 uv=(id.xy*4.+2.)/size;
        float2 v=velocity.SampleLevel(filtered,uv,0)/float2(iw,ih);
        float2 oldUV=(uv+v)*size/(4.*float2(pw,ph));
        float old=previousWeight.SampleLevel(filtered,oldUV,0);
        float keep=.82*(1.-smoothstep(.4,5.,length(v*size)));
        if(all(oldUV>0.) && all(oldUV<1.))amount=lerp(amount,old,keep);
    }
    nextWeight[id.xy]=amount;
}
[numthreads(8,8,1)]
void Focus(uint3 id:SV_DispatchThreadID) {
    uint w,h,iw,ih,mw,mh;
    resolved.GetDimensions(w,h);
    depthLinear.GetDimensions(iw,ih);
    previousWeight.GetDimensions(mw,mh);
    if(any(id.xy>=uint2(w,h)))return;
    int2 p=id.xy;
    float4 src=resolved[p];
    float2 uv=(p+.5)/float2(w,h);
    float z=depthLinear[int2(uv*float2(iw,ih))]*V[9].y;
    float amount=smoothstep(5.,13.,z)*(1.-smoothstep(70.,115.,z));
    if(all(p>=2) && all(p+2<int2(w,h))) {
        amount*=previousWeight.SampleLevel(filtered,(p+.5)/(4.*float2(mw,mh)),0);
        [branch] if(amount>.015) {
            float c=light(src.rgb);
            float4 a=neighbors(p,1), b=neighbors(p,2);
            float4 l=min(a,b), u=max(a,b);
            float lo=min(min(l.x,l.y),min(l.z,l.w));
            float hi=max(max(u.x,u.y),max(u.z,u.w));
            // Restore the two-pixel shoulder of softened edges. Suppress
            // noise, near-black, hard cutouts and bright HDR highlights.
            float span=(hi-lo)/max(.06,hi);
            float strength=amount*smoothstep(.04,.16,span)*(1-smoothstep(.66,.94,span));
            float change=(c-dot(a,.25))*.46+(c-dot(b,.25))*.54;
            float limit=min(.106*c,.20*(hi-lo));
            // Permit a bounded lift at smooth peaks without pushing clipped colors.
            float allowance=min(.034*c,.072*(hi-lo));
            float delta=clamp(change,max(-limit,min(0.,lo-c)-allowance),min(limit,max(0.,hi-c)+allowance));
            float gain=1.+strength*delta/max(.035,c);
            src.rgb*=gain*gain;
        }
    }
    focused[p]=src;
}