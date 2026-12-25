#pragma once

// Both controllers report three independent signals. Grip alone must never
// pull the free thumb or index finger into the palm.
static float FreeDigitCurl(int digit, float grip, unsigned input)
{
    if (digit == 0) return input & 0x20000u ? ((input >> 9) & 0xffu) / 255.0f * 0.55f : 0.0f;
    if (digit == 1) return input & 0x100u ? (input & 0xffu) / 255.0f : 0.0f;
    return grip;
}

// The fitted offsets are in left wrist space. gripToWrist is the local
// rotation composed after the controller orientation. Reflect the axial
// vector in controller coordinates before going to right wrist space.
static ArmRotation FreePalmFit(int side, const ArmRotation& fit, const ArmRotation* gripToWrist)
{
    if (side == 1) return fit;
    const ArmVector axis = gripToWrist[1].Rotate(fit.axis);
    const ArmVector reflected(axis.x, -axis.y, -axis.z);
    return ArmRotation(gripToWrist[0].Inverse().Rotate(reflected), fit.w);
}

// A contact pose is the closed limit. Blend each sensed finger toward that
// limit without moving the wrist, changing ownership or touching input routing.
// Thumb touch arrives filtered in [0, .66]. Missing channels keep authored pose.
static float ContactDigitWeight(int digit, float squeeze, unsigned input)
{
    if (digit == 0)
    {
        if (!(input & 0x20000u)) return 1.0f;
        const float touch = ((input >> 9) & 0xffu) / 168.0f;
        return 0.71f + 0.29f * (touch < 1.0f ? touch : 1.0f);
    }
    if (digit == 1)
    {
        if (!(input & 0x100u)) return 1.0f;
        return 0.32f + 0.68f * ((input & 0xffu) / 255.0f);
    }
    // The last three fingers share a single analog channel.
    const float v = (squeeze - 0.42f) / 0.50f;
    const float t = v < 0.0f ? 0.0f : v > 1.0f ? 1.0f : v;
    return 0.76f + 0.24f*t*t*(3.0f - 2.0f*t);
}
