using System.Text.Json;

internal static unsafe partial class Program
{
    private sealed record VrFitProfile(bool Seated = false, int StandingEyeCm = 0, int StandingTrimCm = VrFitProfile.DefaultStandingTrimCm,
        int SeatedTrimCm = 0, int ArmReachCm = 0, int CharacterSizeTrim = 0, bool ShowFullBody = false,
        bool RoomScaleWalking = true, bool PhysicalCrouchEnabled = true,
        int AutoSprintDelayMs = VrFitProfile.DefaultSprintDelayMs, int RenderScalePercent = 100,
        bool ControllerRelativeMovement = false, bool StickTurning = true,
        bool ScriptedCinema = false, bool VehicleCinema = false,
        int WeaponPitchTrim = 0, int WeaponYawTrim = 0, bool SuitUsesRightHand = false,
        bool WristHudEnabled = true, int WristHudOpacity = 90, int WristSize = 100, int CuffDistance=83,int CuffAround=0,int CuffPitch=0,int CuffBank=0,int CuffTurn=0,int CuffLift=4, int MenuScale = 100, int MenuDistanceCm = 148,
        bool InteractionPrompts = true, bool SceneSharpening = true, bool DepthOfField = false,
        int TurnMode = 0, int SnapTurnAngle = 30, int TurnSensitivity = 100, int Vignette = 0, bool FrameTiming = false,
        bool RightStickMovement = false, int ControllerSmoothing = 0, int Haptics = 0,
        VrButtonBindings? ButtonBindings = null, int SuitSelectorRaiseCm = 0, bool ScarabManualReload = false,
        bool StereoSmaaEnabled = false, bool KeyboardUse = false,
        int AntiAliasing = 0, int NgxPreset = 0, int Sharpness = 100,
        bool DxTessellation = true, bool PomEnabled = true, bool SsdoEnabled = true, bool IndependentHands = false)
    {
        // The SDK's standing stance has a 1.65 m viewOffset.
        private const int GameEyeCm = 165;
        public const int DefaultStandingTrimCm = 16;
        public const int TrimLimitCm = 30;
        public const int MinCharacterSize = 72, MaxCharacterSize = 116;
        public const int DefaultSprintDelayMs = 1250;
        public const int MinRenderScale = 70, MaxRenderScale = 130;
        public const int MaxSuitSelectorRaiseCm = 20;
        [System.Text.Json.Serialization.JsonIgnore]
        public VrButtonBindings Controls => ButtonBindings ?? VrButtonBindings.Default;
        public (int Width, int Height) RenderSize(bool packedStereo)
        {
            int scale = Math.Clamp(RenderScalePercent, MinRenderScale, MaxRenderScale);
            int width = 2 * ((1120 * scale + 100) / 200);
            int height = 2 * ((1260 * scale + 100) / 200);
            return (packedStereo ? 2 * width : width, height);
        }
        [System.Text.Json.Serialization.JsonIgnore]
        public int AutomaticCharacterSize => Math.Clamp((int)MathF.Round(100f * (StandingEyeCm == 0 ? GameEyeCm : StandingEyeCm) / GameEyeCm),
                MinCharacterSize, MaxCharacterSize);
        [System.Text.Json.Serialization.JsonIgnore]
        public int CharacterSize => Math.Clamp(AutomaticCharacterSize + CharacterSizeTrim, MinCharacterSize, MaxCharacterSize);
        [System.Text.Json.Serialization.JsonIgnore]
        public int ScaledArmReachCm => ArmReachCm == 0 ? 0 :
            Math.Clamp((int)MathF.Round((float)ArmReachCm * CharacterSize / AutomaticCharacterSize), 30, 95);
        public VrFitProfile AdjustCharacterSize(int change) => this with
        {
            CharacterSizeTrim = Math.Clamp(CharacterSize + change, MinCharacterSize, MaxCharacterSize) - AutomaticCharacterSize
        };
        public VrFitProfile AdjustHeight(int change) => Seated
            ? this with { SeatedTrimCm = Math.Clamp(SeatedTrimCm + change, -TrimLimitCm, TrimLimitCm) }
            : this with { StandingTrimCm = Math.Clamp(StandingTrimCm + change, -TrimLimitCm, TrimLimitCm) };
        [System.Text.Json.Serialization.JsonIgnore]
        public int TrimCm => Seated ? SeatedTrimCm : StandingTrimCm;
        [System.Text.Json.Serialization.JsonIgnore]
        public int OffsetCm => Math.Clamp((!Seated && StandingEyeCm != 0 ? StandingEyeCm - GameEyeCm : 0) + TrimCm, -45, 45);
        public VrFitProfile ResetView(float eyeMeters) =>
            !Seated && eyeMeters is >= 0.85f and <= 2.35f
                ? this with { StandingEyeCm = (int)MathF.Round(eyeMeters * 100) } : this;

        public static VrFitProfile Load(string path)
        {
            try
            {
                var profile = JsonSerializer.Deserialize<VrFitProfile>(File.ReadAllText(path));
                if (profile != null && (profile.StandingEyeCm is 0 or (>= 85 and <= 235)) &&
                    Math.Abs((long)profile.StandingTrimCm) <= TrimLimitCm &&
                    Math.Abs((long)profile.SeatedTrimCm) <= TrimLimitCm && profile.ArmReachCm is 0 or (>= 30 and <= 95) &&
                    Math.Abs((long)profile.CharacterSizeTrim) <= MaxCharacterSize - MinCharacterSize)
                {
                    int mode = profile.AntiAliasing is >= 1 and <= 6 ? profile.AntiAliasing :
                        profile.StereoSmaaEnabled ? 1 : 0;
                    return profile with
                    {
                        AntiAliasing = mode, StereoSmaaEnabled = mode == 1,
                        NgxPreset = profile.NgxPreset is >= 10 and <= 13 ? profile.NgxPreset : 0,
                        Sharpness = Math.Clamp(profile.Sharpness, 0, 100),
                        AutoSprintDelayMs = profile.AutoSprintDelayMs is 0 or (>= 500 and <= 3000)
                            ? profile.AutoSprintDelayMs : DefaultSprintDelayMs,
                        RenderScalePercent = profile.RenderScalePercent is >= MinRenderScale and <= MaxRenderScale
                            ? profile.RenderScalePercent : 100,
                        WeaponPitchTrim = Math.Clamp(profile.WeaponPitchTrim,-30,30),
                        WeaponYawTrim = Math.Clamp(profile.WeaponYawTrim,-20,20),
                        WristSize = Math.Clamp(profile.WristSize,50,160), WristHudOpacity = Math.Clamp(profile.WristHudOpacity,15,100),
                        CuffDistance=Math.Clamp(profile.CuffDistance,20,190),CuffAround=Math.Clamp(profile.CuffAround,-100,100),
                        CuffPitch=Math.Clamp(profile.CuffPitch,-60,60),CuffBank=Math.Clamp(profile.CuffBank,-60,60),
                        CuffTurn=Math.Clamp(profile.CuffTurn,-180,180),CuffLift=Math.Clamp(profile.CuffLift,0,35),
                        MenuScale = Math.Clamp(profile.MenuScale,80,130),
                        MenuDistanceCm = Math.Clamp(profile.MenuDistanceCm,90,200),
                        SuitSelectorRaiseCm = Math.Clamp(profile.SuitSelectorRaiseCm, 0, MaxSuitSelectorRaiseCm),
                        TurnMode = Math.Clamp(profile.TurnMode,0,2),
                        SnapTurnAngle = profile.SnapTurnAngle is 15 or 30 or 45 or 60 or 90 ? profile.SnapTurnAngle : 30,
                        TurnSensitivity = Math.Clamp(profile.TurnSensitivity,50,150),
                        Vignette = Math.Clamp(profile.Vignette,0,3),
                        ControllerSmoothing = Math.Clamp(profile.ControllerSmoothing,0,2),
                        Haptics = Math.Clamp(profile.Haptics,0,100),
                        ButtonBindings = profile.ButtonBindings is { } buttons && buttons.IsValid() ? buttons : null
                    };
                }
            }
            catch (FileNotFoundException) { return new(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                Console.Error.WriteLine($"Could not read VR settings: {error.Message}");
                return new();
            }
            Console.Error.WriteLine("Invalid VR settings. Using defaults.");
            return new();
        }

        public void Save(string path)
        {
            string pending = $"{path}.{Environment.ProcessId}.tmp";
            try
            {
                File.WriteAllText(pending, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(pending, path, true);
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
    }
}


