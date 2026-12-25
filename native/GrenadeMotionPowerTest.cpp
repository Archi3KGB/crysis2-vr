#include "GrenadeMotionPower.h"
#include <cassert>
#include <limits>
#include <cstdio>

using namespace C2VRGrenadeMotion;
static bool Near(float a, float b) { return std::fabs(a - b) < .0001f; }

int main()
{
    // Synthetic fixture numbers are explicitly NOT Crysis 2 stock values.
    PowerTuning tuning{.65f, 4.65f};
    Swing a{}, b{}, c{};
    assert(GetSwing({0,1.65f,0}, tuning, a));
    assert(GetSwing({0,2.65f,0}, tuning, b));
    assert(GetSwing({0,4.65f,0}, tuning, c));
    assert(a.fraction < b.fraction && b.fraction < c.fraction && Near(c.fraction, 1));
    assert(Near(a.direction.y, 1) && Near(b.direction.y, 1));
    assert(GetSwing({-2.65f,0,0}, tuning, c) && Near(c.direction.x,-1));
    assert(GetSwing({0,0,2.65f}, tuning, c) && Near(c.direction.z,1));
    assert(GetSwing({0,0,-2.65f}, tuning,c) && Near(c.direction.z,-1));
    assert(!GetSwing({0,0,0}, tuning,c));
    assert(!GetSwing({0,.5f,0}, tuning,c));
    assert(!GetSwing({std::numeric_limits<float>::infinity(),0,0}, tuning,c));
    assert(!GetSwing({0,2,0}, {2,1},c));
    assert(GetSwing({0,9,0}, tuning,c) && Near(c.fraction,1));
    float low, medium, full, boosted;
    assert(ApplyGamePower(a.fraction,.2f,1.f,low));
    assert(ApplyGamePower(b.fraction,.2f,1.f,medium));
    assert(ApplyGamePower(1,.2f,1.f,full));
    assert(ApplyGamePower(1,.2f,1.5f,boosted));
    assert(low < medium && medium < full && Near(full,1) && Near(boosted,1.5f));
    assert(!ApplyGamePower(1,2,1,full) && Near(full,1));
    assert(!ApplyGamePower(1,.2f,0,full));
    assert(!ApplyGamePower(-1,.2f,1,full) && Near(full,1));
    std::puts("GrenadeMotionPower: all assertions passed (synthetic values only).");
}
