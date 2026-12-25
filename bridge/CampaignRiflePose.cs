using System.IO.MemoryMappedFiles;
using System.Numerics;

internal static unsafe partial class Program
{
    private static uint PackFingerInputs(float? index, float? thumb)
    {
        static uint Encode(float? value) => value is float amount && float.IsFinite(amount)
            ? 0x100u | (uint)MathF.Round(Math.Clamp(amount, 0f, 1f) * 255f) : 0u;
        return Encode(index) | (Encode(thumb) << 9);
    }

    private readonly record struct ScopeMount(Vector3 Offset, float Diameter, uint Kind, Vector3 ReflexTarget = default,float ViewScale = 1);
    private readonly record struct WeaponMenuMounts(Vector3 Sight, Vector3 Barrel, Vector3 Underbarrel, Vector3 Selector, Vector3 Magazine);

    private readonly record struct MenuHandPose(Vector3[] Joints, Pose PointingRay)
    {
        public const int JointCount = RenderedMenuHand.JointCount;
        public Vector3 IndexTip => Joints[8];
        public Vector3 PinkyPad => Joints[18];
    }

    private sealed class RiflePosePublisher : IDisposable
    {
        private const int HandsOnly = 32;
        private const int ShowFullBodyFlag = 1 << 24;
        private const int MarineArmsFlag = 1 << 25;
        private const int MenuPointingFlag = 1 << 26;
        private const int LeftSaluteFlag = 1 << 27;
        private const int ScarabReloadFlag = 1 << 28;
        private const int HoldingMagazineFlag = 1 << 29;
        private const int LeftPinchFlag = 1 << 30;
        private const int FreeRightHandFlag = 1 << 7;
        private const int ReleaseItemFlag = 1 << 31;
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-ArmsVehicle-Rifle-Scene21", 984);
        private readonly Mutex gate = new(false, @"Local\Crysis2-ArmsVehicle-RifleLock-Scene21");
        private readonly MemoryMappedViewAccessor view;
        private bool active;
        private WeaponSupport? lastSupport;
        private long lastSupportTick;
        private readonly float[] menuHandReadout = new float[(MenuHandPose.JointCount + 2) * 3];
        private readonly Vector3[] menuHandJoints = new Vector3[MenuHandPose.JointCount];
        private long menuHandTick;
        private WeaponMenuMounts? menuMounts;
        private long menuMountTick;
        private ScarabReloadMount? reloadMount;
        private long reloadMountTick;

        public RiflePosePublisher() => view = map.CreateViewAccessor();

