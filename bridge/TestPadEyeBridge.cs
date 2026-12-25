using System.IO.MemoryMappedFiles;
using System.Numerics;

internal static unsafe partial class Program
{
    private sealed class TestPadEyeBridge : IDisposable
    {
        public const string MapName = @"Local\Crysis2-CombinedQA-Eyes-v3";
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(MapName, 152);
        private readonly Mutex mutex = new(false, @"Local\Crysis2-CombinedQA-EyesLock-v1");
        private readonly MemoryMappedViewAccessor view;
        private readonly float[] packet = new float[32];
        private readonly EventWaitHandle frameRequest;
        private Vector3 origin;
        private Quaternion neutral;
        private bool calibrated;
        public float EyeHeightOffset { get; set; }
        public float StanceLift { get; set; }
        public bool VehicleCamera { get; set; }
        public Vector2 MovementHeading { get; private set; } = Vector2.UnitY;
        public Quaternion? BodyHeading => calibrated ? neutral : null;
        public long Key { get; private set; }
        public float? RoomTurnCameraYaw { get; set; }

        public TestPadEyeBridge(bool paced = false)
        {
            view = map.CreateViewAccessor();
            if (paced)
                frameRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Crysis2VR-RenderRequest-v1");
        }

        public bool Publish(Pose head, EyeView* eyes)
        {
            var position = new Vector3(head.X, head.Y, head.Z);
            var orientation = new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
            if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(orientation.LengthSquared()) ||
                orientation.LengthSquared() < 0.5f) return false;
            if (!calibrated && !Recenter(head)) return false;
            Quaternion inverse = Quaternion.Conjugate(neutral);
            var relativeForward = Vector3.Transform(-Vector3.UnitZ, inverse * Quaternion.Normalize(orientation));
            var heading = new Vector2(relativeForward.X, -relativeForward.Z);
            if (heading.LengthSquared() >= 0.01f)
                MovementHeading = Vector2.Normalize(heading);
            Vector3 headOffset = HeadOffset(position, inverse);
            if (!float.IsFinite(headOffset.LengthSquared())) return false;
            for (int eye = 0; eye < 2; eye++)
            {
                EyeView data = eyes[eye];
                Pose pose = data.Pose;
                var eyeOffset = new Vector3(pose.X, pose.Y, pose.Z) - position;
                if (!(eyeOffset.LengthSquared() <= 0.01f)) return false;
                var delta = headOffset + Vector3.Transform(eyeOffset, inverse);
                var rotation = inverse * new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
                if (!float.IsFinite(rotation.LengthSquared()) ||
                    rotation.LengthSquared() < 0.5f) return false;
                int i = eye * 16;
                WriteCryTransform(delta, Quaternion.Normalize(rotation), packet.AsSpan(i, 12));
                packet[i + 12] = data.Left; packet[i + 13] = data.Right;
                packet[i + 14] = data.Down; packet[i + 15] = data.Up;
            }
            Key = System.Diagnostics.Stopwatch.GetTimestamp();
            if (DeferForHands && frameRequest != null) { pending=true; return true; }
            return CommitEyes();
        }
        public bool DeferForHands;
        private bool pending;
        public void FlushEyes(){
            if (!pending) return;
            pending=false;
            CommitEyes();
        }
        private bool CommitEyes(){
            try { if (!mutex.WaitOne(0)) return false; }
            catch (AbandonedMutexException) { }
            try
            {
                view.WriteArray(16, packet, 0, packet.Length);
                view.Write(144, RoomTurnCameraYaw.GetValueOrDefault());
                view.Write(148, RoomTurnCameraYaw.HasValue ? 1u : 0u);
                
                view.Write(8, Key);
                view.Write(0, Environment.TickCount64);
            }
            finally { mutex.ReleaseMutex(); }
            frameRequest?.Set();
            return true;
        }

