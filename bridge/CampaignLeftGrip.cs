using System.Numerics;

internal static unsafe partial class Program
{
    // Only a new index-trigger press at the temple can toggle vision. Moving
    // an already held trigger into this pose cannot repurpose its original click.
    private struct CampaignVisionTrigger
    {
        public const uint Nanovision = 0x0002;
        private MenuTriggerLatch edge;
        private long until;

        public uint Update(ButtonState trigger, Pose? head, Pose? hand, bool enabled, long now)
        {
            if (!enabled || trigger.Active == 0 || head is not Pose eyes || hand is not Pose controller)
            {
                this = default;
                return 0;
            }
            if (edge.TryPress(true, trigger.Pressed != 0) && CampaignLeftGrip.IsAtTemple(eyes, controller))
            {
                until = now + 100;
                Console.WriteLine("Quest left trigger sent Nanovision input.");
            }
            return now < until ? Nanovision : 0;
        }
    }

    private struct CampaignLeftGrip
    {
        public const uint ThrowGrenade = 0x80000;
        private bool ready, consumesGrip, holdingGrenade;
        private PauseCarry resume;
        public bool PendingResume => resume.Pending;
        public bool ShowingRelease => resume.Showing;

        public void PauseHand(bool preserve)
        {
            if (preserve && holdingGrenade) { pulseUntil = 0; resume.Suspend(); }
            else this = default;
        }
        private uint pulse;
        private long pulseUntil;

        public bool ConsumesGrip => consumesGrip;
        public bool HoldingGrenade => holdingGrenade;
        public uint Buttons(long now) => now < pulseUntil ? pulse : 0;

        public void Update(ButtonState grip, Pose? head, Pose? hand, bool enabled, bool supporting, long now,
            bool grenadesAvailable = true, Quaternion? bodyHeading = null, VrFitProfile fit = null,
            bool renderable = true)
        {
            if (resume.Pending)
            {
                var step = resume.Poll(renderable && enabled && grip.Active != 0 && head.HasValue &&
                    hand.HasValue && grenadesAvailable, grip.Pressed != 0, now);
                if (step is CarryStep.Wait or CarryStep.Show) return;
                // Opening a menu must never queue a gameplay action. The belt
                // prop returns to inventory if the hand was opened in the menu.
                if (step != CarryStep.Keep) { this = default; return; }
            }
            if (!enabled || grip.Active == 0 || head is not Pose hmd || hand is not Pose controller)
            {
                ready = holdingGrenade = consumesGrip = false;
                pulseUntil = 0;
                return;
            }

            if (grip.Pressed == 0)
            {
                if (holdingGrenade && grenadesAvailable) Emit(ThrowGrenade, now);
                ready = true;
                holdingGrenade = consumesGrip = false;
            }
            else if (ready)
            {
                ready = false;
                if (supporting) return;
                var headHeading = new Quaternion(hmd.Qx, hmd.Qy, hmd.Qz, hmd.Qw);
                Vector3 offset = LevelOffset(hmd, controller, headHeading);
                if (grenadesAvailable)
                {
                    Vector3 hip = bodyHeading is Quaternion body ? LevelOffset(hmd, controller, body) : offset;
                    float drop = BeltDrop(fit);
                    if (InBeltReach(hip, drop))
                    {
                        holdingGrenade = consumesGrip = true;
                        Console.WriteLine("Quest left grip picked up a belt grenade.");
                    }
                    else if (hip.X < -0.05f && MathF.Abs(hip.Y + drop) <= 0.3f)
                        Console.WriteLine($"Quest grip near belt missed at ({hip.X:F2}, {hip.Y:F2}, {hip.Z:F2}) m.");
                }
            }
        }

        public static bool IsAtTemple(Pose head, Pose hand) =>
            IsTempleOffset(LevelOffset(head, hand, new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw)));

        private static bool IsTempleOffset(Vector3 offset) =>
            offset.X is >= -0.32f and <= -0.10f && MathF.Abs(offset.Z) <= 0.14f &&
            offset.Y is >= -0.09f and <= 0.16f;

        public static Vector3 GrenadePosition(Pose head, Quaternion heading, VrFitProfile fit)
        {
            Vector3 center = BeltCenter(BeltDrop(fit));
            Vector3 right = LevelInventoryRight(heading);
            return ReloadPosition(head) + right * center.X + Vector3.UnitY * center.Y +
                Vector3.Cross(Vector3.UnitY, right) * center.Z;
        }

