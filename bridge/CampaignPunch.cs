using System.Numerics;

internal static unsafe partial class Program
{
    private struct CampaignPunch
    {
        private Vector3 previous;
        private long previousTime;
        private bool extended;

        public bool Update(Pose? head, Pose? hand, bool closed, long now)
        {
            if (!closed || head is not Pose hmd || hand is not Pose controller)
            {
                this = default;
                return false;
            }

            var position = new Vector3(controller.X - hmd.X, controller.Y - hmd.Y, controller.Z - hmd.Z);
            var facing = new Quaternion(hmd.Qx, hmd.Qy, hmd.Qz, hmd.Qw);
            Vector3 forward = Vector3.Transform(-Vector3.UnitZ, facing);
            long elapsed = now - previousTime;
            Vector3 motion = position - previous;
            previousTime = now;
            previous = position;
            if (elapsed is < 5 or > 65) return false;

            Vector3 velocity = motion * (1000f / elapsed);
            float ahead = Vector3.Dot(velocity, forward);
            if (ahead < -0.45f) extended = false;
            if (extended || ahead < 1.55f || Vector3.Dot(position, forward) < 0.18f) return false;
            float speed = velocity.Length();
            if (speed > 7f || ahead < 0.60f * speed) return false;
            extended = true;
            return true;
        }
    }
}
