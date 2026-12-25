// Resolve residual subpixel coverage changes at the distant skyline after DLAA.
// Only this thread reads and writes its own HDR pixel. All neighbourhood reads
// use immutable depth or a separate previous frame for this eye.
Texture2D<float> depthLinear : register(t0);
Texture2D<float2> velocity : register(t1);
Texture2D<float> prior : register(t2);
RWTexture2D<float4> color : register(u0);
RWTexture2D<float> next : register(u1);
cbuffer ViewData : register(b0) { float4 V[10]; };

float4 weights(float f) {
    return float4(-.5*f+f*f-.5*f*f*f,1-2.5*f*f+1.5*f*f*f,
                  .5*f+2*f*f-1.5*f*f*f,-.5*f*f+.5*f*f*f);
}
float reproject(float2 previous) {
    // A negative entry carries a valid neighbour for interpolation, but
    // cannot itself seed history at a newly appearing edge.
    if(!(prior[int2(round(previous))]>0))return 0;
    int2 base=int2(floor(previous));
    float2 f=frac(previous);
    float4 wx=weights(f.x),wy=weights(f.y);
    float sum=0,lo=65504,hi=0;
    [unroll] for(int y=0;y<4;y++) {
        float4 v=float4(prior[base+int2(-1,y-1)],prior[base+int2(0,y-1)],
                        prior[base+int2(1,y-1)],prior[base+int2(2,y-1)]);
        v=abs(v);
        if(any(v==0))return 0;
        if(y==1 || y==2){lo=min(lo,min(v.y,v.z));hi=max(hi,max(v.y,v.z));}
        sum+=dot(wx,v)*wy[y];
    }
    return clamp(sum,lo,hi);
}
[numthreads(8,8,1)]
void Horizon(uint3 id:SV_DispatchThreadID) {
    uint w,h;depthLinear.GetDimensions(w,h);
    int2 p=id.xy;
    if(any(id.xy>=uint2(w,h)))return;
    float z=depthLinear[p];
    float minZ=180.0/max(1.0,V[9].y);
    if(z<minZ){next[p]=0;return;}
    float4 rgba=color[p];
    float Y=dot(rgba.rgb,float3(.2126,.7152,.0722));
    next[p]=-abs(Y);
    if(Y<.015 || Y>8.0 || any(p<2) || any(p>=int2(w,h)-2))return;
    float lo=z,hi=z;
    [unroll] for(int y=-1;y<=1;y++) {
        [unroll] for(int x=-1;x<=1;x++){
            float v=depthLinear[p+int2(x,y)];
            lo=min(lo,v);hi=max(hi,v);
        }
    }
    if(lo<minZ || lo>=.95 || hi<1.5)return;
    next[p]=Y;
    float2 mv=velocity[p];
    float speed2=dot(mv,mv);
    if(!(speed2<144))return;
    float old=speed2<.0004 ? prior[p] : reproject(p+mv);
    if(!(old>0))return;
    float error=abs(old-Y)/max(old,Y);
    float moving=smoothstep(.015,.65,sqrt(speed2));
    float hold=(.89-.46*moving)*(1-smoothstep(.045,.15-.055*moving,error));
    if(hold<=0)return;
    float stable=lerp(Y,old,hold);
    color[p]=float4(rgba.rgb*(stable/Y),rgba.a);
    next[p]=stable;
}