        public bool Recenter(Pose head)
        {
            Vector3 position = new(head.X, head.Y, head.Z);
            Quaternion orientation = new(head.Qx, head.Qy, head.Qz, head.Qw);
            if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(orientation.LengthSquared()) ||
                orientation.LengthSquared() < 0.5f) return false;
            // Keep the world level even if the headset is tilted at calibration.
            var forward = Vector3.Transform(-Vector3.UnitZ, Quaternion.Normalize(orientation));
            if (forward.X * forward.X + forward.Z * forward.Z < 0.000001f) return false;
            origin = position;
            RoomTurnCameraYaw = null;
            neutral = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-forward.X, -forward.Z));
            calibrated = true;
            return true;
        }

        public Vector3? ArmHeadOffset(Pose head)
        {
            if (!calibrated) return null;
            var offset = HeadOffset(new Vector3(head.X, head.Y, head.Z), Quaternion.Conjugate(neutral));
            return float.IsFinite(offset.LengthSquared()) ? new Vector3(offset.X, -offset.Z, offset.Y) : null;
        }

        public bool TryGetRoomMotion(Pose head, out Vector2 offset, out float yaw)
        {
            offset = default;
            yaw = 0;
            if (!calibrated) return false;
            Quaternion inverse = Quaternion.Conjugate(neutral);
            Vector3 delta = Vector3.Transform(new Vector3(head.X, origin.Y, head.Z) - origin, inverse);
            Vector3 forward = Vector3.Transform(-Vector3.UnitZ, inverse * new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw));
            if (!(delta.LengthSquared() <= 4) || !(forward.X * forward.X + forward.Z * forward.Z >= 0.05f)) return false;
            offset = new Vector2(delta.X, -delta.Z);
            yaw = MathF.Atan2(forward.X, -forward.Z);
            return true;
        }

        public void ConsumeBodyMotion(Vector2 translation, float yaw)
        {
            if (!calibrated) return;
            origin += Vector3.Transform(new Vector3(translation.X, 0, -translation.Y), neutral);
            if (yaw != 0)
                neutral = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw) * neutral);
        }

        public bool TryRifleTransform(Pose head, Pose hand, Span<float> matrix)
        {
            if (!TryRelativeHand(head, hand, out Vector3 position, out Quaternion rotation)) return false;
            WriteCryTransform(position, rotation, matrix);
            return true;
        }

        public bool TryHandPose(Pose head, Pose hand, Span<float> data)
        {
            if (!TryRelativeHand(head, hand, out Vector3 pos, out Quaternion rot)) return false;
            data[0] = rot.X; data[1] = -rot.Z; data[2] = rot.Y; data[3] = rot.W;
            data[4] = pos.X; data[5] = -pos.Z; data[6] = pos.Y;
            return true;
        }

        private bool TryRelativeHand(Pose head, Pose hand, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            if (!calibrated) return false;
            Quaternion inverse = Quaternion.Conjugate(neutral);
            Vector3 headPosition = new(head.X, head.Y, head.Z);
            Vector3 handOffset = new Vector3(hand.X, hand.Y, hand.Z) - headPosition;
            if (!(handOffset.LengthSquared() <= 1.44f)) return false;
            position = HeadOffset(headPosition, inverse) + Vector3.Transform(handOffset, inverse);
            if (!(position.LengthSquared() <= 3.24f)) return false;
            rotation = inverse * new Quaternion(hand.Qx, hand.Qy, hand.Qz, hand.Qw);
            if (!(rotation.LengthSquared() is >= 0.5f and <= 1.5f)) return false;
            rotation = Quaternion.Normalize(rotation);
            return true;
        }

        private Vector3 HeadOffset(Vector3 position, Quaternion inverse)
        {
            Vector3 offset = Vector3.Transform(position - origin, inverse);
            float distance = new Vector2(offset.X, offset.Z).Length();
            const float maximum = 0.55f;
            if (distance > maximum)
            {
                float ratio = maximum / distance;
                offset.X *= ratio;
                offset.Z *= ratio;
            }
            offset.Y = Math.Clamp(offset.Y, -0.9f, maximum) + (VehicleCamera ? 0 : EyeHeightOffset + StanceLift);
            return offset;
        }

        private static void WriteCryTransform(Vector3 origin, Quaternion rotation, Span<float> matrix)
        {
            var m = Matrix4x4.CreateFromQuaternion(new(rotation.X, -rotation.Z, rotation.Y, rotation.W));
            matrix[0] = m.M11; matrix[1] = m.M21; matrix[2] = m.M31; matrix[3] = origin.X;
            matrix[4] = m.M12; matrix[5] = m.M22; matrix[6] = m.M32; matrix[7] = -origin.Z;
            matrix[8] = m.M13; matrix[9] = m.M23; matrix[10] = m.M33; matrix[11] = origin.Y;
        }

        public void Dispose()
        {
            frameRequest?.Dispose();
            view.Dispose();
            map.Dispose();
            mutex.Dispose();
        }
    }
}


