using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ActionSetCreate
    {
        public int Type;
        public nint Next;
        public fixed byte Name[64], LocalizedName[128];
        public uint Priority;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActionCreate
    {
        public int Type;
        public nint Next;
        public fixed byte Name[64];
        public int ActionType;
        public uint SubactionCount;
        public ulong* Subactions;
        public fixed byte LocalizedName[128];
    }

    [StructLayout(LayoutKind.Sequential)] private struct SuggestedBinding { public nint Action; public ulong Path; }
    [StructLayout(LayoutKind.Sequential)] private struct BindingProfile { public int Type; public nint Next; public ulong Profile; public uint Count; public SuggestedBinding* Bindings; }
    [StructLayout(LayoutKind.Sequential)] private struct AttachActionSets { public int Type; public nint Next; public uint Count; public nint* Sets; }
    [StructLayout(LayoutKind.Sequential)] private struct ActiveActionSet { public nint Set; public ulong Subaction; }
    [StructLayout(LayoutKind.Sequential)] private struct SyncActionSets { public int Type; public nint Next; public uint Count; public ActiveActionSet* Sets; }
    [StructLayout(LayoutKind.Sequential)] private struct ActionStateGet { public int Type; public nint Next, Action; public ulong Subaction; }
    [StructLayout(LayoutKind.Sequential)] private struct StickState { public int Type; public nint Next; public float X, Y; public uint Changed; public long Time; public uint Active; }
    [StructLayout(LayoutKind.Sequential)] private struct GripState
    {
        public int Type;
        public nint Next;
        public float Value;
        public uint Changed;
        public long Time;
        public uint Active;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ButtonState { public int Type; public nint Next; public uint Pressed, Changed; public long Time; public uint Active; }
    [StructLayout(LayoutKind.Sequential)] private struct PoseActionState { public int Type; public nint Next; public uint Active; }
    [StructLayout(LayoutKind.Sequential)] private struct ActionSpaceCreate { public int Type; public nint Next, Action; public ulong Subaction; public Pose Pose; }

    [DllImport("openxr_loader.dll")] private static extern int xrStringToPath(nint instance, [MarshalAs(UnmanagedType.LPStr)] string path, out ulong value);
    [DllImport("openxr_loader.dll")] private static extern int xrCreateActionSet(nint instance, ActionSetCreate* info, out nint actionSet);
    [DllImport("openxr_loader.dll")] private static extern int xrDestroyActionSet(nint actionSet);
    [DllImport("openxr_loader.dll")] private static extern int xrCreateAction(nint actionSet, ActionCreate* info, out nint action);
    [DllImport("openxr_loader.dll")] private static extern int xrSuggestInteractionProfileBindings(nint instance, BindingProfile* profile);
    [DllImport("openxr_loader.dll")] private static extern int xrAttachSessionActionSets(nint session, AttachActionSets* info);
    [DllImport("openxr_loader.dll")] private static extern int xrSyncActions(nint session, SyncActionSets* info);
    [DllImport("openxr_loader.dll")] private static extern int xrGetActionStateVector2f(nint session, ActionStateGet* info, StickState* state);
    [DllImport("openxr_loader.dll")] private static extern int xrGetActionStateFloat(nint session, ActionStateGet* info, GripState* state);
    [DllImport("openxr_loader.dll")] private static extern int xrGetActionStateBoolean(nint session, ActionStateGet* info, ButtonState* state);
    [DllImport("openxr_loader.dll")] private static extern int xrGetActionStatePose(nint session, ActionStateGet* info, PoseActionState* state);
    [DllImport("openxr_loader.dll")] private static extern int xrCreateActionSpace(nint session, ActionSpaceCreate* info, out nint space);

    private sealed class QuestStickPublisher : IDisposable
    {
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-CombinedQA-Movement-v5", 32);
        private readonly Mutex gate = new(false, @"Local\Crysis2-CombinedQA-MovementLock-v5");
        private readonly MemoryMappedViewAccessor view;

        public (float X, float Y, float Turn) LastPublishedStick { get; private set; }

        public QuestStickPublisher() => view = map.CreateViewAccessor();

        public void Write(float x, float y, float turn, uint buttons, bool active, float pitch = 0,
            VehicleSeat seat = VehicleSeat.OnFoot, bool vehicleMenu = false)
        {
            try { if (!gate.WaitOne(0)) return; }
            catch (AbandonedMutexException) { }
            try
            {
                view.Write(8, x);
                view.Write(12, y);
                view.Write(16, turn);
                view.Write(20, buttons);
                view.Write(24, pitch);
                view.Write(28, (uint)seat | (vehicleMenu ? 8u : 0u));
                view.Write(0, active ? Environment.TickCount64 : 0L);
                LastPublishedStick = active ? (x, y, turn) : default;
            }
            finally { gate.ReleaseMutex(); }
        }

        public void Dispose()
        {
            Write(0, 0, 0, 0, false);
            view.Dispose();
            gate.Dispose();
            map.Dispose();
        }
    }

    private struct GrabGripRelease
    {
        public const uint Throw = 0x200000;
        private uint held;
        private long pickupUntil, throwUntil;
        private bool armed;
        private PauseCarry resume;

        public void PauseHand(bool preserve)
        {
            if (preserve && held != 0 && armed) resume.Suspend();
            else this = default;
        }
        public bool PendingResume => resume.Pending;
        public bool ShowingRelease => resume.Showing;

        public uint Update(uint prop, bool active, bool squeezed, bool pickingUp, long now)
        {
            if (resume.Pending)
            {
                if (prop != 0 && prop != held) this = default;
                else
                {
                    var step = resume.Poll(active && prop == held, squeezed, now);
                    if (step is CarryStep.Wait or CarryStep.Show) return 0;
                    if (step == CarryStep.Cancel) { this = default; return 0; }
                }
            }
            if (resume.WaitForMenu(active && held != 0 && armed && prop == 0, now)) return 0;
            if (!active)
            {
                this = default;
                return 0;
            }
            if (prop == 0 && pickingUp && squeezed) pickupUntil = now + 1200;
            if (prop != held)
            {
                held = prop;
                armed = prop != 0 && now < pickupUntil;
                throwUntil = 0;
                if (prop != 0) pickupUntil = 0;
            }
            if (prop == 0) return 0;
            if (squeezed) armed = true;
            else if (armed)
            {
                armed = false;
                throwUntil = now + 120;
            }
            return now < throwUntil ? Throw : 0;
        }
    }

    private sealed partial class QuestMovement : IDisposable
    {
        private readonly nint instance, session;
        private readonly QuestStickPublisher publisher;
        private readonly CampaignUse useKey;
        private bool sequenceUseHeld;
        public (float X, float Y, float Turn) LastPublishedStick => publisher.LastPublishedStick;
        private nint actionSet, moveAction, turnAction, rightStickClickAction, recoveryMenuAction, gripAction, gripSpace, aimAction, aimSpace;
        private nint supportAction, supportSpace, suitThumbRestAction, cloakThumbRestAction, leftAimAction, leftAimSpace;
        private readonly nint[] indexTravel = new nint[2], indexTouch = new nint[2], thumbTouch = new nint[2];
        private readonly FingerInputFilter[] indexFilter = new FingerInputFilter[2], thumbFilter = new FingerInputFilter[2];
        private bool fingerBindings, fingerInputReported;
        private RifleSupportGrip support;
        private GrabGripRelease grabRelease;
        private SuitGesture suitGesture;
        private SuitPadShortcuts suitPads;
        private bool padsAllowed;
        // World motion uses the existing heading transform. Measure pulls relative to the headset.
private sealed class SwimStrokes
{
    private struct Arm
    {
        private float extent;
        private long peak, last;
        public bool Pull(float reach,long now)
        {
            if(peak==0 || reach>extent || now-peak>700){peak=now;extent=reach;return false;}
            if(extent-reach<.145f || now-peak<75 || now-last<300)return false;
            peak=0;last=now;return true;
        }
    }
    private Arm left,right;
    private long previous,lastPull;
    private int lastSide;
    private bool fast;
    public void Reset(){previous=lastPull=0;lastSide=0;fast=false;left=right=default;}
    public float Step(long now,float l,float r,out bool sprint)
    {
        if(now<previous || now-previous>160)Reset();
        previous=now;
        int side=(left.Pull(l,now)?1:0)|(right.Pull(r,now)?2:0);
        if(side!=0){
            long delta=now-lastPull;
            if(side==3 || (lastSide!=side && delta<=155)){
                fast=false;lastSide=3;lastPull=now;
            }else{
                fast=lastSide is 1 or 2 && lastSide!=side && delta<=850;
                lastSide=side;lastPull=now;
            }
        }
        float drive=lastPull==0?0:Math.Clamp((1050-(now-lastPull))/520f,0,1);
        sprint=fast && drive>.35f;
        return drive;
    }
}
private readonly SwimStrokes strokes=new();
public bool Swimming;
public int WaterDepth;
private float swimPitch;
private void SwimInput(long now,Pose? head,Vector2? heading,ref Vector2 relative,ref uint buttons)
{
    if(!Swimming || head is not Pose h || LeftGrip is not Pose l || RightGrip is not Pose r || !heading.HasValue){
        strokes.Reset();return;
    }
    var look=Vector3.Transform(-Vector3.UnitZ,new Quaternion(h.Qx,h.Qy,h.Qz,h.Qw));
    // Looking around with fixed hands must not count as a pull.
    float Reach(Pose p)=>new Vector3(p.X-h.X,p.Y-h.Y,p.Z-h.Z).Length();
    float force=strokes.Step(now,Reach(l),Reach(r),out bool fast);
    if(force<=0)return;
    float pitch=Math.Clamp(look.Y,-.96f,.96f);
    if(relative.LengthSquared()<.03f || relative.LengthSquared()<force*force)
    {
        relative=OrientMovement(new Vector2(0,force),heading.Value);
        swimPitch=MathF.Abs(pitch)<.15f || (pitch>0 && WaterDepth<=0) ? 0 : pitch;
        if(fast && force>.22f)buttons|=Sprint;
    }
}
        private ModuleClicks moduleClicks;
        private long moduleCloseGuard;
        private bool panelWasOpen; private long tutorialCloseStart, lessonPromptAt;
        private ButtonLatch noPadMode;
        public bool TouchSuitAvailable { get; private set; }
        public Quaternion? SuitPanelRotation => suitGesture.PanelRotation;
        public SuitChoice HighlightedSuitChoice => suitGesture.Choice;
        public long? SuitConfirmationElapsed(long now) => suitGesture.ConfirmationElapsed(now);
        public Pose? RightAim { get; private set; }
        public Pose? LeftMenuAim { get; private set; }
        public bool WeaponMenuClose { get; private set; }
        private MenuTriggerLatch weaponMenuCloseLatch;
        public Pose? RifleAim { get; private set; }
        public Pose? RightGrip { get; private set; }
        public Pose? LeftGrip { get; private set; }
        public Pose? VisualLeftGrip => scarabReload.GuidedGrip ?? support.AnchoredHand(RifleAim) ?? LeftGrip;
        public bool RetainingSuitGrip { get; private set; }
        private Pose? cachedSupportRight, cachedSupportAim;
        private long cachedSupportAt;
        public uint SupportedWeapon => support.Item;
        public float RightSqueeze { get; private set; }
        public float LeftSqueeze { get; private set; }
        public uint RightFingers { get; private set; }
        public uint LeftFingers { get; private set; }
        public bool HoldingGrenade => leftGesture.HoldingGrenade;
        public bool LeftSalute { get; private set; }
        private bool leftSqueezeHeld, rightSqueezeHeld;
        private HandCarry handCarry;
        public bool RightHandFree => handCarry.LeftOnly;
        public uint ReleaseItem => handCarry.DropItem;
        private int carryScene;
        private ScarabReload scarabReload;
        private ShoulderReference shoulderReference;
        private Pose? waistGrenade, heldMagazine;
        private Quaternion inventoryRotation = Quaternion.Identity;
        public ScarabReloadCommand ManualReloadCommand => scarabReload.Command;
        public float ManualBoltProgress => scarabReload.BoltProgress;
        public uint ManualBoltGripItem => scarabReload.BoltGripItem;
        public ScarabReloadMount? WristFeed {get; private set;}
        public bool ManualBoltPending { get; private set; }
        private bool pinchButtonDown;
        public bool IndexSlider { get; private set; }
        public bool LeftPinchPose => IndexSlider && scarabReload.PinchPose;

        public InventoryProps WorldInventoryProps(long now)
        {
            Pose? drop = scarabReload.DropVisual(now, inventoryRotation);
            return new(waistGrenade, heldMagazine, drop, scarabReload.DroppedItem, scarabReload.HeldItem);
        }

        private static Pose PlaceInventoryProp(Vector3 position, Quaternion rotation) => new()
        {
            X = position.X, Y = position.Y, Z = position.Z,
            Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W
        };
        private CampaignLeftGrip leftGesture;
        private CampaignVisionTrigger visionTrigger;
        private CampaignSalute salute;
        private long meleeUntil;
        private bool clickArmed, clickHeld;
        private uint clickRoute;
        private const uint FireMode = 0x0004; // Stock gamepad D-pad left.
        private CampaignPunch leftPunch, rightPunch;
        public ButtonState MenuTrigger { get; private set; }
        private bool zoomNeedsRelease = true;
        public bool NativeMenuBack { get; private set; }
        private ButtonLatch nativeAccept, nativeCancel;
        private PauseInput pauseInput;
        private bool nativeMoveArmed, nativeCancelHeld;
        private static readonly ButtonBinding NativeAccept = new("Menu select", "", 0x1000);
        private static readonly ButtonBinding NativeCancel = new("Menu back", "", 0x2000);
        private bool armed, reported, displaced, turnArmed, turnReported, turning, previousUpgradesOpen, previousUpgradePointer;
        private bool previousWeaponMenuOpen;
        private long modulesCloseUntil;

        public void RequestModulesClose(long now) => modulesCloseUntil = now + 100;
        private const float DeadZoneSquared = 0.16f * 0.16f;
        private const float StanceThreshold = 0.75f;
        private const uint WeaponMenu = 0x40000;
        private const uint Melee = 0x0080;
        private const uint Sprint = 0x0040;
        private const uint Crouch = 0x2000;
        private AutoSprint autoSprint;
        private LoweredWeaponSprint loweredWeaponSprint;
        private ManualSprint manualSprint;
        private VrButtonBindings previousGameplayControls = VrButtonBindings.Default;
        private SnapSteering snapSteering;
        private nint leftHaptic, rightHaptic;
        private bool previousFire;
        public bool WeaponZoomHeld => (previousButtons & Zoom) != 0;
        private Quaternion smoothedAim;
        private long aimSample;
        [StructLayout(LayoutKind.Sequential)] private struct HapticAction
        { public int Type; public nint Next, Action; public ulong Subaction; }
        [StructLayout(LayoutKind.Sequential)] private struct HapticVibration
        { public int Type; public nint Next; public long Duration; public float Frequency, Amplitude; }
        [DllImport("openxr_loader.dll")] private static extern int xrApplyHapticFeedback(nint session,
            in HapticAction action,in HapticVibration feedback);
        public bool SnapTurning => snapSteering.Turning;
        private bool cellHeld;
        public bool CellDesk;
        private long lastPanelAck;
        public void PanelFeedback(long ack,int side,long now,int strength){
            if(ack<=lastPanelAck || now-ack>300)return;
            lastPanelAck=ack;Vibrate(side==1?rightHaptic:leftHaptic,strength);
        }
        private const uint FreeLeftGrip = 0x100000;
        private const uint Interact = 0x4000, Zoom = 0x20000;
        // Default right-handed Crysis VR bindings. Values below target Crysis 2 native gamepad actions.
        private readonly record struct ButtonBinding(string Name, string Path, uint Tap, uint Hold = 0, int HoldMs = 0,
            uint UpgradesTap = 0, bool SeparateTaps = false);
        private const int RightStickActionIndex = 5; // Preserve OpenXR action names for the other bindings.
        private const int SuitClickIndex = 4, InteractButtonIndex = 6, RightGripButtonIndex = 5, ExplosivesButtonIndex = 1, PauseButtonIndex = 3;
        private const int VisorButtonIndex = 2, ZoomButtonIndex = 7, TriggerButtonIndex = 8;
        private static readonly ButtonBinding RifleItemButton = new("Switch weapon / hold for explosives", "/user/hand/right/input/b/click",
            0x8000, 0x0008, 350, UpgradesTap: 0x0020, SeparateTaps: true);
        private static readonly ButtonBinding SuitButton = new("Sprint / suit fallback / mounted controls", "/user/hand/left/input/thumbstick/click", 0x0100, 0x0020, 150);
        private const string SuitThumbRestPath = "/user/hand/left/input/thumbrest/touch";
        private static readonly ButtonBinding RightStickClick = new("Fire mode / contextual melee / close Weapon Setup", "/user/hand/right/input/thumbstick/click", 0);
        private static readonly ButtonBinding InteractButton = new("Foregrip / pick up / interact", "/user/hand/left/input/squeeze/value", Interact);
        private static readonly ButtonBinding AimZoomButton = new("Weapon sights / visor zoom", "/user/hand/left/input/trigger/value", Zoom);
        private static readonly ButtonBinding[] Buttons =
        {
            new("Reload / weapon menu", "/user/hand/right/input/a/click", 0x4000, WeaponMenu, 250, UpgradesTap: 0x1000),
            new("Cycle explosives", "/user/hand/right/input/b/click", 0x0008, UpgradesTap: 0x0020),
            new("Tactical visor", "/user/hand/left/input/x/click", 0x0001),
            new("Pause / objectives", "/user/hand/left/input/y/click", 0x0010),
            SuitButton,
            new("Switch item", "/user/hand/right/input/squeeze/value", 0x8000),
            InteractButton,
            AimZoomButton,
            new("Primary fire", "/user/hand/right/input/trigger/value", 0x10000, UpgradesTap: 0x1000),
        };

        private struct AutoSprint
        {
            private long forwardSince, lastSample;
            private bool sprinting;

            public bool Update(bool allowed, float x, float y, long now, int delayMs = VrFitProfile.DefaultSprintDelayMs)
            {
                // Use the physical stick so turning the head cannot cancel forward intent.
                if (!allowed || delayMs == 0 || MathF.Abs(x) > 0.42f || y < (sprinting ? 0.68f : 0.80f))
                {
                    this = default;
                    return false;
                }
                if (forwardSince == 0 || now - lastSample > 200) forwardSince = now;
                lastSample = now;
                return sprinting = now - forwardSince >= delayMs;
            }
        }

        private struct LoweredWeaponSprint
        {
            private bool sprinting;

            public bool Update(bool allowed, bool supporting, Pose? aim, Vector2 move)
            {
                if (!allowed || !supporting || aim is not Pose pose || !TryReadAimRotation(pose, out Quaternion rotation))
                    return sprinting = false;

                // Leave a gap between the start and stop angles and stick thresholds.
                float down = -Vector3.Transform(-Vector3.UnitZ, rotation).Y;
                float stickThreshold = sprinting ? 0.65f : 0.80f;
                return sprinting = down >= (sprinting ? 0.40f : 0.57f) &&
                    move.LengthSquared() >= stickThreshold * stickThreshold;
            }
        }

        private struct ManualSprint
        {
            private MenuTriggerLatch click;
            private bool running;

            public bool Update(bool allowed, ButtonState button)
            {
                bool pressed = click.TryPress(button.Active != 0, button.Pressed != 0);
                if (!allowed || button.Active == 0) return running = false;
                if (pressed) running = !running;
                return running;
            }
        }

        private static ButtonState ChooseSuitInput(ButtonState thumbRest, ButtonState stickClick, bool moving)
            => thumbRest.Active != 0 ? thumbRest : moving ? default : stickClick;

        private struct ButtonLatch
        {
            private bool armed, held, holdSent;
            private long pressedAt, pulseUntil;
            private uint pulse;

            public uint Update(ButtonBinding binding, uint active, uint pressed, long now)
            {
                if (active == 0) { this = default; return 0; }
                if (pressed == 0) armed = true;
                if (!armed) return 0;
                if (binding.Hold == 0) return pressed == 0 ? 0 : binding.Tap;

                if (pressed != 0 && !held)
                {
                    if (binding.SeparateTaps) pulseUntil = 0;
                    held = true;
                    holdSent = false;
                    pressedAt = now;
                }
                if (held && !holdSent && now - pressedAt >= binding.HoldMs)
                {
                    holdSent = true;
                    pulse = binding.Hold;
                    pulseUntil = now + 90;
                }
                if (pressed == 0 && held)
                {
                    if (!holdSent)
                    {
                        pulse = binding.Tap;
                        pulseUntil = now + 90;
                    }
                    held = false;
                }
                return now < pulseUntil ? pulse : 0;
            }
        }

        private readonly nint[] buttonActions = new nint[Buttons.Length];

        private enum PauseRoute { Disabled, Gameplay, NativeMenu, VrMenu }

        private struct PauseInput
        {
            private MenuTriggerLatch physicalPress;
            private PauseRoute route;
            private long pulseUntil;

            public (uint Button, bool Back) Update(PauseRoute next, ButtonState physical, long now)
            {
                if (next != route)
                {
                    pulseUntil = 0;
                    physicalPress = default;
                }
                route = next;
                bool pressed = physicalPress.TryPress(physical.Active != 0, physical.Pressed != 0);
                if (pressed && route is PauseRoute.Gameplay or PauseRoute.NativeMenu) pulseUntil = now + 90;
                return (now < pulseUntil ? Buttons[PauseButtonIndex].Tap : 0, pressed && route == PauseRoute.VrMenu);
            }
        }
        private readonly ButtonLatch[] buttonLatches = new ButtonLatch[Buttons.Length];
        private uint previousButtons;

        private struct FingerInputFilter
        {
            private float value;
            private long lastSample;

            public float? Update(float? input, long now)
            {
                if (!input.HasValue) { lastSample = 0; return null; }
                long elapsed = now - lastSample;
                float mix = lastSample != 0 && elapsed is >= 0 and <= 100 ? 1f - MathF.Exp(-elapsed / 28f) : 1f;
                value += (input.Value - value) * mix;
                lastSample = now;
                return value;
            }
        }
        private VehicleSeat lastVehicleSeat;
        private VehicleSticks vehicleSticks;
        private TurretGripAim turretAim;
        private bool turretLeftHeld, turretRightHeld;

        private Vector2 ReadTurretAim(nint local, long displayTime, Pose? head, long now)
        {
            if (gripSpace == 0 || supportSpace == 0) return Vector2.Zero;
            var left = ReadGrip(buttonActions[InteractButtonIndex], "left");
            var right = ReadGrip(buttonActions[RightGripButtonIndex], "right");
            if (left.Active == 0 || right.Active == 0)
            {
                turretAim = default;
                turretLeftHeld = turretRightHeld = false;
                return Vector2.Zero;
            }

            turretLeftHeld = GripPressed(left.Value, turretLeftHeld);
            turretRightHeld = GripPressed(right.Value, turretRightHeld);
            bool held = turretLeftHeld && turretRightHeld;
            if (!held) return turretAim.Update(true, false, default, default, now);

            var leftPose = ReadControllerPose(supportAction, supportSpace, local, displayTime, 15);
            var rightPose = ReadControllerPose(gripAction, gripSpace, local, displayTime, 15);
            if (head is not Pose view || leftPose is not Pose l || rightPose is not Pose r)
                return turretAim.Update(false, true, default, default, now);
            Vector3 midpoint = new((l.X + r.X) * 0.5f, (l.Y + r.Y) * 0.5f, (l.Z + r.Z) * 0.5f);
            Vector3 headRight = Vector3.Transform(Vector3.UnitX, new Quaternion(view.Qx, view.Qy, view.Qz, view.Qw));
            return turretAim.Update(true, true, midpoint, headRight, now);
        }
        private readonly ButtonLatch[] vehicleLatches = new ButtonLatch[Buttons.Length];
        private ButtonLatch vehicleHornLatch;
        private static readonly ButtonBinding VehicleSeatPause = new("Change seat / hold to pause", "", 0x2000, 0x0010, 400);
        private static readonly ButtonBinding VehicleHorn = new("Vehicle horn / gun release", "", 0x0080);

        private uint VehicleButton(int index, uint nativeButton, long now, ButtonBinding? split = null)
        {
            var binding = split ?? Buttons[index] with { Tap = nativeButton, Hold = 0 };
            var button = ReadButton(buttonActions[index], binding.Name);
            return vehicleLatches[index].Update(binding, button.Active, button.Pressed, now);
        }

        public static uint Stance(float rightY) =>
            rightY >= StanceThreshold ? 0x1000u : rightY <= -StanceThreshold ? 0x2000u : 0u;

        public static int ExerciseSprintInGame()
        {
            using var publisher = new QuestStickPublisher();
            using var rifle = new RiflePosePublisher();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var sprint = new AutoSprint();
            var crouch = new PhysicalCrouch();
            var fit = new VrFitProfile(Seated: true);
            bool? toggle = null;
            int standingSprintFrames = 0, crouchedForwardFrames = 0;
            long firstSprint = -1;
            float minCrouchHeight = 99;
            float? largestStandingStep = null, largestSprintingStep = null;
            NativeBodyPose? previous = null;
            while (timer.ElapsedMilliseconds < 9700)
            {
                long elapsed = timer.ElapsedMilliseconds, now = Environment.TickCount64;
                NativeStance? stance = rifle.ReadStance(now);
                NativeBodyPose? body = rifle.ReadBody(now);
                toggle ??= stance?.Toggle;
                crouch.Update(fit, float.NaN, stance, true, now);

                bool standWalk = elapsed is >= 700 and < 4200;
                bool crouchWalk = elapsed is >= 5100 and < 8700;
                bool crouchInput = elapsed is >= 4500 and < 4700 ||
                    (toggle == false && elapsed is >= 4700 and < 8750) ||
                    (toggle == true && elapsed is >= 8900 and < 9100 && minCrouchHeight < 1.34f);
                float y = standWalk || crouchWalk ? 1 : 0;
                bool running = sprint.Update(y > 0 && !crouchInput && crouch.CanSprint, 0, y, now);
                uint buttons = (crouchInput ? Crouch : 0) | (running ? Sprint : 0);
                publisher.Write(0, y, 0, buttons, true);
                if (standWalk && running)
                {
                    standingSprintFrames++;
                    if (firstSprint < 0) firstSprint = elapsed;
                }
                if (crouchWalk && stance is NativeStance current)
                {
                    minCrouchHeight = Math.Min(minCrouchHeight, current.EyeMeters);
                    if (current.EyeMeters < 1.34f) crouchedForwardFrames++;
                    if (running && current.EyeMeters < 1.34f) throw new InvalidOperationException("Sent sprint while crouched in game.");
                }
                if (standWalk && body is NativeBodyPose sample && previous is NativeBodyPose prior &&
                    sample.Tick > prior.Tick && sample.Tick - prior.Tick <= 75)
                {
                    float speed = Vector3.Distance(sample.Position, prior.Position) * 1000 / (sample.Tick - prior.Tick);
                    if (running) largestSprintingStep = Math.Max(largestSprintingStep ?? 0, speed);
                    else largestStandingStep = Math.Max(largestStandingStep ?? 0, speed);
                }
                if (body.HasValue) previous = body;
                Thread.Sleep(12);
            }
            if (firstSprint < 1950 || standingSprintFrames == 0 || crouchedForwardFrames < 50)
                throw new InvalidOperationException($"Incomplete game input check. First sprint {firstSprint} ms, crouched samples {crouchedForwardFrames}.");
            Console.WriteLine(FormattableString.Invariant(
                $"Game input passed. First sprint {firstSprint - 700} ms after forward. Crouched forward frames {crouchedForwardFrames}, min eye {minCrouchHeight:F3} m. Measured peak pre-sprint/sprint speed {largestStandingStep:F2}/{largestSprintingStep:F2} m/s."));
            return 0;
        }

        public static void VerifySprintAndSuitControls()
        {
            SuitPadShortcuts.Verify();
            SnapSteering.Check();
            var forward = new AutoSprint();
            for (long now = 1000; now < 2250; now += 20)
                if (forward.Update(true, 0.12f, 0.92f, now))
                    throw new InvalidOperationException("Sprint started before the forward hold elapsed.");
            if (forward.Update(true, 0.12f, 0.92f, 2249) ||
                !forward.Update(true, 0.12f, 0.92f, 2250) ||
                !forward.Update(true, 0.12f, 0.72f, 2270) ||
                forward.Update(true, 0.80f, 0.85f, 2290) ||
                forward.Update(true, 0, 0.90f, 2310) ||
                forward.Update(true, 0, -0.90f, 2330) ||
                forward.Update(true, 0, 0, 2350))
                throw new InvalidOperationException("Sprint did not respect forward direction or stick release.");

            for (long now = 4000; now <= 6500; now += 20) forward.Update(true, 0, 1, now);
            if (forward.Update(true, 0, 1, 6750))
                throw new InvalidOperationException("A gap in input should require a new forward hold.");
            for (long now = 7000; now <= 9600; now += 20)
                if (forward.Update(false, 0, 1, now))
                    throw new InvalidOperationException("Sprint ran when locomotion was blocked.");
            if (forward.Update(true, 0, 1, 9620))
                throw new InvalidOperationException("Blocked time counted toward sprint.");
            forward = default;
            for (long now = 10000; now <= 11500; now += 20)
                if (forward.Update(true, 0, 1, now, delayMs: 0))
                    throw new InvalidOperationException("Disabled auto-sprint sent sprint input.");
            for (long now = 12000; now < 12750; now += 20)
                if (forward.Update(true, 0, 1, now, delayMs: 750))
                    throw new InvalidOperationException("The custom sprint delay fired early.");
            if (!forward.Update(true, 0, 1, 12750, delayMs: 750))
                throw new InvalidOperationException("The custom sprint delay failed to start sprinting.");

            var loweredSprint = new LoweredWeaponSprint();
            var lowAim = new Pose { Qx = -0.3826834f, Qw = 0.9238795f };
            var levelAim = new Pose { Qw = 1 };
            Vector2[] directions = { Vector2.UnitY, Vector2.UnitX, -Vector2.UnitY, -Vector2.UnitX,
                Vector2.Normalize(new Vector2(1, -1)) };
            foreach (Vector2 direction in directions)
            {
                if (loweredSprint.Update(true, true, levelAim, direction) ||
                    !loweredSprint.Update(true, true, lowAim, direction) ||
                    loweredSprint.Update(true, true, levelAim, direction))
                    throw new InvalidOperationException("Lower-weapon sprint must start and stop with the aim in every direction.");
            }
            if (loweredSprint.Update(true, false, lowAim, Vector2.UnitX) ||
                loweredSprint.Update(false, true, lowAim, Vector2.UnitX) ||
                loweredSprint.Update(true, true, null, Vector2.UnitX) ||
                loweredSprint.Update(true, true, lowAim, Vector2.Zero))
                throw new InvalidOperationException("Lower-weapon sprint requires locomotion, stick input and a tracked foregrip.");

            ButtonState released = new() { Active = 1 };
            ButtonState pressed = new() { Active = 1, Pressed = 1 };
            ManualSprint manual = default;
            if (manual.Update(true, pressed) || manual.Update(true, released) ||
                !manual.Update(true, pressed) || !manual.Update(true, released) ||
                manual.Update(true, pressed) || manual.Update(true, released) ||
                !manual.Update(true, pressed) || manual.Update(false, pressed) ||
                manual.Update(true, pressed) || manual.Update(true, released) ||
                !manual.Update(true, pressed) || manual.Update(true, default))
                throw new InvalidOperationException("Manual sprint did not toggle or clear with locomotion and input loss.");
            if (ChooseSuitInput(released, pressed, moving: false).Pressed != 0 ||
                ChooseSuitInput(pressed, released, moving: true).Pressed == 0 ||
                ChooseSuitInput(default, pressed, moving: true).Active != 0 ||
                ChooseSuitInput(default, pressed, moving: false).Pressed == 0)
                throw new InvalidOperationException("Thumb-rest selection and the stationary stick fallback must keep sprint separate.");

            var crouch = new PhysicalCrouch();
            var fit = new VrFitProfile(StandingEyeCm: 165);
            var standing = new NativeStance(1.65f, true);
            crouch.Update(fit, 1.65f, new NativeStance(1.05f, true), true, 1000);
            if (crouch.CanSprint) throw new InvalidOperationException("Controller crouch should block sprint while latched.");
            crouch.Update(fit, 1.65f, standing, true, 1120);
            if (!crouch.CanSprint) throw new InvalidOperationException("Standing should allow sprint.");
            crouch.Update(fit, 1.20f, standing, true, 1240);
            crouch.Update(fit, 1.20f, standing, true, 1380);
            if (!crouch.IsSquatting || crouch.CanSprint)
                throw new InvalidOperationException("Physical crouch should block sprint before the game crouches.");
            crouch.Update(fit, 1.65f, null, true, 1400);
            if (crouch.CanSprint) throw new InvalidOperationException("Sprint requires fresh stance feedback.");
            fit = fit with { PhysicalCrouchEnabled = false };
            crouch.Update(fit, 1.20f, standing, true, 1500);
            crouch.Update(fit, 1.20f, standing, true, 1650);
            if (crouch.IsSquatting || !crouch.CanSprint || crouch.Apply(0x2000, 1650) != 0x2000)
                throw new InvalidOperationException("Disabling physical crouch affected the thumbstick crouch or sprint.");

            if (Buttons[SuitClickIndex] != SuitButton || SuitButton.Path != "/user/hand/left/input/thumbstick/click" ||
                RightStickClick.Path != "/user/hand/right/input/thumbstick/click" ||
                Buttons.Count(binding => binding.Path == SuitButton.Path) != 1 ||
                Buttons.Any(binding => binding.Path == RightStickClick.Path))
                throw new InvalidOperationException("Sprint, suit fallback, and Weapon Setup must keep their respective stick clicks.");
            ButtonLatch click = default;
            var detach = SuitButton with { Tap = Melee, Hold = 0 };
            click.Update(detach, 1, 0, 2000);
            if (click.Update(detach, 1, 1, 2100) != Melee || click.Update(detach, 1, 0, 2200) != 0)
                throw new InvalidOperationException("The mounted-gun detach route did not preserve held left-stick input.");
            Console.WriteLine("Manual sprint, automatic sprint, crouch, thumb-rest suit input, and mounted detach passed.");
        }

        public static void VerifyButtonRoutes()
        {
            PauseInput pause = default;
            ButtonState released = new() { Active = 1 };
            ButtonState held = new() { Active = 1, Pressed = 1 };
            if (pause.Update(PauseRoute.Gameplay, released, 500) != (0u, false) ||
                pause.Update(PauseRoute.Gameplay, held, 510) != (0x0010u, false) ||
                pause.Update(PauseRoute.NativeMenu, held, 525) != (0u, false) ||
                pause.Update(PauseRoute.VrMenu, held, 540) != (0u, false) ||
                pause.Update(PauseRoute.VrMenu, released, 550) != (0u, false) ||
                pause.Update(PauseRoute.VrMenu, held, 570) != (0u, true) ||
                pause.Update(PauseRoute.VrMenu, held, 585) != (0u, false) ||
                pause.Update(PauseRoute.Gameplay, held, 625) != (0u, false))
                throw new InvalidOperationException("A pause press must reach only the menu context in which it began.");
            if (RightClickAction(CampaignPrompt.Padlock) != Melee ||
                RightClickAction(CampaignPrompt.PowerKick) != Melee ||
                RightClickAction(CampaignPrompt.None) != FireMode)
                throw new InvalidOperationException("Right-stick click did not route to the expected native action.");
            if (!HasGripInteraction(CampaignPrompt.Pickup) || !HasGripInteraction(CampaignPrompt.Swap) ||
                !HasGripInteraction(CampaignPrompt.Grab) || !HasGripInteraction(CampaignPrompt.Use) ||
                !HasGripInteraction(CampaignPrompt.HoldDoor) || !HasGripInteraction(CampaignPrompt.EnterVehicle) || HasGripInteraction(CampaignPrompt.ZoomVisor))
                throw new InvalidOperationException("Pickup, swap, and Use prompts must route to the grip.");
            var visor = SequenceButtonControl(CampaignPrompt.OpenVisor);
            var tag = SequenceButtonControl(CampaignPrompt.Tag);
            var explosives = SequenceButtonControl(CampaignPrompt.Explosives);
            ButtonLatch prompted = default;
            if (SequenceButtonControl(CampaignPrompt.None).Index >= 0 ||
                SequenceButtonControl(CampaignPrompt.LookAt).Index >= 0 ||
                visor.Index != VisorButtonIndex || SequenceButtonControl(CampaignPrompt.CloseVisor) != visor ||
                prompted.Update(visor.Binding, 1, 1, 700) != 0 ||
                prompted.Update(visor.Binding, 1, 0, 710) != 0 ||
                prompted.Update(visor.Binding, 1, 1, 720) != 0x0001 ||
                tag.Index != TriggerButtonIndex || tag.Binding.Tap != 0x10000 ||
                SequenceButtonControl(CampaignPrompt.ZoomVisor).Binding != AimZoomButton ||
                SequenceButtonControl(CampaignPrompt.VehiclePrimary) != tag ||
                SequenceButtonControl(CampaignPrompt.VehicleSecondary) != (ZoomButtonIndex, AimZoomButton) ||
                explosives.Index != ExplosivesButtonIndex || explosives.Binding.Tap != 0 || explosives.Binding.Hold != 0x0008)
                throw new InvalidOperationException("The scripted prompt did not isolate its own control.");
            var reload = Buttons[0];
            ButtonLatch latch = default;
            if (latch.Update(reload, 1, 1, 1000) != 0 ||
                latch.Update(reload, 1, 0, 1100) != 0 ||
                latch.Update(reload, 1, 1, 1200) != 0 ||
                latch.Update(reload, 1, 0, 1280) != 0x4000 ||
                latch.Update(reload, 1, 0, 1371) != 0 ||
                latch.Update(reload, 1, 1, 1400) != 0 ||
                latch.Update(reload, 1, 1, 1650) != WeaponMenu ||
                latch.Update(reload, 1, 0, 1800) != 0 ||
                Stance(0.74f) != 0 || Stance(0.75f) != 0x1000 || Stance(-0.75f) != 0x2000)
                throw new InvalidOperationException("Crysis controller tap, hold, or stance mapping failed.");

            ButtonLatch trigger = default;
            if (trigger.Update(AimZoomButton, 1, 1, 1900) != 0 ||
                trigger.Update(AimZoomButton, 1, 0, 1920) != 0 ||
                trigger.Update(AimZoomButton, 1, 1, 1960) != Zoom ||
                trigger.Update(AimZoomButton, 1, 1, 2200) != Zoom ||
                trigger.Update(AimZoomButton, 0, 1, 2220) != 0)
                throw new InvalidOperationException("The left index trigger must retain its normal zoom binding.");

            ButtonLatch interact = default;
            if (interact.Update(InteractButton, 1, 0, 1900) != 0 ||
                interact.Update(InteractButton, 1, 1, 1960) != 0x4000 ||
                interact.Update(InteractButton, 1, 1, 2200) != 0x4000 ||
                interact.Update(InteractButton, 1, 0, 2220) != 0)
                throw new InvalidOperationException("The left grip did not retain its physical interaction input.");

            ButtonLatch item = default;
            if (item.Update(RifleItemButton, 1, 0, 2500) != 0 ||
                item.Update(RifleItemButton, 1, 1, 2520) != 0 ||
                item.Update(RifleItemButton, 1, 0, 2600) != 0x8000 ||
                item.Update(RifleItemButton, 1, 1, 2630) != 0 ||
                item.Update(RifleItemButton, 1, 0, 2690) != 0x8000 ||
                item.Update(RifleItemButton, 1, 1, 2800) != 0 ||
                item.Update(RifleItemButton, 1, 1, 3149) != 0 ||
                item.Update(RifleItemButton, 1, 1, 3150) != 0x0008 ||
                item.Update(RifleItemButton, 1, 0, 3250) != 0 ||
                GripPressed(0.47f, false) || !GripPressed(0.55f, false) ||
                !GripPressed(0.47f, true) || GripPressed(0.40f, true))
                throw new InvalidOperationException("The rifle grip or B button routing failed.");
        }

        public QuestMovement(nint instance, nint session, bool suitSelector, bool bindRightAim, bool bindSupport, bool touchPlus,
            CampaignUse useOverride = null)
        {
            useKey = useOverride ?? new CampaignUse(FreeLeftGrip, Interact);
            this.instance = instance;
            this.session = session;
            var setInfo = new ActionSetCreate { Type = 28 };
            Encoding.ASCII.GetBytes("campaign_movement", new Span<byte>(setInfo.Name, 64));
            Encoding.ASCII.GetBytes("Campaign movement", new Span<byte>(setInfo.LocalizedName, 128));
            Check(xrCreateActionSet(instance, &setInfo, out actionSet), "Create movement action set", instance);
            try
            {
                moveAction = CreateAction("move", "Move", 3);
                turnAction = CreateAction("turn", "Turn", 3);
                rightStickClickAction = CreateAction($"button_{RightStickActionIndex}", RightStickClick.Name, 1);
                bool bindLeftGrip = suitSelector || bindSupport;
                int bindingCount = 6 + Buttons.Length + (suitSelector ? 1 : 0) + (bindRightAim ? 2 : 0) + (bindLeftGrip ? 1 : 0);
                const int fingerBindingCount = 12;
                SuggestedBinding* bindings = stackalloc SuggestedBinding[bindingCount + (suitSelector ? 2 : 0) +
                    (bindSupport ? fingerBindingCount : 0)];
                bindings[0] = new SuggestedBinding { Action = moveAction, Path = ToPath("/user/hand/left/input/thumbstick") };
                bindings[1] = new SuggestedBinding { Action = turnAction, Path = ToPath("/user/hand/right/input/thumbstick") };
                bindings[2] = new SuggestedBinding { Action = rightStickClickAction, Path = ToPath(RightStickClick.Path) };
                for (int i = 0; i < Buttons.Length; i++)
                {
                    var button = Buttons[i];
                    int actionIndex = i < RightStickActionIndex ? i : i + 1;
                    bool analogGrip = bindSupport && (i == RightGripButtonIndex || i == InteractButtonIndex);
                    string name = bindSupport && i == ExplosivesButtonIndex ? RifleItemButton.Name :
                        analogGrip && i == RightGripButtonIndex ? "Right hand squeeze" : button.Name;
                    var action = CreateAction($"button_{actionIndex}", name, analogGrip ? 2 : 1);
                    buttonActions[i] = action;
                    bindings[3 + i] = new SuggestedBinding { Action = action, Path = ToPath(button.Path) };
                }
                int nextBinding = 3 + Buttons.Length;
                recoveryMenuAction = CreateAction("recovery_menu", "Open pause menu", 1);
                bindings[nextBinding++] = new SuggestedBinding
                    { Action = recoveryMenuAction, Path = ToPath("/user/hand/left/input/menu/click") };
                if (suitSelector)
                {
                    gripAction = CreateAction("suit_hand_position", "Right hand grip position", 4);
                    bindings[nextBinding++] = new SuggestedBinding { Action = gripAction, Path = ToPath("/user/hand/right/input/grip/pose") };
                }
                if (bindRightAim)
                {
                    aimAction = CreateAction("upgrade_aim", "Right-hand aim", 4);
                    bindings[nextBinding++] = new SuggestedBinding { Action = aimAction, Path = ToPath("/user/hand/right/input/aim/pose") };
                    leftAimAction = CreateAction("weapon_menu_aim", "Left-hand Weapon Setup pointer", 4);
                    bindings[nextBinding++] = new SuggestedBinding { Action = leftAimAction, Path = ToPath("/user/hand/left/input/aim/pose") };
                }
                if (bindLeftGrip)
                {
                    supportAction = CreateAction("left_grip_pose", "Left hand grip position", 4);
                    bindings[nextBinding++] = new SuggestedBinding { Action = supportAction, Path = ToPath("/user/hand/left/input/grip/pose") };
                }
                leftHaptic=CreateAction("left_vibration","Left controller vibration",100);
                rightHaptic=CreateAction("right_vibration","Right controller vibration",100);
                bindings[nextBinding++]=new SuggestedBinding {Action=leftHaptic,Path=ToPath("/user/hand/left/output/haptic")};
                bindings[nextBinding++]=new SuggestedBinding {Action=rightHaptic,Path=ToPath("/user/hand/right/output/haptic")};
                if (suitSelector && !nativePimax)
                {
                    suitThumbRestAction = CreateAction("suit_thumb_rest", "Suit selector thumb rest", 1);
                    bindings[nextBinding++] = new SuggestedBinding { Action = suitThumbRestAction, Path = ToPath(SuitThumbRestPath) };
                    cloakThumbRestAction = CreateAction("cloak_thumb_rest", "Cloak thumb rest", 1);
                    bindings[nextBinding++] = new SuggestedBinding { Action = cloakThumbRestAction,
                        Path = ToPath("/user/hand/right/input/thumbrest/touch") };
                }
                int suitBindingCount = nextBinding;
                if (bindSupport)
                {
                    for (int side = 0; side < 2; ++side)
                    {
                        bool right = side == 0;
                        string hand = right ? "right" : "left";
                        string inputPath = $"/user/hand/{hand}/input";
                        indexTravel[side] = CreateAction($"{hand}_index_travel", $"{hand} index travel", 2);
                        indexTouch[side] = CreateAction($"{hand}_index_touch", $"{hand} index touch", 1);
                        thumbTouch[side] = CreateAction($"{hand}_thumb_touch", $"{hand} thumb touch", 1);
                        bindings[nextBinding++] = new SuggestedBinding { Action = indexTravel[side], Path = ToPath($"{inputPath}/trigger/value") };
                        bindings[nextBinding++] = new SuggestedBinding { Action = indexTouch[side], Path = ToPath($"{inputPath}/trigger/touch") };
                        foreach (string thumbControl in new[] { "thumbstick", "thumbrest", right ? "a" : "x", right ? "b" : "y" })
                            if (!nativePimax || thumbControl!="thumbrest") bindings[nextBinding++] = new SuggestedBinding { Action = thumbTouch[side], Path = ToPath($"{inputPath}/{thumbControl}/touch") };
                    }
                }
                fingerBindings = SuggestControllerBindings("/interaction_profiles/oculus/touch_controller", bindings,
                    bindingCount, suitBindingCount, nextBinding, required: true);
                if (touchPlus)
                    fingerBindings |= SuggestControllerBindings("/interaction_profiles/meta/touch_controller_plus", bindings,
                        bindingCount, suitBindingCount, nextBinding, required: false);
                nint set = actionSet;
                var attach = new AttachActionSets { Type = 60, Count = 1, Sets = &set };
                Check(xrAttachSessionActionSets(session, &attach), "Attach movement action set", instance);
                if (suitSelector)
                {
                    var space = new ActionSpaceCreate { Type = 38, Action = gripAction, Pose = new Pose { Qw = 1 } };
                    Check(xrCreateActionSpace(session, &space, out gripSpace), "Create the right controller space", instance);
                }
                if (bindRightAim)
                {
                    var space = new ActionSpaceCreate { Type = 38, Action = aimAction, Pose = new Pose { Qw = 1 } };
                    Check(xrCreateActionSpace(session, &space, out aimSpace), "Create the upgrades pointer space", instance);
                    space.Action = leftAimAction;
                    Check(xrCreateActionSpace(session, &space, out leftAimSpace), "Create the Weapon Setup pointer space", instance);
                }
                if (bindLeftGrip)
                {
                    var space = new ActionSpaceCreate { Type = 38, Action = supportAction, Pose = new Pose { Qw = 1 } };
                    Check(xrCreateActionSpace(session, &space, out supportSpace), "Create the left controller space", instance);
                }
                publisher = new QuestStickPublisher();
                Console.WriteLine("Quest movement and turn bindings attached.");
            }
            catch
            {
                if (supportSpace != 0) xrDestroySpace(supportSpace);
                if (aimSpace != 0) xrDestroySpace(aimSpace);
                if (leftAimSpace != 0) xrDestroySpace(leftAimSpace);
                if (gripSpace != 0) xrDestroySpace(gripSpace);
                xrDestroyActionSet(actionSet);
                throw;
            }
        }

        private bool SuggestControllerBindings(string path, SuggestedBinding* bindings, int standardCount,
            int suitCount, int fullCount, bool required)
        {
            var profile = new BindingProfile { Type = 51, Profile = ToPath(path), Count = (uint)fullCount, Bindings = bindings };
            int result = xrSuggestInteractionProfileBindings(instance, &profile);
            if (result == 0) return fullCount > suitCount;
            if (fullCount > suitCount)
            {
                profile.Count = (uint)suitCount;
                if (xrSuggestInteractionProfileBindings(instance, &profile) == 0) return false;
            }
            if (suitCount > standardCount)
            {
                if (suitCount == standardCount + 2)
                {
                    // Retain the original left selector on profiles without a right pad.
                    profile.Count = (uint)(standardCount + 1);
                    if (xrSuggestInteractionProfileBindings(instance, &profile) == 0) return false;
                }
                profile.Count = (uint)standardCount;
                result = xrSuggestInteractionProfileBindings(instance, &profile);
            }
            if (required) Check(result, "Bind the Quest controls", instance);
            else if (result != 0) Console.WriteLine($"Touch Plus profile unavailable ({result}).");
            return false;
        }

        private nint CreateAction(string name, string localizedName, int type)
        {
            var info = new ActionCreate { Type = 29, ActionType = type };
            Encoding.ASCII.GetBytes(name, new Span<byte>(info.Name, 64));
            Encoding.ASCII.GetBytes(localizedName, new Span<byte>(info.LocalizedName, 128));
            Check(xrCreateAction(actionSet, &info, out nint action), $"Create {localizedName} action", instance);
            return action;
        }

        private StickState ReadStick(nint action, string side)
        {
            var request = new ActionStateGet { Type = 58, Action = action };
            var stick = new StickState { Type = 25 };
            Check(xrGetActionStateVector2f(session, &request, &stick), $"Read {side} thumbstick", instance);
            if (!float.IsFinite(stick.X) || !float.IsFinite(stick.Y)) stick.Active = 0;
            return stick;
        }

        private ButtonState ReadButton(nint action, string name)
        {
            var request = new ActionStateGet { Type = 58, Action = action };
            var response = new ButtonState { Type = 23 };
            Check(xrGetActionStateBoolean(session, &request, &response), $"Read {name} action", instance);
            return response;
        }

        private ButtonState ReadPhysicalButton(VrButton button, string name)
        {
            nint action = button switch
            {
                VrButton.A => buttonActions[0],
                VrButton.B => buttonActions[ExplosivesButtonIndex],
                VrButton.X => buttonActions[VisorButtonIndex],
                VrButton.Y => buttonActions[PauseButtonIndex],
                VrButton.LeftStick => buttonActions[SuitClickIndex],
                VrButton.RightStick => rightStickClickAction,
                _ => 0
            };
            return action != 0 ? ReadButton(action, name) : default;
        }

        private static VrControl? RebindableButton(int index) => index switch
        {
            0 => VrControl.Reload,
            ExplosivesButtonIndex => VrControl.Cycle,
            VisorButtonIndex => VrControl.Visor,
            _ => null
        };

        private ButtonState ReadOnFootButton(int index, string name, VrButtonBindings controls)
            => RebindableButton(index) is VrControl action ? ReadPhysicalButton(controls.For(action), name) :
                ReadButton(buttonActions[index], name);

        private GripState ReadGrip(nint action, string side)
        {
            var request = new ActionStateGet { Type = 58, Action = action };
            var state = new GripState { Type = 24 };
            Check(xrGetActionStateFloat(session, &request, &state), $"Read {side} grip", instance);
            if (state.Active == 0 || !float.IsFinite(state.Value))
                return default;
            state.Value = Math.Clamp(state.Value, 0f, 1f);
            return state;
        }

        private static bool GripPressed(float value, bool wasPressed) => value >= (wasPressed ? 0.42f : 0.55f);

        private uint ReadFingerInputs(int side, long now)
        {
            GripState travel = ReadGrip(indexTravel[side], "index trigger");
            ButtonState touch = ReadButton(indexTouch[side], "index touch");
            ButtonState thumb = ReadButton(thumbTouch[side], "thumb touch");
            float? index = travel.Active != 0 || touch.Active != 0
                ? MathF.Max(travel.Value, touch.Active != 0 && touch.Pressed != 0 ? 0.22f : 0f) : null;
            float? thumbCurl = thumb.Active != 0 ? thumb.Pressed != 0 ? 0.66f : 0f : null;
            uint fingers = PackFingerInputs(indexFilter[side].Update(index, now), thumbFilter[side].Update(thumbCurl, now));
            if (fingers != 0 && !fingerInputReported)
            {
                fingerInputReported = true;
                Console.WriteLine($"Controller finger input active: index travel={travel.Active != 0}, index touch={touch.Active != 0}, thumb touch={thumb.Active != 0}.");
            }
            return fingers;
        }

        private Pose? ReadControllerPose(nint action, nint space, nint local, long time, ulong requiredFlags)
        {
            var request = new ActionStateGet { Type = 58, Action = action };
            var state = new PoseActionState { Type = 27 };
            Check(xrGetActionStatePose(session, &request, &state), "Read controller tracking state", instance);
            if (state.Active == 0) return null;
            var location = new Location { Type = 42 };
            Check(xrLocateSpace(space, local, time, &location), "Locate controller", instance);
            if ((location.Flags & requiredFlags) != requiredFlags) return null;
            var position = new Vector3(location.Pose.X, location.Pose.Y, location.Pose.Z);
            return float.IsFinite(position.LengthSquared()) ? location.Pose : null;
        }

        private uint ReadButtons(uint pressed, long now, bool upgradesOpen, bool upgradePointer, bool allowFire,
            bool allowHandActions, bool rifleMode, bool zoomAvailable, VrButtonBindings controls,
            Pose? head, bool visionAvailable, ButtonState indexPress)
        {
            if (upgradesOpen != previousUpgradesOpen || upgradePointer != previousUpgradePointer)
            {
                Array.Clear(buttonLatches);
                previousUpgradesOpen = upgradesOpen;
                previousUpgradePointer = upgradePointer;
            }
            for (int i = 0; i < buttonActions.Length; i++)
            {
                if (i is SuitClickIndex or PauseButtonIndex || (rifleMode && i == RightGripButtonIndex)) continue;
                var binding = rifleMode && i == ExplosivesButtonIndex ? RifleItemButton : Buttons[i];
                if (rifleMode && i == InteractButtonIndex)
                {
                    if (allowHandActions && !upgradesOpen && support.IsInteracting) pressed |= FreeLeftGrip;
                    continue;
                }
                if (binding == AimZoomButton)
                {
                    var zoom = indexPress;
                    bool zoomAllowed = allowHandActions && !upgradesOpen && zoomAvailable;
                    pressed |= visionTrigger.Update(zoom, head, LeftGrip,
                        visionAvailable && !zoomAllowed && allowHandActions && !upgradesOpen, now);
                    // A trigger held while pointing must be released before it can zoom.
                    if (zoom.Active == 0 || (!zoomAllowed && zoom.Pressed != 0)) zoomNeedsRelease = true;
                    else if (zoom.Pressed == 0) zoomNeedsRelease = false;
                    if (!zoomAllowed || zoomNeedsRelease)
                    {
                        buttonLatches[i] = default;
                        continue;
                    }
                    pressed |= buttonLatches[i].Update(binding, zoom.Active, zoom.Pressed, now);
                    continue;
                }
                if (!upgradesOpen && !allowFire && i == Buttons.Length - 1)
                {
                    buttonLatches[i] = default;
                    continue;
                }
                if (upgradesOpen)
                {
                    if (upgradePointer || binding.UpgradesTap == 0) continue;
                    binding = binding with { Tap = binding.UpgradesTap, Hold = 0 };
                }
                var button = upgradesOpen ? ReadButton(buttonActions[i], binding.Name) : ReadOnFootButton(i, binding.Name, controls);
                pressed |= buttonLatches[i].Update(binding, button.Active, button.Pressed, now);
            }
            if (pressed != previousButtons)
            {
                Console.WriteLine($"Quest buttons tick={now} mask=0x{pressed:X5}.");
                previousButtons = pressed;
            }
            return pressed;
        }

        private ulong ToPath(string text)
        {
            Check(xrStringToPath(instance, text, out ulong value), text, instance);
            return value;
        }

        public static Vector2 OrientMovement(Vector2 stick, Vector2 heading)
        {
            if (stick.LengthSquared() > 1) stick = Vector2.Normalize(stick);
            return new Vector2(stick.X * heading.Y + stick.Y * heading.X,
                stick.Y * heading.Y - stick.X * heading.X);
        }

        private void Vibrate(nint action,int strength)
        {
            if(strength<=0 || action==0) return;
            HapticAction route=new(){Type=59,Action=action};
            HapticVibration vibration=new(){Type=13,Duration=38000000,Amplitude=0.6f*strength/100f};
            xrApplyHapticFeedback(session,in route,in vibration);
        }

        // Only owns the five authored sequence cues. A stale held input cannot start a new step.
        private struct CueHand {
            public bool held, armed;
            public float start, high;
            public long since;
            public bool Step(Pose? hand,Pose h,float grip,long now,CampaignPrompt cue){
                if(hand is not Pose p){this=default;return false;}
                float x=p.X-h.X,z=p.Z-h.Z,drop=h.Y-p.Y;
                float r=MathF.Sqrt(x*x+z*z);
                float forward=-(2*(h.Qx*h.Qz+h.Qw*h.Qy))*x-(1-2*(h.Qx*h.Qx+h.Qy*h.Qy))*z;
                bool throwCue=cue==CampaignPrompt.SceneThrow;
                if(grip<.32f){
                    bool released=throwCue && held && now-since<1100 && forward-start>.14f && forward>.22f;
                    held=false;armed=true;return released;
                }
                if(!armed)return false;
                bool push=throwCue || cue==CampaignPrompt.Strike;
                float travel=push?forward:r;
                if(!held){
                    if(grip<.55f)return false;
                    held=true;start=high=travel;since=now;return false;
                }
                if(push){
                    if(travel<start || now-since>1100){start=travel;since=now;}
                    return !throwCue && now-since<=600 && travel-start>.14f && travel>.23f;
                }
                if(travel>high || now-since>1200){high=travel;since=now;}
                if(cue==CampaignPrompt.Advance)return high-r>.09f;
                return drop>.10f && drop<.52f && forward>0 && r<.30f && high-r>.085f
                    && (cue!=CampaignPrompt.Revive || now-since<720);
            }
        }
        private struct SceneGesture {
            private CueHand left,right;
            private CampaignPrompt cue;
            private bool ready,latched;
            private long previous,until;
            public uint Step(CampaignPrompt kind,Pose? head,Pose? l,Pose? r,float lg,float rg,
                bool alternative,long now,out int feedback){
                feedback=0;
                if(head is not Pose h){this=default;return 0;}
                if(kind!=cue || previous==0 || now-previous>180){this=default;cue=kind;}
                previous=now;
                if(!alternative)ready=true;
                if(now<until)return 0x400000u;
                if(latched){
                    if(kind!=CampaignPrompt.Advance && (alternative || lg>.32f || rg>.32f))return 0;
                    latched=false;left=right=default;
                }
                bool a=left.Step(l,h,lg,now,kind);
                bool b=kind!=CampaignPrompt.Inject && right.Step(r,h,rg,now,kind);
                if(!a && !b && !(alternative && ready))return 0;
                if(kind==CampaignPrompt.Advance && alternative && ready)return 0x400000u;
                feedback=a?1:b?2:kind==CampaignPrompt.Inject?1:2;
                ready=false;latched=true;until=now+(kind==CampaignPrompt.Advance?340:145);
                return 0x400000u;
            }
        }
        private SceneGesture sceneGesture;
        private uint CinematicInput(CampaignPrompt cue,Pose? head,VrFitProfile fit,long now){
            bool swapped=fit?.RightStickMovement==true;
            bool alt;
            if(cue is CampaignPrompt.Revive or CampaignPrompt.Advance){
                bool left=(cue==CampaignPrompt.Advance)!=swapped;
                var stick=ReadStick(left?moveAction:turnAction,left?"left":"right");
                alt=stick.Active!=0 && stick.Y>StanceThreshold;
            }else if(cue==CampaignPrompt.Inject){var a=ReadPhysicalButton(VrButton.A,"Inject");alt=a.Active!=0 && a.Pressed!=0;}
            else{
                var button=cue==CampaignPrompt.Strike?
                    ReadPhysicalButton((fit?.Controls??VrButtonBindings.Default).FireMode,"Contextual strike"):
                    ReadButton(buttonActions[TriggerButtonIndex],"Scene throw");
                alt=button.Active!=0 && button.Pressed!=0;
            }
            uint bits=sceneGesture.Step(cue,head,LeftGrip,RightGrip,LeftSqueeze,RightSqueeze,alt,now,out int hand);
            if(hand!=0){
                Vibrate(hand==1?leftHaptic:rightHaptic,fit?.Haptics??0);
                Console.WriteLine($"Campaign cue={cue} hand={hand} alternative={alt} tick={now}");
            }
            return bits;
        }
        private bool holdingSequencePose;
        private CampaignPrompt pullCue;
        private int pullSide;
        private long pullEnd, pullStart, pullLog;
        private float anchorY,anchorZ;
        private bool waitL,waitR;
        private void ResetPull(){
            pullCue=CampaignPrompt.None;
            pullEnd=pullStart=pullSide=0;
            waitL=waitR=false;
        }
        private uint PullInput(CampaignPrompt cue,Pose? head,long now){
            const uint stroke=0x400000;
            if(now>pullLog){Console.WriteLine($"Reach tick={now} cue={cue} head={head.HasValue} L={LeftGrip?.Y} R={RightGrip?.Y} squeeze={LeftSqueeze}/{RightSqueeze}");pullLog=now+255;}
            if(cue!=pullCue){pullCue=cue;pullEnd=0;pullSide=0;}
            if(LeftSqueeze<0.3f)waitL=false;
            if(RightSqueeze<0.3f)waitR=false;
            if(now<pullEnd)return stroke;
            if(head is not Pose h){pullSide=0;return 0;}
            if(pullSide==0){
                if(cue!=CampaignPrompt.PullRight && !waitL && LeftSqueeze>.55f && LeftGrip.HasValue)
                    {pullSide=1;waitL=true;}
                else if(cue!=CampaignPrompt.PullLeft && !waitR && RightSqueeze>.55f && RightGrip.HasValue)
                    {pullSide=2;waitR=true;}
                else return 0;
                pullStart=now;
            }
            bool left=pullSide==1;
            if((left?LeftGrip:RightGrip) is not Pose p || (left?LeftSqueeze:RightSqueeze)<.3f){
                pullSide=0;return 0;
            }
            float y=p.Y-h.Y;
            float z=MathF.Sqrt((p.X-h.X)*(p.X-h.X)+(p.Z-h.Z)*(p.Z-h.Z));
            if(now==pullStart){anchorY=y;anchorZ=z;}
            float travel=MathF.Max(anchorY-y,anchorZ-z);
            if(cue!=CampaignPrompt.Hang && travel<.09f && now-pullStart<600)return 0;
            Console.WriteLine($"Traversal tick={now} cue={cue} side={pullSide} travel={travel:F3} ms={now-pullStart}");
            pullEnd=now+220;pullSide=0;
            return stroke;
        }
        private CampaignPrompt sequencePrompt;
        private ButtonLatch sequenceButton;
        private bool sequenceStickCentered;

        private uint ReadSequenceButtons(CampaignPrompt prompt, Pose? head, GripState left, nint local,
            long displayTime, PhysicalCrouch physicalCrouch, VrFitProfile fit, ButtonState thumbRest, ButtonState sprintClick, ButtonState leftClick, long now)
        {
            if(prompt is >= CampaignPrompt.Revive and <= CampaignPrompt.Strike)
                return CinematicInput(prompt,head,fit,now);
            if(prompt is >= CampaignPrompt.PullLeft and <= CampaignPrompt.Rise)
                return PullInput(prompt,head,now);
            if(pullCue!=CampaignPrompt.None)ResetPull();
            if (prompt != sequencePrompt)
            {
                sequencePrompt = prompt;
                moduleClicks = default;
                visionTrigger = default;
                sequenceButton = default;
                sequenceStickCentered = false;
                leftSqueezeHeld = false;
                leftGesture = default;
                leftPunch = rightPunch = default;
                meleeUntil = 0;
                clickArmed = clickHeld = false;
                suitPads = default;
                suitGesture = default;
                moduleClicks = default; noPadMode = default;
            }

            if (prompt is CampaignPrompt.Nanovision or CampaignPrompt.VisionOff)
                return visionTrigger.Update(ReadButton(buttonActions[ZoomButtonIndex], AimZoomButton.Name),
                    head, LeftGrip, true, now);

            if (HasGripInteraction(prompt))
            {
                leftSqueezeHeld = left.Active != 0 && GripPressed(left.Value, leftSqueezeHeld);
                var squeeze = new ButtonState { Active = left.Active, Pressed = leftSqueezeHeld ? 1u : 0u };
                return sequenceButton.Update(InteractButton with { Tap = FreeLeftGrip }, squeeze.Active, squeeze.Pressed, now);
            }

            uint suitMask = SequenceSuitButtons(prompt);
            if (suitMask != 0)
            {
                if (prompt == CampaignPrompt.SuitModules)
                    return now<moduleCloseGuard?0u:moduleClicks.Update(now, leftClick.Active != 0, leftClick.Pressed != 0, false);
                var input = ChooseSuitInput(thumbRest, sprintClick, moving: false);
                uint suit = ReadSuitButtons(input, false, false, head, local, displayTime, fit, now, TouchSuitAvailable);
                return suit & suitMask;
            }

            if (prompt is CampaignPrompt.Crouch or CampaignPrompt.Slide or CampaignPrompt.Jump or CampaignPrompt.Ledge)
            {
                bool swapped = fit?.RightStickMovement == true;
                var stick = ReadStick(swapped ? moveAction : turnAction, swapped ? "left" : "right");
                if (stick.Active == 0) sequenceStickCentered = false;
                else if (MathF.Abs(stick.Y) < StanceThreshold) sequenceStickCentered = true;
                uint stance = sequenceStickCentered ? Stance(stick.Y) : 0;
                if (prompt is CampaignPrompt.Crouch or CampaignPrompt.Slide)
                    return (physicalCrouch?.Apply(stance & Crouch, now) ?? (stance & Crouch)) & Crouch;
                return stance & 0x1000;
            }

            if (prompt is CampaignPrompt.PowerKick or CampaignPrompt.Padlock or CampaignPrompt.Special)
            {
                bool leftHit = leftPunch.Update(head, LeftGrip, LeftSqueeze >= 0.88f, now);
                bool rightHit = rightPunch.Update(head, RightGrip, RightSqueeze >= 0.88f, now);
                if ((leftHit || rightHit) && now >= meleeUntil + 280) meleeUntil = now + 110;
                var fireMode = (fit?.Controls ?? VrButtonBindings.Default).FireMode;
                return PollFireModeClick(true, prompt, fireMode) | (now < meleeUntil ? Melee : 0);
            }

            var control = SequenceButtonControl(prompt);
            if (control.Index < 0) return 0;
            var button = prompt == CampaignPrompt.LeaveGun ? ReadButton(buttonActions[control.Index], control.Binding.Name) :
                ReadOnFootButton(control.Index, control.Binding.Name, fit?.Controls ?? VrButtonBindings.Default);
            return sequenceButton.Update(control.Binding, button.Active, button.Pressed, now);
        }

        internal static uint SequenceSuitButtons(CampaignPrompt prompt) => prompt switch
        {
            CampaignPrompt.Armor => 0x0100u,
            CampaignPrompt.Cloak => 0x0200u,
            CampaignPrompt.SuitModules => 0x0020u,
            _ => 0
        };

        private static (int Index, ButtonBinding Binding) SequenceButtonControl(CampaignPrompt prompt) =>
            prompt switch
            {
                CampaignPrompt.OpenVisor or CampaignPrompt.CloseVisor =>
                    (VisorButtonIndex, Buttons[VisorButtonIndex]),
                CampaignPrompt.LeaveGun => (VisorButtonIndex, Buttons[VisorButtonIndex] with { Tap = Interact }),
                CampaignPrompt.ZoomVisor or CampaignPrompt.VehicleSecondary => (ZoomButtonIndex, AimZoomButton),
                CampaignPrompt.Tag or CampaignPrompt.Fire or CampaignPrompt.ThrowObject or CampaignPrompt.VehiclePrimary =>
                    (TriggerButtonIndex, Buttons[TriggerButtonIndex]),
                CampaignPrompt.WeaponSetup => (0, Buttons[0] with { Tap = 0 }),
                CampaignPrompt.Explosives => (ExplosivesButtonIndex, RifleItemButton with { Tap = 0 }),
                CampaignPrompt.DetachGun => (SuitClickIndex, SuitButton with { Tap = Melee, Hold = 0 }),
                _ => (-1, default(ButtonBinding))
            };

        public void Poll(bool focused, Vector2? heading, nint local, long displayTime, Pose? head,
            bool menuOpen, bool upgradesOpen, bool upgradePointer, bool pausePointer, bool resumePause,
            RiflePosePublisher rifle, PhysicalCrouch physicalCrouch, RoomScaleMovement roomScale, bool weaponMenuOpen,
            bool measuringReach, Quaternion? bodyHeading, VrFitProfile fit, VehicleSeat vehicleSeat,
            CampaignPrompt prompt = CampaignPrompt.None, bool sequencePose = false, bool trackModulesHands = false, bool visorActive = false,
            bool gameplayPause = false, int sceneRevision = 0, bool renderable = true, uint usePid = 0, bool tutorialClickFrame = false)
        {
            padsAllowed = focused && (renderable || sequencePose) && head.HasValue && !menuOpen && !upgradesOpen &&
                !pausePointer && !resumePause && !gameplayPause && !weaponMenuOpen && vehicleSeat == VehicleSeat.OnFoot &&
                (!sequencePose || prompt is CampaignPrompt.Armor or CampaignPrompt.Cloak);
            if (!padsAllowed || sceneRevision != carryScene) { suitPads = default; noPadMode = default; }
            // The first-sample lesson can publish Nanovision for a few frames
            // between repetitions of its locked Modules instruction.
            long lessonNow = Environment.TickCount64;
            if (!tutorialClickFrame || !sequencePose || !focused || !head.HasValue || sceneRevision != carryScene ||
                pausePointer || resumePause || gameplayPause || menuOpen || vehicleSeat != VehicleSeat.OnFoot)
                lessonPromptAt = 0;
            else if (prompt == CampaignPrompt.SuitModules) lessonPromptAt = lessonNow;
            else if (prompt == CampaignPrompt.Nanovision && lessonPromptAt > 0 && lessonNow - lessonPromptAt <= 180)
                prompt = CampaignPrompt.SuitModules;
            if(panelWasOpen && !upgradesOpen)moduleCloseGuard=Environment.TickCount64+500;
            panelWasOpen=upgradesOpen;
            if(!Swimming || !focused || sequencePose || menuOpen || upgradesOpen || weaponMenuOpen || vehicleSeat!=VehicleSeat.OnFoot || sceneRevision!=carryScene)strokes.Reset();
            if (!focused || (!renderable && !tutorialClickFrame) || !head.HasValue || pausePointer || resumePause || gameplayPause ||
                (menuOpen && !upgradesOpen) || weaponMenuOpen || vehicleSeat != VehicleSeat.OnFoot ||
                sceneRevision != carryScene || (sequencePose && prompt != CampaignPrompt.SuitModules))
                moduleClicks = default;
            if (!focused || !renderable || menuOpen || upgradesOpen || gameplayPause || sequencePose ||
                weaponMenuOpen || visorActive || pausePointer || vehicleSeat != VehicleSeat.OnFoot)
                rifle?.Scenery.Suspend();
            bool cellUse=CellDesk && (prompt is CampaignPrompt.None or CampaignPrompt.Use or CampaignPrompt.Grab) && focused && renderable && !sequencePose && !menuOpen &&
                !upgradesOpen && !gameplayPause && !weaponMenuOpen && !pausePointer && !visorActive && vehicleSeat==VehicleSeat.OnFoot;
            if(cellUse)prompt=CampaignPrompt.Use;
            bool keyboardUse = !cellHeld && !cellUse && fit?.KeyboardUse == true && usePid != 0 && !menuOpen && !upgradesOpen &&
                !weaponMenuOpen && !gameplayPause && !pausePointer && vehicleSeat == VehicleSeat.OnFoot;
            if (sceneRevision != carryScene || menuOpen || pausePointer || vehicleSeat != VehicleSeat.OnFoot)
                useKey.Cancel();
            RetainingSuitGrip = false;
            WeaponMenuClose = false;
            LeftSalute = false;
            WristFeed=null;ManualBoltPending = false;
            waistGrenade = heldMagazine = null;
            if (!renderable || sceneRevision != carryScene || !focused || menuOpen || upgradesOpen ||
                gameplayPause || sequencePose || vehicleSeat != VehicleSeat.OnFoot || visorActive || rifle == null)
            {
                handCarry = default;
                rightSqueezeHeld = false;
            }
            if (sceneRevision != carryScene)
            {
                carryScene = sceneRevision;
                scarabReload.PauseHand(false);
                grabRelease = default;
                leftGesture = default;
                leftSqueezeHeld = false;
            }
            if (menuOpen || sequencePose || vehicleSeat != VehicleSeat.OnFoot || rifle == null) salute = default;
            RightFingers = LeftFingers = 0;
            if (!focused) { sceneGesture=default; Deactivate(); return; }
            var active = new ActiveActionSet { Set = actionSet };
            var sync = new SyncActionSets { Type = 61, Count = 1, Sets = &active };
            int result = xrSyncActions(session, &sync);
            if (result == 0 && nativePimax) TraceBindings();
            if (result == 8) { Deactivate(); return; } // XR_SESSION_NOT_FOCUSED.
            Check(result, "Sync movement actions", instance);
            var controls = fit?.Controls ?? VrButtonBindings.Default;
            if (controls != previousGameplayControls)
            {
                previousGameplayControls = controls;
                Array.Clear(buttonLatches);
                manualSprint = default;
                pauseInput = default;
                sequenceButton = default;
                suitPads = default;
                suitGesture = default;
                clickArmed = clickHeld = false;
            }
            var thumbRest = suitThumbRestAction != 0 ? ReadButton(suitThumbRestAction, "suit thumb rest") : default;
            var leftClick = ReadButton(buttonActions[SuitClickIndex], SuitButton.Name);
            var sprintClick = controls.Sprint == VrButton.LeftStick ? leftClick : ReadPhysicalButton(controls.Sprint, "Sprint");
            bool specialScene=prompt is >= CampaignPrompt.Revive and <= CampaignPrompt.Strike;
            if(!specialScene || menuOpen || gameplayPause || upgradesOpen || pausePointer || !head.HasValue)sceneGesture=default;
            if (sequencePose || (!menuOpen && !upgradesOpen && (specialScene || prompt is >= CampaignPrompt.PullLeft and <= CampaignPrompt.Rise)))
            {
                grabRelease = default;
                if (!holdingSequencePose) Deactivate();
                holdingSequencePose = true;
                RightAim = aimSpace != 0 ? ReadControllerPose(aimAction, aimSpace, local, displayTime, 15) : null;
                RightGrip = gripSpace != 0 ? ReadControllerPose(gripAction, gripSpace, local, displayTime, 15) : null;
                LeftGrip = supportSpace != 0 ? ReadControllerPose(supportAction, supportSpace, local, displayTime, 15) : null;
                RightSqueeze = ReadGrip(buttonActions[RightGripButtonIndex], "right").Value;
                GripState left = ReadGrip(buttonActions[InteractButtonIndex], "left");
                LeftSqueeze = left.Value;
                long poseTime = Environment.TickCount64;
                if (fingerBindings && RightGrip.HasValue) RightFingers = ReadFingerInputs(0, poseTime);
                if (fingerBindings && LeftGrip.HasValue) LeftFingers = ReadFingerInputs(1, poseTime);
                RifleAim = ReadPalmAim(fit, poseTime);
                TouchSuitAvailable = thumbRest.Active != 0;
                uint promptedButtons = specialScene && (menuOpen || gameplayPause || upgradesOpen || pausePointer) ? 0 : ReadSequenceButtons(prompt, head, left, local, displayTime, physicalCrouch,
                    fit, thumbRest, sprintClick, leftClick, poseTime);
                sequenceUseHeld = left.Active != 0 && GripPressed(left.Value, sequenceUseHeld);
                promptedButtons = useKey.Route(promptedButtons, prompt, keyboardUse, usePid,
                    left.Active != 0 && LeftGrip.HasValue, sequenceUseHeld, poseTime);
                if (promptedButtons != previousButtons)
                    Console.WriteLine($"Quest sequence input tick={poseTime} prompt={prompt} mask=0x{promptedButtons:X5}.");
                previousButtons = promptedButtons;
                if(specialScene && promptedButtons!=0)promptedButtons|=(uint)prompt<<24;
                publisher.Write(0, 0, 0, promptedButtons, true, seat: vehicleSeat);
                return;
            }
            if (holdingSequencePose)
            {
                Deactivate();
                ResetPull(); holdingSequencePose = false;
            }
            TouchSuitAvailable = thumbRest.Active != 0;

            var move = ReadStick(moveAction, "left");
            var turn = ReadStick(turnAction, "right");
            if(fit?.RightStickMovement==true) (move,turn)=(turn,move);
            long now = Environment.TickCount64;
            if (vehicleSeat != lastVehicleSeat || menuOpen)
            {
                visionTrigger = default;
                lastVehicleSeat = vehicleSeat;
                turretAim = default;
                turretLeftHeld = turretRightHeld = false;
                vehicleSticks = default;
                Array.Clear(vehicleLatches);
                vehicleHornLatch = default;
            }
            bool rifleMode = rifle != null;
            bool pointerMenu = upgradePointer || pausePointer;
            bool readAim = pointerMenu || (rifleMode && !menuOpen);
            RightAim = readAim && aimSpace != 0 ? ReadControllerPose(aimAction, aimSpace, local, displayTime, 15) : null;
            LeftMenuAim = upgradePointer && leftAimSpace != 0
                ? ReadControllerPose(leftAimAction, leftAimSpace, local, displayTime, 15) : null;
            MenuTrigger = upgradePointer ? ReadButton(buttonActions[ZoomButtonIndex], AimZoomButton.Name) :
                pointerMenu ? ReadButton(buttonActions[^1], Buttons[^1].Name) : default;
            if (pausePointer && !upgradePointer)
            {
                ButtonState confirm = ReadButton(buttonActions[0], NativeAccept.Name);
                if (confirm.Active != 0)
                    MenuTrigger = MenuTrigger with { Active = 1, Pressed = MenuTrigger.Pressed | confirm.Pressed };
            }
            NativeMenuBack = false;
            bool nativePause = menuOpen && !upgradesOpen && !pausePointer;
            PauseRoute pauseRoute = pausePointer ? PauseRoute.VrMenu : nativePause ? PauseRoute.NativeMenu :
                !upgradesOpen && (vehicleSeat is VehicleSeat.OnFoot or VehicleSeat.Gunner) ? PauseRoute.Gameplay : PauseRoute.Disabled;
            ButtonState pauseButton = pauseRoute == PauseRoute.Gameplay
                ? controls.Pause == VrButton.Unbound ? ReadButton(recoveryMenuAction, "Open pause menu") : ReadPhysicalButton(controls.Pause, "Pause")
                : ReadButton(buttonActions[PauseButtonIndex], Buttons[PauseButtonIndex].Name);
            var pause = pauseInput.Update(pauseRoute, pauseButton, now);
            if (!nativePause)
            {
                nativeAccept = default;
                nativeMoveArmed = false;
            }
            if (pausePointer || nativePause)
            {
                grabRelease.PauseHand(gameplayPause);
                leftGesture.PauseHand(gameplayPause);
                Array.Clear(buttonLatches);
                RifleAim = null;
                RightGrip = measuringReach && gripSpace != 0 ? ReadControllerPose(gripAction, gripSpace, local, displayTime, 15) : null;
                LeftGrip = measuringReach && supportSpace != 0 ? ReadControllerPose(supportAction, supportSpace, local, displayTime, 15) : null;
                RightSqueeze = LeftSqueeze = 0;
                suitPads = default;
                suitGesture = default;
                moduleClicks = default; noPadMode = default;
                support = default;
                scarabReload.PauseHand(gameplayPause && fit?.ScarabManualReload == true);
                if (!scarabReload.PendingResume && !grabRelease.PendingResume && !leftGesture.PendingResume)
                    leftSqueezeHeld = false;
                meleeUntil = 0;
                autoSprint = default;
                loweredWeaponSprint = default;
                manualSprint = default;
                snapSteering = default;
                aimSample=0;
                previousFire=false;
                leftPunch = rightPunch = default;
                armed = turnArmed = displaced = turning = false;
                ButtonState back = ReadButton(buttonActions[ExplosivesButtonIndex], NativeCancel.Name);
                uint cancel = nativeCancel.Update(NativeCancel, back.Active, back.Pressed, now);
                bool cancelHeld = cancel != 0;
                NativeMenuBack = cancelHeld && !nativeCancelHeld || pause.Back;
                nativeCancelHeld = cancelHeld;
                uint nativeActions = 0;
                if (nativePause)
                {
                    ButtonState accept = ReadButton(buttonActions[0], NativeAccept.Name);
                    nativeActions = nativeAccept.Update(NativeAccept, accept.Active, accept.Pressed, now) | cancel;
                    nativeMoveArmed = move.Active != 0 && (nativeMoveArmed || move.X * move.X + move.Y * move.Y <= DeadZoneSquared);
                }
                publisher.Write(nativeMoveArmed ? Math.Clamp(move.X, -1, 1) : 0,
                    nativeMoveArmed ? Math.Clamp(move.Y, -1, 1) : 0, 0,
                    nativeActions | (resumePause ? Buttons[PauseButtonIndex].Tap : pause.Button), true, seat: vehicleSeat,
                    vehicleMenu: vehicleSeat != VehicleSeat.OnFoot);
                return;
            }
            nativeCancel = default;
            nativeCancelHeld = false;
            if (vehicleSeat != VehicleSeat.OnFoot)
            {
                grabRelease = default;
                // Arms, gestures, and walking use the player context only.
                RifleAim = RightGrip = LeftGrip = null;
                RightSqueeze = LeftSqueeze = 0;
                scarabReload.ResetGrip(scarabReload.OwnsGrip);
                leftGesture = default;
                leftPunch = rightPunch = default;
                meleeUntil = 0;
                autoSprint = default;
                loweredWeaponSprint = default;
                manualSprint = default;
                support = default;
                suitPads = default;
                suitGesture = default;
                moduleClicks = default; noPadMode = default;
                armed = turnArmed = displaced = turning = false;
                Array.Clear(buttonLatches);

                bool gunner = vehicleSeat is VehicleSeat.Gunner or VehicleSeat.StationaryGun or VehicleSeat.ArmedDriver;
                var input = vehicleSticks.Route(vehicleSeat, new Vector2(move.X, move.Y), move.Active != 0,
                    new Vector2(turn.X, turn.Y), turn.Active != 0 && !gunner);
                Vector2 aim = gunner ? ReadTurretAim(local, displayTime, head, now) : input.Aim;
                if (vehicleSeat == VehicleSeat.StationaryGun)
                {
                    uint actions = VehicleButton(2, 0x4000, now) | VehicleButton(PauseButtonIndex, 0x0010, now) |
                        VehicleButton(SuitClickIndex, Melee, now) | VehicleButton(8, 0x10000, now);
                    publisher.Write(0, 0, aim.X, actions, true, aim.Y, vehicleSeat);
                    return;
                }
                var horn = ReadButton(rightStickClickAction, RightStickClick.Name);
                uint vehicleButtons = VehicleButton(2, 0x4000, now) |
                    (vehicleSeat == VehicleSeat.Gunner ? pause.Button : VehicleButton(PauseButtonIndex, 0, now, VehicleSeatPause)) |
                    VehicleButton(SuitClickIndex, 0x0001, now) |
                    vehicleHornLatch.Update(VehicleHorn, horn.Active, horn.Pressed, now);
                if (vehicleSeat is VehicleSeat.Driver or VehicleSeat.ArmedDriver)
                    vehicleButtons |= VehicleButton(0, 0x1000, now);
                if (vehicleSeat is VehicleSeat.ArmedDriver or VehicleSeat.Gunner)
                    vehicleButtons |= VehicleButton(TriggerButtonIndex, 0x10000, now) |
                        VehicleButton(ZoomButtonIndex, Zoom, now);
                publisher.Write(input.Drive.X, input.Drive.Y, aim.X, vehicleButtons, true,
                    aim.Y, vehicleSeat);
                return;
            }
            if (weaponMenuOpen != previousWeaponMenuOpen)
            {
                suitPads = default;
                suitGesture = default;
                moduleClicks = default; noPadMode = default;
                previousWeaponMenuOpen = weaponMenuOpen;
            }
            bool moveNeutral = move.X * move.X + move.Y * move.Y <= DeadZoneSquared;
            bool useThumbRest = TouchSuitAvailable && !upgradesOpen && !weaponMenuOpen;
            var suit = weaponMenuOpen
                ? ReadButton(rightStickClickAction, RightStickClick.Name)
                : upgradesOpen ? leftClick : ChooseSuitInput(thumbRest, sprintClick, !moveNeutral && !suitGesture.Held);
            WeaponMenuClose = weaponMenuCloseLatch.TryPress(weaponMenuOpen && suit.Active != 0, suit.Pressed != 0);
            uint suitButtons = weaponMenuOpen ? 0 : ReadSuitButtons(suit, menuOpen, upgradesOpen, head, local, displayTime, fit, now, useThumbRest);
            bool allowModules = now>=moduleCloseGuard && !weaponMenuOpen && (padsAllowed || upgradesOpen);
            uint modules = moduleClicks.Update(now, allowModules && leftClick.Active != 0,
                leftClick.Pressed != 0, upgradesOpen, !useThumbRest && !upgradesOpen && moveNeutral && controls.Sprint == VrButton.LeftStick);
            if (!useThumbRest && !upgradesOpen && controls.Sprint == VrButton.LeftStick) suitButtons = 0;
            if (modules != 0) { suitButtons = modules; noPadMode = default; suitPads = default; }
            bool holdingSuit = suitGesture.Held && (!useThumbRest || suitGesture.PanelRotation.HasValue);
            bool confirmationBlocksInput = suitGesture.ConfirmationBlocksInput(now);
            bool selectingSuit = (holdingSuit || confirmationBlocksInput) && !menuOpen;
            bool suitUpgrades = upgradesOpen && !weaponMenuOpen;
            if (!suitUpgrades) modulesCloseUntil = 0;
            if (suitUpgrades && now < modulesCloseUntil) suitButtons |= 0x0020u;
            if ((suitButtons & 0x0020u) == 0) tutorialCloseStart = 0;
            else if (trackModulesHands && tutorialCloseStart == 0) tutorialCloseStart = now;
            if (tutorialCloseStart != 0 && now - tutorialCloseStart >= 16)
                suitButtons &= ~0x0020u;
            bool preserveSupport = selectingSuit || suitUpgrades || (!menuOpen && useThumbRest && suitGesture.Held);
            bool readGrips = rifleMode && (!menuOpen || weaponMenuOpen || suitUpgrades);
            RightGrip = readGrips && gripSpace != 0 ? ReadControllerPose(gripAction, gripSpace, local, displayTime, 15) : null;
            LeftGrip = readGrips && supportSpace != 0 ? ReadControllerPose(supportAction, supportSpace, local, displayTime, 15) : null;
            uint heldGrab = rifleMode ? rifle.ReadHeldGrab(now) : 0;
            uint grabThrow = 0;
            ScarabReloadMount? reloadMount = rifleMode && fit?.ScarabManualReload == true
                ? rifle.ReadScarabReloadMount(now) : null;
            WristFeed=fit?.ScarabManualReload==true ? reloadMount : rifleMode ? rifle.ReadScarabReloadMount(now) : null;
            var indexPress = ReadButton(buttonActions[ZoomButtonIndex], AimZoomButton.Name);
            bool useTracked = false;
            bool canStartReload = false;
            Vector3 reloadShoulder = default, weaponDown = default;
            Vector3? reloadSocket = null;
            Quaternion? dockRotation = null;
            if (rifleMode)
            {
                GripState primaryGrip = ReadGrip(buttonActions[RightGripButtonIndex], "right");
                RightSqueeze = primaryGrip.Value;
                rightSqueezeHeld = primaryGrip.Active != 0 && GripPressed(primaryGrip.Value, rightSqueezeHeld);
                GripState left = ReadGrip(buttonActions[InteractButtonIndex], "left");
                LeftSqueeze = left.Value;
                if (fingerBindings)
                {
                    if (RightGrip.HasValue) RightFingers = ReadFingerInputs(0, now);
                    if (LeftGrip.HasValue) LeftFingers = ReadFingerInputs(1, now);
                }
                leftSqueezeHeld = left.Active != 0 && GripPressed(left.Value, leftSqueezeHeld);
                bool playProps=fit?.IndependentHands == true && focused && !pausePointer && readGrips && renderable && !menuOpen && !upgradesOpen && !gameplayPause &&
                    !sequencePose && !weaponMenuOpen && !visorActive && !selectingSuit &&
                    vehicleSeat==VehicleSeat.OnFoot && head.HasValue;
                var scenery=rifle.Scenery;
                uint sceneContact=rifle.SceneContact(now);
                bool leftAvailable=heldGrab==0 && !handCarry.LeftOnly && !support.ConsumesGrip &&
                    !support.IsInteracting && !leftGesture.ConsumesGrip && !scarabReload.OwnsGrip &&
                    !grabRelease.PendingResume && !leftGesture.PendingResume && !scarabReload.PendingResume;
                bool rightAvailable=(sceneContact&128)!=0 || handCarry.LeftOnly || rifle.ReadUnarmed(now) || heldGrab!=0;
                if (fit?.IndependentHands != true) scenery.Suspend();
                else scenery.PollScene(now,sceneContact,
                    playProps && left.Active!=0 && LeftGrip.HasValue,playProps && primaryGrip.Active!=0 && RightGrip.HasValue,
                    leftAvailable && !cellUse && !cellHeld,rightAvailable,GripPressed(left.Value,scenery.Left),GripPressed(primaryGrip.Value,scenery.Right),prompt);
                // Only a matching prop may take a generic prompt. A door or switch
                // keeps its existing controller and optional keyboard routing.
                bool propPrompt = !cellUse && scenery.Hint != 0 &&
                    (prompt == CampaignPrompt.Grab || SceneGrips.PromptAllows(sceneContact, prompt));
                if(scenery.Left)leftSqueezeHeld=false;
                if(scenery.Right)rightSqueezeHeld=false;
                var squeeze = new ButtonState { Active = left.Active, Pressed = leftSqueezeHeld ? 1u : 0u };
                Pose? palmAim = ReadPalmAim(fit, now);
                bool wasSupporting = support.IsSupporting;
                bool freshMainPose = readGrips && RightGrip.HasValue && palmAim.HasValue;
                if (!trackModulesHands && preserveSupport && wasSupporting &&
                    (suitUpgrades || (!freshMainPose && now - cachedSupportAt <= 160)))
                {
                    // Right-hand pointing in Suit Upgrades must not move the held rifle.
                    RightGrip = cachedSupportRight;
                    palmAim = cachedSupportAim;
                }
                // A confirmed door or switch wins a NEW squeeze only. Never disturb an existing hold.
                bool directUse = !propPrompt && !scenery.Left && CampaignUse.Direct(prompt) && heldGrab == 0 && !handCarry.LeftOnly &&
                    !grabRelease.PendingResume && !leftGesture.ConsumesGrip && !preserveSupport &&
                    !menuOpen && !upgradesOpen && !weaponMenuOpen;
                WeaponSupport? foregrip = (wasSupporting || (prompt != CampaignPrompt.EnterVehicle && !directUse)) &&
                    (!menuOpen || (suitUpgrades && wasSupporting)) &&
                    RightGrip.HasValue && head.HasValue ? rifle.ReadSupport(now) : null;
                // The world object ID can arrive a frame after the controller.
                // While waiting, the same squeeze must not start a new pickup.
                bool handActionsAvailable = !menuOpen && !selectingSuit && !grabRelease.PendingResume && !scenery.Left;
                uint grenadeCount = rifle.ReadBeltGrenadeCount();
                bool grenadesAvailable = rifle.ReadGrenadesAvailable(now);
                Vector3? grenadeTarget = null;
                Quaternion? inventoryHeading = null;
                if (head is Pose eyes)
                {
                    inventoryHeading = bodyHeading ?? new Quaternion(eyes.Qx, eyes.Qy, eyes.Qz, eyes.Qw);
                    grenadeTarget = CampaignLeftGrip.GrenadePosition(eyes, inventoryHeading.Value, fit);
                    if (fit?.ScarabManualReload == true)
                        reloadShoulder = ShoulderMagazinePosition(shoulderReference.Eyes(eyes), inventoryHeading.Value, fit);
                    Vector3 right = LevelInventoryRight(inventoryHeading.Value);
                    inventoryRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-right.Z, right.X));
                }
                Pose? reloadHand = LeftGrip;
                if (reloadHand == null && reloadMount.HasValue && left.Active != 0 &&
                    readGrips && handActionsAvailable && supportSpace != 0)
                    reloadHand = ReadControllerPose(supportAction, supportSpace, local, displayTime, 3);
                if (reloadMount is ScarabReloadMount mount && head.HasValue &&
                    palmAim is Pose weapon &&
                    TryReadAimRotation(weapon, out Quaternion weaponRotation))
                {
                    dockRotation = weaponRotation;
                    reloadSocket = ReloadPosition(weapon) + Vector3.Transform(mount.Socket, weaponRotation);
                    weaponDown = Vector3.Transform(-Vector3.UnitY, weaponRotation);
                }
                bool reloadAvailable = (head.HasValue || scarabReload.PendingResume) && handActionsAvailable && !visorActive &&
                    !suitGesture.Held && heldGrab == 0 && !leftGesture.HoldingGrenade;
                bool atTemple = reloadMount.HasValue && head is Pose reloadEyes && reloadHand is Pose templeHand &&
                    CampaignLeftGrip.IsAtTemple(reloadEyes, templeHand);
                bool wasHoldingMagazine = scarabReload.HoldingMagazine;
                bool wasGuiding = scarabReload.Guiding, wasSliding = scarabReload.Sliding;
                Quaternion? wristRotation = reloadHand is Pose trackedWrist && TryReadAimRotation(trackedWrist, out Quaternion wristQ)
                    ? wristQ : null;
                bool visibleHands = renderable && head.HasValue && RightGrip.HasValue && palmAim.HasValue && reloadHand.HasValue;
                if (scarabReload.PendingResume && fit?.ScarabManualReload != true) scarabReload.PauseHand(false);
                scarabReload.Update(reloadMount, reloadAvailable, left.Active != 0,
                    leftSqueezeHeld, reloadHand is Pose offHandPose ? ReloadPosition(offHandPose) : null,
                    reloadShoulder, reloadSocket, now, inventoryHeading, wristRotation, dockRotation,
                    allowPropGrab: readGrips && LeftGrip.HasValue && !wasSupporting && !support.IsInteracting &&
                        !atTemple && !HasGripInteraction(prompt) && !leftGesture.ConsumesGrip &&
                        (indexPress.Active == 0 || indexPress.Pressed == 0),
                    renderable: visibleHands);
                ScarabBoltFingers? boltFingers = null;
                if (reloadAvailable && reloadMount is { Bolt: not null } slider &&
                    (slider.Nova ? slider.BoltOpen && !slider.MagazineOut :
                        !wasSupporting && !support.IsInteracting && !atTemple && !scarabReload.HoldingMagazine) &&
                    readGrips && (slider.Nova ? left.Active != 0 : indexPress.Active != 0 && !leftSqueezeHeld) &&
                    (slider.Nova ? reloadHand : LeftGrip) is Pose boltHand &&
                    palmAim is Pose boltAim && TryReadAimRotation(boltAim, out Quaternion boltRotation))
                {
                    Vector3 grip = ReloadPosition(boltAim);
                    Quaternion inverse = Quaternion.Conjugate(boltRotation);
                    if (!slider.Nova)
                        boltFingers = new(default, default, Vector3.Transform(ReloadPosition(boltHand) - grip, inverse),
                            ReloadPosition(boltHand), Vector3.Transform(Vector3.UnitZ, boltRotation));
                    else if (rifle.ReadMenuHand(boltHand, now) is MenuHandPose glove)
                        boltFingers = new(Vector3.Transform(glove.IndexTip - grip, inverse),
                            Vector3.Transform(glove.PinkyPad - grip, inverse));
                }
                bool sliderPressed = reloadMount is { Nova: true } ? leftSqueezeHeld :
                    indexPress.Active != 0 && indexPress.Pressed != 0;
                if (sliderPressed && !pinchButtonDown && reloadMount is { Nova: false } && boltFingers == null)
                {
                    string reason = !reloadAvailable ? "context" : wasSupporting ? "support" :
                        support.IsInteracting ? "interaction" : atTemple ? "temple" :
                        scarabReload.HoldingMagazine ? "held-object" : leftSqueezeHeld ? "grip" :
                        !readGrips || LeftGrip == null || palmAim == null ? "tracking" : "no-target";
                    Console.WriteLine($"VR pinch unavailable tick={now} reason={reason}");
                }
                pinchButtonDown = sliderPressed;
                scarabReload.UpdateBolt(reloadMount, boltFingers, sliderPressed, now);
                if (reloadMount is { Nova: false } && ((!wasGuiding && scarabReload.Guiding) ||
                    (!wasSliding && scarabReload.Sliding))) Vibrate(leftHaptic, fit?.Haptics ?? 0);
                IndexSlider = reloadMount is { Nova: false };
                ManualBoltPending = reloadAvailable &&
                    reloadMount is { BoltOpen: true, MagazineOut: false, Loaded: > 0, Bolt: not null };
                if (scarabReload.HoldingMagazine && LeftGrip == null) LeftGrip = reloadHand;
                bool reloadOwnsGrip = scarabReload.OwnsGrip;
                if (reloadOwnsGrip)
                {
                    support = default;
                    handActionsAvailable = false;
                    foregrip = null;
                }
                if (weaponMenuOpen) support = default;
                bool resumingObject = grabRelease.PendingResume || leftGesture.PendingResume;
                RifleAim = support.Update(reloadOwnsGrip || resumingObject ? default : squeeze, palmAim, LeftGrip,
                    heldGrab == 0 && !weaponMenuOpen ? foregrip : null, preserveSupport, now,
                    canInteract: heldGrab == 0 && handActionsAvailable && !propPrompt && HasGripInteraction(prompt));
                useTracked = left.Active != 0 && LeftGrip.HasValue && handActionsAvailable && !propPrompt &&
                    !support.IsSupporting && !reloadOwnsGrip && heldGrab == 0 && !resumingObject;
                bool canCarry = fit?.IndependentHands == true && focused && renderable && readGrips && freshMainPose && LeftGrip.HasValue &&
                    primaryGrip.Active != 0 && left.Active != 0 && !menuOpen && !upgradesOpen &&
                    !selectingSuit && !preserveSupport && !weaponMenuOpen && !gameplayPause && !sequencePose &&
                    vehicleSeat == VehicleSeat.OnFoot && !visorActive && heldGrab == 0 &&
                    !leftGesture.ConsumesGrip && !reloadOwnsGrip && !resumingObject && !support.IsInteracting;
                bool previouslyLeft = handCarry.LeftOnly;
                uint priorDrop = handCarry.DropItem;
                RifleAim = handCarry.Update(now, foregrip?.Item ?? 0, support.Item, canCarry,
                    leftSqueezeHeld, rightSqueezeHeld, LeftGrip, RifleAim);
                if (handCarry.ReturnDistance is float distanceToHand)
                    Console.WriteLine($"VR hand return tick={now} item={foregrip?.Item ?? 0} gapMm={(int)MathF.Round(distanceToHand*1000)} radiusMm={(int)MathF.Round(HandCarry.Reach*1000)} accepted={handCarry.Caught}");
                if (previouslyLeft != handCarry.LeftOnly || priorDrop == 0 && handCarry.DropItem != 0)
                    Console.WriteLine($"VR hand ownership tick={now} item={foregrip?.Item ?? 0} leftOnly={handCarry.LeftOnly} release={handCarry.DropItem}");
                if (wasSupporting && reloadMount is ScarabReloadMount bracedMount &&
                    RifleAim is Pose bracedAim && TryReadAimRotation(bracedAim, out Quaternion bracedRotation))
                {
                    reloadSocket = ReloadPosition(bracedAim) + Vector3.Transform(bracedMount.Socket, bracedRotation);
                    weaponDown = Vector3.Transform(-Vector3.UnitY, bracedRotation);
                }
                if (menuOpen || selectingSuit || visorActive)
                {
                    if (grabRelease.PendingResume) grabRelease = default;
                    if (leftGesture.PendingResume) leftGesture = default;
                }
                grabThrow = grabRelease.Update(heldGrab, left.Active != 0 && LeftGrip.HasValue &&
                    (grabRelease.PendingResume ? visibleHands : handActionsAvailable),
                    leftSqueezeHeld, support.IsInteracting && prompt == CampaignPrompt.Grab, now);
                leftGesture.Update(squeeze, head, LeftGrip, heldGrab == 0 && readGrips && handActionsAvailable,
                    support.IsSupporting || support.IsInteracting, now, grenadesAvailable, bodyHeading, fit, visibleHands);
                if (scarabReload.ShowingRelease || grabRelease.ShowingRelease || leftGesture.ShowingRelease)
                    LeftSqueeze = 1f;
                if (scarabReload.HeldMagazine is Vector3 magazinePosition)
                {
                    Quaternion gripRotation = scarabReload.GuidedGrip is Pose guided
                        ? new Quaternion(guided.Qx, guided.Qy, guided.Qz, guided.Qw)
                        : wristRotation ?? inventoryRotation;
                    var held = HoldMagazineInPalm(magazinePosition, gripRotation, reloadMount?.Nova == true, scarabReload.PalmOffset);
                    heldMagazine = PlaceInventoryProp(held.Position, held.Rotation);
                    if (!wasHoldingMagazine && scarabReload.HoldingMagazine) Vibrate(leftHaptic, fit?.Haptics ?? 0);
                }
                if (grenadeTarget is Vector3 grenadePosition && !menuOpen && !selectingSuit && !visorActive && heldGrab == 0 &&
                    grenadeCount > (leftGesture.HoldingGrenade ? 1u : 0u))
                    waistGrenade = PlaceInventoryProp(grenadePosition, inventoryRotation);
                canStartReload = !scarabReload.PendingResume && reloadAvailable && reloadSocket.HasValue && !support.IsInteracting && !leftGesture.ConsumesGrip;
                LeftSalute = salute.Update(head, LeftGrip,
                    readGrips && left.Active != 0 && handActionsAvailable && !suitGesture.Held && !visorActive &&
                    heldGrab == 0 && !support.IsSupporting && !support.IsInteracting && !leftGesture.ConsumesGrip &&
                    !HasGripInteraction(prompt), LeftSqueeze, LeftFingers, now);
                RetainingSuitGrip = preserveSupport && support.IsSupporting;
                if (!support.IsSupporting)
                {
                    cachedSupportRight = cachedSupportAim = null;
                    cachedSupportAt = 0;
                }
                else if (freshMainPose)
                {
                    cachedSupportRight = RightGrip;
                    cachedSupportAim = palmAim;
                    cachedSupportAt = now;
                }
                bool padlock = prompt == CampaignPrompt.Padlock;
                bool leftHit = leftPunch.Update(head, LeftGrip, !scarabReload.ShoulderSqueeze &&
                    heldGrab == 0 && readGrips && handActionsAvailable && !LeftSalute &&
                    !support.ConsumesGrip && !support.IsInteracting &&
                    (!leftGesture.ConsumesGrip || padlock) && LeftSqueeze >= 0.88f, now);
                bool rightHit = rightPunch.Update(head, RightGrip, !scenery.Right && heldGrab == 0 && readGrips && !menuOpen && !selectingSuit && (padlock || rifle.ReadUnarmed(now)) &&
                    RightSqueeze >= 0.88f, now);
                if ((leftHit || rightHit) && now >= meleeUntil + 280)
                {
                    meleeUntil = now + 110;
                    Console.WriteLine($"Quest fist gesture sent native melee input. tick={now} left={leftHit} right={rightHit}");
                }
                if (support.IsSupporting != wasSupporting)
                {
                    if (support.IsSupporting) Vibrate(leftHaptic,fit?.Haptics??0);
                    Console.WriteLine(support.IsSupporting ? "Left hand grabbed the rifle foregrip." :
                        $"Left hand released the rifle foregrip. tick={now} selector={selectingSuit} upgrades={suitUpgrades} " +
                        $"squeeze={left.Value:F2} active={left.Active} leftPose={LeftGrip.HasValue} rightPose={RightGrip.HasValue} " +
                        $"weapon={foregrip?.Item ?? 0}.");
                }
            }
            else scarabReload.ResetGrip(scarabReload.OwnsGrip);

            bool turnNeutral = turn.X * turn.X <= DeadZoneSquared;
            armed = move.Active != 0 && (armed || moveNeutral);
            turnArmed = !holdingSuit && turn.Active != 0 &&
                (turnArmed || turn.X * turn.X + turn.Y * turn.Y <= DeadZoneSquared);
            if (armed && !reported)
            {
                reported = true;
                Console.WriteLine("Quest left thumbstick active and centered.");
            }
            if (turnArmed && !turnReported)
            {
                turnReported = true;
                Console.WriteLine("Quest right thumbstick active and centered.");
            }
            bool selectorBlocksMovement = suitGesture.PanelRotation.HasValue &&
                (!suitGesture.Confirmed || confirmationBlocksInput);
            bool moving = armed && !moveNeutral && !selectorBlocksMovement;
            if (moving != displaced)
            {
                displaced = moving;
                Console.WriteLine($"Quest move tick={Environment.TickCount64} ({(moving ? move.X : 0):F2}, {(moving ? move.Y : 0):F2}).");
            }
            bool snapMode=fit?.TurnMode==1;
            float snapYaw=snapSteering.Update(snapMode && !menuOpen && !holdingSuit,turnArmed,turn.X,
                roomScale?.NativeYaw??float.NaN,fit?.SnapTurnAngle??30,now);
            bool rotating = snapMode ? snapYaw!=0 : turnArmed && !turnNeutral &&
                fit?.StickTurning!=false && fit?.TurnMode!=2;
            if (rotating != turning)
            {
                turning = rotating;
                Console.WriteLine($"Quest turn tick={Environment.TickCount64} {(rotating ? turn.X : 0):F2}.");
            }
            if (!Swimming && fit?.ControllerRelativeMovement == true && LeftGrip is Pose offHand && bodyHeading is Quaternion neutral)
            {
                var q = Quaternion.Conjugate(neutral) * new Quaternion(offHand.Qx, offHand.Qy, offHand.Qz, offHand.Qw);
                Vector3 forward = Vector3.Transform(-Vector3.UnitZ, q);
                Vector2 offHandHeading = new(forward.X,-forward.Z);
                if (offHandHeading.LengthSquared() >= 0.1f) heading = Vector2.Normalize(offHandHeading);
            }
            var relative = moving && heading.HasValue
                ? OrientMovement(new Vector2(move.X, move.Y), heading.Value) : Vector2.Zero;
            Pose? guide = focused && renderable && !Swimming && !sequencePose && !menuOpen && !upgradesOpen &&
                !weaponMenuOpen && !pausePointer && !gameplayPause && !upgradePointer && !holdingSuit &&
                !RightHandFree && vehicleSeat == VehicleSeat.OnFoot && RightGrip.HasValue &&
                rifle?.GuidedSwarm(now) == true ? RifleAim : null;
            var room = roomScale?.Request(head, armed && turnArmed && !holdingSuit &&
                MathF.Abs(turn.Y) < StanceThreshold, moving, rotating, now, guide) ?? default;
            if (!moving) relative = room.Walk;
            bool allowFire = !RightHandFree && ReleaseItem == 0 && heldGrab == 0 && (!rifleMode || (head.HasValue && RightAim.HasValue && !holdingSuit));
            bool allowHandActions = !menuOpen && !selectingSuit;
            uint stance = turnArmed && !upgradesOpen ? Stance(turn.Y) : 0;
            if (!menuOpen && !holdingSuit && physicalCrouch != null)
                stance = physicalCrouch.Apply(stance, now);
            uint gestures = !menuOpen && !holdingSuit ? leftGesture.Buttons(now) | (now < meleeUntil ? Melee : 0) : 0;
            bool sprintAllowed = moving && heading.HasValue && allowHandActions && !upgradesOpen &&
                (stance & Crouch) == 0 && physicalCrouch?.CanSprint != false;
            int sprintDelay = fit?.AutoSprintDelayMs ?? VrFitProfile.DefaultSprintDelayMs;
            bool armedSprint = rifleMode && !rifle.ReadUnarmed(now);
            bool runningWithWeapon = loweredWeaponSprint.Update(sprintAllowed && armedSprint && sprintDelay > 0,
                support.IsSupporting, RifleAim, new Vector2(move.X, move.Y));
            bool runningUnarmed = autoSprint.Update(sprintAllowed && !armedSprint, move.X, move.Y, now, sprintDelay);
            bool runningManually = manualSprint.Update(sprintAllowed && !weaponMenuOpen && modules == 0, sprintClick);
            uint sprint = runningWithWeapon || runningUnarmed || runningManually ? Sprint : 0;
            uint click = PollFireModeClick(allowHandActions && !weaponMenuOpen && !upgradesOpen, prompt, controls.FireMode);
            uint buttons = ReadButtons(suitButtons | stance | gestures | sprint | click | pause.Button | grabThrow,
                now, upgradesOpen, upgradePointer, allowFire, allowHandActions, rifleMode, visorActive || support.IsSupporting,
                controls, head, rifleMode && !weaponMenuOpen && !upgradePointer && heldGrab == 0 &&
                    !leftGesture.ConsumesGrip && !scarabReload.OwnsGrip && !support.IsInteracting, indexPress);
            if(prompt==CampaignPrompt.Steady && support.IsSupporting && (buttons&Zoom)!=0 && !weaponMenuOpen && !upgradesOpen)
                buttons |= Sprint;
            buttons = scarabReload.RouteButton(buttons, menuOpen ? null : reloadMount, canStartReload, now,
                reloadSocket.GetValueOrDefault(), weaponDown);
            buttons = useKey.Route(buttons, prompt, keyboardUse, usePid,
                useTracked && !leftGesture.ConsumesGrip, leftSqueezeHeld, now);
            if(!leftSqueezeHeld)cellHeld=false;
            if(cellUse && (buttons&FreeLeftGrip)!=0)cellHeld=true;
            if(cellHeld)buttons=(buttons&~FreeLeftGrip)|(cellUse?0x800000u:0u);
            bool fire=(buttons&0x10000)!=0 && !menuOpen;
            if(fire && !previousFire) Vibrate(rightHaptic,fit?.Haptics??0);
            previousFire=fire;
            swimPitch=0;
            if(focused && renderable && !sequencePose && !menuOpen && !upgradesOpen && !weaponMenuOpen && !pausePointer && !gameplayPause && !upgradePointer && !holdingSuit && vehicleSeat==VehicleSeat.OnFoot)
                SwimInput(now,head,heading,ref relative,ref buttons);
            if (upgradePointer) { relative = Vector2.Zero; rotating = false; }
            if(!Swimming && focused && renderable && !sequencePose && !menuOpen && !upgradesOpen && !weaponMenuOpen && !pausePointer && !gameplayPause && !upgradePointer && !holdingSuit && vehicleSeat==VehicleSeat.OnFoot && head.HasValue && (buttons>>24)==0)
                buttons|=0x80000000u;
            float viewPitch = swimPitch;
            if (guide is Pose guidedPose && TryReadAimRotation(guidedPose, out Quaternion aimRotation))
                {
                viewPitch = Math.Clamp(Vector3.Transform(-Vector3.UnitZ, aimRotation).Y, -.97f, .97f);
                if (MathF.Abs(viewPitch) < .0001f) viewPitch = .0001f; // zero means pitch control inactive
            }
            float stickYaw=snapMode?snapYaw:Math.Clamp(turn.X*(fit?.TurnSensitivity??100)/100f,-1,1);
            publisher.Write(Math.Clamp(relative.X, -1, 1), Math.Clamp(relative.Y, -1, 1),
                rotating ? stickYaw : room.Turn, buttons, armed || turnArmed || suit.Active != 0 || suitButtons != 0, pitch:viewPitch);
        }

        private uint ReadSuitButtons(ButtonState suit, bool menuOpen, bool upgradesOpen,
            Pose? head, nint local, long displayTime, VrFitProfile fit, long now, bool fromThumbRest)
        {
            if (!padsAllowed || menuOpen || upgradesOpen) return 0;
            if (!fromThumbRest)
            {
                // Controllers without thumb rests retain stationary suit shortcuts.
                var fallback = SuitButton with { Tap = 0x0100, Hold = 0x0200, HoldMs = 330 };
                return noPadMode.Update(fallback, suit.Active, suit.Pressed, now);
            }
            var right = cloakThumbRestAction != 0 ? ReadButton(cloakThumbRestAction, "Cloak thumb rest") : default;
            return SuitGesture.Mask(suitPads.Update(now, suit.Active != 0, suit.Pressed != 0,
                right.Active != 0, right.Pressed != 0));
        }

        public static bool HasGripInteraction(CampaignPrompt prompt) => prompt is CampaignPrompt.ReleaseSwarmer or CampaignPrompt.Use or CampaignPrompt.Pickup or
            CampaignPrompt.Swap or CampaignPrompt.Grab or CampaignPrompt.HoldDoor or CampaignPrompt.OpenDoor or
            CampaignPrompt.OpenGate or CampaignPrompt.FindAmmo or CampaignPrompt.ReloadCheckpoint or CampaignPrompt.EnterVehicle;

        private static bool TryReadAimRotation(Pose aim,out Quaternion q)
        {
            q=new Quaternion(aim.Qx,aim.Qy,aim.Qz,aim.Qw);
            if(q.LengthSquared() is not (>=0.5f and <=1.5f)) return false;
            q=Quaternion.Normalize(q);
            return true;
        }
        private uint PollFireModeClick(bool allowed, CampaignPrompt prompt, VrButton physicalButton)
        {
            if (!allowed)
            {
                clickArmed = clickHeld = false;
                return 0;
            }
            var button = ReadPhysicalButton(physicalButton, "Fire mode / contextual melee");
            if (button.Active == 0)
            {
                clickArmed = clickHeld = false;
                return 0;
            }
            if (button.Pressed == 0)
            {
                clickArmed = true;
                clickHeld = false;
                return 0;
            }
            if (!clickArmed) return 0;
            if (!clickHeld)
            {
                clickHeld = true;
                clickRoute = RightClickAction(prompt);
                Console.WriteLine(clickRoute == Melee ? "Quest button sent contextual melee." :
                    "Quest button requested the next fire mode.");
            }
            return clickRoute;
        }

        private static uint RightClickAction(CampaignPrompt prompt) =>
            prompt is CampaignPrompt.Padlock or CampaignPrompt.PowerKick or CampaignPrompt.Special ? Melee : FireMode;

        private Pose? ReadPalmAim(VrFitProfile fit, long now)
        {
            Pose? palmAim = RightAim;
            if (RightAim is Pose aimed && RightGrip is Pose palm)
            {
                aimed.X = palm.X; aimed.Y = palm.Y; aimed.Z = palm.Z;
                palmAim = aimed;
            }
            if (palmAim is Pose aim && fit != null && (fit.WeaponPitchTrim != 0 || fit.WeaponYawTrim != 0))
            {
                const float radians = MathF.PI / 180f;
                var trim = Quaternion.CreateFromYawPitchRoll(fit.WeaponYawTrim * radians, fit.WeaponPitchTrim * radians, 0);
                var q = Quaternion.Normalize(new Quaternion(aim.Qx, aim.Qy, aim.Qz, aim.Qw) * trim);
                palmAim = aim with { Qx=q.X, Qy=q.Y, Qz=q.Z, Qw=q.W };
            }
            if (palmAim is Pose trackedAim && fit?.ControllerSmoothing>0 && TryReadAimRotation(trackedAim,out Quaternion orientation))
            {
                long elapsed=now-aimSample;
                float alpha=elapsed is >0 and <100 ? 1-MathF.Exp(-elapsed/(fit.ControllerSmoothing==1?23f:43f)) : 1;
                smoothedAim=alpha==1 ? orientation : Quaternion.Slerp(smoothedAim,orientation,alpha);
                aimSample=now;
                palmAim=trackedAim with {Qx=smoothedAim.X,Qy=smoothedAim.Y,Qz=smoothedAim.Z,Qw=smoothedAim.W};
            }
            else aimSample=0;
            return palmAim;
        }

        private void Deactivate()
        {
            useKey.Cancel();
            sequenceUseHeld = false;
            modulesCloseUntil = 0;
            ResetPull(); holdingSequencePose = false;
            sequencePrompt = CampaignPrompt.None;
            sequenceButton = default;
            sequenceStickCentered = false;
            armed = turnArmed = false;
            clickArmed = clickHeld = false;
            displaced = turning = false;
            previousButtons = 0;
            autoSprint = default;
            loweredWeaponSprint = default;
            manualSprint = default;
            TouchSuitAvailable = false;
            vehicleSticks = default;
            turretAim = default;
            turretLeftHeld = turretRightHeld = false;
            Array.Clear(vehicleLatches);
            vehicleHornLatch = default;
            previousUpgradesOpen = previousUpgradePointer = previousWeaponMenuOpen = false;
            weaponMenuCloseLatch = default;
            RightAim = RifleAim = RightGrip = LeftGrip = null;
            support = default;
            handCarry = default;
            rightSqueezeHeld = false;
            scarabReload.ResetGrip(scarabReload.OwnsGrip);
            leftSqueezeHeld = false;
            leftGesture = default;
            LeftSalute = false;
            WristFeed=null;ManualBoltPending = false;
            salute = default;
            meleeUntil = 0;
            leftPunch = rightPunch = default;
            RightSqueeze = LeftSqueeze = 0;
            RightFingers = LeftFingers = 0;
            Array.Clear(indexFilter);
            Array.Clear(thumbFilter);
            MenuTrigger = default;
            LeftMenuAim = null;
            zoomNeedsRelease = true;
            visionTrigger = default;
            NativeMenuBack = nativeMoveArmed = nativeCancelHeld = false;
            nativeAccept = nativeCancel = default;
            pauseInput = default;
            suitPads = default;
            suitGesture = default;
            moduleClicks = default; noPadMode = default;
            Array.Clear(buttonLatches);
            grabRelease = default;
            publisher.Write(0, 0, 0, 0, false);
        }

        public void Dispose()
        {
            useKey.Dispose();
            publisher.Dispose();
            if (supportSpace != 0) xrDestroySpace(supportSpace);
            if (aimSpace != 0) xrDestroySpace(aimSpace);
            if (leftAimSpace != 0) xrDestroySpace(leftAimSpace);
            if (gripSpace != 0) xrDestroySpace(gripSpace);
            xrDestroyActionSet(actionSet);
        }
    }

    private static int TestSyntheticMovement()
    {
        QuestMovement.VerifyButtonRoutes();
        using var stick = new QuestStickPublisher();
        for (int i = 0; i < 205; i++)
        {
            float x = i >= 180 ? 0.7f : 0;
            float turn = i is >= 100 and < 140 ? 0.65f : 0;
            float stance = i is >= 110 and < 121 ? 0.9f :
                i is >= 145 and < 152 or >= 171 and < 178 ? -0.9f : 0;
            stick.Write(x, 0, turn, QuestMovement.Stance(stance), true);
            Thread.Sleep(16);
        }
        // Stop publishing while the stick is held to exercise the game's stale-input timeout.
        Thread.Sleep(500);
        return 0;
    }
}



// Forearm03






