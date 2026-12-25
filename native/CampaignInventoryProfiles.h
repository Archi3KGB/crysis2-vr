#pragma once
#include <string.h>

// The bridge already tracks each entity separately. Share only immutable
// avatar/asset metadata here, never a live gesture or a held item's state.
enum CampaignInventoryLayout { InventoryDisabled, InventoryTracked, InventoryCompact };
// Some first-person characters carry the inventory art in their skin.
// When a variant exists, it shares the animation data and uses its own material.
struct CampaignInventorySkin
{
    const char* gestureJoint;
    const char* material[2];
    const char* magazineJoint;
    bool rearSlide;
};

static const CampaignInventorySkin kFelineSkin = {
    "slider_part1", { "objects/weapons/us/feline/feline", "objects/weapons/us/feline/feline_cell" }
};

static const CampaignInventorySkin kGrendelSkin = {
    "lever", { "objects/weapons/us/grendel/grendel_fp", NULL }
};

static const CampaignInventorySkin kDsg1Skin = {
    "slider", { "objects/weapons/us/dsg1/dsg1_rework", NULL }
};

static const CampaignInventorySkin kNovaSkin = {
    "slider_chamber", { "objects/weapons/us/nova/nova_rework", NULL }, "magazine", true
};
static const CampaignInventorySkin kHammerSkin = {
    "slider_chamber", { "objects/weapons/us/hammer/hammer", NULL }, "magazine", true
};
static const CampaignInventorySkin kAY69Skin = {
    "charging_handle_jnt", { "objects/weapons/us/ay69/ay69", NULL }, "mag_jnt", false
};

static const char* InventoryMagazineJoint(const CampaignInventorySkin* skin)
{
    return skin && skin->magazineJoint ? skin->magazineJoint : "magazine";
}

struct CampaignInventoryProfile
{
    const char* name;
    const char* variant;
    CampaignInventoryLayout layout;
    const char* handProp;
    const char* skin;
    bool panelOverride;
    const CampaignInventorySkin* embedded;
};

static const CampaignInventoryProfile kInventoryProfiles[] = {
    { "", NULL, InventoryDisabled, NULL, NULL, false },
    { "SCARAB", "CellSCARAB", InventoryTracked,
      "objects/weapons/us/scarab/scarab_magazine_fp.cgf",
      "objects/weapons/us/scarab/scarab_fp.chr", true, NULL },
    { "SCAR", "CellSCAR", InventoryTracked,
      "objects/weapons/us/scar_v2/scar_v2_magazine_fp.cgf",
      "objects/weapons/us/scar_v2/scar_v2_fp.chr", false, NULL },
    // Reuse the existing Nova slot and append new profiles to preserve IDs.
    { "Nova", NULL, InventoryTracked, NULL, "objects/weapons/us/nova/nova_fp.chr", false, &kNovaSkin },
    { "Feline", "CellFeline", InventoryTracked, NULL,
      "objects/weapons/us/feline/feline_fp.chr", false, &kFelineSkin },
    { "Grendel", NULL, InventoryTracked, NULL,
      "objects/weapons/us/grendel/grendel_fp.chr", false, &kGrendelSkin },
    { "DSG1", NULL, InventoryTracked, NULL,
      "objects/weapons/us/dsg1/dsg1_fp.chr", false, &kDsg1Skin },
    { "Hammer", NULL, InventoryTracked, NULL, "objects/weapons/us/hammer/hammer_fp.chr", false, &kHammerSkin },
    { "AY69", NULL, InventoryTracked, NULL, "objects/weapons/us/ay69/ay69_fp.chr", false, &kAY69Skin }
};
enum { InventoryProfileCount = sizeof(kInventoryProfiles) / sizeof(kInventoryProfiles[0]) };

static unsigned CampaignInventoryIndex(const char* name)
{
    if (!name || !*name) return 0;
    for (unsigned i = 1; i < InventoryProfileCount; ++i)
    {
        const CampaignInventoryProfile& profile = kInventoryProfiles[i];
        if (profile.layout == InventoryDisabled) continue;
        if (!_stricmp(name, profile.name) || (profile.variant && !_stricmp(name, profile.variant)))
            return i;
    }
    return 0;
}

static unsigned CampaignInventoryVariant(const CampaignInventoryProfile& profile, const char* name)
{
    return name && profile.variant && !_stricmp(name, profile.variant) ? 1u : 0u;
}

static const char* InventoryGestureJoint(unsigned index)
{
    const CampaignInventorySkin* skin = kInventoryProfiles[index].embedded;
    return skin ? skin->gestureJoint : "lever";
}

// UI samples can trail an item switch by a frame, even between two variants
// sharing one profile. Keep unrelated waist and drop visuals independent.
static unsigned CampaignInventoryVisualMask(unsigned mask, unsigned owner, unsigned current)
{
    return owner && owner == current ? mask : mask & ~4u;
}
