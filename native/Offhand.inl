// Same mesh and local palm transform as the selected grenade. The spare
// belt slot remains available, even when this is the last grenade.
static CampaignBeltSlot g_offhandSlot;
static const int kOffhandSlot = g_campaignFirstBeltSlot + g_campaignDockedIndex + 1;
struct OffhandFrame {
    bool placed=false;
    ~OffhandFrame(){ if(!placed) Clear(); }
    static void Clear(){
        CampaignBeltSlot &s=g_offhandSlot;
        if(s.mesh && s.actor && CampaignRenderEntity(s.actorId)==s.actor){
            const ULONG_PTR* t=*(const ULONG_PTR**)s.actor;
            if(((BeltGetStatObj)t[0x298/8])(s.actor,kOffhandSlot|0x40000000)==s.mesh)
                ((BeltFreeSlot)t[0x230/8])(s.actor,kOffhandSlot);
        }
        s=CampaignBeltSlot();
    }
    void Draw(void* actor,const float* base,const ArmVector& palm,ULONGLONG now){
        CampaignGrenadeThrow &h=g_campaignGrenade;
        const char* art=GrenadeArt(h.item);
        void* mesh=CampaignBeltGrenadeMesh(h.item);
        if(!actor || !mesh)return;
        DWORD id=*(DWORD*)((BYTE*)actor+0x10);
        const float* root=((RifleEntityWorld)(g_rifleEntities+0x7970))(actor);
        if(!root || !id)return;
        const ULONG_PTR* t=*(const ULONG_PTR**)actor;
        CampaignBeltSlot &s=g_offhandSlot;
        const int key=kOffhandSlot|0x40000000;
        auto get=(BeltGetStatObj)t[0x298/8];
        if(s.mesh && (s.actor!=actor || s.actorId!=id || s.embeddedIndex!=h.item || get(actor,key)!=s.mesh))Clear();
        if(!s.mesh){
            ULONG_PTR info[16]={};
            if(((ArmSlotInfo)t[0x240/8])(actor,kOffhandSlot,info))return;
            if(art && t[0x2B8/8]==(ULONG_PTR)(g_rifleEntities+0xBB50) &&
                ((BeltLoadGeometry)t[0x2B8/8])(actor,kOffhandSlot,art,NULL,0)==kOffhandSlot){
                mesh=get(actor,key);
                MotionLog("Offhand using explicit geometry.\n");
            }else ((BeltSetStatObj)t[0x2B0/8])(actor,mesh,key,false,-1.0f);
            s.embeddedIndex=h.item;
            if(get(actor,key)!=mesh)return;
            s.actorId=id;s.actor=actor;s.mesh=mesh;
            MotionLog("Offhand mesh attached while rifle selected.\n");
        }
        const ArmRotation grip=CampaignGrenadeRotation(base),model=CampaignGrenadeModelRotation(grip);
        ArmVector x=model.Rotate(ArmVector(1,0,0)),y=model.Rotate(ArmVector(0,1,0)),z=model.Rotate(ArmVector(0,0,1));
        const ArmVector origin=CampaignGrenadeCenter(grip,model,palm);
        const ArmVector p=origin;
        float world[12]={x.x,y.x,z.x,p.x,x.y,y.y,z.y,p.y,x.z,y.z,z.z,p.z},local[12];
        WorldToRifleLocal(root,world,local);
        ((BeltSetSlotLocal)t[0x258/8])(actor,kOffhandSlot,local,0);
        ((RifleSetSlotFlags)t[0x270/8])(actor,kOffhandSlot,1u);
        h.drawnPoint=origin;h.drawnTick=now;placed=true;
    }
};