        private static float BeltDrop(VrFitProfile fit)
        {
            if (fit?.Seated == true) return 0.54f;
            return fit is { StandingEyeCm: > 0 }
                ? Math.Clamp(fit.StandingEyeCm * 0.0042f, 0.48f, 0.84f)
                : 0.66f;
        }

        private static Vector3 BeltCenter(float drop) => new(-0.27f, -drop, 0.03f);

        private static bool InBeltReach(Vector3 offset, float drop)
        {
            if (offset.X > -0.085f) return false;
            var distance = (offset - BeltCenter(drop)) / new Vector3(0.24f, 0.22f, 0.28f);
            return distance.LengthSquared() <= 1f;
        }

        private static Vector3 LevelOffset(Pose head, Pose hand, Quaternion heading)
        {
            Vector3 right = Vector3.Transform(Vector3.UnitX, heading);
            var levelRight = new Vector2(right.X, right.Z);
            if (levelRight.LengthSquared() < 0.25f) return new Vector3(float.NaN);
            levelRight = Vector2.Normalize(levelRight);
            var horizontal = new Vector2(hand.X - head.X, hand.Z - head.Z);
            return new(Vector2.Dot(horizontal, levelRight), hand.Y - head.Y,
                Vector2.Dot(horizontal, new Vector2(levelRight.Y, -levelRight.X)));
        }

