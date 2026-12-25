// Ordinary scenery only. The engine loads the local render files once, before
// play. For variants sharing an entity prefix the profile is representative.
// No file reads, physics raycasts or mesh allocations on either eye's draw path.
enum SceneSurfaceKind { SceneRound, SceneRim, SceneBroad, ScenePlate, SceneBox };
struct SceneSurface {
    const char* prefix;
    const char* path;
    SceneSurfaceKind kind;
    CampaignGripBounds box;
    CampaignPalmProfile profile;
    bool loaded;
    float Hull(const ArmVector& p) const {
        // Unscaled cross-sections in model coordinates. Unlike an enclosing
        // box, the side distance follows the taper and curvature of a cup.
        const int N=CampaignPalmProfile::Layers;
        const float at=max(0.f,min(float(N-1),(p.z-box.low.z)*N/(box.high.z-box.low.z)-.5f));
        const int a=min(int(at),N-2);
        const float t=at-a;
        float d=-1.f;
        for (int k=0;k<CampaignPalmProfile::Directions;++k){
            const float lo=profile.support[a][k],hi=profile.support[a+1][k];
            d=max(d,profile.axis[k].Dot(p)-(lo+(hi-lo)*t));
        }
        return d;
    }
    float Distance(const ArmVector& p) const {
        const float cap=max(box.low.z-p.z,p.z-box.high.z);
        float wall=Hull(p);
        if(kind==SceneRim){
            // Preserve a hollow center. Keep the base and the thin wall at
            // the outer contour. A solid convex hull would block the thumb.
            wall=max(wall,min(-wall-.004f,p.z-box.low.z-.005f));
        }
        if(wall>0 && cap>0)return sqrtf(wall*wall+cap*cap);
        return max(wall,cap);
    }
};
static SceneSurface g_propSurfaces[]={
    {"beverage.papercup_","objects/props/street_furniture/strfrn_papercup/strfrn_papercup_02.cgf",SceneRound},
    {"medical.deeptray_large","objects/props/medical_equipment/medcl_trays/medcl_deeptray_large.cgf",SceneRim},
    {"medical.deeptray_small","objects/props/medical_equipment/medcl_trays/medcl_deeptray_small.cgf",SceneRim},
    {"medical.kidneybowl","objects/props/medical_equipment/medcl_trays/medcl_kidneybowl.cgf",SceneRim},
    {"beverage.waterbottle","objects/props/props/props_bottles/props_waterbottle.cgf",SceneRound},
    {"trash.can","objects/props/street_furniture/strfrn_cans/can01.cgf",SceneRound},
    {"store.shampoo_","objects/props/internal_furniture/intfrn_store_misc/intfrn_store_merchandise_shampoo_02.cgf",SceneRound},
    {"store.juice_box_","objects/props/internal_furniture/intfrn_store_misc/intfrn_store_merchandise_juice_box_1 .cgf",SceneBox},
    {"store.tissue_box","objects/props/internal_furniture/intfrn_store_misc/intfrn_store_merchandise_tissue_box_closed.cgf",SceneBox},
    {"store.cereal_box_","objects/props/internal_furniture/intfrn_store_misc/intfrn_store_merchandise_cereal_box_2.cgf",SceneBox},
    {"kitchen.plate_a","objects/props/internal_furniture/intfrn_plates/intfrn_plate_a.cgf",ScenePlate},
    {"kitchen.plate_b","objects/props/internal_furniture/intfrn_plates/intfrn_plate_b.cgf",ScenePlate},
    {"misc.toy","objects/props/street_furniture/strfrn_toy/strfrn_toy.cgf",SceneBroad},
    {"misc.shoe","objects/props/street_furniture/strfrn_shoe/strfrn_shoe.cgf",SceneBroad},
};
static const SceneSurface* ScenerySurface(int index) {
    if(index<=0 || index>=int(sizeof(kSceneryNames)/sizeof(*kSceneryNames)))return NULL;
    for(int i=0;i<int(sizeof(g_propSurfaces)/sizeof(*g_propSurfaces));++i){
        const SceneSurface& s=g_propSurfaces[i];
        if(s.loaded && !strncmp(kSceneryNames[index],s.prefix,strlen(s.prefix)))return &s;
    }
    return NULL;
}
