using System.Numerics;

internal static unsafe partial class Program
{
    // The menu hides the avatar. Wait for fresh input after gameplay returns,
    // then show the hand briefly before releasing anything. Never replay a click.
    private enum CarryStep { Wait, Keep, Show, Release, Cancel }
    private struct PauseCarry
    {
        private long firstPoll, firstVisible, missingSince;

        // The game can hide its object IDs before the menu update arrives.
        // Keep ownership for two HUD polls, without showing a stale pose.
        public bool WaitForMenu(bool missing, long now)
        {
            if (!missing) { missingSince = 0; return false; }
            if (missingSince == 0) missingSince = now;
            return now >= missingSince && now - missingSince < 160;
        }

        private int visibleSamples;
        public bool Pending { get; private set; }
        public bool Showing => Pending && visibleSamples != 0;

        public void Suspend() => this = new PauseCarry { Pending = true };

        public CarryStep Poll(bool ready, bool pressed, long now)
        {
            if (firstPoll == 0) firstPoll = now;
            if (now < firstPoll || (now - firstPoll > 1200 && (!ready || !Showing)))
            {
                this = default;
                return CarryStep.Cancel;
            }
            if (!ready)
            {
                firstVisible = 0;
                visibleSamples = 0;
                return CarryStep.Wait;
            }
            if (!pressed)
            {
                if (visibleSamples++ == 0) firstVisible = now;
                if (visibleSamples < 3 || now - firstVisible < 120) return CarryStep.Show;
            }
            this = default;
            return pressed ? CarryStep.Keep : CarryStep.Release;
        }
    }

    private partial struct ScarabReload
    {
        public bool PendingResume => resume.Pending;
        public bool ShowingRelease => resume.Showing;

        public void PauseHand(bool preserve)
        {
            ejectedAt = 0;
            if (!preserve || phase is not (Phase.InHand or Phase.Removed) || Command != default)
            {
                ResetGrip(OwnsGrip);
                return;
            }
            if (!resume.Pending) Console.WriteLine($"VR pause saved held item={item} kind={phase}.");
            resume.Suspend();
            HeldMagazine = null;
            // Old contact samples are relative to the pose before the menu opened.
            guide = default;
            closestContact = null;
        }

        private void ResumeHand(ScarabReloadMount? mount, bool available, bool active, bool pressed,
            Vector3? hand, Quaternion? wrist, bool renderable, long now)
        {
            if (!available || (mount is ScarabReloadMount current &&
                (current.Item != item || (phase == Phase.Removed && !current.MagazineOut))))
            {
                ResetGrip(!active || pressed);
                return;
            }
            var action = resume.Poll(renderable && active && mount.HasValue && hand.HasValue &&
                wrist.HasValue, pressed, now);
            if (action == CarryStep.Wait) return;
            if (action == CarryStep.Cancel)
            {
                ResetGrip(!active || pressed);
                return;
            }
            // No input events or geometric crossings on the first live sample.
            lastTrackedAt = lastHeldSample = now;
            lastPropPosition = hand.Value;
            if (action == CarryStep.Release)
            {
                var pose = HoldMagazineInPalm(hand.Value, wrist.Value, mount.Value.Nova, PalmOffset);
                ejectedAt = now;
                ejectedFrom = pose.Position;
                releaseRotation = pose.Rotation;
                ejectionSpeed = default;
                DroppedItem = item;
                Console.WriteLine($"VR resume visible release item={item} tick={now}.");
                ResetGrip(false);
                return;
            }
            HeldMagazine = hand.Value;
            if (action == CarryStep.Keep) Console.WriteLine($"VR resume retained item={item} tick={now}.");
        }

