#pragma once

// Filter only the collision correction. Tracked pose and steering remain live.
struct CampaignContact
{
    ArmVector resolved;
    ArmVector lastHit;
    ULONGLONG tick;
    ULONGLONG hitTick;

    void Reset()
    {
        resolved = lastHit = ArmVector();
        tick = hitTick = 0;
    }

    ArmVector Resolve(const ArmVector& displacement, ULONGLONG now)
    {
        if (!tick || now < tick || now - tick > 150) Reset();
        const ULONGLONG elapsed = tick ? now - tick : 16;
        tick = now;

        const bool contact = displacement.Dot(displacement) > 0.0015f * 0.0015f;
        if (contact)
        {
            // Retain sub-millimetre differences from adjacent faces and keep contact
            // through an isolated missed ray at a seam.
            if (!hitTick || (displacement - lastHit).Dot(displacement - lastHit) > 0.002f * 0.002f)
                lastHit = displacement;
            hitTick = now;
        }
        const bool hold = hitTick && now - hitTick <= 65;
        const ArmVector target = hold ? lastHit : ArmVector();
        const bool entering = target.Dot(resolved) >= 0 && target.Dot(target) > resolved.Dot(resolved);
        const float weight = 1.0f - (float)exp(-(double)elapsed / (entering ? 10.0 : 55.0));
        resolved = resolved + (target - resolved) * weight;
        if (!hold && resolved.Dot(resolved) < 0.001f * 0.001f) resolved = ArmVector();
        return resolved;
    }
};

static bool CheckCampaignContact()
{
    CampaignContact state = {};
    const ArmVector wall(-0.10f, 0, 0);
    if (state.Resolve(wall, 1000).x >= -0.07f) return false;
    const float atWall = state.Resolve(wall, 1016).x;
    const float seam = state.Resolve(ArmVector(), 1032).x;
    if (seam > atWall || seam < -0.10f) return false;
    const float adjacent = state.Resolve(ArmVector(-0.101f, 0, 0), 1048).x;
    if (adjacent < -0.1001f || adjacent > seam) return false;
    const float withdrawing = state.Resolve(ArmVector(), 1120).x;
    if (withdrawing <= adjacent || withdrawing >= 0) return false;
    const ArmVector reset = state.Resolve(ArmVector(), 1300);
    return reset.Dot(reset) == 0;
}
