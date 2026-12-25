using System.Numerics;

internal static unsafe partial class Program
{
    private enum SupportStyle : uint { Foregrip = 1, Pistol = 2 }

    private readonly record struct WeaponSupport(uint Item, Vector3 Offset, SupportStyle Style, bool Guided = false);

    private struct RifleSupportGrip
    {
        private const float GrabRadius = 0.30f;
        private enum Hold { WaitForRelease, Released, Free, Interact, Support }
        private Hold hold;
        private WeaponSupport attached;
        private long releaseGraceUntil;
        private Quaternion aimCorrection;
        private Quaternion rearAtPickup;
        private bool waitingForHand;
        private bool anchoringHand;
        public bool IsSupporting => hold == Hold.Support;
        public bool IsInteracting => hold == Hold.Interact;
        public uint Item => IsSupporting ? attached.Item : 0;
        public bool ConsumesGrip => hold is Hold.Support or Hold.WaitForRelease;

        public Pose? AnchoredHand(Pose? aim)
        {
            if (!IsSupporting || !(waitingForHand || anchoringHand) || aim is not Pose weapon) return null;
            var orientation = new Quaternion(weapon.Qx, weapon.Qy, weapon.Qz, weapon.Qw);
            Vector3 target = new Vector3(weapon.X, weapon.Y, weapon.Z) + Vector3.Transform(attached.Offset, orientation);
            return weapon with { X = target.X, Y = target.Y, Z = target.Z };
        }

        public Pose? Update(ButtonState button, Pose? rifle, Pose? left, WeaponSupport? grip, bool selectingSuit = false,
            long now = 0, bool canInteract = false)
        {
            anchoringHand = false;
            if (selectingSuit && IsSupporting)
            {
                waitingForHand = true;
                releaseGraceUntil = now + 250;
            }
            bool protect = IsSupporting && (selectingSuit || now < releaseGraceUntil);
            if (button.Active == 0 && !protect) { hold = Hold.WaitForRelease; return rifle; }
            if (button.Pressed == 0 && !protect) { hold = Hold.Released; return rifle; }
            if (selectingSuit && !IsSupporting) { hold = Hold.WaitForRelease; return rifle; }

            if (hold == Hold.Released)
            {
                bool canGrab = grip is WeaponSupport available && rifle is Pose weapon && left is Pose palm &&
                    CanGrabSupport(weapon, palm, available);
                hold = canGrab ? Hold.Support : canInteract ? Hold.Interact : Hold.Free;
                attached = canGrab ? grip.Value : default;
                if (canGrab && attached.Guided){
                    var pose=rifle.Value;
                    rearAtPickup=Quaternion.Normalize(new(pose.Qx,pose.Qy,pose.Qz,pose.Qw));
                }
                releaseGraceUntil = 0;
                aimCorrection = Quaternion.Identity;
                // Use a generous grab radius, with a tighter range for changing the gun's aim.
                waitingForHand = canGrab && !IsNearSupport(rifle.Value, left.Value, grip.Value);
            }
            if (!IsSupporting) return rifle;
            bool matchingWeapon = grip is WeaponSupport observed ? observed.Item == attached.Item : protect;
            if (matchingWeapon && rifle is Pose current)
            {
                if (grip.HasValue) attached = grip.Value;
                Quaternion main = new(current.Qx, current.Qy, current.Qz, current.Qw);
                if (main.LengthSquared() is >= 0.5f and <= 1.5f)
                {
                    main = Quaternion.Normalize(main);
                    // Keep the rear hand as a pivot. Only front-hand displacement steers the swarm.
                    if(attached.Guided){
                        main=rearAtPickup;
                        current=current with { Qx=main.X, Qy=main.Y, Qz=main.Z, Qw=main.W };
                    }
                    if (attached.Style == SupportStyle.Pistol)
                    {
                        anchoringHand = true;
                        return rifle;
                    }
                    if (selectingSuit || waitingForHand)
                    {
                        // Keep the attached hand's aim correction while the physical hand drives the selector.
                        Quaternion saved = Quaternion.Normalize(main * aimCorrection);
                        Pose heldAim = current with { Qx = saved.X, Qy = saved.Y, Qz = saved.Z, Qw = saved.W };
                        waitingForHand = selectingSuit || button.Active == 0 || button.Pressed == 0 ||
                            left is not Pose hand || !IsNearSupport(heldAim, hand, attached);
                        if (waitingForHand) return heldAim;
                    }
                    if (left is Pose steeringHand && TryAlign(current, steeringHand, attached.Offset, out Pose aligned))
                    {
                        aimCorrection = Quaternion.Normalize(Quaternion.Conjugate(main) *
                            new Quaternion(aligned.Qx, aligned.Qy, aligned.Qz, aligned.Qw));
                        return aligned;
                    }
                    else
                    {
                        // The grab radius applies at pickup. A still-squeezed hand stays
                        // on the same rifle even when its pose cannot steer it safely.
                        anchoringHand = true;
                        Quaternion stable = Quaternion.Normalize(main * aimCorrection);
                        return current with { Qx = stable.X, Qy = stable.Y, Qz = stable.Z, Qw = stable.W };
                    }
                }
            }

            // A held squeeze cannot grab another weapon or become Interact on tracking loss.
            hold = Hold.WaitForRelease;
            waitingForHand = false;
            releaseGraceUntil = 0;
            return rifle;
        }

