// Grip positions and wrist rotations are in weapon model space. They were sampled
// from the settled campaign holding animations and use the original weapon scale.
enum WeaponSupportStyle { WeaponSupportNone, WeaponSupportForegrip, WeaponSupportPistol };

struct WeaponGrip
{
    ArmJoint right, left;
    WeaponSupportStyle support;
    ArmVector leftPalmOffset; // Visual fit in weapon space. The two-handed aim pivot uses left.point.
};

static const WeaponGrip g_grendelGrip = {
    ArmJoint(ArmRotation(ArmVector(0.01690f, -0.03482f, 0.53013f), 0.84703f),
        ArmVector(0.031f, -0.078f, -0.122f)),
    ArmJoint(ArmRotation(ArmVector(0.56765f, 0.36109f, 0.52677f), 0.51952f),
        ArmVector(-0.023f, 0.216f, -0.071f)),
    WeaponSupportForegrip
};

static const struct WeaponGripEntry
{
    const char* itemClass;
    WeaponGrip grip;
} g_weaponGrips[] = {
    {"C4", {
        ArmJoint(ArmRotation(ArmVector(0.07357f, -0.11115f, 0.51945f), 0.84404f),
            ArmVector(0.015f, -0.04f, -0.06f)),
        ArmJoint(), WeaponSupportNone}},
    {"Nova", {
        ArmJoint(ArmRotation(ArmVector(0.07357f, -0.11115f, 0.51945f), 0.84404f),
            ArmVector(0.02198f, -0.09462f, -0.10049f)),
        ArmJoint(ArmRotation(ArmVector(0.68634f, 0.63676f, 0.30731f), 0.17038f),
            ArmVector(-0.03418f, -0.05669f, -0.13727f)),
        WeaponSupportPistol}},
    {"Hammer", {
        ArmJoint(ArmRotation(ArmVector(0.07556f, -0.10981f, 0.50417f), 0.85325f),
            ArmVector(0.01784f, -0.09491f, -0.10104f)),
        ArmJoint(ArmRotation(ArmVector(0.69895f, 0.62486f, 0.30262f), 0.17157f),
            ArmVector(-0.03730f, -0.05489f, -0.13718f)),
        WeaponSupportPistol}},
    {"Revolver", {
        ArmJoint(ArmRotation(ArmVector(0.08514f, -0.07982f, 0.49563f), 0.86066f),
            ArmVector(0.00991f, -0.09645f, -0.10066f)),
        ArmJoint(ArmRotation(ArmVector(0.71190f, 0.62659f, 0.27473f), 0.15848f),
            ArmVector(-0.04722f, -0.05429f, -0.13381f)),
        WeaponSupportPistol}},
    {"AY69", {
        ArmJoint(ArmRotation(ArmVector(0.08514f, -0.07982f, 0.49563f), 0.86066f),
            ArmVector(0.00992f, -0.09645f, -0.10066f)),
        ArmJoint(ArmRotation(ArmVector(0.69894f, 0.62486f, 0.30261f), 0.17164f),
            ArmVector(-0.03527f, -0.04739f, -0.13856f)),
        WeaponSupportPistol}},
    {"Feline", {
        ArmJoint(ArmRotation(ArmVector(0.02010f, -0.00683f, 0.58415f), 0.81137f),
            ArmVector(0.03427f, -0.09284f, -0.11780f)),
        ArmJoint(ArmRotation(ArmVector(0.47960f, 0.27322f, 0.37407f), 0.74526f),
            ArmVector(0.00907f, 0.10517f, -0.09319f)),
        WeaponSupportForegrip}},
    {"K-Volt", {
        ArmJoint(ArmRotation(ArmVector(0.00001f, 0.00001f, 0.70711f), 0.70711f),
            ArmVector(0.04424f, -0.12723f, -0.04762f)),
        ArmJoint(ArmRotation(ArmVector(0.72823f, 0.67863f, 0.09555f), -0.00180f),
            ArmVector(-0.05187f, 0.27448f, -0.14647f)),
        WeaponSupportForegrip}},
    {"SCAR", {
        ArmJoint(ArmRotation(ArmVector(0.01682f, -0.03450f, 0.52994f), 0.84717f),
            ArmVector(0.03098f, -0.07796f, -0.12199f)),
        ArmJoint(ArmRotation(ArmVector(0.71641f, 0.25416f, 0.34578f), 0.55008f),
            ArmVector(0.00001f, 0.27752f, -0.06560f)),
        WeaponSupportForegrip}},
    {"SCARAB", {
        ArmJoint(ArmRotation(ArmVector(0.01682f, -0.03450f, 0.52994f), 0.84717f),
            ArmVector(0.03098f, -0.07796f, -0.12199f)),
        ArmJoint(ArmRotation(ArmVector(0.71641f, 0.25415f, 0.34578f), 0.55008f),
            ArmVector(0.00001f, 0.27753f, -0.06560f)),
        WeaponSupportForegrip, ArmVector(-0.01333f, 0.0f, 0.0f)}},
    {"Marshall", {
        ArmJoint(ArmRotation(ArmVector(0.01544f, -0.03519f, 0.56434f), 0.82465f),
            ArmVector(0.03441f, -0.26810f, -0.11026f)),
        ArmJoint(ArmRotation(ArmVector(0.69511f, 0.26346f, 0.32082f), 0.58693f),
            ArmVector(-0.00479f, 0.23427f, -0.08561f)),
        WeaponSupportForegrip}},
    {"Jackal", {
        ArmJoint(ArmRotation(ArmVector(0.01544f, -0.03519f, 0.56434f), 0.82465f),
            ArmVector(0.03437f, -0.10987f, -0.11026f)),
        ArmJoint(ArmRotation(ArmVector(0.67884f, 0.39566f, 0.34179f), 0.51556f),
            ArmVector(-0.01277f, 0.28369f, -0.07565f)),
        WeaponSupportForegrip}},
    {"HMG", {
        ArmJoint(ArmRotation(ArmVector(-0.03869f, -0.05983f, 0.40141f), 0.91312f),
            ArmVector(0.12106f, -0.51413f, -0.00232f)),
        ArmJoint(ArmRotation(ArmVector(0.89046f, 0.33913f, 0.24587f), -0.17782f),
            ArmVector(-0.22702f, 0.09903f, 0.05581f)),
        WeaponSupportForegrip}},
    {"Mk60", {
        ArmJoint(ArmRotation(ArmVector(0.01918f, -0.02407f, 0.72917f), 0.68364f),
            ArmVector(0.04840f, -0.11836f, -0.13596f)),
        ArmJoint(ArmRotation(ArmVector(0.61751f, 0.34851f, 0.25975f), 0.65556f),
            ArmVector(0.00487f, 0.26323f, -0.12345f)),
        WeaponSupportForegrip}},
    {"DSG1", {
        ArmJoint(ArmRotation(ArmVector(0.01682f, -0.03450f, 0.52994f), 0.84717f),
            ArmVector(0.03098f, -0.07796f, -0.12199f)),
        ArmJoint(ArmRotation(ArmVector(0.72156f, 0.24486f, 0.34126f), 0.55039f),
            ArmVector(-0.00961f, 0.21097f, -0.06339f)),
        WeaponSupportForegrip}},
    {"Gauss", {
        ArmJoint(ArmRotation(ArmVector(-0.03023f, -0.01547f, 0.55816f), 0.82904f),
            ArmVector(0.02983f, -0.06770f, -0.12353f)),
        ArmJoint(ArmRotation(ArmVector(0.72588f, 0.26486f, 0.33720f), 0.53781f),
            ArmVector(0.00077f, 0.32818f, -0.09167f)),
        WeaponSupportForegrip}},
    {"mike", {
        ArmJoint(ArmRotation(ArmVector(-0.06311f, -0.06570f, 0.62277f), 0.77708f),
            ArmVector(0.03341f, -0.11323f, -0.11874f)),
        ArmJoint(ArmRotation(ArmVector(0.61396f, 0.57158f, 0.30709f), 0.44949f),
            ArmVector(-0.05385f, 0.27227f, -0.04560f)),
        WeaponSupportForegrip}},
    {"LTag", {
        ArmJoint(ArmRotation(ArmVector(0.01682f, -0.03450f, 0.52994f), 0.84717f),
            ArmVector(0.03095f, -0.07798f, -0.12196f)),
        ArmJoint(ArmRotation(ArmVector(0.67308f, 0.32450f, 0.47711f), 0.46263f),
            ArmVector(-0.04356f, 0.15931f, -0.07784f)),
        WeaponSupportForegrip}},
    // Swarmer FP: rear grip_right socket and unfolded handle_left palm center.
    {"Swarmer", {
        ArmJoint(ArmRotation(ArmVector(-0.03869f, -0.05983f, 0.40141f), 0.91312f),
            ArmVector(0.10336f, -0.46590f, 0.00688f)),
        ArmJoint(ArmRotation(ArmVector(0.89046f, 0.33913f, 0.24587f), -0.17782f),
            ArmVector(-0.1794f, 0.0798f, 0.0507f)),
        WeaponSupportForegrip}},
    {"JAW", {

        ArmJoint(ArmRotation(ArmVector(0.01544f, -0.03519f, 0.56434f), 0.82465f),
            ArmVector(0.03329f, -0.08838f, -0.11082f)),
        ArmJoint(ArmRotation(ArmVector(0.91941f, 0.38396f, 0.08410f), -0.01372f),
            ArmVector(-0.11221f, 0.21857f, -0.13569f)),
        WeaponSupportForegrip}},
    {"FY71", {
        ArmJoint(ArmRotation(ArmVector(0.01682f, -0.03450f, 0.52994f), 0.84717f),
            ArmVector(0.03098f, -0.07796f, -0.12199f)),
        ArmJoint(ArmRotation(ArmVector(0.71641f, 0.25416f, 0.34578f), 0.55008f),
            ArmVector(0.00001f, 0.27752f, -0.06560f)),
        WeaponSupportForegrip}},
};

