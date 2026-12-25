using System.Numerics;

internal static unsafe partial class Program
{
    // All positions here are metres in the same local tracking space.
    // The normal pose is based at the primary controller, even when the
    // secondary hand changes the item's orientation.
    private struct HandCarry
    {
        public const float Reach = 0.10f;
        private const int EaseMs = 90;
        private uint owner;
        private bool pressed, requireOpen;
        private long previous, releasedAt, easeStart;
        private Vector3 localPoint;
        private Quaternion localRotation;
        private Pose easeFrom;
        public bool LeftOnly { get; private set; }
        public uint DropItem => releasedAt != 0 ? owner : 0;
        public float? ReturnDistance { get; private set; }
        public bool Caught { get; private set; }
        public bool Missed { get; private set; }

        private static bool Valid(Pose p) =>
            float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) &&
            new Quaternion(p.Qx,p.Qy,p.Qz,p.Qw).LengthSquared() is >= .98f and <= 1.02f;

        private static Vector3 Point(Pose p) => new(p.X,p.Y,p.Z);
        private static Quaternion Rotation(Pose p) =>
            Quaternion.Normalize(new Quaternion(p.Qx,p.Qy,p.Qz,p.Qw));

        private static Pose Place(Pose p, Vector3 pos, Quaternion q) =>
            p with { X=pos.X, Y=pos.Y, Z=pos.Z, Qx=q.X, Qy=q.Y, Qz=q.Z, Qw=q.W };

        private Pose Follow(Pose hand, Pose model)
        {
            var q = Rotation(hand);
            return Place(model,Point(hand) + Vector3.Transform(localPoint,q),Quaternion.Normalize(q*localRotation));
        }

        private Pose Ease(long now, Pose target)
        {
            if (easeStart == 0) return target;
            float t = Math.Clamp((now-easeStart)/(float)EaseMs,0,1);
            if (t >= 1) { easeStart=0; return target; }
            t = t*t*(3-2*t);
            return Place(target,Vector3.Lerp(Point(easeFrom),Point(target),t),
                Quaternion.Slerp(Rotation(easeFrom),Rotation(target),t));
        }