        private static bool CanGrabSupport(Pose rifle, Pose left, WeaponSupport grip)
        {
            if(grip.Guided) return IsNearSupport(rifle,left,grip);
            return TrySupportOffset(rifle, left, grip, out Vector3 offset) && offset.LengthSquared() <= GrabRadius * GrabRadius;
        }

        private static bool TrySupportOffset(Pose rifle, Pose left, WeaponSupport grip, out Vector3 local)
        {
            local = default;
            Quaternion rotation = new(rifle.Qx, rifle.Qy, rifle.Qz, rifle.Qw);
            if (!(rotation.LengthSquared() is >= 0.5f and <= 1.5f)) return false;
            rotation = Quaternion.Normalize(rotation);
            local = Vector3.Transform(new Vector3(left.X - rifle.X, left.Y - rifle.Y, left.Z - rifle.Z),
                Quaternion.Conjugate(rotation)) - grip.Offset;
            return true;
        }

        private static bool IsNearSupport(Pose rifle, Pose left, WeaponSupport grip)
        {
            if (!TrySupportOffset(rifle, left, grip, out Vector3 local)) return false;
            // The tighter envelope gates two-handed steering.
            float lateral = Math.Clamp(grip.Offset.Length() * 0.48f, 0.07f, 0.12f);
            float axial = Math.Clamp(grip.Offset.Length() * 0.66f, 0.10f, 0.18f);
            Vector3 nearby = local / new Vector3(lateral, lateral, axial);
            return nearby.LengthSquared() <= 1f;
        }

        private static bool TryAlign(Pose rifle, Pose left, Vector3 foregrip, out Pose aligned)
        {
            aligned = rifle;
            Quaternion rotation = new(rifle.Qx, rifle.Qy, rifle.Qz, rifle.Qw);
            if (!(rotation.LengthSquared() is >= 0.5f and <= 1.5f)) return false;
            rotation = Quaternion.Normalize(rotation);
            Vector3 offset = new(left.X - rifle.X, left.Y - rifle.Y, left.Z - rifle.Z);
            float minimum = MathF.Min(0.15f, foregrip.Length() * 0.55f);
            if (!(offset.LengthSquared() >= minimum * minimum && offset.LengthSquared() <= 0.64f)) return false;
            Vector3 expected = Vector3.Transform(Vector3.Normalize(foregrip), rotation);
            Vector3 desired = Vector3.Normalize(offset);
            float dot = Vector3.Dot(expected, desired);
            if (!(dot > -0.45f)) return false;
            var turn = Quaternion.Normalize(new Quaternion(Vector3.Cross(expected, desired), 1 + dot));
            var result = Quaternion.Normalize(turn * rotation);
            aligned.Qx = result.X; aligned.Qy = result.Y; aligned.Qz = result.Z; aligned.Qw = result.W;
            return true;
        }

