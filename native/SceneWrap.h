// The pose solver works in the same calibrated palm frame as the prop anchor.
// Inputs remain live while the final contact angles are reused between frames.
struct SceneAttachment {
    const SceneSurface* surface;
    int index;
    ULONGLONG began;
    ArmJoint modelFromPalm;
    float scale, amount;
};
static SceneAttachment g_sceneAttachment[2];

static void PositionSceneProp(int hand, const ScenePalmHold& h, const SceneSurface& s, const ArmVector& palm,
    const ArmRotation& wrist, float scale,float t,ArmVector& p,ArmRotation& q)
{
    const int side=1-hand;
    const float sign=hand?-1.f:1.f;
    const ArmVector center=(s.box.low+s.box.high)*.5f;
    const ArmRotation palmAxis=NormalizeArmRotation(wrist*g_campaignArms.gripToWrist[side].Inverse());
    ArmRotation grip;
    ArmVector at,target;
    if(s.kind==SceneRim){
        grip=SceneTrayRotation(hand,wrist);
        at=LargeSceneTray(h.index)?SceneTrayContact(hand,scale):
            ArmVector(hand?s.box.high.x:s.box.low.x,center.y,s.box.high.z-.012f)*scale;
        target=palm+grip.Rotate(ArmVector(sign*.032f,.014f,.005f));
    }else if(s.kind==ScenePlate){
        grip=palmAxis;
        at=ArmVector(hand?s.box.high.x:s.box.low.x,center.y,s.box.high.z)*scale;
        target=palm+palmAxis.Rotate(ArmVector(sign*.025f,0,-.010f));
    }else{
        // Rest the narrow side against the pads. The long axis of a cup
        // runs through the row of fingers, from little finger to index.
        grip=palmAxis*ArmRotation(ArmVector(-.70710678f,0,0),.70710678f);
        const ArmVector extent=s.box.high-s.box.low;
        if(extent.x>extent.y*1.15f)
            grip=grip*ArmRotation(ArmVector(0,0,.70710678f),.70710678f);
        const bool lowBox=s.kind==SceneBox && extent.z<extent.y;
        if(lowBox)grip=palmAxis;
        // Face the same side of the asymmetric toy toward either palm.
        if(hand && !strcmp(s.prefix,"misc.toy"))
            grip=palmAxis*ArmRotation(ArmVector(0,0,1),0)*palmAxis.Inverse()*grip;
        const float width=(lowBox?extent.x:min(extent.x,extent.y))*scale;
        const float depth=(lowBox?extent.z:max(extent.x,extent.y))*scale;
        float sideGap=.013f, towardsFingers=.012f;
        // Grasp broad boxes near a corner so both sides are reachable.
        if(s.kind==SceneBox){
            sideGap=lowBox?.026f:.040f;
            const float inset=lowBox?.018f:(extent.x>.15f?.008f:.038f);
            towardsFingers=depth*.5f-inset;
        }
        else if(s.kind==SceneBroad){sideGap=.02f;towardsFingers=min(.040f,depth*.25f);}
        else if(extent.z>.32f){sideGap=.030f;}
        target=palm+palmAxis.Rotate(ArmVector(sign*(sideGap+width*.5f),0,-towardsFingers));
        // Offset the thicker side of the toy away from the right thumb.
        if(hand && !strcmp(s.prefix,"misc.toy"))
            target=target+palmAxis.Rotate(ArmVector(-.016f,-.015f,-.012f));
        at=center*scale;
    }
    q=BlendFingerRotation(h.initial,grip,t);
    p=(h.start+h.initial.Rotate(at))*(1-t)+target*t-q.Rotate(at);
    SceneAttachment& a=g_sceneAttachment[side];
    a.surface=&s;a.index=h.index;a.began=h.began;a.scale=scale;a.amount=t;
    a.modelFromPalm=ArmJoint(NormalizeArmRotation(grip.Inverse()*palmAxis),
        (at+grip.Inverse().Rotate(palm-target))*(1.f/scale));
}
#ifdef _MSC_VER
#pragma optimize("gt", on)
#endif
// Work in palm-relative metres. Each digit has three articulated links and
// a padded fingertip. Test their swept samples against the prop cross-sections.
struct SceneDigitFit {
    ArmJoint joints[3];
    float gap,tip;
    bool valid;
};
struct SceneFitCache {
    const SceneSurface* surface;
    void* skeleton;
    ULONGLONG began;
    float ratio;
    SceneDigitFit fit[5];
    bool reported;
    ArmJoint root[5];
};
static SceneFitCache g_sceneFitCache[2];

static float SceneSegmentGap(const SceneAttachment& a,const ArmVector& from,const ArmVector& to,
                             float radius,float& tip) {
    const ArmVector start=a.modelFromPalm.point+a.modelFromPalm.rotation.Rotate(from)*(1.f/a.scale);
    const ArmVector span=a.modelFromPalm.rotation.Rotate(to-from)*(1.f/a.scale);
    const int count=max(2,min(16,(int)ceilf(span.Length()*a.scale/.004f)));
    float gap=1;
    for(int i=0;i<=count;++i){
        tip=a.surface->Distance(start+span*(float(i)/count))*a.scale-radius;
        gap=min(gap,tip);
    }
    return gap;
}