        public Pose? DropVisual(long now, Quaternion heading)
        {
            if (DroppedMagazine(now) is not DroppedMagazinePose drop) return null;
            var q = (releaseRotation ?? heading) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, drop.Roll);
            return new Pose { X=drop.Position.X, Y=drop.Position.Y, Z=drop.Position.Z,
                Qx=q.X, Qy=q.Y, Qz=q.Z, Qw=q.W };
        }
    }

    private static void VerifyPauseCarry(ScarabReloadMount sample)
    {
        var wrist = Quaternion.CreateFromYawPitchRoll(.42f,.18f,-.34f);
        Vector3 palm = new(-.2f, .95f, -.33f);
        Vector3 restored = palm + new Vector3(.11f, .06f, -.08f);
        var fit = new Vector3(.04f, -.027f, -.019f);
        var start = sample with { PalmOffset = fit, PropContact = true, VisualTick = 101 };
        var empty = start with { MagazineOut=true, PropContact=false, Reserve=100 };
        void Step(ref ScarabReload hand, ScarabReloadMount? item, long t, bool pressed, Vector3? pose,
            bool active=true, bool draw=true) =>
            hand.Update(item,true,active,pressed,pose,Vector3.One,Vector3.Zero,t,
                wrist:wrist,weapon:Quaternion.Identity,allowPropGrab:true,renderable:draw);
        ScarabReload MakeHand(bool removed)
        {
            ScarabReload hand = default;
            Step(ref hand,start,98,false,palm);
            if (removed)
            {
                Step(ref hand,start,104,true,palm);
                Step(ref hand,start,155,true,palm-Vector3.UnitY*.06f);
                Step(ref hand,empty,180,true,palm);
            }
            else
            {
                hand.Update(start,true,true,true,palm,palm,Vector3.Zero,104);
            }
            if (!hand.HoldingMagazine || hand.HeldMagazine != palm)
                throw new InvalidOperationException("Test item was not in the hand.");
            hand.PauseHand(true);
            hand.PauseHand(true);
            if (!hand.PendingResume || hand.HeldMagazine.HasValue || hand.Command != default)
                throw new InvalidOperationException("Paused visual or action leaked into the menu.");
            return hand;
        }

        foreach (bool removed in new[] { false, true })
        {
            var item = removed ? empty : start;
            var keep = MakeHand(removed);
            Step(ref keep,null,80810,false,null,false);
            Step(ref keep,item,81010,false,null,false);
            if (!keep.PendingResume || keep.DropVisual(81010,wrist).HasValue)
                throw new InvalidOperationException("Missing pose was interpreted as release.");
            Step(ref keep,item,81110,true,restored);
            if (keep.PendingResume || keep.HeldMagazine != restored || keep.PalmOffset != fit ||
                keep.Command != default || keep.Guiding)
                throw new InvalidOperationException("Pause did not restore the same grip.");
            // Object metadata disappears just before the next pause is reported.
            Step(ref keep,null,81131,true,restored);
            Step(ref keep,null,81211,true,restored);
            keep.PauseHand(true);
            Step(ref keep,item,84500,true,palm);
            if (keep.HeldMagazine != palm || !keep.HoldingMagazine || keep.Command != default)
                throw new InvalidOperationException("Second pause lost the held item.");
            Step(ref keep,null,84510,true,palm);
            Step(ref keep,null,84685,true,palm);
            if (keep.HoldingMagazine) throw new InvalidOperationException("Expired item ownership survived.");
            var release = MakeHand(removed);
            Step(ref release,item,10001,false,restored,draw:false);
            Step(ref release,item,10251,false,restored);
            Step(ref release,item,10351,false,restored);
            if (!release.ShowingRelease || release.HeldMagazine != restored || release.DropVisual(10351,wrist).HasValue)
                throw new InvalidOperationException("Release skipped the initial visible frames.");
            Step(ref release,item,10390,false,restored);
            var held = HoldMagazineInPalm(restored,wrist,false,fit);
            if (release.OwnsGrip || release.HeldMagazine.HasValue || release.Command != default ||
                release.DropVisual(10390,Quaternion.Identity) is not Pose first ||
                Vector3.Distance(ReloadPosition(first),held.Position) > .0001f ||
                Math.Abs(Quaternion.Dot(held.Rotation,new(first.Qx,first.Qy,first.Qz,first.Qw))) < .999f ||
                release.DropVisual(10520,wrist) is not Pose next || next.Y >= first.Y)
                throw new InvalidOperationException("Release lost the rendered hand pose.");
            Step(ref release,item,10400,false,restored);
            if (release.DropVisual(11000,wrist).HasValue || release.HoldingMagazine)
                throw new InvalidOperationException("Release effect was not one-shot.");
            var other = MakeHand(removed);
            Step(ref other,item with { Item = 303 },6000,true,restored);
            if (other.PendingResume || other.HoldingMagazine || other.DropVisual(6000,wrist).HasValue)
                throw new InvalidOperationException("Carried visual survived an owner change.");
            var lost = MakeHand(removed);
            Step(ref lost,null,7000,false,null,false);
            Step(ref lost,null,8300,false,null,false);
            if (lost.PendingResume || lost.HoldingMagazine) throw new InvalidOperationException("Carry timeout failed.");
            var load = MakeHand(removed);
            load.PauseHand(false);
            Step(ref load,item,6040,true,restored);
            if (load.HoldingMagazine || load.HeldMagazine.HasValue)
                throw new InvalidOperationException("A previous level's held item reappeared.");
        }

        PauseCarry late = default;
        late.Suspend();
        if (late.Poll(false, false, 101) != CarryStep.Wait ||
            late.Poll(true, false, 1250) != CarryStep.Show ||
            late.Poll(true, false, 1290) != CarryStep.Show ||
            late.Poll(true, false, 1390) != CarryStep.Release || late.Pending)
            throw new InvalidOperationException("Late tracking recovery truncated a visible release.");

        GrabGripRelease world = default;
        world.Update(52,true,true,false,100);
        world.Update(0,true,true,false,125);
        world.PauseHand(true);
        if (world.Update(0,false,false,false,9100)!=0 || world.Update(52,true,false,false,9170)!=0 ||
            world.Update(52,true,false,false,9210)!=0 || world.Update(52,true,false,false,9300)==0 ||
            world.Update(52,true,false,false,9460)!=0)
            throw new InvalidOperationException("World prop release must appear once after resume.");
        world.Update(52,true,true,false,9600);
        world.PauseHand(true);
        if (world.Update(52,true,true,false,20000)!=0 || world.PendingResume ||
            world.Update(52,true,false,false,20080)==0)
            throw new InvalidOperationException("World prop was not retained while squeezed.");
        var eyes = new Pose { Qw=1 };
        Pose belt = new() { Qw=1, X=-.27f, Y=-.66f, Z=.03f };
        foreach (bool down in new[]{true,false})
        {
            CampaignLeftGrip visual = default;
            ButtonState up = new(){Active=1};
            var squeeze = up with { Pressed=1 };
            visual.Update(up,eyes,belt,true,false,100);
            visual.Update(squeeze,eyes,belt,true,false,120);
            visual.PauseHand(true);
            foreach (long t in new long[]{5050,5090,5210})
                visual.Update(down?squeeze:up,eyes,belt,true,false,t);
            if (visual.HoldingGrenade!=down || visual.Buttons(5211)!=0)
                throw new InvalidOperationException("Resume queued a belt action.");
        }
        Console.WriteLine("Pause carry passed for held, released, interrupted, stale, world, and belt visuals.");
    }
}