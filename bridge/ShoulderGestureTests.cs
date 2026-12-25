using System.Numerics;

internal static unsafe partial class Program
{
    private static void VerifyShoulderGestures(Pose eyes, Vector3 shoulder, ScarabReloadMount sample)
    {
        VerifyShoulderCenter();
        // Check the same amount of hand variation around the new center in every direction.
        // Include the corners of the centimetre rounding interval.
        Vector3[] misses = { new(.10f,-.01f,.10f), new(.09f,-.03f,.11f), new(.08f,-.09f,.12f) };
        foreach (var offset in misses)
        {
            for (int i = 0; i < 32; ++i)
            {
                var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * MathF.Tau / 32);
                Vector3 anchor = Vector3.Transform(shoulder, yaw);
                for (int bits = 0; bits < 8; ++bits)
                {
                    Vector3 uncertainty = new((bits & 1) == 0 ? -.005f : .005f,
                        (bits & 2) == 0 ? -.005f : .005f, (bits & 4) == 0 ? -.005f : .005f);
                    if (!InMagazineReach(anchor + offset + uncertainty, anchor, yaw))
                        throw new InvalidOperationException("Recorded reach outside shoulder pickup.");
                }
            }
            ScarabReload grip = default;
            grip.Update(sample, true, true, false, shoulder + offset, shoulder, null, 100);
            grip.Update(sample, true, true, true, shoulder + offset, shoulder, null, 120);
            if (!grip.HoldingMagazine || !grip.ShoulderSqueeze)
                throw new InvalidOperationException("Recorded squeeze failed to take ownership.");
        }

        if (InMagazineReach(shoulder - .171f * Vector3.UnitZ, shoulder, Quaternion.Identity) ||
            InMagazineReach(shoulder + .211f * Vector3.UnitZ, shoulder, Quaternion.Identity))
            throw new InvalidOperationException("Shoulder pickup crossed its depth limits.");

        // A miss just beyond either edge must stay a miss even during the return motion.
        foreach (var near in new[] { shoulder - .18f*Vector3.UnitZ, shoulder + .21f*Vector3.UnitX })
        {
            ScarabReload grip = default;
            CampaignPunch gesture = default;
            bool Move(Vector3 pos, bool down, long t)
            {
                grip.Update(sample, true, true, down, pos, shoulder, null, t);
                Pose hand = new() { X=pos.X, Y=pos.Y, Z=pos.Z, Qw=1 };
                return gesture.Update(eyes, hand, down && !grip.ShoulderSqueeze, t);
            }
            Vector3 front = new(-.19f, -.12f, -.20f);
            Vector3 next = front - .045f * Vector3.UnitZ;
            Move(near, false, 200);
            Move(near, true, 220);
            if (!grip.ShoulderSqueeze || grip.OwnsGrip)
                throw new InvalidOperationException("Near miss should block only the left fist gesture.");
            grip.Update(sample, true, false, false, null, shoulder, null, 250);
            if (!grip.ShoulderSqueeze || Move(front, true, 340) || Move(next, true, 360))
                throw new InvalidOperationException("Return motion triggered a second gesture.");
            Move(front, false, 390);
            if (grip.ShoulderSqueeze || Move(front, true, 420) || !Move(next, true, 440))
                throw new InvalidOperationException("An ordinary new squeeze did not rearm.");
        }
        Console.WriteLine("Shoulder gestures passed: 768 rotated sway samples, near misses and rearming.");
    }

    private static void VerifyShoulderCenter()
    {
        var fit = new VrFitProfile(StandingEyeCm: 156);
        var eye = new Vector3(.25f, 1.56f, -.48f);
        for (int i = 0; i < 32; ++i)
        {
            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * MathF.Tau / 32);
            Vector3 center = ShoulderMagazinePosition(eye, yaw, fit);
            Vector3 expected = eye + Vector3.Transform(new Vector3(-.202f, 0, .05f), yaw);
            if (Vector3.Distance(center, expected) > .0001f)
                throw new InvalidOperationException("Center must follow body yaw and the calibrated eye anchor.");

            Vector3 previous = eye + Vector3.Transform(new Vector3(-.152f, 0, .19f), yaw);
            Vector3 local = ShoulderOffset(previous - center, yaw);
            if (Vector3.Distance(local, new Vector3(.05f, 0, -.14f)) > .0001f ||
                !InMagazineReach(previous, center, yaw))
                throw new InvalidOperationException("The former center should remain reachable.");

            foreach (Vector3 outside in new[] { Vector3.Zero, new(.18f, 0, .05f), new(-.27f, 0, -.20f) })
                if (InMagazineReach(eye + Vector3.Transform(outside, yaw), center, yaw))
                    throw new InvalidOperationException("The pickup overlapped an unrelated gesture.");
        }
        Console.WriteLine("Shoulder center and body-relative diagnostics passed at 32 headings.");
    }
}