        private void Emit(uint action, long now)
        {
            pulse = action;
            pulseUntil = now + 100;
            Console.WriteLine("Quest released a grenade from the belt.");
        }
    }

    private struct CampaignSalute
    {
        private long? heldSince;
        private bool active;

        public bool Update(Pose? head, Pose? hand, bool available, float grip, uint fingers, long now)
        {
            uint index = fingers & 0xFFu;
            if (!available || head is not Pose eyes || hand is not Pose wrist ||
                (fingers & 0x100u) == 0 || !(grip >= (active ? 0.55f : 0.82f)) || index < (active ? 153u : 210u))
            {
                this = default;
                return false;
            }

            // Once raised, keep the pose while both inputs are held so the player can turn the hand outward.
            if (active) return true;
            Vector3 toEyes = new(eyes.X - wrist.X, eyes.Y - wrist.Y, eyes.Z - wrist.Z);
            var q = new Quaternion(wrist.Qx, wrist.Qy, wrist.Qz, wrist.Qw);
            var view = new Quaternion(eyes.Qx, eyes.Qy, eyes.Qz, eyes.Qw);
            float distance = toEyes.Length();
            bool facing = distance is >= 0.22f and <= 0.65f && toEyes.Y is >= -0.20f and <= 0.34f &&
                q.LengthSquared() is >= 0.98f and <= 1.02f && view.LengthSquared() is >= 0.98f and <= 1.02f &&
                Vector3.Dot(Vector3.Transform(-Vector3.UnitZ, view), -toEyes) >= 0.18f &&
                Vector3.Dot(Vector3.Transform(Vector3.UnitX, q), toEyes) >= 0.72f * distance &&
                Vector3.Transform(-Vector3.UnitY, q).Y >= 0.60f;
            if (!facing)
            {
                heldSince = null;
                return false;
            }
            heldSince ??= now;
            return active = now - heldSince.Value >= 150;
        }
    }

    private static void VerifyCampaignSalute()
    {
        CampaignSalute salute = default;
        Pose head = new() { Qw = 1 };
        Pose palmIn = new() { Z = -0.38f, Y = -0.10f, Qx = 0.7071068f, Qz = 0.7071068f };
        Pose palmOut = new() { Z = -0.38f, Y = -0.10f, Qx = 0.7071068f, Qz = -0.7071068f };
        const uint triggerHeld = 0x1FF;
        if (salute.Update(head, palmOut, true, 1, triggerHeld, 10) ||
            salute.Update(head, palmOut, true, 1, triggerHeld, 300) ||
            salute.Update(head, palmIn, true, 1, 0x100, 350) ||
            salute.Update(head, palmIn, true, 1, triggerHeld, 400) ||
            !salute.Update(head, palmIn, true, 1, triggerHeld, 550) ||
            !salute.Update(head, palmOut, true, 1, triggerHeld, 600) ||
            salute.Update(head, palmOut, true, 0.40f, triggerHeld, 650) ||
            salute.Update(head, palmIn, false, 1, triggerHeld, 900) ||
            salute.Update(head, palmIn, true, 1, triggerHeld, 950) ||
            salute.Update(head, null, true, 1, triggerHeld, 1200))
            throw new InvalidOperationException("The salute did not respect the palm pose, hold time, or release.");
    }

    private static void VerifyGrabGripRelease()
    {
        GrabGripRelease release = default;
        const uint prop = 3528;
        if (release.Update(0, true, true, true, 100) != 0 ||
            release.Update(0, true, false, false, 160) != 0 ||
            release.Update(prop, true, false, false, 220) != GrabGripRelease.Throw ||
            release.Update(prop, true, false, false, 360) != 0)
            throw new InvalidOperationException("A quick Left Grip release did not throw once after the pickup completed.");

        release = default;
        release.Update(prop, true, true, false, 500);
        if (release.Update(prop, false, false, false, 530) != 0 ||
            release.Update(prop, true, false, false, 560) != 0)
            throw new InvalidOperationException("Losing controller tracking threw a prop.");
        if (release.Update(prop, true, true, false, 700) != 0 ||
            release.Update(prop, true, false, false, 750) != GrabGripRelease.Throw ||
            release.Update(0, true, false, false, 770) != 0)
            throw new InvalidOperationException("A held prop did not throw on release or the throw outlived the prop.");
    }

    private static void VerifyCampaignHandGestures()
    {
        VerifyGrabGripRelease();
        VerifyCampaignSalute();
        Pose head = new() { Qw = 1 };
        Pose temple = new() { X = -0.20f, Qw = 1 };
        Pose belt = new() { X = -0.24f, Y = -0.66f, Z = -0.03f, Qw = 1 };
        Pose forward = new() { X = -0.25f, Y = -0.2f, Z = -0.35f, Qw = 1 };
        ButtonState open = new() { Active = 1 };
        ButtonState closed = new() { Active = 1, Pressed = 1 };

        CampaignLeftGrip grip = default;
        grip.Update(open, head, temple, true, false, 100);
        grip.Update(closed, head, temple, true, false, 120);
        if (grip.ConsumesGrip || grip.Buttons(120) != 0)
            throw new InvalidOperationException("Grip at the temple must never toggle Nanovision.");
        CampaignVisionTrigger vision = default;
        if (vision.Update(open, head, temple, true, 100) != 0 ||
            vision.Update(closed, head, temple, true, 120) != CampaignVisionTrigger.Nanovision ||
            vision.Update(closed, head, temple, true, 250) != 0 ||
            vision.Update(open, head, forward, true, 260) != 0 ||
            vision.Update(closed, head, forward, true, 280) != 0 ||
            vision.Update(closed, head, temple, true, 300) != 0 ||
            vision.Update(open, head, temple, true, 310) != 0 ||
            vision.Update(closed, head, temple, false, 350) != 0 ||
            vision.Update(closed, head, temple, true, 360) != 0 ||
            vision.Update(open, head, temple, true, 390) != 0 ||
            vision.Update(closed, head, null, true, 405) != 0 ||
            vision.Update(closed, head, temple, true, 440) != 0 ||
            vision.Update(open, head, temple, true, 470) != 0 ||
            vision.Update(closed, head, temple, true, 490) != CampaignVisionTrigger.Nanovision)
            throw new InvalidOperationException("Nanovision requires one fresh Left Trigger press at the temple.");
        grip.Update(open, head, belt, true, false, 280);
        grip.Update(closed, head, belt, true, false, 300);
        grip.Update(closed, head, forward, true, false, 475);
        if (!grip.ConsumesGrip || grip.Buttons(475) != 0)
            throw new InvalidOperationException("The grenade did not stay in the grip until release.");
        grip.Update(open, head, forward, true, false, 500);
        if (grip.ConsumesGrip || grip.Buttons(500) != CampaignLeftGrip.ThrowGrenade)
            throw new InvalidOperationException("A belt grab and release did not send the throw action.");

        grip.Update(closed, head, belt, true, false, 640);
        grip.Update(closed, head, null, true, false, 660);
        grip.Update(open, head, forward, true, false, 700);
        if (grip.Buttons(700) != 0) throw new InvalidOperationException("Losing tracking armed a grenade throw.");
        grip.Update(closed, head, temple, true, true, 720);
        if (grip.ConsumesGrip || grip.Buttons(720) != 0)
            throw new InvalidOperationException("The temple gesture took over from an occupied foregrip.");
        grip.Update(open, head, forward, true, false, 760);
        grip.Update(closed, head, forward, true, false, 780);
        if (grip.ConsumesGrip || grip.Buttons(780) != 0)
            throw new InvalidOperationException("A normal interact grip was consumed by a gesture.");
        grip.Update(open, head, belt, true, false, 800, false);
        grip.Update(closed, head, belt, true, false, 820, false);
        grip.Update(open, head, belt, true, false, 840, false);
        if (grip.ConsumesGrip || grip.Buttons(840) != 0)
            throw new InvalidOperationException("An empty inventory consumed the belt grip.");

        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Pose lookingAside = head with { Qy = turned.Y, Qw = turned.W };
        Pose outsideOldBelt = belt with { X = -0.42f, Y = -0.75f, Z = -0.12f };
        CampaignLeftGrip widerBelt = default;
        widerBelt.Update(open, lookingAside, outsideOldBelt, true, false, 865, bodyHeading: Quaternion.Identity);
        widerBelt.Update(closed, lookingAside, outsideOldBelt, true, false, 880, bodyHeading: Quaternion.Identity);
        if (!widerBelt.HoldingGrenade)
            throw new InvalidOperationException("Looking sideways moved the belt away from the left hip.");
        widerBelt.Update(open, lookingAside, forward, true, false, 895, bodyHeading: Quaternion.Identity);
        if (widerBelt.Buttons(895) != CampaignLeftGrip.ThrowGrenade)
            throw new InvalidOperationException("The wider belt grab did not release a grenade.");
        Pose oppositeHip = outsideOldBelt with { X = 0.32f };
        widerBelt.Update(closed, lookingAside, oppositeHip, true, false, 910, bodyHeading: Quaternion.Identity);
        if (widerBelt.HoldingGrenade)
            throw new InvalidOperationException("Turning the head let the right hip grab the left belt.");

        CampaignLeftGrip seatedBelt = default;
        Pose seatedHip = belt with { X = -0.35f, Y = -0.43f };
        seatedBelt.Update(open, head, seatedHip, true, false, 930, fit: new VrFitProfile(Seated: true));
        seatedBelt.Update(closed, head, seatedHip, true, false, 950, fit: new VrFitProfile(Seated: true));
        if (!seatedBelt.HoldingGrenade)
            throw new InvalidOperationException("The belt did not fit the seated pose.");

        Pose rifle = new() { X = 0.2f, Y = -0.25f, Z = -0.4f, Qw = 1 };
        WeaponSupport foregrip = new(1, new Vector3(-0.05f, 0.04f, -0.26f), SupportStyle.Foregrip);
        RifleSupportGrip support = default;
        foreach (var (stocked, prompt) in new[] { (false, false), (true, false), (true, true) })
        {
            grip = default;
            support.Update(open, rifle, belt, foregrip);
            grip.Update(open, head, belt, true, false, 960, stocked);
            support.Update(closed, rifle, belt, foregrip, canInteract: prompt);
            grip.Update(closed, head, belt, true, support.IsSupporting || support.IsInteracting, 970, stocked);
            bool expectGrenade = stocked && !prompt;
            if (support.IsSupporting || support.IsInteracting != prompt || grip.HoldingGrenade != expectGrenade)
                throw new InvalidOperationException("The belt reach did not respect inventory and the active world prompt.");
            support.Update(open, rifle, forward, foregrip);
            grip.Update(open, head, forward, true, false, 980, stocked);
            if ((grip.Buttons(980) == CampaignLeftGrip.ThrowGrenade) != expectGrenade)
                throw new InvalidOperationException("A release at the belt threw with the wrong inventory state.");
        }

        CampaignPunch punch = default;
        Pose hand = new() { Z = -0.18f, Qw = 1 };
        if (punch.Update(head, hand, true, 1000)) throw new InvalidOperationException("The first tracked hand sample triggered melee.");
        hand.Z -= 0.045f;
        if (!punch.Update(head, hand, true, 1020)) throw new InvalidOperationException("A forward closed-fist motion did not trigger melee.");
        hand.Z -= 0.045f;
        if (punch.Update(head, hand, true, 1040)) throw new InvalidOperationException("One punch triggered twice.");
        hand.Z += 0.04f;
        punch.Update(head, hand, true, 1060);
        hand.Z -= 0.045f;
        if (!punch.Update(head, hand, true, 1080)) throw new InvalidOperationException("Retracting the fist did not rearm melee.");
        hand.Z -= 0.045f;
        if (punch.Update(head, hand, false, 1100)) throw new InvalidOperationException("An open hand triggered melee.");
        Console.WriteLine("Temple trigger, stocked and empty belt with a rifle equipped, interaction, tracking-loss cancellation, and fist motion passed.");
    }
}