        public Pose? Update(long now, uint item, uint attached, bool live, bool leftDown, bool rightDown,
            Pose? left, Pose? current)
        {
            if (!live || item == 0 || left is not Pose hand || current is not Pose model ||
                !Valid(hand) || !Valid(model) || (owner != 0 && (item != owner || now < previous || now - previous > 110)))
            {
                bool blocked = requireOpen || owner != 0 || rightDown;
                this = default;
                requireOpen = blocked;
                return current;
            }
            previous = now;
            Caught = Missed = false;
            ReturnDistance = null;
            // A missed squeeze cannot turn into a catch by crossing into range.
            bool newSqueeze = rightDown && !requireOpen;
            if (!rightDown) requireOpen = false;

            if (releasedAt != 0)
            {
                if (leftDown || now - releasedAt > 100) this = default;
                else return easeFrom;
                return current;
            }
            if (LeftOnly)
            {
                Pose carried = Follow(hand,model);
                if (newSqueeze)
                {
                    float distance = Vector3.Distance(Point(carried),Point(model));
                    ReturnDistance = distance;
                    Caught = distance <= Reach;
                    Missed = !Caught;
                    requireOpen = Missed;
                }
                if (Caught)
                {
                    // Preserve the displayed pose on this frame, even if the other
                    // hand opens simultaneously. Follow the new owner over a few frames.
                    easeStart = now;
                    easeFrom = carried;
                    LeftOnly = false;
                }
                else if (!leftDown)
                {
                    // Only a confirmed catch can prevent the last owner's drop.
                    releasedAt = now;
                    easeFrom = carried;
                    LeftOnly = false;
                    return carried;
                }
                else if (attached == item) return carried;
            }
            if (!leftDown)
            {
                var result = Ease(now,model);
                pressed = false;
                if (easeStart == 0) owner = 0;
                return result;
            }
            if (item != attached)
            {
                bool blocked = requireOpen || (owner != 0 && rightDown);
                this = default;
                requireOpen = blocked;
                return current;
            }
            owner = item;
            if (rightDown && !requireOpen)
            {
                Pose visible = Ease(now,model);
                var inverse = Quaternion.Conjugate(Rotation(hand));
                localPoint = Vector3.Transform(Point(visible) - Point(hand), inverse);
                localRotation = Quaternion.Normalize(inverse * Rotation(visible));
                pressed = true;
                return visible;
            }
            if (!pressed) return Ease(now,model);
            easeStart = 0;
            LeftOnly = true;
            return Follow(hand,model);
        }
    }

    private static void CheckHandCarry()
    {
        static void Expect(bool ok,string label)
        {
            if (!ok) throw new InvalidOperationException("Hand transfer: " + label);
        }
        Pose l = new() { X = -.3f, Qw = 1 }, model = new() { X = .1f, Qw = 1 };
        var state = new HandCarry();
        state.Update(1,1,1,true,true,false,l,model);
        state.Update(10,1,0,true,false,false,l,model);
        Expect(!state.LeftOnly && state.DropItem == 0, "ordinary hold");
        state.Update(20,1,0,true,true,true,l,model);
        state.Update(30,1,1,true,true,false,l,model);
        Expect(!state.LeftOnly,"unrelated squeeze");
        state.Update(40,1,1,true,true,true,l,model);
        Pose carried = state.Update(50,1,1,true,true,false,l with { X = -.25f }, model with {X=.6f}).Value;
        Expect(state.LeftOnly && Math.Abs(carried.X - .15f)<1e-5f, "follow left only");
        var leftOnly = state;
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ,MathF.PI/2);
        var turn = state.Update(55,1,1,true,true,false,l with {Qz=q.Z,Qw=q.W},model).Value;
        Expect(Math.Abs(turn.X+.3f)<1e-5f && Math.Abs(turn.Y-.4f)<1e-5f, "rotation");
        state.Update(60,1,1,true,true,true,l,model);
        state.Update(70,1,0,true,false,true,l,model);
        Expect(!state.LeftOnly && state.DropItem==0, "return right");
        state=leftOnly;
        state.Update(60,1,0,true,false,false,l,model);
        Expect(state.DropItem==1 && !state.LeftOnly, "normal release");
        state.Update(70,2,0,true,false,false,l,model);
        Expect(state.DropItem==0,"next item protected");
        state=leftOnly;
        state.Update(60,1,0,true,false,false,l,model);
        state.Update(140,1,0,true,false,false,l,model);
        state.Update(175,1,0,true,false,false,l,model);
        Expect(state.DropItem==0,"bounded request");
        for(int i=0;i<7;i++)
        {
            state=leftOnly;
            state.Update(i==1 ? 400 : 60,i==2 ? 2u : 1u,0,i!=0,i==6,i==3,
                i==4 ? null : l, i==5 ? model with {X=float.NaN} : model);
            Expect(!state.LeftOnly && state.DropItem==0,"invalid sample, prompt, recatch or stale state " + i);
            state.Update(420,1,0,true,false,false,l,model);
            Expect(state.DropItem==0,"no delayed drop " + i);
        }
        state=leftOnly;
        var far=model with { X=.5f };
        var at=state.Update(60,1,1,true,true,true,l,far).Value;
        Expect(state.LeftOnly && state.Missed && Math.Abs(state.ReturnDistance.Value-.4f)<.0001f &&
            Math.Abs(at.X-.1f)<.0001f && state.DropItem==0, "reject distant squeeze");
        state.Update(70,1,1,true,true,true,l,model);
        Expect(state.LeftOnly && !state.Missed && !state.Caught, "held squeeze remains rejected");
        state.Update(80,1,1,true,true,false,l,model);
        var nearby=model with {X=.175f};
        var start=state.Update(90,1,1,true,true,true,l,nearby).Value;
        Expect(!state.LeftOnly && state.Caught && Math.Abs(start.X-.1f)<.0001f,"near return without snap");
        var mid=state.Update(135,1,0,true,false,true,l,nearby).Value;
        var end=state.Update(180,1,0,true,false,true,l,nearby).Value;
        Expect(Math.Abs(mid.X-.1375f)<.0001f && end.Equals(nearby) && state.DropItem==0,"return blend");
        state=leftOnly;
        var swung=l with { X=-.18f, Qz=q.Z, Qw=q.W };
        var turned=state.Update(60,1,1,true,true,true,swung,model).Value;
        Expect(state.Missed && state.LeftOnly && Math.Abs(turned.X+.18f)<.001f && Math.Abs(turned.Y-.4f)<.001f,
            "old point rejected after rotation and translation");
        state.Update(70,1,1,true,true,false,swung,turned);
        state.Update(80,1,0,true,false,true,swung,turned);
        Expect(state.Caught && !state.LeftOnly && state.DropItem==0,"moving target same-frame catch");
        state=leftOnly;
        state.Update(60,1,0,true,false,true,l,far);
        Expect(state.Missed && state.DropItem==1,"far simultaneous squeeze cannot cancel drop");
        state.Update(70,1,0,true,false,true,l,model);
        Expect(state.DropItem==1 && !state.Caught,"drop request survives missed button");
        state=leftOnly;
        state.Update(60,1,1,true,true,true,l,far);
        state.Update(70,1,0,true,false,true,l,model);
        Expect(!state.Caught && state.DropItem==1,"no catch on held miss during release");
        state=leftOnly;
        state.Update(60,1,1,false,true,true,null,far);
        state.Update(70,1,1,true,true,true,l,model);
        state.Update(80,1,1,true,true,false,l,model);
        Expect(!state.LeftOnly && state.DropItem==0,"no synthetic press after invalid input");
        state.Update(90,1,1,true,true,true,l,model);
        state.Update(100,1,0,true,false,false,l,model);
        Expect(!state.LeftOnly && state.DropItem==0,"simultaneous release while supported");
        for(int i=0;i<360;i++)
        {
            var rot=Quaternion.CreateFromYawPitchRoll(i*.019f,i*.009f,i*.013f);
            var target=l with { X=.07f, Y=.3f, Z=-.25f, Qx=rot.X, Qy=rot.Y, Qz=rot.Z, Qw=rot.W };
            var xyz=new Vector3(target.X,target.Y,target.Z)+Vector3.Transform(new Vector3(.4f,0,0),rot);
            foreach(float offset in new[]{.099f,.101f})
            {
                state=leftOnly;
                var hand=model with {X=xyz.X+offset,Y=xyz.Y,Z=xyz.Z};
                state.Update(70,1,1,true,true,true,target,hand);
                Expect(state.Caught==(offset<.1f) && state.Missed==state.LeftOnly,"swept contact boundary");
            }
        }
        Console.WriteLine("Hand return checks passed including 720 rotated contact tests.");
        Console.WriteLine("Hand transfer checks passed.");
    }
}
