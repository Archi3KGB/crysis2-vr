#pragma once
#include <cmath>

// Engine-independent candidate for the Crysis 2 VR belt grenade only.
// All game speed/scalar values must come from the verified stock launch path.
namespace C2VRGrenadeMotion
{
    struct Vec3 { float x, y, z; };
    struct PowerTuning
    {
        float deadZoneMetresPerSecond; // VR input threshold, NOT a game value.
        float fullPowerMetresPerSecond; // VR input calibration, NOT a game value.
    };
    struct Swing { Vec3 direction; float speed, fraction; };

    inline bool Finite(float value) { return std::isfinite(value); }
    inline bool GetSwing(Vec3 worldVelocity, PowerTuning tuning, Swing& result)
    {
        result = Swing{};
        if (!Finite(worldVelocity.x) || !Finite(worldVelocity.y) || !Finite(worldVelocity.z) ||
            !Finite(tuning.deadZoneMetresPerSecond) || !Finite(tuning.fullPowerMetresPerSecond) ||
            tuning.deadZoneMetresPerSecond < 0 || tuning.fullPowerMetresPerSecond <= tuning.deadZoneMetresPerSecond)
            return false;
        const float speed = std::sqrt(worldVelocity.x * worldVelocity.x + worldVelocity.y * worldVelocity.y +
                                      worldVelocity.z * worldVelocity.z);
        if (!Finite(speed) || speed <= tuning.deadZoneMetresPerSecond) return false;
        const float strength = (speed - tuning.deadZoneMetresPerSecond) /
                               (tuning.fullPowerMetresPerSecond - tuning.deadZoneMetresPerSecond);
        result.direction = Vec3{worldVelocity.x / speed, worldVelocity.y / speed, worldVelocity.z / speed};
        result.speed = speed;
        result.fraction = strength < 1.0f ? strength : 1.0f;
        return true;
    }

    // Engine-supplied lower bound and the actual pre-modification stock launch
    // scalar for this throw. Do not pass a speculative lower bound or a value
    // from a different grenade/suit state. The caller retains stock behavior
    // when the scalar semantics/bounds cannot be verified.
    inline bool ApplyGamePower(float fraction, float verifiedGameMinimum, float actualStockScalar, float& output)
    {
        output = actualStockScalar;
        if (!Finite(fraction) || !Finite(verifiedGameMinimum) || !Finite(actualStockScalar) ||
            fraction < 0.0f || fraction > 1.0f || verifiedGameMinimum < 0.0f ||
            actualStockScalar <= 0.0f || verifiedGameMinimum > actualStockScalar) return false;
        output = verifiedGameMinimum + (actualStockScalar - verifiedGameMinimum) * fraction;
        return Finite(output);
    }
}