struct SceneLink {
    ArmVector end, direction;
    float gap,tip;
};
static SceneLink SceneLinkAt(const SceneAttachment& a,const ArmVector& start,float length,
    float radius,float angle,float lateral,float sign) {
    SceneLink link;
    float normal=sqrtf(max(0.f,1-lateral*lateral));
    link.direction=ArmVector(sign*normal*sinf(angle),lateral,-normal*cosf(angle));
    link.end=start+link.direction*length;
    link.gap=SceneSegmentGap(a,start,link.end,radius,link.tip);
    return link;
}

// Search a limited family of anatomically ordered curls. A candidate that
// cuts through the object must never win just because its tip is closer.
static SceneDigitFit FitSceneDigit(const SceneAttachment& a,int side,int d,ArmJoint parent,
    const ArmJoint (&open)[3],float scale)
{
    SceneDigitFit fit={};
    const bool thumb=d==0;
    const float sign=side?1.f:-1.f;
    const ArmVector root=parent.point+parent.rotation.Rotate(open[0].point*scale);
    const ArmVector bone[3]={open[1].point,open[2].point,
        ArmVector(min(.022f,max(.012f,open[2].point.Length()*.8f)),0,0)};
    const float radius=(thumb?.0085f:d==4?.006f:.0075f)*scale;
    const float lengths[]={bone[0].Length()*scale,bone[1].Length()*scale,bone[2].Length()*scale};
    if(!(lengths[0]>.004f && lengths[1]>.004f && lengths[2]>.004f))return fit;
    float best=1e5f, bestM=0,bestJ=0,bestK=0;
    ArmVector chosen[3];
    // A coarse pass finds a safe arc. Search one grid cell around it
    // for the most comfortable fit without paying that cost on every frame.
    for(int pass=0; pass<2; ++pass){
      const float m0=bestM,j0=bestJ,k0=bestK;
      for(int mi=0;mi<=(pass?8:18);++mi){
        const float m=pass?m0+(mi-4)*.2f:float(mi);
        if(m<0 || m>18)continue;
        const float angle0=thumb?1.05f+.075f*m:.08f+.092f*m;
        const float sweep=thumb?.43f:(d-2.5f)*.046f;
        SceneLink l0=SceneLinkAt(a,root,lengths[0],radius,angle0,sweep,sign);
        if(l0.gap<.00005f)continue;
        for(int ji=0;ji<=(pass?8:12);++ji){
            const float j=pass?j0+(ji-4)*.2f:float(ji);
            if(j<0 || j>12)continue;
            const float bend=.08f+.126f*j;
            const float angle1=angle0+(thumb?-bend:bend);
            const SceneLink l1=SceneLinkAt(a,l0.end,lengths[1],radius,angle1,thumb?.13f:sweep*.65f,sign);
            if(l1.gap<.00005f)continue;
            for(int ki=0;ki<=(pass?8:6);++ki){
                const float k=pass?k0+(ki-4)*.2f:float(ki);
                if(k<0 || k>6)continue;
                const float endBend=.04f+.16f*k;
                const float angle2=angle1+(thumb?-endBend:endBend);
                const SceneLink l2=SceneLinkAt(a,l1.end,lengths[2],radius,angle2,thumb?-.18f:sweep*.3f,sign);
                if(l2.gap<.00005f)continue;
                if(!thumb && l2.end.z>.01f && l2.end.x*sign<.017f)continue;
                const float curlCost=fabs(endBend-bend*.65f)+.25f*fabs(bend-.9f);
                const float score=fabs(l2.tip-.0006f)+.3f*fabs(l1.tip-.0007f)+
                    .15f*fabs(l0.tip-.001f)+.0016f*curlCost;
                if(score>=best)continue;
                best=score;bestM=m;bestJ=j;bestK=k;
                fit.valid=true;
                fit.gap=min(l0.gap,min(l1.gap,l2.gap));fit.tip=l2.tip;
                chosen[0]=l0.direction;chosen[1]=l1.direction;chosen[2]=l2.direction;
            }
        }
      }
      if(!fit.valid)return fit;
    }
    for(int j=0;j<3;++j){
        fit.joints[j]=open[j];
        ArmRotation original=parent.rotation*open[j].rotation;
        ArmRotation aim=NormalizeArmRotation(ArmDirectionChange(original.Rotate(bone[j]),chosen[j])*original);
        fit.joints[j].rotation=NormalizeArmRotation(parent.rotation.Inverse()*aim);
        parent.rotation=aim;
    }
    return fit;
}

#ifdef _MSC_VER
#pragma optimize("", on)
#endif

