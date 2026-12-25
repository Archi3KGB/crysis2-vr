// Captured CE3 DX11 frame constants, slot VS b3 and tone map PS b0.
cbuffer Current : register(b0) { float4 V[10]; };
cbuffer Previous : register(b1) { float4 P[10]; };
#ifdef EYE_FLOW
cbuffer Partner : register(b3) { float4 Q[10]; };
cbuffer BaseEye : register(b4) { float4 E[10]; };
#endif
cbuffer Tone : register(b2) { float4 H[8]; };
Texture2D<float> depthLinear : register(t0);
Texture2D<float4> objects : register(t1);
Texture2D<float2> luminance : register(t2);
RWTexture2D<float2> flow : register(u0);
RWTexture2D<float> ndc : register(u1);
RWTexture2D<float> exposure : register(u2);
#ifdef MATCH_METER
RWTexture2D<float2> sceneMeter : register(u5);
#endif
RWTexture2D<float> currentBias : register(u3);

Texture2D<float4> hdrScene : register(t3);
Texture2D<float4> history : register(t4);
Texture2D<float4> lastEye : register(t5);
SamplerState filtered : register(s0);
RWTexture2D<float4> nextHistory : register(u4);

// Previous and current stereo cameras are independent. Distinguish real
// motion from large native velocities pointing into a different surface.
#ifdef QUALITY_MOTION
Texture2D<float> previousNdc : register(t6);
float2 projected(float2 uv, float z, out float2 delta, out float priorDistance) {
#else
float2 projected(float2 uv, float z, out float2 delta) {
#endif
    float2 clip=(uv-.5)*float2(2,-2);
    float3 f=V[3].xyz;
    float2 offset=float2(dot(V[0].xyz,f),dot(V[1].xyz,f));
    float3 x=V[0].xyz-offset.x*f, y=V[1].xyz-offset.y*f;
    float3 ray=f+x*((clip.x-offset.x)/dot(x,x))+y*((clip.y-offset.y)/dot(y,y));
    float3 prevPoint=(V[6].xyz-P[6].xyz)+ray*z;
    float pz=dot(P[3].xyz,prevPoint);
#ifdef QUALITY_MOTION
    priorDistance=pz;
#endif
    float2 po=float2(dot(P[0].xyz,P[3].xyz),dot(P[1].xyz,P[3].xyz));
    float2 prevClip=float2(dot(P[0].xyz,prevPoint),dot(P[1].xyz,prevPoint))/max(.001,pz);
    delta=(po-offset)*float2(.5,-.5);
    return ((prevClip-po)-(clip-offset))*float2(.5,-.5);
}
float2 decode(float2 rg){
    float2 v=2*(rg-127.0/255.0);
    return v*abs(v);
}
float2 feature(uint2 p, float2 size) {
    float z=clamp(depthLinear[p]*V[9].y,V[9].x,8.);
    float3 rgb=hdrScene.SampleLevel(filtered,(float2(p)+.5)/size,0).rgb;
    return log2(float2(.0001+max(0.,dot(rgb,float3(.21,.72,.07))),z));
}
float diff(float2 a,float2 b){
    return dot(min(abs(a-b),2.),float2(.32,1.8));
}
float errorAt(float2 uv,float2 stepUV,float2 center,float2 right,float2 down) {
    if(any(uv<0.) || any(uv>=1.))return 20.;
    return diff(center,history.SampleLevel(filtered,uv,0).xy) +
       .45*(diff(right,history.SampleLevel(filtered,uv+float2(stepUV.x,0),0).xy)
           +diff(down,history.SampleLevel(filtered,uv+float2(0,stepUV.y),0).xy));
}
// Sparse per-eye registration only where the native field is suspect. The
// search works in pixel space, accounting for the projection jitter delta.
[numthreads(8,8,1)]
void TrackNear(uint3 id:SV_DispatchThreadID) {
    uint w,h; depthLinear.GetDimensions(w,h);
    uint2 maxp=uint2(w,h)-1, p=min(maxp,id.xy*4+2);
    if(any(id.xy*4>maxp))return;
    float2 size=float2(w,h), stepUV=1./ceil(size*.25);
    float z=max(V[9].x,depthLinear[p]*V[9].y);
    float4 enc=objects[p];
    float2 field=decode(enc.rg)*size;
    uint hw,hh;history.GetDimensions(hw,hh);
    float2 a=z<1.65?feature(p,size):float2(0,3);
    if(z<1.65) {
        float2 delta;
#ifdef QUALITY_MOTION
        float unused;
        float2 camera=projected((p+.5)/size,z,delta,unused)*size;
#else
        float2 camera=projected((p+.5)/size,z,delta)*size;
#endif
        if(!hw || enc.a<=.05)field=camera;
        else if(length(field-camera)>max(6.,w*.008)){
            float2 b=feature(min(p+uint2(4,0),maxp),size), c=feature(min(p+uint2(0,4),maxp),size);
            float2 uv=(id.xy+.5+delta*size*.25)*stepUV;
            float nativeError=errorAt(uv+field*.25*stepUV,stepUV,a,b,c);
            float bestError=errorAt(uv+camera*.25*stepUV,stepUV,a,b,c);
            float2 best=camera;
            // Keep the true native vector whenever it matches. Otherwise
            // search locally around the camera projection, including the
            // last same-eye displacement for a moving rigid object.
            if(nativeError>.14) {
                float2 prior=history.SampleLevel(filtered,uv,0).zw;
                float priorErr=errorAt(uv+prior*.25*stepUV,stepUV,a,b,c);
                if(priorErr+.025<bestError){best=prior;bestError=priorErr;}
                [loop] for(float stepPx=8.;stepPx>=1. && bestError>.065;stepPx*=.5) {
                    float2 base=best;
                    [unroll] for(int axis=0;axis<4;++axis){
                        float2 displacement=base+stepPx*(axis<2?float2(axis?1:-1,0):float2(0,axis==2?1:-1));
                        float cost=errorAt(uv+displacement*.25*stepUV,stepUV,a,b,c);
                        if(cost+.015<bestError){bestError=cost;best=displacement;}
                    }
                }
                if(bestError+.08<nativeError)field=best;
            }
        }
    }
    nextHistory[id.xy]=float4(a,field);
}
[numthreads(8,8,1)]
void Prepare(uint3 id : SV_DispatchThreadID) {
    uint w,h;depthLinear.GetDimensions(w,h);
    uint2 pos=id.xy;
    if(any(pos>=uint2(w,h)))return;
    if(!any(pos)){
#ifdef MATCH_METER
        // Enabling the CE3 velocity path activates an adapted luminance input
        // that reads zero at native startup on the prepared stereo renderer.
        // Move toward that reference in midtones, retaining the full meter
        // under high illumination. The two passes must agree on this value.
        float2 metered=luminance[uint2(0,0)];
        float base=H[1].x;
        if(base>0.0001 && H[3].x>0. && H[3].x<=1. && metered.x>=0.) {
            float response=lerp(.05,1.,smoothstep(.75,2.5,metered.x/base));
            metered.x*=response;
        }
        sceneMeter[pos]=metered;
        float lum=lerp(base,metered.x,H[3].x);
#else
        float lum=lerp(H[1].x,luminance[uint2(0,0)].x,H[3].x);
#endif
        exposure[pos]=clamp(H[7].y*H[1].y/max(.0001,1.000001+H[1].z*lum),.0001,10000.);
    }
    float2 size=float2(w,h), uv=(pos+.5)/size;
    float near=V[9].x, far=V[9].y;
    float z=clamp(depthLinear[pos]*far,near,far);
    ndc[pos]=saturate((1-near/z)*far/(far-near));
    float2 delta;
#ifdef QUALITY_MOTION
    float priorDistance;
    float2 camera=projected(uv,z,delta,priorDistance);
#else
    float2 camera=projected(uv,z,delta);
#endif
    float4 enc=objects[pos];
    float2 obj=decode(enc.rg);
#ifdef EYE_FLOW
    // CE3's marked dynamic surfaces can include the horizontal displacement
    // to the other eye. Compare origins at the SAME instant. For the first
    // eye both are last pair's matrices; the second has this pair available.
    if(enc.a>.05 && z>=1.65) {
        float3 axis = E[0].xyz - dot(E[0].xyz,E[3].xyz)*E[3].xyz;
        float3 separation = E[6].xyz - Q[6].xyz;
        float baseline2=dot(separation,separation);
        if(baseline2>.0001 && baseline2<.04 && dot(axis,axis)>.01) {
            float disparity=.5*dot(separation,axis)/z;
            float adjusted=obj.x-disparity;
            // The squared encoding is coarsely quantized. Respect the
            // uncertainty of half a code point for near-static motion.
            float unit=1./255.;
            float tolerance=(2.*sqrt(abs(obj.x))+unit)*unit;
            obj.x=abs(adjusted-camera.x)<tolerance?camera.x:adjusted;
        }
    }
#endif
    bool disoccluded=false;
    if(z<1.65 && enc.a>.05 && length((obj-camera)*size)>max(6.,w*.008)){
        float4 tracked=history[pos>>2];
        // Never pull a coarse motion sample across the silhouette.
        float logZ=log2(z);
        if(abs(tracked.y-logZ)<.28)obj=tracked.zw/size;
        if(length((obj-camera)*size)>max(12.,w*.025)){
            float2 prevUV=uv+obj+delta;
            float priorZ=lastEye.SampleLevel(filtered,prevUV,0).y;
            disoccluded=any(prevUV<=0.) || any(prevUV>=1.) || abs(priorZ-logZ)>.55;
            if(disoccluded)obj=camera;
        }
    }
    flow[pos]=clamp(lerp(camera,obj,enc.a),-2,2)*size;
    // Prefer current samples on near surfaces with missing or divergent motion.
    float close = 1.0-smoothstep(.55,1.65,z);
    float risk = max(1.0-enc.a, smoothstep(.5,5.,length((obj-camera)*size)));
    float baseBias = close * (disoccluded ? .9 : .12 + .65*risk);
// In Quality mode, reduce stale history only where reliable object motion
// separates from camera motion. Measure in input pixels so a distant silhouette
// only a few pixels wide need not move a large fraction of the screen.
#ifdef QUALITY_MOTION
    float2 nativePixels = obj*size;
    float residual = length(nativePixels-camera*size);
    float trust = smoothstep(.25, .85, enc.a);
    // Ignore cleared velocity texels, background, and extreme correspondence errors.
    float moving = smoothstep(.50, 2.50, residual) * smoothstep(.15, .65, length(nativePixels));
    float valid = (1.-smoothstep(32., 64., residual)) * (1.-smoothstep(.90, .99, z/far));
    float distant = smoothstep(1.65, 3.25, z);
    float motionBias = .30 * distant * moving * trust * valid;
    // Unmarked moving silhouettes can have only camera vectors. Check the
    // same eye at its prior projection. A static depth edge must be allowed
    // to match any of the four texels surrounding the fractional position.
    uint priorW, priorH;
    previousNdc.GetDimensions(priorW,priorH);
    float2 priorUv = uv + camera + delta;
    if (priorW==w && priorH==h && distant>0 && priorDistance>0 &&
        all(priorUv>1./size) && all(priorUv<1.-1./size)) {
        float4 oldDepth = previousNdc.GatherRed(filtered,priorUv);
        // Compare in inverse metres to avoid four depth divisions.
        float previousNear=P[9].x, previousFar=P[9].y;
        float4 invZ=(1.-oldDepth)/previousNear + oldDepth/previousFar;
        float4 gap=abs(invZ*priorDistance-1.);
        float error=min(min(gap.x,gap.y),min(gap.z,gap.w));
        float uncovered = smoothstep(.045,.16,error);
        // Bright foliage and distant detail should keep accumulating when
        // only the head moves. Fade the override for fast camera motion.
        float cameraLimit=1.-smoothstep(12.,44.,length(camera*size));
        motionBias=max(motionBias, .42*distant*uncovered*cameraLimit);
    }
    baseBias = max(baseBias, motionBias);
#endif
    currentBias[pos] = baseBias;
}