        public ScarabReloadMount? ReadScarabReloadMount(long now)
        {
            try
            {
                if (gate.WaitOne(0))
                {
                    try
                    {
                        reloadMountTick = view.ReadInt64(648);
                        uint item = view.ReadUInt32(656), ammo = view.ReadUInt32(636);
                        Vector3 socket = new(view.ReadSingle(624), view.ReadSingle(628), view.ReadSingle(632));
                        if (item != view.ReadUInt32(568) || !(socket.LengthSquared() is > 0.0001f and < 0.64f))
                            socket = new(0, -0.04f, -0.15f);
                        long boltTick = view.ReadInt64(864);
                        Vector3 bolt = new(view.ReadSingle(876), view.ReadSingle(880), view.ReadSingle(884));
                        Vector3? boltOffset = item == view.ReadUInt32(872) && boltTick > 0 &&
                            Math.Max(now, Environment.TickCount64) - boltTick < 160 &&
                            bolt.LengthSquared() is > 0.0001f and < 0.64f ? bolt : null;
                        long drawTick = view.ReadInt64(560);
                        // Last word of the existing 952-byte sample. Only accept the
                        // object's own draw. Older renderers leave the word zero.
                        uint visual = item != 0 && item == view.ReadUInt32(568) && drawTick > 0
                            ? view.ReadUInt32(948) : 0;
                        float? progress = (visual & 2) != 0 && drawTick == boltTick && boltOffset.HasValue &&
                            (visual >> 2) <= 1000 ? (visual >> 2) * .001f : null;
                        // The unused first visual slot now contains the renderer's
                        // local grip fit. Require its owner, tag and a recent sample.
                        Vector3? palmOffset = null;
                        long fitTick = view.ReadInt64(680);
                        if (view.ReadUInt32(688) == 0x54494647u && view.ReadUInt32(676) == item &&
                            fitTick > 0 && fitTick <= now + 16 && now - fitTick < 150)
                        {
                            Vector3 v = new(view.ReadSingle(664), view.ReadSingle(668), view.ReadSingle(672));
                            if (v.X is > .012f and < .085f && v.LengthSquared() < .0121f) palmOffset = v;
                        }
                        DockShape? shape = null;
                        if (item != 0 && item == view.ReadUInt32(900) && item == view.ReadUInt32(568) &&
                            drawTick > 0 && Math.Max(now, Environment.TickCount64) - drawTick < 125)
                        {
                            var half = new Vector3(view.ReadSingle(904), view.ReadSingle(908), view.ReadSingle(912));
                            var center = new Vector3(view.ReadSingle(916), view.ReadSingle(920), view.ReadSingle(924));
                            var orientation = new Quaternion(view.ReadSingle(928), view.ReadSingle(932),
                                view.ReadSingle(936), view.ReadSingle(940));
                            if (half.X > 0 && half.Y > 0 && half.Z > 0 && half.LengthSquared() < 0.25f &&
                                center.LengthSquared() < 6.25f && orientation.LengthSquared() is > 0.98f and < 1.02f)
                                shape = new(item, drawTick, half, center, Quaternion.Normalize(orientation));
                        }
                        int capacity = (int)((ammo >> 20) & 127), loaded = (int)((ammo >> 10) & 1023), reserve = (int)(ammo & 1023);
                        reloadMount = item != 0 && capacity is >= 5 and <= 100 && loaded <= capacity + 1
                            ? new(item, socket, capacity, loaded, reserve, (ammo & (1u << 30)) != 0,
                                (ammo & (1u << 31)) != 0, boltOffset, (ammo & (1u << 29)) != 0, shape, view.ReadUInt32(896),
                                boltOffset.HasValue ? view.ReadUInt32(944) : 0u, boltTick,
                                (visual & 1) != 0, drawTick, progress, palmOffset) : null;
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (AbandonedMutexException) { gate.ReleaseMutex(); reloadMount = null; }
            now = Math.Max(now, Environment.TickCount64);
            return reloadMountTick > 0 && now >= reloadMountTick && now - reloadMountTick < 125 ? reloadMount : null;
        }

        public WeaponMenuMounts? ReadWeaponMenuMounts(long now)
        {
            try
            {
                if (gate.WaitOne(0))
                {
                    try
                    {
                        menuMountTick = view.ReadInt64(560);
                        Vector3 ReadPoint(int at) => new(view.ReadSingle(at), view.ReadSingle(at + 4), view.ReadSingle(at + 8));
                        Vector3 sight = ReadPoint(576), barrel = ReadPoint(588), lower = ReadPoint(600), selector = ReadPoint(612), magazine = ReadPoint(624);
                        menuMounts = view.ReadUInt32(568) != 0 && sight.LengthSquared() < 2 && barrel.LengthSquared() < 2 &&
                            lower.LengthSquared() < 2 && selector.LengthSquared() < 2 && magazine.LengthSquared() < 2
                            ? new(sight, barrel, lower, selector, magazine) : null;
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (AbandonedMutexException) { gate.ReleaseMutex(); menuMountTick = 0; }
            return menuMountTick > 0 && now >= menuMountTick && now - menuMountTick < 200 ? menuMounts : null;
        }

        public void WriteScopeViewRequest(bool requested, long now) =>
            view.Write(260, requested ? ((uint)now << 1) | 1u : 0u);

        public MenuHandPose? ReadMenuHand(Pose grip, long now)
        {
            try
            {
                if (gate.WaitOne(0))
                {
                    try
                    {
                        long sample = view.ReadInt64(272);
                        if (sample != menuHandTick)
                        {
                            view.ReadArray(280, menuHandReadout, 0, menuHandReadout.Length);
                            menuHandTick = sample;
                        }
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (AbandonedMutexException) { gate.ReleaseMutex(); menuHandTick = 0; }
            if (menuHandTick <= 0 || menuHandTick > now || now - menuHandTick > 160) return null;
            var q = new Quaternion(grip.Qx, grip.Qy, grip.Qz, grip.Qw);
            if (!(q.LengthSquared() is >= 0.5f and <= 1.5f)) return null;
            q = Quaternion.Normalize(q);
            var palm = new Vector3(grip.X, grip.Y, grip.Z);

            Vector3 ReadVector(int index)
            {
                int start = index * 3;
                // CryEngine +Y forward, +Z up to OpenXR -Z forward, +Y up.
                return new Vector3(menuHandReadout[start], menuHandReadout[start + 2], -menuHandReadout[start + 1]);
            }
            for (int i = 0; i < menuHandJoints.Length; i++)
            {
                Vector3 offset = ReadVector(i);
                if (!(offset.LengthSquared() < 0.0625f)) return null;
                menuHandJoints[i] = palm + Vector3.Transform(offset, q);
            }
            Vector3 origin = ReadVector(MenuHandPose.JointCount);
            Vector3 direction = ReadVector(MenuHandPose.JointCount + 1);
            if (!(origin.LengthSquared() is > 0.0001f and < 0.0625f) ||
                !(direction.LengthSquared() is >= 0.95f and <= 1.05f)) return null;
            direction = Vector3.Normalize(Vector3.Transform(direction, q));
            float alignment = Vector3.Dot(-Vector3.UnitZ, direction);
            Quaternion rotation = alignment < -0.99999f
                ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI)
                : Quaternion.Normalize(new Quaternion(Vector3.Cross(-Vector3.UnitZ, direction), 1 + alignment));
            var tip = palm + Vector3.Transform(origin, q);
            return new MenuHandPose(menuHandJoints, new Pose { X = tip.X, Y = tip.Y, Z = tip.Z,
                Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W });
        }

        public ScopeMount? ReadScopeMount(long now)
        {
            try { if (!gate.WaitOne(0)) return null; }
            catch (AbandonedMutexException) { gate.ReleaseMutex(); return null; }
            try
            {
                long tick = view.ReadInt64(232);
                if (tick <= 0 || tick > now || now - tick > 125) return null;
                Vector3 offset = new(view.ReadSingle(240), view.ReadSingle(244), view.ReadSingle(248));
                float diameter = view.ReadSingle(252);
                uint kind = view.ReadUInt32(256);
                return kind is 1 or 2 or 3 && offset.LengthSquared() <= 0.25f && diameter is >= 0.018f and <= 0.06f
                    ? new ScopeMount(offset, diameter, kind, kind == 3
                        ? new Vector3(view.ReadSingle(968), view.ReadSingle(972), view.ReadSingle(976)) : default, kind==3 ? view.ReadSingle(980) : 1f) : null;
            }
            finally { gate.ReleaseMutex(); }
        }

        public WeaponSupport? ReadSupport(long now)
        {
            try { if (!gate.WaitOne(0)) return SupportIsFresh(lastSupportTick, now) ? lastSupport : null; }
            catch (AbandonedMutexException) { gate.ReleaseMutex(); lastSupport = null; return null; }
            try
            {
                long tick = view.ReadInt64(120);
                uint item = view.ReadUInt32(168);
                var offset = new Vector3(view.ReadSingle(172), view.ReadSingle(176), view.ReadSingle(180));
                var style = (SupportStyle)view.ReadUInt32(188);
                lastSupportTick = tick;
                return lastSupport = SupportIsFresh(tick, now) && item != 0 &&
                    style is SupportStyle.Foregrip or SupportStyle.Pistol &&
                    offset.LengthSquared() is >= 0.0036f and <= 0.64f ? new WeaponSupport(item, offset, style, GuidedSwarm(now)) : null;
            }
            finally { gate.ReleaseMutex(); }
        }

        private static bool SupportIsFresh(long tick, long now) => tick > 0 && tick <= now && now - tick <= 250;

        public Vector2 ReadHeadContact(long now)
        {
            long sample = view.ReadInt64(208);
            long tick = sample >> 16;
            if (tick <= 0 || tick > now || now - tick > 120) return Vector2.Zero;
            var inward = new Vector2(unchecked((sbyte)sample), unchecked((sbyte)(sample >> 8)));
            return inward.LengthSquared() > 1 ? Vector2.Normalize(inward) : Vector2.Zero;
        }

        public bool ReadSequencePose(long now)
        {
            uint sample = view.ReadUInt32(228);
            uint age = unchecked((uint)now - (sample >> 1)) & 0x7FFFFFFFu;
            return (sample & 1) != 0 && age <= 180;
        }

        public NativeStance? ReadStance(long now)
        {
            uint sample = view.ReadUInt32(140);
            uint age = unchecked((uint)now - (sample >> 16)) & 0xFFFF;
            int mode = (int)(sample & 3);
            float eyeMeters = ((sample >> 2) & 0xFFF) / 1000f;
            return age <= 160 && mode is 1 or 2 && eyeMeters is >= 0.25f and <= 2.25f
                ? new NativeStance(eyeMeters, mode == 2) : null;
        }

        public readonly SceneGrips Scenery=new();
        public uint SceneContact(long now)
        {
            ulong sample=view.ReadUInt64(960);
            return unchecked((uint)now-(uint)(sample>>32))<=100 ? (uint)sample:0;
        }

        public uint ReadHeldGrab(long now)
        {
            ulong sample = view.ReadUInt64(264);
            return unchecked((uint)now - (uint)(sample >> 32)) <= 150 ? (uint)sample : 0;
        }

        public VehicleSeat ReadVehicleSeat(long now) => ReadVehicleSeatSample(now) ?? VehicleSeat.OnFoot;

        public VehicleSeat? ReadVehicleSeatSample(long now)
        {
            long sample = view.ReadInt64(200);
            long tick = sample >> 3;
            return tick > 0 && tick <= now && now - tick <= 160 ? (VehicleSeat)(sample & 7) : null;
        }

        public bool GuidedSwarm(long now)
        {
            uint tick = view.ReadUInt32(956);
            return tick != 0 && unchecked((uint)now - tick) <= 120;
        }
        public bool ReadUnarmed(long now) => ReadStanceFlag(now, 0x4000);
        public bool ReadGrenadesAvailable(long now) => ReadStanceFlag(now, 0x8000);
        public uint ReadBeltGrenadeCount() => view.ReadUInt32(860);

        private bool ReadStanceFlag(long now, uint flag)
        {
            uint sample = view.ReadUInt32(140);
            uint age = unchecked((uint)now - (sample >> 16)) & 0xFFFF;
            return age <= 160 && (sample & flag) != 0;
        }

        public NativeBodyPose? ReadBody(long now)
        {
            try { if (!gate.WaitOne(0)) return null; }
            catch (AbandonedMutexException) { gate.ReleaseMutex(); return null; }
            try
            {
                long tick = view.ReadInt64(144);
                if (tick <= 0 || tick > now || now - tick > 150) return null;
                System.Numerics.Vector3 position = new(view.ReadSingle(152), view.ReadSingle(156), view.ReadSingle(160));
                float yaw = view.ReadSingle(164);
                return float.IsFinite(position.LengthSquared()) && MathF.Abs(yaw) <= MathF.PI
                    ? new NativeBodyPose(tick, position, yaw) : null;
            }
            finally { gate.ReleaseMutex(); }
        }

        public void Write(float[] matrix, float[] hands = null, uint supportingItem = 0, float rightSqueeze = 0, float leftSqueeze = 0,
            int armReachCm = 0, System.Numerics.Vector3? headOffset = null, int characterSize = 0, bool inspection = false,
            bool holdingGrenade = false, float? roomTurnCameraYaw = null, bool showFullBody = false, bool marineArms = false,
            uint rightFingers = 0, uint leftFingers = 0, int standingEyeCm = 0, bool menuPointing = false, bool leftSalute = false,
            bool scarabManualReload = false, ScarabReloadCommand reload = default,
            float[] inventoryTransforms = null, uint inventoryMask = 0, uint droppedItem = 0,
            float boltProgress = 0, uint boltGripItem = 0, bool leftPinch = false, uint heldItem = 0,
            bool freeRightHand = false, uint releaseItem = 0)
        {
            bool hasSample = matrix != null || hands != null || inventoryMask != 0;
            if (!hasSample && !active) return;
            try { if (!gate.WaitOne(0)) return; }
            catch (AbandonedMutexException) { }
            try
            {
                if (hasSample)
                {
                    if (matrix != null) view.WriteArray(8, matrix, 0, 12);
                    int reach = Math.Clamp(armReachCm, 0, 95) << 8;
                    int bodyScale = Math.Clamp(characterSize, 0, VrFitProfile.MaxCharacterSize) << 16;
                    int flags = (inspection ? 8 : 0) | (matrix == null ? HandsOnly : 0) | (hands == null ? 0 :
                        bodyScale | reach | (armReachCm > 0 ? 16 : 0) | 1);
                    if (matrix != null && hands != null && !inspection)
                    {
                        if (freeRightHand && supportingItem != 0) flags |= FreeRightHandFlag;
                        else if (releaseItem != 0 && supportingItem == 0)
                        {
                            flags |= ReleaseItemFlag;
                            supportingItem = releaseItem;
                        }
                    }
                    if (holdingGrenade && hands != null) flags |= 64;
                    if (showFullBody && hands != null) flags |= ShowFullBodyFlag;
                    if (marineArms && hands != null) flags |= MarineArmsFlag;
                    if (menuPointing && hands != null) flags |= MenuPointingFlag;
                    if (leftSalute && hands != null) flags |= LeftSaluteFlag;
                    if (scarabManualReload) flags |= ScarabReloadFlag;
                    if (leftPinch && hands != null && scarabManualReload && boltGripItem != 0) flags |= LeftPinchFlag;
                    if (hands != null && (inventoryMask & 4u) != 0) flags |= HoldingMagazineFlag;
                    if (hands != null && headOffset is System.Numerics.Vector3 head)
                    {
                        flags |= 4;
                        view.Write(128, head.X);
                        view.Write(132, head.Y);
                        view.Write(136, head.Z);
                    }
                    view.Write(952, hands!=null && !inspection?Scenery.Request:0u);
                    view.Write(56, flags);
                    uint right = (uint)MathF.Round(Math.Clamp(rightSqueeze, 0, 1) * 65535);
                    uint left = (uint)MathF.Round(Math.Clamp(leftSqueeze, 0, 1) * 65535);
                    view.Write(60, right | (left << 16));
                    if (hands != null) view.WriteArray(64, hands, 0, 14);
                    view.Write(184, hands != null ? supportingItem : 0u);
                    view.Write(192, roomTurnCameraYaw.GetValueOrDefault());
                    view.Write(196, roomTurnCameraYaw.HasValue ? 1u : 0u);
                    view.Write(216, hands != null ? rightFingers : 0u);
                    view.Write(220, hands != null ? leftFingers : 0u);
                    view.Write(224, hands != null && standingEyeCm is >= 85 and <= 235 ? standingEyeCm : 0);
                    view.Write(640, scarabManualReload ? reload.Item : 0u);
                    view.Write(644, scarabManualReload ? reload.Value : 0u);
                    view.Write(888, scarabManualReload ? boltProgress : 0f);
                    view.Write(892, scarabManualReload ? boltGripItem : 0u);
                    // Slot zero's first seven words are written by the native glove solver.
                    // Publish the owner of this exact visual sample with the gesture.
                    view.Write(692, (inventoryMask & 4u) != 0 ? heldItem : 0u);
                    view.Write(660, inventoryMask);
                    if (inventoryMask != 0)
                    {
                        // Leave slot zero intact.
                        view.WriteArray(712, inventoryTransforms, 12, 36);
                        view.Write(856, droppedItem);
                    }
                }
                view.Write(0, hasSample ? Environment.TickCount64 : 0L);
                active = hasSample;
            }
            finally { gate.ReleaseMutex(); }
        }

        public void Dispose()
        {
            Write(null);
            view.Dispose();
            gate.Dispose();
            map.Dispose();
        }
    }
}

