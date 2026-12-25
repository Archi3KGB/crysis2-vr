cbuffer Params : register(b0) {
    float4 a,b,style,tint;
    float4 viewport; // eye width, height, packed x, unused
}
Texture2D<float> depthTex : register(t0);
RWBuffer<float> samplesOut : register(u0);
Buffer<float> samples : register(t1);
// Only gather the area of the marker and a narrow strip under the beam.
// Normalized UVs make the depth test independent of DLSS render resolution.
[numthreads(64,1,1)]
void GatherSight(uint id:SV_DispatchThreadID) {
    uint w,h;depthTex.GetDimensions(w,h);
    float2 uv;
    if(id<16384) uv=b.xy+((float2(id%128,id/128)+.5)/128-.5)*.032;
    else uv=lerp(a.xy,b.xy,(id-16384)/2047.);
    int2 p=clamp(int2(uv*float2(w,h)),0,int2(w-1,h-1));
    samplesOut[id]=depthTex.Load(int3(p,0))*b.w;
}
struct PointV {float4 pos:SV_Position;nointerpolation uint beam:TEXCOORD0;};
PointV SightVS(uint id:SV_VertexID){
    PointV v;
    v.beam=id>=6;
    uint i=id%6;
    float2 s=float2(i==1||i==4||i==5,i==2||i==3||i==5);
    float2 A=a.xy*viewport.xy,B=b.xy*viewport.xy,L=B-A;
    float2 n=float2(-L.y,L.x)/max(.001,length(L));
    float2 p=v.beam ? lerp(A,B,s.x)+n*(s.y*2-1)*8 : B+(s*2-1)*.016*viewport.xy;
    v.pos=float4(p/viewport.xy*float2(2,-2)+float2(-1,1),0,1);
    return v;
}
float4 SightPS(PointV v):SV_Target {
    float2 p=v.pos.xy-float2(viewport.z,0);
    float2 B=b.xy*viewport.xy;
    float2 q=p-B;
    float scale=clamp(viewport.y/2400.,.65,3.)*style.y;
    float scene,z,d;
    if(v.beam){
        float2 L=B-a.xy*viewport.xy;
        float t=saturate(1+dot(q,L)/max(1e-4,dot(L,L)));
        z=rcp(lerp(rcp(a.z),rcp(b.z),t));
        scene=samples[16384+(uint)round(t*2047)];
        d=length(q+(1-t)*L)-clamp(.62*scale,.55,4.);
    }else{
        int2 ix=clamp(int2((q/viewport.xy/.032+.5)*128),0,127);
        scene=samples[ix.y*128+ix.x];z=b.z;
        float r=length(q);
        d=r-max(1.3,2.4*scale);
        if(style.x>=3){
            float gap=(2.6+3.0*style.z)*scale;
            float2 u=abs(q);
            float crossDist=max(min(u.x,u.y)-max(.72,.76*scale),abs(max(u.x,u.y)-gap-3*scale)-3*scale);
            d=min(r-max(.85,1.05*scale),crossDist);
            if(style.x==4){
                float ring=(4+style.z*(2+3.5*style.w))*scale;
                d=min(r-max(1.,1.4*scale),abs(r-ring)-max(.7,.68*scale));
            }
        }
    }
    clip(scene-z+max(.012,z*.002));
    float coverage=saturate(.6-d);
    float alpha=v.beam ? .48*coverage : saturate(1.75-d);
    return float4(lerp(.015.xxx,tint.rgb,coverage),alpha*tint.a);
}
