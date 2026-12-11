internal static unsafe partial class Program
{
    private readonly record struct NativeStance(float EyeMeters, bool Toggle);

    private sealed class PhysicalCrouch
    {
        private const uint CrouchButton = 0x2000;
        private const float StandingEye = 1.65f, CrouchedBoundary = 1.34f;
        private float standingFloor;
        private bool squatting, controlsStance;
        private long loweredAt = -1, lastFloor, pulseUntil, nextPulse;
        private NativeStance? game;
        private bool canControl;
        public bool IsSquatting => squatting;
        public bool CanSprint => !squatting && game is NativeStance { EyeMeters: >= CrouchedBoundary };

        public float CameraLift => controlsStance && game is NativeStance stance
            ? Math.Clamp(StandingEye - stance.EyeMeters, 0, 0.65f) : 0;

        public void Update(VrFitProfile fit, float floorEye, NativeStance? stance, bool canControl, long now)
        {
            game = stance;
            this.canControl = canControl && stance.HasValue;
            if (fit.Seated || !fit.PhysicalCrouchEnabled)
            {
                squatting = false;
                loweredAt = -1;
                standingFloor = 0;
                return;
            }
            if (!canControl) return;
            if (floorEye is not (>= 0.4f and <= 2.35f))
            {
                if (now - lastFloor > 250) { squatting = false; loweredAt = -1; }
                return;
            }
            lastFloor = now;
            if (fit.StandingEyeCm > 0) standingFloor = fit.StandingEyeCm / 100f;
            else if (standingFloor == 0 && floorEye >= 0.85f) standingFloor = floorEye;
            if (standingFloor == 0) return;
            float drop = standingFloor - floorEye;
            if (drop < (squatting ? 0.22f : 0.33f))
            {
                loweredAt = -1;
                squatting = false;
            }
            else if (!squatting)
            {
                if (loweredAt < 0) loweredAt = now;
                if (now - loweredAt >= 120) squatting = true;
            }
        }

        public uint Apply(uint manual, long now)
        {
            if (!canControl || game is not NativeStance stance) return manual;
            bool gameCrouched = stance.EyeMeters < CrouchedBoundary;
            if (!controlsStance)
            {
                // A crouch entered by button or keyboard belongs to the player.
                if (!squatting || gameCrouched || (manual & CrouchButton) != 0) return manual;
                controlsStance = true;
                Console.WriteLine("Physical crouch engaged.");
            }
            if (!squatting && !gameCrouched && stance.EyeMeters >= 1.61f && now >= pulseUntil)
            {
                controlsStance = false;
                nextPulse = 0;
                Console.WriteLine("Physical crouch released.");
                return manual;
            }
            manual &= ~CrouchButton;
            if (!stance.Toggle) return squatting ? manual | CrouchButton : manual;
            if (now < pulseUntil) return manual | CrouchButton;
            if (squatting == gameCrouched || now < nextPulse) return manual;
            pulseUntil = now + 100;
            nextPulse = now + 650;
            return manual | CrouchButton;
        }
    }
}
