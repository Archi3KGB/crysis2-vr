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

    private readonly record struct ScopeMount(Vector3 Offset, float Diameter, uint Kind);

    private sealed class RiflePosePublisher : IDisposable
    {
        private const int HandsOnly = 32;
        private const int ShowFullBodyFlag = 1 << 24;
        private const int MarineArmsFlag = 1 << 25;
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-ArmsVehicle-Rifle-v4", 264);
        private readonly Mutex gate = new(false, @"Local\Crysis2-ArmsVehicle-RifleLock-v4");
        private readonly MemoryMappedViewAccessor view;
        private bool active;
        private WeaponSupport? lastSupport;
        private long lastSupportTick;

        public RiflePosePublisher() => view = map.CreateViewAccessor();

        public void WriteScopeViewRequest(bool requested, long now) =>
            view.Write(260, requested ? ((uint)now << 1) | 1u : 0u);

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
                    ? new ScopeMount(offset, diameter, kind) : null;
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
                    offset.LengthSquared() is >= 0.0036f and <= 0.64f ? new WeaponSupport(item, offset, style) : null;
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

        public VehicleSeat ReadVehicleSeat(long now) => ReadVehicleSeatSample(now) ?? VehicleSeat.OnFoot;

        public VehicleSeat? ReadVehicleSeatSample(long now)
        {
            long sample = view.ReadInt64(200);
            long tick = sample >> 3;
            return tick > 0 && tick <= now && now - tick <= 160 ? (VehicleSeat)(sample & 7) : null;
        }

        public bool ReadUnarmed(long now) => ReadStanceFlag(now, 0x4000);
        public bool ReadGrenadesAvailable(long now) => ReadStanceFlag(now, 0x8000);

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
            uint rightFingers = 0, uint leftFingers = 0, int standingEyeCm = 0)
        {
            bool hasSample = matrix != null || hands != null;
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
                    if (holdingGrenade && hands != null) flags |= 64;
                    if (showFullBody && hands != null) flags |= ShowFullBodyFlag;
                    if (marineArms && hands != null) flags |= MarineArmsFlag;
                    if (hands != null && headOffset is System.Numerics.Vector3 head)
                    {
                        flags |= 4;
                        view.Write(128, head.X);
                        view.Write(132, head.Y);
                        view.Write(136, head.Z);
                    }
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