static const WeaponGrip& CampaignWeaponGrip(const char* itemClass)
{
    // Cell variants share the same grip geometry as their campaign models.
    if (!_strnicmp(itemClass, "Cell", 4)) itemClass += 4;
    if (!_stricmp(itemClass, "Grendel")) return g_grendelGrip;

    for (unsigned int i = 0; i < sizeof(g_weaponGrips)/sizeof(g_weaponGrips[0]); ++i)
        if (!_stricmp(itemClass, g_weaponGrips[i].itemClass)) return g_weaponGrips[i].grip;

    static const WeaponGrip unknown = { g_grendelGrip.right, ArmJoint(), WeaponSupportNone };
    return unknown;
}

// Bend offsets from the open hand, in radians. These are rounded fit values
// sampled from the game's settled body poses. Rifles with the same stock hand
// shape share an entry; their palm anchors and wrist rotations stay per weapon.
static const float g_rifleHandguardCurl[4][3] = {
    {-0.25f, -0.30f, 0.35f}, {-0.25f, 0.80f, 0.35f},
    { 0.95f,  0.10f, 0.20f}, { 0.95f, 0.30f, 0.45f}
};
static const struct WeaponSupportCurl
{
    const char* itemClass;
    float fingers[4][3];
} g_weaponSupportCurls[] = {
    {"Feline", {{-0.20f, 0.30f, -0.05f}, {0.55f, 0.55f, -0.30f}, {0.95f, -0.20f, -0.30f}, {0.95f, -0.30f, -0.20f}}},
    {"K-Volt", {{0.90f, 0.55f, 0.50f}, {0.55f, 0.95f, 0.45f}, {0.85f, 0.85f, 0.50f}, {0.20f, 0.20f, 0.45f}}},
    {"Marshall", {{-0.30f, 0.00f, 0.30f}, {0.15f, 0.85f, 0.30f}, {0.95f, 0.10f, 0.20f}, {0.95f, 0.30f, 0.45f}}},
    {"HMG", {{0.50f, 0.35f, 0.05f}, {0.95f, 0.55f, 0.05f}, {0.95f, 0.25f, -0.25f}, {0.95f, 0.50f, 0.30f}}},
    {"Mk60", {{0.40f, 0.05f, 0.40f}, {0.60f, 0.30f, 0.45f}, {0.85f, 0.70f, -0.30f}, {0.80f, 0.80f, 0.95f}}},
    {"mike", {{-0.20f, -0.20f, -0.20f}, {-0.20f, -0.20f, -0.20f}, {-0.20f, -0.20f, -0.20f}, {-0.20f, -0.20f, 0.30f}}},
    {"LTag", {{-0.30f, -0.30f, -0.30f}, {-0.30f, -0.30f, -0.30f}, {-0.05f, -0.30f, -0.30f}, {0.10f, -0.30f, 0.10f}}},
    {"Swarmer", {{0.72f, 0.55f, 0.32f}, {0.86f, 0.63f, 0.42f}, {0.9f, 0.67f, 0.45f}, {0.92f, 0.68f, 0.48f}}},
    {"JAW", {{0.95f, 0.25f, 0.60f}, {0.95f, 0.40f, 0.25f}, {0.95f, 0.25f, 0.75f}, {0.75f, 0.75f, 0.65f}}}
};

typedef const float (*WeaponFingerCurl)[3];

static WeaponFingerCurl CampaignWeaponFingerCurl(const char* itemClass)
{
    if (!_strnicmp(itemClass, "Cell", 4)) itemClass += 4;
    for (unsigned int i = 0; i < sizeof(g_weaponSupportCurls)/sizeof(g_weaponSupportCurls[0]); ++i)
        if (!_stricmp(itemClass, g_weaponSupportCurls[i].itemClass)) return g_weaponSupportCurls[i].fingers;
    return g_rifleHandguardCurl;
}
