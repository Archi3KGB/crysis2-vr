// Private, opt-in scenery. Index 0 = no object. Generated names are strict
// alphanumerics with dots/underscores from ordinary campaign layer objects.
static const char* const kSceneryNames[] = { "",
#include "SceneNames.inl"
};
#include "SceneSurface.h"
struct ScenePalmHold {
    int index;
    bool down;
    ArmRotation offset;
    ArmRotation initial;
    ArmVector start;
    ULONGLONG began;
    bool checked;
};
static bool LargeSceneTray(int index) {
    static const char prefix[]="medical.deeptray_large";
    return !strncmp(kSceneryNames[index],prefix,sizeof(prefix)-1);
}
// The actual large tray bounds are [-.1287,.1295] x [-.2496,.2481] x [-.0002,.1046].
// Its origin is on the floor of the tray. Attach a point on the side just below
// the top lip to the space between the curled fingers and the thumb.
static ArmVector SceneTrayContact(int hand,float scale) {
    return ArmVector(hand?.1295f:-.1287f,-.058f,.087f)*scale;
}
static ArmRotation SceneTrayRotation(int hand,const ArmRotation& wrist) {
    // Scene order is L,R and the skeleton stores R,L. In the calibrated palm
    // frame +Y is the index side and -Z is along the extended fingers.
    const ArmRotation palm=wrist*g_campaignArms.gripToWrist[1-hand].Inverse();
    // The rim runs from the pinky toward the index. Keep the tray level for a
    // neutral controller, cancelling only the relaxed wrist's pitch adjustment.
    return NormalizeArmRotation(palm*g_freeWristPitch.Inverse());
}
static void TraceScene(const char* text) { AppendTextFile("scene_hands.txt",text,(DWORD)strlen(text)); }
#include "SceneWrap.h"
static void TraceSceneHold(int hand, int index, const char* action, ULONGLONG now) {
    char msg[160];
    sprintf(msg,"Scene tick=%I64u hand=%d action=%s name=%s\n",now,hand+1,action,kSceneryNames[index]);
    TraceScene(msg);
}
static bool CampaignHeldEntityHidden(void* entity);
static const float* SceneryTM(int index) {
    void* obj=FindCampaignNamedEntity(kSceneryNames[index]);
    if(!obj)return NULL;
    const char* cls=CampaignEntityClass(obj);
    if(strcmp(cls,"RigidBodyEx") && strcmp(cls,"DestroyableObject"))return NULL;
    // Match SceneHands.lua before offering a grip or moving the fingers.
    if(CampaignHeldEntityHidden(obj))return NULL;
    const float* tm=((RifleEntityWorld)(g_rifleEntities+0x7970))(obj);
    if(!tm)return NULL;
    for(int j=0;j<12;++j)if(!(fabs(tm[j])<=(j%4==3?8192:5)))return NULL;
    if(ArmVector(tm[0],tm[4],tm[8]).Length()<.1f)return NULL;
    return tm;
}
static float g_sceneryEase[2];
static float CampaignEnvironmentHit(const ArmVector&,const ArmVector&);
static void* CampaignRenderEntity(DWORD);
// Contact low byte: target L/R, held L/R, handoff L/R, free rig L/R.
// The two 10-bit catalog indices travel back on the grip edge to avoid
// changing targets while the camera or the other hand is moving.
C_ASSERT(sizeof(kSceneryNames)/sizeof(*kSceneryNames)<=1024);
static bool SceneSightLine(const ArmVector& eye,const ArmVector& delta,float distance) {
    const float hit=CampaignEnvironmentHit(eye,delta*((distance+.05f)/distance));
    return hit<0 || hit>=distance-.16f;
}
static void UpdateSceneryHands(const ArmVector palms[2],const ArmVector reach[2],const ArmRotation wrists[2],int available,ULONGLONG now) {
    static const bool enabled=strstr(GetCommandLineA(),"-vr-scene-props")!=NULL;
    if(!enabled || !g_rifleData)return;
    static ScenePalmHold hands[2]={};
    static int nearby[64],count,pending[64],found,cursor=1;
    static ULONGLONG report,previous;
    static DWORD priorMask,priorFlags;
    if(now==previous)return;
    previous=now;
    g_sceneAttachment[0].surface=g_sceneAttachment[1].surface=NULL;
    const DWORD mask=g_riflePose.sceneryRequest;
    if(!(mask&12)){
        g_sceneryEase[0]=g_sceneryEase[1]=0;
        InterlockedExchange64(&g_rifleData->sceneryContact,0);
        if(now>=report){char b[110];sprintf(b,"Scene tick=%I64u waiting for tracked hands available=%d input=%u\n",now,available,mask);TraceScene(b);report=now+1200;}
        return;
    }
    const int limit=sizeof(kSceneryNames)/sizeof(*kSceneryNames);
    CampaignCameraSample view={};
    AcquireSRWLockShared(&g_campaignCameraLock);
    if(g_nextCampaignCamera)view=g_campaignCameraSamples[(g_nextCampaignCamera-1)%16];
    ReleaseSRWLockShared(&g_campaignCameraLock);
    const ArmVector eye(view.tracked[3],view.tracked[7],view.tracked[11]);
    const ArmVector forward(view.tracked[1],view.tracked[5],view.tracked[9]);
    const bool see=view.tick && view.tick+180>=now && !view.scripted && !view.vehicle && !view.scope;
    const LONG64 sample=InterlockedCompareExchange64(&g_sceneHudTarget,0,0);
    void* hud=sample && (DWORD)now-(DWORD)(sample>>32)<=145 ? CampaignRenderEntity((DWORD)sample):NULL;
    for(int n=0;n<56;++n) {
        if(cursor>=limit) {
            memcpy(nearby,pending,found*sizeof(int));
            count=found;found=0;cursor=1;
            break;
        }
        int index=cursor++;
        if(found>=64)continue;
        const float* w=SceneryTM(index); if(!w)continue;
        ArmVector center(w[3],w[7],w[11]);
        if((center-palms[0]).Length()<2.65f || (center-palms[1]).Length()<2.65f || (see && (center-eye).Length()<2.65f))
            pending[found++]=index;
    }
    // Direct touch wins. For seated play also allow the visible prop in focus,
    // including when the floor is beyond the player's physical arm length.
    float gap[2]={10,10},weight[2]={};
    int choice[2]={},focus=0,hudMatch=0;
    float bestSight=100;
    int take=0,press=0;
    const float span=min((palms[0]-palms[1]).Length(),(reach[0]-reach[1]).Length());
    for(int j=0;j<count;++j){
        int id=nearby[j];
        const float* w=SceneryTM(id); if(!w)continue;
        ArmVector center(w[3],w[7],w[11]);
        const bool tray=!strncmp(kSceneryNames[id],"medical.deeptray_",17);
        const int owner=id==hands[0].index?0:id==hands[1].index?1:-1;
        if(hud && FindCampaignNamedEntity(kSceneryNames[id])==hud)hudMatch=id;
        if(see && owner<0){
            ArmVector delta=center-eye;
            const float dist=delta.Length(),along=delta.Dot(forward);
            const float miss=sqrtf(max(0.f,delta.Dot(delta)-along*along));
            const bool exact=hudMatch==id;
            const float cone=tray?.155f:.080f;
            // The old flat-screen target sometimes remains on the table
            // when the player looks down with their head. Use it only as
            // a small tie-breaker between objects near the headset ray.
            const float score=miss/max(.38f,dist)+dist*.014f-(exact?.020f:0.f);
            if(dist>.10f && dist<=2.20f && along>dist*(exact?.84f:.931f) &&
                (exact || miss<cone+dist*.082f) && score<bestSight && SceneSightLine(eye,delta,dist)){
                focus=id;bestSight=score;
            }
        }
        for(int i=0;i<2;++i){
            if(hands[i].index || !(available&(1<<i)))continue;
            const float raw=(center-reach[i]).Length(),shown=(center-palms[i]).Length();
            const float d=min(raw,shown);
            if(owner>=0){
                float contactGap=d;
                if(owner!=i && LargeSceneTray(id)){
                    const ArmVector lip=ArmWorldPoint(w,SceneTrayContact(owner,1.f));
                    contactGap=min(contactGap,min((lip-reach[i]).Length(),(lip-palms[i]).Length()));
                }
                if(owner!=i && span<.235f && contactGap<(tray?.21f:.155f)){
                    choice[i]=id;gap[i]=-1.f;take|=1<<i;
                }
                continue;
            }
            weight[i]=max(weight[i],min(1.f,(.37f-raw)/.19f));
            if(shown<=.52f && d<(tray?.228f:.172f) && d<gap[i]){choice[i]=id;gap[i]=d;}
        }
    }
    for(int i=0;i<2;++i){
        if(!(mask&(4<<i)))continue;
        if(!hands[i].index && (available&(1<<i)) && !choice[i])choice[i]=focus;
        bool down=(mask&(1<<i))!=0;
        if(down && !hands[i].down && !hands[i].index && (available&(1<<i)) && choice[i]){
            const int expected=(mask>>(8+i*10))&1023;
            if(!expected || expected==choice[i])press|=1<<i;
            else TraceSceneHold(i,choice[i],"target-changed",now);
        }
        hands[i].down=down;
    }
    if(press==3 && choice[0]==choice[1]) {
        const float* w=SceneryTM(choice[0]);
        if(w){ArmVector p(w[3],w[7],w[11]);press=(p-palms[0]).Length()<=(p-palms[1]).Length()?1:2;}
        else press=0;
    }
    // Resolve the receiving grip before releasing the old one. The Lua owner
    // changes without re-enabling physics, even on a simultaneous release.
    int transfer[2]={};
    for(int i=0;i<2;++i){
        if(!(press&(1<<i)))continue;
        const int id=choice[i];
        const float* w=SceneryTM(id);if(!w)continue;
        if(hands[1-i].index==id){
            if(!(take&(1<<i)))continue;
            hands[1-i].index=0;
            transfer[i]=2-i;
        }
        ScenePalmHold& h=hands[i];
        h.index=id;h.began=now;
        h.start=ArmVector(w[3],w[7],w[11]);
        char position[180];
        sprintf(position,"Scene pickup tick=%I64u hand=%d name=%s from=%.3f,%.3f,%.3f distance=%.3f eyeHeight=%.3f\n",
            now,i+1,kSceneryNames[id],h.start.x,h.start.y,h.start.z,(h.start-palms[i]).Length(),eye.z);
        TraceScene(position);
        h.initial=ArmMatrixRotation(w);
        h.offset=wrists[i].Inverse()*h.initial;
        h.checked=false;
        TraceSceneHold(i,h.index,transfer[i]?"transfer":gap[i]<1.f?"touch":"focus",now);
        TraceSceneHold(i,h.index,"request",now);
    }
    DWORD contacts=(DWORD)available<<6;
    if(hudMatch)contacts|=0x10000000;
    for(int i=0;i<2;++i){
        ScenePalmHold& h=hands[i];
        if(!(mask&(4<<i)))continue;
        if(!h.index){
            if(choice[i] && (hands[1-i].index!=choice[i] || (take&(1<<i)))){
                contacts|=(1<<i)|(choice[i]<<(8+10*i));
                if(take&(1<<i))contacts|=16<<i;
            }
            continue;
        }
        const float* w=SceneryTM(h.index);
        float dist=w?(ArmVector(w[3],w[7],w[11])-palms[i]).Length():100;
        if(!h.down || !w || !(dist<=((now-h.began<310)?2.85f:.70f))){
            RunConsoleCommand(i?"#if C2VRCarry then C2VRCarry(2,'') end":"#if C2VRCarry then C2VRCarry(1,'') end");
            TraceSceneHold(i,h.index,h.down?"invalid":"release",now);
            h.index=0;continue;
        }
        contacts|=4<<i;
        const float duration=min(245.f,90.f+90.f*(palms[i]-h.start).Length());
        float t=min(1.f,float(now-h.began)/duration);
        t=t*t*(3-2*t);
        ArmVector p=h.start*(1-t)+palms[i]*t;
        ArmRotation q=NormalizeArmRotation(wrists[i]*h.offset);
        ArmVector x=q.Rotate(ArmVector(1,0,0)),y=q.Rotate(ArmVector(0,1,0)),z=q.Rotate(ArmVector(0,0,1));
        const SceneSurface* surface=ScenerySurface(h.index);
        const float objectScale=ArmVector(w[0],w[4],w[8]).Length();
        if(surface && objectScale>.1f && objectScale<3.f &&
           fabsf(ArmVector(w[1],w[5],w[9]).Length()-objectScale)<.005f &&
           fabsf(ArmVector(w[2],w[6],w[10]).Length()-objectScale)<.005f){
            PositionSceneProp(i,h,*surface,palms[i],wrists[i],objectScale,t,p,q);
            x=q.Rotate(ArmVector(1,0,0));y=q.Rotate(ArmVector(0,1,0));z=q.Rotate(ArmVector(0,0,1));
        }
        if(LargeSceneTray(h.index)){
            const float scale=ArmVector(w[0],w[4],w[8]).Length();
            const ArmRotation grip=SceneTrayRotation(i,wrists[i]);
            const ArmVector at=SceneTrayContact(i,scale);
            const ArmVector target=palms[i]+grip.Rotate(ArmVector(i?-.032f:.032f,.014f,.005f));
            // Preserve the old rim placement if the asset could not be read.
            if(!g_sceneAttachment[1-i].surface){
                q=BlendFingerRotation(h.initial,grip,t);
                p=(h.start+h.initial.Rotate(at))*(1-t)+target*t-q.Rotate(at);
                x=q.Rotate(ArmVector(1,0,0));y=q.Rotate(ArmVector(0,1,0));z=q.Rotate(ArmVector(0,0,1));
            }
            if(now-h.began>=350 && !h.checked){
                const ArmVector prior=ArmWorldPoint(w,SceneTrayContact(i,1.f));
                char trace[235];
                sprintf(trace,"Tray fit tick=%I64u hand=%d name=%s lastGapMm=%.2f up=%.3f,%.3f,%.3f\n",
                    now,i+1,kSceneryNames[h.index],(prior-target).Length()*1000.f,z.x,z.y,z.z);
                TraceScene(trace);h.checked=true;
            }
        }
        else if(!g_sceneAttachment[1-i].surface && !strncmp(kSceneryNames[h.index],"medical.deeptray_",17))p=p+z*(.064f*t);
        double ax=atan2(y.z,z.z),ay=asin(max(-1.f,min(1.f,-x.z))),az=atan2(x.y,x.x);
        if(!(fabs(p.x)<8192 && fabs(p.y)<8192 && fabs(p.z)<8192 && fabs(ax)<4 && fabs(ay)<4 && fabs(az)<4))continue;
        char call[512];
        sprintf_s(call,"#if not C2VRCarry then Script.ReloadScript('Scripts/Crysis2VR/SceneHands.lua') end if C2VRCarry then C2VRCarry(%d,'%s',%.4f,%.4f,%.4f,%.4f,%.4f,%.4f,%d) end",i+1,kSceneryNames[h.index],p.x,p.y,p.z,ax,ay,az,transfer[i]);
        RunConsoleCommand(call);
    }
    for(int i=0;i<2;++i){
        const float wanted=hands[i].index?1.f:weight[i];
        g_sceneryEase[1-i]+=max(-.09f,min(.09f,wanted-g_sceneryEase[1-i]));
    }
    InterlockedExchange64(&g_rifleData->sceneryContact,((LONG64)(DWORD)now<<32)|contacts);
    if(now>=report || (priorMask&3)!=(mask&3) || (priorFlags&12)!=(contacts&12)){
        report=now+370;
        char line[410];
        sprintf(line,"Scene tick=%I64u near=%d available=%d input=%u flags=%u ids=%d/%d hud=%d focus=%d eye=%.3f,%.3f,%.3f facing=%.3f,%.3f,%.3f L=%.3f,%.3f,%.3f R=%.3f,%.3f,%.3f span=%.3f\n",
            now,count,available,mask&15,contacts&255,choice[0],choice[1],hudMatch,focus,eye.x,eye.y,eye.z,forward.x,forward.y,forward.z,
            palms[0].x,palms[0].y,palms[0].z,palms[1].x,palms[1].y,palms[1].z,span);
        TraceScene(line);
    }
    priorMask=mask;priorFlags=contacts;
}