static void FitHeldScenery(int side,void* skeleton,const ULONG_PTR* table,float scale,
                           const CampaignFingerPose& hand,CampaignFingerJoints& posed)
{
    const SceneAttachment& a=g_sceneAttachment[side];
    if(!a.surface || !UsesFreePalm(side,hand) || hand.marine || hand.menuPointing ||
       (side && (hand.holdingObject || hand.grenade || hand.magazine || hand.pinch)) ||
       !(scale>=.4f && scale<=2.f))return;
    SceneFitCache& cache=g_sceneFitCache[side];
    const float ratio=scale/a.scale;
    if(cache.surface!=a.surface || cache.skeleton!=skeleton || fabsf(ratio-cache.ratio)>.001f){
        cache=SceneFitCache();
        cache.surface=a.surface;cache.skeleton=skeleton;cache.ratio=ratio;
        const ArmParentId parentId=(ArmParentId)table[4];
        const ArmGetJoint bind=(ArmGetJoint)table[11];
        const ArmJoint wristInBind=g_campaignArms.bindPose[side][2].Inverse();
        const ArmRotation basis=g_campaignArms.gripToWrist[side];
        const ArmJoint palmFromWrist(basis,basis.Rotate(g_campaignArms.wristToPalm[side])*(-1.f));
        CampaignFingerPose neutral=hand;
        neutral.leftSqueeze=neutral.rightSqueeze=0;
        neutral.inputs[0]=neutral.inputs[1]=0;
        neutral.salute=false;
        CampaignFingerJoints open;
        SolveCampaignFingers(side,neutral,open);
        FitFreePalm(side,neutral,open);
        LARGE_INTEGER start,stop,freq;QueryPerformanceFrequency(&freq);QueryPerformanceCounter(&start);
        for(int d=0;d<5;++d){
            const ArmFinger* digit=g_fingers[side][d];
            if(digit[0].id<0 || digit[1].id<0 || digit[2].id<0 ||
                parentId(skeleton,digit[2].id)!=digit[1].id || parentId(skeleton,digit[1].id)!=digit[0].id)continue;
            const short root=parentId(skeleton,digit[0].id);
            if(root<0)continue;
            const CampaignPalmBone& palm=g_palmBones[side][d];
            const ArmJoint local=(d && root==palm.id)?palm.free:wristInBind * *bind(skeleton,root);
            ArmJoint parent=palmFromWrist*local;
            parent.point=parent.point*scale;
            cache.root[d]=parent;
            cache.fit[d]=FitSceneDigit(a,side,d,parent,open[d],scale);
        }
        QueryPerformanceCounter(&stop);
        char timeLog[180];
        sprintf(timeLog,"Scene solve tick=%I64u hand=%d name=%s ms=%.3f\n",GetTickCount64(),2-side,
            kSceneryNames[a.index],(stop.QuadPart-start.QuadPart)*1000.0/freq.QuadPart);
        TraceScene(timeLog);
    }
    if(cache.began!=a.began){cache.began=a.began;cache.reported=false;}
    // Pressure still drives the four long fingers. Grip at normal holding
    // pressure reaches the surface. The index can close sooner on the trigger.
    const float pressure=side?hand.leftSqueeze:hand.rightSqueeze;
    const float grip=max(0.f,min(1.f,(pressure-.35f)/.5f));
    const float trigger=FreeDigitCurl(1,grip,hand.inputs[side]);
    int fitted=0;
    float tips[5],minimum=1.f;
    for(int d=0;d<5;++d){
        const SceneDigitFit& fit=cache.fit[d];
        tips[d]=-1000;
        if(!fit.valid)continue;
        ++fitted;
        const float flex=d==0?1.f:d==1?.68f+.32f*max(trigger,grip):.8f+.2f*grip;
        const float weight=flex*a.amount;
        for(int j=0;j<3;++j){
            ArmJoint& dst=posed[d][j];
            const ArmJoint& end=fit.joints[j];
            dst.point=dst.point+(end.point-dst.point)*weight;
            dst.rotation=BlendFingerRotation(dst.rotation,end.rotation,weight);
        }
        if(a.amount>=.999f && !cache.reported){
            // Forward-check the joints actually sent to the renderer.
            ArmJoint parent=cache.root[d];
            float pad=0;
            for(int j=0;j<3;++j){
                const ArmJoint& cur=posed[d][j];
                parent=parent*ArmJoint(cur.rotation,cur.point*scale);
                const ArmVector bone=j<2?posed[d][j+1].point:
                    ArmVector(min(.022f,max(.012f,cur.point.Length()*.8f)),0,0);
                const float radius=(d==0?.0085f:d==4?.006f:.0075f)*scale;
                const float gap=SceneSegmentGap(a,parent.point,parent.point+parent.rotation.Rotate(bone*scale),radius,pad);
                minimum=min(minimum,gap);
            }
            tips[d]=pad*1000.f;
        }
    }
    if(a.amount>=.999f && !cache.reported){
        char log[320];
        sprintf(log,"Scene fingers tick=%I64u hand=%d name=%s fitted=%d minMm=%.2f tipMm=%.2f,%.2f,%.2f,%.2f,%.2f\n",
            GetTickCount64(),2-side,kSceneryNames[a.index],fitted,minimum*1000.f,tips[0],tips[1],tips[2],tips[3],tips[4]);
        TraceScene(log);
        cache.reported=true;
    }
}
