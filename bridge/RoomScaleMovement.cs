using System.Numerics;

internal static unsafe partial class Program
{
    private readonly record struct NativeBodyPose(long Tick, Vector3 Position, float Yaw);

    private sealed class RoomScaleMovement
    {
        private readonly GameProjection projection;
        private NativeBodyPose? previous;
        private bool walking, turning;
        private long followWalkUntil, followTurnUntil;
        private Vector2 requestedWalk;
        public Vector2 InwardContact { get; set; }

        private static Vector2 RemoveInwardMotion(Vector2 motion, Vector2 inward) =>
            motion - inward * MathF.Max(0, Vector2.Dot(motion, inward));

        public bool Enabled { get; set; }
        public bool SuspendRequests { get; set; }
        public bool FollowWalking { get; set; } = true;
        public bool FollowHeadYaw { get; set; } = true;
        public float HeadYaw { get; private set; } = float.NaN;
        public float NativeYaw { get; private set; } = float.NaN;
        public float CompensatedYaw { get; private set; }
        public float RequestedTurn { get; private set; }
        public RoomScaleMovement(GameProjection projection) => this.projection = projection;

        public void Reconcile(NativeBodyPose? body, long now)
        {
            CompensatedYaw = 0;
            NativeYaw = body?.Yaw ?? float.NaN;
            if (!Enabled)
            {
                Reset();
                return;
            }
            if (body is not NativeBodyPose current)
            {
                if (previous is NativeBodyPose old && now - old.Tick > 150) Reset();
                return;
            }
            if (previous is not NativeBodyPose prior || current.Tick - prior.Tick > 150)
            {
                Reset();
                previous = current;
                return;
            }
            if (current.Tick <= prior.Tick) return;
            previous = current;

            Vector3 delta = current.Position - prior.Position;
            float turn = WrapAngle(current.Yaw - prior.Yaw);
            if (delta.LengthSquared() > 0.22f * 0.22f || MathF.Abs(turn) > 0.55f)
            {
                followWalkUntil = followTurnUntil = 0;
                walking = turning = false;
                return;
            }
            float cos = MathF.Cos(prior.Yaw), sin = MathF.Sin(prior.Yaw);
            Vector2 consumed = Vector2.Zero;
            if (now <= followWalkUntil && requestedWalk.LengthSquared() > 0.0001f)
            {
                var actual = new Vector2(delta.X * cos - delta.Y * sin, delta.X * sin + delta.Y * cos);
                Vector2 direction = Vector2.Normalize(requestedWalk);
                consumed = direction * MathF.Max(0, Vector2.Dot(actual, direction));
            }
            CompensatedYaw = now <= followTurnUntil ? turn : 0;
            projection.ConsumeBodyMotion(consumed, CompensatedYaw);
        }

        public (Vector2 Walk, float Turn) Request(Pose? head, bool sticksReady,
            bool manualWalk, bool manualTurn, long now, Pose? guide = null)
        {
            HeadYaw = float.NaN;
            RequestedTurn = 0;
            if (Enabled && SuspendRequests)
            {
                walking = turning = false;
                // Consume game motion already requested before crouch. Do not request another step or turn.
                if (manualWalk || !FollowWalking) followWalkUntil = 0;
                if (manualTurn) followTurnUntil = 0;
                return default;
            }
            if (!Enabled || !sticksReady || head is not Pose tracked || previous is not NativeBodyPose body || now - body.Tick > 150 ||
                !projection.TryGetRoomMotion(tracked, out Vector2 offset, out float yaw))
            {
                walking = turning = false;
                followWalkUntil = followTurnUntil = 0;
                return default;
            }

            HeadYaw = yaw;
            // The original Swarmer follows body aim. Compensate its turn like a physical turn,
            // but keep walking and headset position derived from the actual head.
            float desired = 0;
            bool guided = guide is Pose sight && projection.TryGetRoomMotion(sight, out _, out desired);
            if (guided) yaw = desired;
            float distance = offset.Length();
            bool hadWalk = walking, hadTurn = turning;
            walking = FollowWalking && !manualWalk && distance > (walking ? 0.085f : 0.18f);
            turning = !manualTurn && (guided ? MathF.Abs(yaw) > (turning ? .035f : .07f)
                : FollowHeadYaw && MathF.Abs(yaw) > (turning ? .44f : .82f));
            if (manualWalk || !FollowWalking) followWalkUntil = 0;
            if (manualTurn) followTurnUntil = 0;
            Vector2 walk = walking ? offset * (Math.Clamp(distance * 1.5f, 0.25f, 0.55f) / distance) : Vector2.Zero;
            walk = RemoveInwardMotion(walk, InwardContact);
            if (walking && walk.LengthSquared() >= 0.005f)
            {
                requestedWalk = walk;
                followWalkUntil = now + 160;
                if (!hadWalk) Console.WriteLine("Room-scale step requested.");
            }
            else if (InwardContact != Vector2.Zero)
            {
                requestedWalk = Vector2.Zero;
                followWalkUntil = 0;
                walk = Vector2.Zero;
            }
            if (turning) followTurnUntil = now + 160;
            if (turning && !hadTurn) Console.WriteLine("Room-scale body turn requested.");
            float turn = turning ? MathF.CopySign(Math.Clamp(MathF.Abs(yaw) * (guided ? 2.5f : 1.15f), guided ? .55f : .40f, 1f), yaw) : 0;
            RequestedTurn = turn;
            return (walk, turn);
        }

        public float? CameraYawForPose(long now) =>
            Enabled && followTurnUntil > 0 && now <= followTurnUntil &&
                previous is NativeBodyPose sample && now - sample.Tick <= 75 ? sample.Yaw : null;

        private void Reset()
        {
            previous = null;
            requestedWalk = Vector2.Zero;
            walking = turning = false;
            followWalkUntil = followTurnUntil = 0;
        }

        public static void CheckWallContact()
        {
            Vector2 wall = Vector2.UnitY;
            if (RemoveInwardMotion(Vector2.UnitY, wall) != Vector2.Zero ||
                RemoveInwardMotion(new Vector2(0.25f, 0.5f), wall) != new Vector2(0.25f, 0) ||
                RemoveInwardMotion(-Vector2.UnitY, wall) != -Vector2.UnitY)
                throw new InvalidOperationException("Room-scale walking did not preserve sideways movement at contact.");

            var crouching = new RoomScaleMovement(null)
            {
                Enabled = true, SuspendRequests = true,
                walking = true, turning = true, followWalkUntil = 1160, followTurnUntil = 1160
            };
            if (crouching.Request(null, true, false, false, 1000) != (Vector2.Zero, 0f) ||
                crouching.walking || crouching.turning || crouching.followWalkUntil != 1160 || crouching.followTurnUntil != 1160)
                throw new InvalidOperationException("Crouch did not retain compensation for pending room-scale movement.");
            crouching.Request(null, true, true, true, 1030);
            if (crouching.followWalkUntil != 0 || crouching.followTurnUntil != 0)
                throw new InvalidOperationException("Manual crouch movement retained automatic compensation.");
        }

        private static float WrapAngle(float radians) => MathF.Atan2(MathF.Sin(radians), MathF.Cos(radians));
    }
}