        public static void Check()
        {
            Pose rifle = new() { X = 0.2f, Y = -0.25f, Z = -0.4f, Qw = 1 };
            WeaponSupport carbine = new(1, new Vector3(-0.0486f, 0.0459f, -0.2646f), SupportStyle.Foregrip);
            WeaponSupport compact = new(2, new Vector3(-0.016f, 0.020f, -0.105f), SupportStyle.Foregrip);
            Pose near = new() { X = rifle.X + carbine.Offset.X + 0.02f, Y = rifle.Y + carbine.Offset.Y,
                Z = rifle.Z + carbine.Offset.Z, Qw = 1 };
            Pose away = new() { X = -0.28f, Y = -0.45f, Z = -0.25f, Qw = 1 };
            ButtonState release = new() { Active = 1 };
            ButtonState squeeze = new() { Active = 1, Pressed = 1 };
            Pose center = rifle with { X = rifle.X + carbine.Offset.X, Y = rifle.Y + carbine.Offset.Y, Z = rifle.Z + carbine.Offset.Z };
            if (!IsNearSupport(rifle, center with { Z = center.Z + 0.15f }, carbine) ||
                IsNearSupport(rifle, center with { X = center.X + 0.15f }, carbine))
                throw new InvalidOperationException("Rifle support rejected an axial approach or accepted a sideways grab.");

            RifleSupportGrip grip = default;
            grip.Update(squeeze, rifle, near, carbine);
            if (!grip.ConsumesGrip || grip.hold != Hold.WaitForRelease) throw new InvalidOperationException("A held controller entered the support grip.");
            grip.Update(release, rifle, near, carbine);
            Pose tooFar = center with { X = center.X - 0.31f };
            Pose stockPosition = center with { X = center.X - 0.29f };
            grip.Update(squeeze, rifle, tooFar, carbine);
            grip.Update(squeeze, rifle, near, carbine, canInteract: true);
            if (grip.IsSupporting || grip.IsInteracting)
                throw new InvalidOperationException("An empty squeeze started a new action before release.");
            grip.Update(release, rifle, stockPosition, carbine);
            Pose stockAim = grip.Update(squeeze, rifle, stockPosition, carbine, canInteract: true).Value;
            if (grip.Item != carbine.Item || grip.IsInteracting || !stockAim.Equals(rifle) || grip.AnchoredHand(stockAim) is null)
                throw new InvalidOperationException("Within the grab radius, the foregrip must take priority without snapping the aim.");
            grip.Update(squeeze, rifle, tooFar, carbine, canInteract: true);
            if (!grip.IsSupporting || grip.IsInteracting)
                throw new InvalidOperationException("A held foregrip became an interaction after leaving the grab radius.");
            grip.Update(release, rifle, near, carbine);
            grip.Update(squeeze, rifle, tooFar, carbine, canInteract: true);
            grip.Update(squeeze, rifle, near, carbine);
            if (grip.ConsumesGrip || !grip.IsInteracting)
                throw new InvalidOperationException("An out-of-range interaction must stay selected while held, even if the prompt clears.");
            grip.Update(release, rifle, near, carbine);

            Pose first = grip.Update(squeeze, rifle, near, carbine).Value;
            near.X += 0.12f;
            Pose shifted = grip.Update(squeeze, rifle, near, carbine).Value;
            Vector3 desired = Vector3.Normalize(new Vector3(near.X - rifle.X, near.Y - rifle.Y, near.Z - rifle.Z));
            var rotation = new Quaternion(shifted.Qx, shifted.Qy, shifted.Qz, shifted.Qw);
            Vector3 actual = Vector3.Transform(Vector3.Normalize(carbine.Offset), rotation);
            if (!grip.ConsumesGrip || shifted.X != rifle.X || shifted.Y != rifle.Y || shifted.Z != rifle.Z ||
                MathF.Abs(first.Qy - shifted.Qy) < 0.05f || Vector3.DistanceSquared(desired, actual) > 0.000001f)
                throw new InvalidOperationException("The support hand did not steer the rifle around the main hand.");

            foreach (Pose outside in new[] { rifle with { X = rifle.X - 0.95f }, rifle with { Z = rifle.Z + 0.35f } })
            {
                Pose held = grip.Update(squeeze, rifle, outside, carbine).Value;
                if (grip.Item != carbine.Item || grip.AnchoredHand(held) is null ||
                    MathF.Abs(Quaternion.Dot(new Quaternion(held.Qx, held.Qy, held.Qz, held.Qw), rotation)) < 0.9999f)
                    throw new InvalidOperationException("A squeezed foregrip dropped or changed aim outside the steering range.");
            }
            Pose returned = grip.Update(squeeze, rifle, near, carbine).Value;
            if (grip.Item != carbine.Item || grip.AnchoredHand(returned) is not null)
                throw new InvalidOperationException("The latched foregrip did not resume steering after a wide movement.");

            Pose stillHeld = grip.Update(squeeze, rifle, null, carbine).Value;
            if (grip.Item != carbine.Item || grip.AnchoredHand(stillHeld) is null)
                throw new InvalidOperationException("A missing controller pose detached an actively squeezed grip.");
            Pose released = grip.Update(release, rifle, near, carbine).Value;
            if (grip.ConsumesGrip || released.Qy != rifle.Qy)
                throw new InvalidOperationException("Releasing the grip did not restore one-handed aim.");
            near.X -= 0.12f;
            grip.Update(squeeze, rifle, near, carbine);
            if (grip.Item != carbine.Item)
                throw new InvalidOperationException("The initial weapon did not latch.");
            var compactHand = new Pose { X = rifle.X + compact.Offset.X, Y = rifle.Y + compact.Offset.Y,
                Z = rifle.Z + compact.Offset.Z, Qw = 1 };
            grip.Update(squeeze, rifle, compactHand, compact);
            if (grip.Item != 0 || !grip.ConsumesGrip)
                throw new InvalidOperationException("A held grip transferred to a different weapon.");
            grip.Update(release, rifle, compactHand, compact);
            grip.Update(squeeze, rifle, compactHand, compact);
            if (grip.Item != compact.Item)
                throw new InvalidOperationException("The short weapon did not use its own foregrip.");

            WeaponSupport pistol = new(3, new Vector3(-0.0505f, -0.0331f, -0.0341f), SupportStyle.Pistol);
            Pose pistolPalm = new() { X = rifle.X + pistol.Offset.X - 0.05f, Y = rifle.Y + pistol.Offset.Y,
                Z = rifle.Z + pistol.Offset.Z, Qw = 1 };
            grip.Update(release, rifle, pistolPalm, pistol);
            grip.Update(squeeze, rifle, pistolPalm, pistol);
            if (grip.Item != pistol.Item)
                throw new InvalidOperationException("The pistol failed to latch a nearby support hand.");
            pistolPalm.X -= 0.04f;
            Pose braced = grip.Update(squeeze, rifle, pistolPalm, pistol).Value;
            if (grip.Item != pistol.Item || !braced.Equals(rifle))
                throw new InvalidOperationException("The pistol brace steered the weapon or dropped with normal hand motion.");
            grip.Update(squeeze, rifle, away, pistol);
            if (grip.Item != pistol.Item || grip.AnchoredHand(rifle) is null)
                throw new InvalidOperationException("Moving the support hand away released a squeezed pistol brace.");
            grip.Update(squeeze, rifle, pistolPalm, pistol);
            if (grip.Item != pistol.Item)
                throw new InvalidOperationException("The pistol brace did not stay anchored.");
            pistolPalm.X += 0.04f;
            grip.Update(release, rifle, pistolPalm, pistol);
            grip.Update(squeeze, rifle, pistolPalm, pistol);
            if (grip.Item != pistol.Item)
                throw new InvalidOperationException("The pistol brace did not rearm after release.");
            RifleSupportGrip menuGrip = default;
            menuGrip.Update(release, rifle, near, carbine);
            Pose beforeMenu = menuGrip.Update(squeeze, rifle, near, carbine).Value;
            Pose duringMenu = menuGrip.Update(squeeze, rifle, away, carbine, selectingSuit: true, now: 1000).Value;
            Pose relaxedDuringMenu = menuGrip.Update(default, rifle, null, null, selectingSuit: true, now: 1100).Value;
            if (menuGrip.AnchoredHand(relaxedDuringMenu) is not Pose { Qw: > 0 })
                throw new InvalidOperationException("A missing left-controller sample removed the rendered support hand.");
            Pose afterMenu = menuGrip.Update(release, rifle, away, carbine, now: 1160).Value;
            if (menuGrip.Item != carbine.Item || MathF.Abs(beforeMenu.Qy - duringMenu.Qy) > 0.0001f ||
                MathF.Abs(beforeMenu.Qy - relaxedDuringMenu.Qy) > 0.0001f || MathF.Abs(beforeMenu.Qy - afterMenu.Qy) > 0.0001f)
                throw new InvalidOperationException("Suit selection released the support hand or let it steer the gun.");
            menuGrip.Update(squeeze, rifle, near, carbine, now: 1210);
            near.X += 0.12f;
            Pose resumed = menuGrip.Update(squeeze, rifle, near, carbine, now: 1260).Value;
            if (menuGrip.Item != carbine.Item || MathF.Abs(resumed.Qy - afterMenu.Qy) < 0.05f)
                throw new InvalidOperationException("Foregrip steering did not resume when the hand returned.");
            menuGrip.Update(squeeze, rifle, away, carbine, selectingSuit: true, now: 2000);
            menuGrip.Update(release, rifle, away, carbine, now: 2050);
            if (!menuGrip.IsSupporting)
                throw new InvalidOperationException("A brief squeeze release dropped the grip as the selector closed.");
            menuGrip.Update(release, rifle, away, carbine, now: 2300);
            if (menuGrip.IsSupporting || menuGrip.ConsumesGrip)
                throw new InvalidOperationException("A grip release after suit selection failed to drop the foregrip.");
            menuGrip.Update(squeeze, rifle, near, carbine, selectingSuit: true);
            menuGrip.Update(squeeze, rifle, near, carbine);
            if (menuGrip.IsSupporting || !menuGrip.ConsumesGrip)
                throw new InvalidOperationException("A grip pressed in the selector was reused as a gameplay action.");
            menuGrip = default;
            menuGrip.Update(release, rifle, compactHand, compact, now: 2500);
            menuGrip.Update(squeeze, rifle, compactHand, compact, now: 2600);
            menuGrip.Update(squeeze, rifle, null, carbine, selectingSuit: true, now: 2700);
            if (menuGrip.IsSupporting)
                throw new InvalidOperationException("Suit grip protection carried across a confirmed weapon change.");
            var swarm = new WeaponSupport(3, new Vector3(-.255f,.04f,-.49f), SupportStyle.Foregrip, true);
            var front = rifle with { X=rifle.X+swarm.Offset.X, Y=rifle.Y+swarm.Offset.Y, Z=rifle.Z+swarm.Offset.Z };
            RifleSupportGrip guided = default;
            guided.Update(release,rifle,front,swarm);
            guided.Update(squeeze,rifle,front,swarm,canInteract:true);
            var twist = rifle with { Qy=.5f, Qw=.8660254f };
            var steady = guided.Update(squeeze,twist,front,swarm).Value;
            var moved = guided.Update(squeeze,twist,front with { X=front.X+.17f },swarm).Value;
            if(!guided.IsSupporting || MathF.Abs(steady.Qy)>.001f || MathF.Abs(moved.Qy)<.05f)
                throw new InvalidOperationException("Swarmer front-hand steering failed.");
            if(guided.Update(release,twist,front,swarm).Value.Qy!=twist.Qy || guided.IsSupporting)
                throw new InvalidOperationException("Rear hand aim did not resume.");
            guided.Update(squeeze,twist,away,swarm,canInteract:true);
            if(!guided.IsInteracting) throw new InvalidOperationException("Swarmer release away from handle blocked.");
            Console.WriteLine("Swarmer steering, wrist isolation, and release passed.");
            Console.WriteLine("Rifle grips, wide movement, pistol braces, suit selector tracking gaps, release grace, weapon swaps, and Interact passed.");
        }
    }
}
