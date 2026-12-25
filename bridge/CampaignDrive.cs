using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static unsafe partial class Program
{
    private sealed class CampaignDrive
    {
        public int Sequence { get; set; }
        public int Milliseconds { get; set; }
        public float Yaw { get; set; }
        public float YawSweep { get; set; }
        public bool ScenePass {get;set;}
        public float Pitch { get; set; }
        public float WeaponYaw { get; set; }
        public float LeanX { get; set; }
        public float LeanZ { get; set; }
        public float LeanSway { get; set; }
        public float HeadDrop { get; set; }
        public bool PhysicalCrouch { get; set; }
        public int CharacterSize { get; set; }
        public int StandingEyeCm { get; set; } = 156;
        public int ArmReachCm { get; set; }
        public float? CameraBaseYaw { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Turn { get; set; }
        public uint Buttons { get; set; }
        public bool FullBody { get; set; }
        public bool Foregrip { get; set; }
        public float? RightIndex { get; set; }
        public float? LeftIndex { get; set; }
        public float? RightThumb { get; set; }
        public float? LeftThumb { get; set; }
        public bool HoldGrenade { get; set; }
        public float FreeLeftSqueeze { get; set; }
        public float LeftHandLift { get; set; }
        public float LeftHandRoll { get; set; }
        public float[] LeftHandOrientation { get; set; }
        public float[] LeftHandOffset { get; set; }
        public bool StockHands { get; set; }
        public bool FixedOpticHands { get; set; }
        public bool WeaponMenuHand { get; set; }
        public bool ExclusiveScope { get; set; }
        public string Attachment { get; set; }
        public bool CaptureBurst { get; set; }
        public bool DesktopColor { get; set; }
        public float? TargetX { get; set; }
        public float? TargetY { get; set; }
        public float? JumpAtX { get; set; }
        public float Speed { get; set; } = .65f;
        public bool FaceTarget { get; set; }
    }

    private static int RunCampaignDrive(string directory, int gamePid, string log, bool compact, bool paced)
    {
        Directory.CreateDirectory(directory);
        string controls = Path.Combine(directory, "control.json");
        string status = Path.Combine(directory, "status.json");
        string preview = Path.Combine(directory, compact ? "latest.jpg" : "latest.png");
        var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        using var game = Process.GetProcessById(gamePid);
        using var headset = new TestPadEyeBridge(paced);
        using var hands = new RiflePosePublisher();
        using var pad = new QuestStickPublisher();
        var crouch = new PhysicalCrouch();
        CampaignSalute salute = default;
        var grabGrip = new GrabGripRelease();
        var standingFit = new VrFitProfile(StandingEyeCm: 156);
        using var hud = new CampaignHudState(log, reportVideo: true);
        using var overlays = new CampaignInterfaceSource();
        using var attachmentBridge = new UpgradesBridge();
        int attachmentSelected = -1;
        string[] equipped = Array.Empty<string>();
        CampaignInterfaceFrame renderedOverlay = default;
        using var visorMarkers = new TacticalVisorMarkerSource();
        using var visorCenter = new TacticalVisorSource();
        int visibleVisorMarkers = 0;
        string recording = DateTime.Now.ToString("HHmmss");
        EyeView* eyes = stackalloc EyeView[2];
        eyes[0] = new EyeView { Left = -.942f, Right = .698f, Up = .768f, Down = -.960f };
        eyes[1] = new EyeView { Left = -.698f, Right = .942f, Up = .768f, Down = -.960f };
        float[] grip = new float[12], handPoses = new float[14];
        CampaignDrive input = new() { Sequence = -1 };
        try
        {
            if (File.Exists(controls) && JsonSerializer.Deserialize<CampaignDrive>(File.ReadAllText(controls), json) is CampaignDrive previous)
                input.Sequence = previous.Sequence;
        }
        catch (IOException) { }
        catch (JsonException) { }
        var timer = Stopwatch.StartNew();
        long now, changeAt = 0, nextPoll = 0, nextImage = 0, nextStatus = 0, nextArchive = 0;
        long nextEyeSample = 0;
        bool calibrated = false;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out nint device, out _, out nint context));
        nint staging = 0;
        var menuSceneDepth = new WeaponMenuSceneDepth(device, context);
        SharedStereoFrame source = null;
        SceneSharpening filter = null;
        SceneSharpening desktopColor = null;
        StereoPairCapture rawCapture = null;
        string rawDirectory = Path.Combine(directory, "raw-pairs");
        long pairs = 0, latestEyeKey = 0;
        var menuViews = new Dictionary<long, (Pose Head, Pose Weapon, EyeView Left, EyeView Right)>();
        var menuViewOrder = new Queue<long>();
        int scopePairs = 0, worldPairs = 0;
        CampaignPrompt previousPrompt = CampaignPrompt.None;

        string actions = Path.Combine(directory, "actions.jsonl");
        try
        {
            while (!game.HasExited)
            {
                now = timer.ElapsedMilliseconds;
                if (now >= nextPoll)
                {
                    nextPoll = now + 45;
                    hud.Poll();
                    try
                    {
                        if (File.Exists(controls) && JsonSerializer.Deserialize<CampaignDrive>(File.ReadAllText(controls), json) is CampaignDrive command &&
                            command.Sequence != input.Sequence)
                        {
                            input = command;
                            changeAt = now;
                            File.AppendAllText(actions, JsonSerializer.Serialize(new { Milliseconds = now, Command = input }) + "\n");
                        }
                    }
                    catch (IOException) { }
                    catch (JsonException) { }
                }

                float sweepYaw = Math.Clamp(input.YawSweep, 0, 90) * MathF.Sin((now - changeAt) * MathF.Tau / 4000);
                long stageTime=now-changeAt;
                bool passScene=input.Sequence==110 && input.ScenePass;
                float sceneYaw=passScene?(stageTime<7100?-6:-18):input.Yaw;
                float scenePitch=passScene?(stageTime<7100?-27:-69):input.Pitch;
                Quaternion rotation = calibrated
                    ? Quaternion.CreateFromYawPitchRoll(Math.Clamp(sceneYaw + sweepYaw, -175, 175) * MathF.PI / 180,
                        Math.Clamp(scenePitch, -70, 65) * MathF.PI / 180, 0)
                    : Quaternion.Identity;
                float sway = calibrated ? Math.Clamp(input.LeanSway, 0, 0.08f) *
                    MathF.Sin((now - changeAt) * 0.017f) : 0;
                var position = calibrated ? new Vector3(Math.Clamp(input.LeanX, -.65f, .65f) + sway,
                    -Math.Clamp(input.HeadDrop, 0, .65f), Math.Clamp(input.LeanZ, -.65f, .65f)) : Vector3.Zero;
                var head = new Pose { X = position.X, Y = position.Y, Z = position.Z,
                    Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W };
                long stanceNow = Environment.TickCount64;
                if (input.PhysicalCrouch)
                {
                    crouch.Update(standingFit, standingFit.StandingEyeCm / 100f + position.Y,
                        hands.ReadStance(stanceNow), calibrated && !hud.MenuOpen && !hud.ScriptedCamera, stanceNow);
                    headset.StanceLift = crouch.CameraLift;
                }
                else headset.StanceLift = 0;
                var eyeOffset = Vector3.Transform(new Vector3(.031f, 0, 0), rotation);
                eyes[0].Pose = head;
                eyes[0].Pose.X -= eyeOffset.X; eyes[0].Pose.Y -= eyeOffset.Y; eyes[0].Pose.Z -= eyeOffset.Z;
                eyes[1].Pose = head;
                eyes[1].Pose.X += eyeOffset.X; eyes[1].Pose.Y += eyeOffset.Y; eyes[1].Pose.Z += eyeOffset.Z;
                headset.RoomTurnCameraYaw = input.CameraBaseYaw;
                bool eyesPublished = (!paced || now >= nextEyeSample) && headset.Publish(head, eyes);
                if (eyesPublished)
                {
                    calibrated = true;
                    nextEyeSample = now + 14;
                }

                NativeBodyPose? body = hands.ReadBody(Environment.TickCount64);
                var hand = input.FixedOpticHands
                    ? new Vector3(0, -.20f, -.53f)
                    : position + Vector3.Transform(new Vector3(.19f, -.25f, -.40f), rotation);
                Quaternion weaponRotation = (input.FixedOpticHands ? Quaternion.Identity : rotation) * Quaternion.CreateFromAxisAngle(Vector3.UnitY,
                    Math.Clamp(input.WeaponYaw, -60, 60) * MathF.PI / 180);
                var right = new Pose { X = hand.X, Y = hand.Y, Z = hand.Z, Qx = weaponRotation.X, Qy = weaponRotation.Y,
                    Qz = weaponRotation.Z, Qw = weaponRotation.W };
                Vector3 leftOffset = new(input.Foregrip ? .08f : -.19f,
                    -.25f + Math.Clamp(input.LeftHandLift, 0, .22f), input.Foregrip ? -.68f : -.43f);
                if (input.LeftHandOffset is { Length: 3 } relativeHand)
                    leftOffset = new Vector3(relativeHand[0], relativeHand[1], relativeHand[2]);
                var reach = position + Vector3.Transform(leftOffset, rotation);
                if (input.WeaponMenuHand && eyesPublished)
                {
                    menuViews[headset.Key] = (head, right, eyes[0], eyes[1]);
                    menuViewOrder.Enqueue(headset.Key);
                    if (menuViewOrder.Count > 96) menuViews.Remove(menuViewOrder.Dequeue());
                }
                var leftRotation = rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ,
                    Math.Clamp(input.LeftHandRoll, -90, 90) * MathF.PI / 180);
                if (input.LeftHandOrientation is { Length: 4 } orientation)
                {
                    var local = new Quaternion(orientation[0], orientation[1], orientation[2], orientation[3]);
                    if (local.LengthSquared() is >= 0.5f and <= 1.5f)
                        leftRotation = rotation * Quaternion.Normalize(local);
                }
                var left = new Pose { X = reach.X, Y = reach.Y, Z = reach.Z,
                    Qx = leftRotation.X, Qy = leftRotation.Y, Qz = leftRotation.Z, Qw = leftRotation.W };
                if(input.Sequence==110)
                {
                    long ms=now-changeAt;
                    bool l=ms is >=1200 and <5150 or >=7200 and <8480;
                    bool r=ms is >=2400 and <3800 or >=6200 and <9320;
                    float S(long t)=>Math.Clamp((ms-t)/420f,0,1);
                    var lp=new Vector3(-.195f,-.55f,-.49f);
                    var rp=new Vector3(.195f,-.55f,-.49f);
                    lp.Y+=.29f*(S(1480)-S(4540)+S(7400)-S(8540));
                    lp.X-=.055f*(S(1580)-S(3830));
                    if (input.LeftHandOffset is {Length:3} otherProp)
                        lp+=new Vector3(otherProp[0],otherProp[1],otherProp[2])*S(5560);
                    rp.Y+=.25f*(S(2630)-S(3900)+S(6410)-S(8660));
                    rp.X+=.055f*(S(6410)-S(8260));
                    if(passScene){
                        // Head-selected tray, both handoff directions, then drop beyond
                        // the counter and look down to recover without crouching.
                        l=ms is >=2700 and <5240 or >=8340 and <9610;
                        r=ms is >=1210 and <3170 or >=4640 and <6520;
                        var mid=new Vector3(0,-.256f,-.33f);
                        var far=new Vector3(.216f,-.29f,-.542f);
                        var homeL=new Vector3(-.251f,-.32f,-.165f);
                        var homeR=new Vector3(.251f,-.32f,-.165f);
                        lp=Vector3.Lerp(homeL,mid+new Vector3(-.046f,0,0),S(1900)-S(5510));
                        rp=Vector3.Lerp(homeR,mid+new Vector3(.046f,0,0),S(1840)-S(3280)+S(3920));
                        rp=Vector3.Lerp(rp,far,S(5680)-S(6640));
                    }
                    left=new Pose{X=lp.X,Y=lp.Y+position.Y,Z=lp.Z+position.Z,Qw=1};
                    right=new Pose{X=rp.X,Y=rp.Y+position.Y,Z=rp.Z+position.Z,Qw=1};
                    if(!headset.TryHandPose(head,right,handPoses.AsSpan(0,7)) ||
                       !headset.TryHandPose(head,left,handPoses.AsSpan(7,7)))throw new Exception("Scene pose outside volume");
                    uint contact=hands.SceneContact(stanceNow);
                    hands.Scenery.PollScene(stanceNow,contact,true,true,true,(contact&128)!=0 || hands.ReadUnarmed(stanceNow),l,r,
                        overlays.ActivePrompt(stanceNow));
                    hands.Write(null,handPoses,0u,r?.71f:0,l?.71f:0,armReachCm:input.ArmReachCm,headOffset:headset.ArmHeadOffset(head),
                        characterSize:input.CharacterSize,showFullBody:input.FullBody,standingEyeCm:input.StandingEyeCm,
                        rightFingers:PackFingerInputs(r?.6f:0,r?.62f:0),leftFingers:PackFingerInputs(l?.6f:0,l?.62f:0));
                }
                else if (input.StockHands)
                {
                    salute = default;
                    hands.Write(null, null, 0u, 0f, 0f);
                }
                else if (headset.TryRifleTransform(head, right, grip) &&
                    headset.TryHandPose(head, right, handPoses.AsSpan(0, 7)) &&
                    headset.TryHandPose(head, left, handPoses.AsSpan(7, 7)))
                {
                    uint item = input.Foregrip ? hands.ReadSupport(Environment.TickCount64)?.Item ?? 0 : 0;
                    bool holdingGrenade = input.HoldGrenade && hands.ReadGrenadesAvailable(Environment.TickCount64);
                    uint leftFingers = PackFingerInputs(input.LeftIndex, input.LeftThumb);
                    bool leftSalute = salute.Update(head, left,
                        !input.Foregrip && !holdingGrenade && !hud.MenuOpen && !hud.UpgradesOpen && !hud.Intro &&
                        !hud.VideoPlaying && !hud.ScriptedCamera && hands.ReadHeldGrab(stanceNow) == 0,
                        input.FreeLeftSqueeze, leftFingers, stanceNow);
                    hands.Write(grip, handPoses, item, .9f, input.Foregrip || holdingGrenade ? .9f : input.FreeLeftSqueeze,
                        armReachCm: input.ArmReachCm, headOffset: headset.ArmHeadOffset(head), characterSize: input.CharacterSize, showFullBody: input.FullBody,
                        marineArms: hud.Intro, holdingGrenade: holdingGrenade,
                        rightFingers: PackFingerInputs(input.RightIndex, input.RightThumb),
                        leftFingers: leftFingers, standingEyeCm: input.StandingEyeCm,
                        menuPointing: input.WeaponMenuHand && hud.UpgradesOpen, leftSalute: leftSalute);
                }
                else salute = default;

                bool acting = now - changeAt < Math.Clamp(input.Milliseconds, 0, 12000);
                if ((input.WeaponMenuHand || !string.IsNullOrEmpty(input.Attachment)) &&
                    attachmentBridge.Read(Environment.TickCount64) is { IsWeapon: true } weapon)
                {
                    equipped = weapon.Rows.Where(row => row.Equipped).Select(row => row.Id).ToArray();
                    int row = Array.FindIndex(weapon.Rows, option => option.Owned && option.Id == input.Attachment);
                    int hit = UpgradesOverlay.SimulatedWeaponHit(weapon, row);
                    long menuNow = Environment.TickCount64;
                    UpgradeCommand? selection = attachmentSelected != input.Sequence && attachmentBridge.StockHidden && hit >= 0 && hit == row
                        ? new UpgradeCommand(hit, 1) : null;
                    if (attachmentBridge.Publish(weapon, selection, menuNow) && selection.HasValue)
                        attachmentSelected = input.Sequence;
                }
                else if (input.Attachment == null)
                {
                    attachmentBridge.Clear();
                    equipped = Array.Empty<string>();
                }
                float x = acting ? Math.Clamp(input.X, -1, 1) : 0;
                float y = acting ? Math.Clamp(input.Y, -1, 1) : 0;
                float turn = acting ? Math.Clamp(input.Turn, -1, 1) : 0;
                uint buttons = acting ? input.Buttons : 0u;
                if (acting && body is NativeBodyPose current && input.TargetX is float tx && input.TargetY is float ty)
                {
                    float dx = tx - current.Position.X, dy = ty - current.Position.Y;
                    float distance = MathF.Sqrt(dx * dx + dy * dy);
                    if (input.FaceTarget && distance > .1f)
                    {
                        float error = MathF.Atan2(dx, dy) - current.Yaw;
                        error = MathF.Atan2(MathF.Sin(error), MathF.Cos(error));
                        turn = MathF.Abs(error) <= .07f ? 0 : MathF.CopySign(Math.Clamp(MathF.Abs(error) * .65f, .25f, .55f), error);
                        x = y = 0;
                    }
                    else if (distance > .16f)
                    {
                        float speed = Math.Clamp(distance * .62f, .28f, Math.Clamp(input.Speed, .28f, 1));
                        float sin = MathF.Sin(current.Yaw), cos = MathF.Cos(current.Yaw);
                        x = (dx * cos - dy * sin) * speed / distance;
                        y = (dx * sin + dy * cos) * speed / distance;
                    }
                    else x = y = 0;
                }
                if (acting && body is NativeBodyPose jumpBody && input.JumpAtX is float line && input.TargetX is float landingX &&
                    MathF.Sign(landingX - line) * (jumpBody.Position.X - line) >= 0)
                    buttons |= 0x1000;
                if (input.PhysicalCrouch) buttons = crouch.Apply(buttons, stanceNow);
                buttons |= grabGrip.Update(hands.ReadHeldGrab(stanceNow), !input.StockHands,
                    input.FreeLeftSqueeze >= 0.55f, (buttons & 0x100000u) != 0, stanceNow);
                pad.Write(x, y, turn, buttons, calibrated, seat: hands.ReadVehicleSeat(Environment.TickCount64));
                long gameNow = Environment.TickCount64;
                hands.WriteScopeViewRequest(acting && input.ExclusiveScope, gameNow);
                bool drawSubtitles = source?.Flat == false && !hud.VideoPlaying && !hud.MenuOpen;
                bool drawOverlays = drawSubtitles && !hud.ScriptedCamera;
                CampaignPrompt incomingPrompt = drawOverlays ? overlays.ActivePrompt(gameNow) : CampaignPrompt.None;
                if (incomingPrompt != previousPrompt)
                {
                    nextImage = now;
                    previousPrompt = incomingPrompt;
                }
                overlays.Acknowledge(drawOverlays, renderedOverlay, gameNow, drawSubtitles);
                visorMarkers.Acknowledge(drawOverlays && visibleVisorMarkers > 0, gameNow);
                VisorRange? visorRange = drawOverlays ? visorCenter.Read(gameNow) : null;
                visorCenter.RequestCenter(visorRange.HasValue, gameNow);

                if (source == null && SharedStereoFrame.HasPublishedFrame(gamePid))
                {
                    source = new SharedStereoFrame(device);
                    SharedTextureDesc desc = new()
                    {
                        Width = (uint)source.Width, Height = (uint)source.Height, Mips = 1, ArraySize = 1,
                        Format = (uint)source.Format, Samples = 1, Usage = 3, CpuAccess = 0x20000
                    };
                    var create = (delegate* unmanaged<nint, SharedTextureDesc*, nint, out nint, int>)(*(nint**)device)[5];
                    Marshal.ThrowExceptionForHR(create(device, &desc, 0, out staging));
                    rawCapture = new StereoPairCapture(device, context, source.Width, source.Height, source.Format,
                        rawDirectory, bursts: true, sampleStep: 8, continuous: true);
                    if (source.Format == 28)
                        filter = new SceneSharpening(device, context, source.Resource, (uint)source.Width, (uint)source.Height, linearCapture: true);
                }

                rawCapture?.ReadPending();
                if (source != null && source.TryAcquire())
                {
                    bool burst = acting && input.CaptureBurst;
                    bool save = now >= nextImage;
                    try
                    {
                        if (!source.Flat)
                        {
                            latestEyeKey = source.EyeKey;
                            pairs++;
                            if (source.Scoped) scopePairs++;
                            else worldPairs++;
                            rawCapture?.Queue(source.Resource, source.LastSerial, source.EyeKey);
                        }
                        if (save && filter != null && !source.Flat)
                        {
                            if (input.DesktopColor)
                            {
                                desktopColor ??= new SceneSharpening(device, context, source.Resource, (uint)source.Width, (uint)source.Height);
                                desktopColor.CopySharpened(staging);
                            }
                            else filter.CopySharpened(staging);
                        }
                        else if (save) source.CopyAcquired(context, staging);
                        if (save && input.WeaponMenuHand) menuSceneDepth.Copy(source);
                    }
                    finally { source.Release(context); }
                    if (save)
                    {
                        nextImage = now + (burst ? 165 : 950);
                        var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)(*(nint**)context)[14];
                        var unmap = (delegate* unmanaged<nint, nint, uint, void>)(*(nint**)context)[15];
                        SharedMappedTexture pixels;
                        Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &pixels));
                        using var image = new Bitmap(1280, 720);
                        using var graphics = Graphics.FromImage(image);
                        try
                        {
                            using var loaded = new Bitmap(source.Width, source.Height, checked((int)pixels.RowPitch),
                                PixelFormat.Format32bppRgb, pixels.Data);
                            graphics.DrawImage(loaded, 0, 0, image.Width, image.Height);
                        }
                        finally { unmap(context, staging, 0); }
                        long captureNow = Environment.TickCount64;
                        var marks = drawOverlays ? visorMarkers.Read(captureNow, out _) : default;
                        visibleVisorMarkers = marks.Length;
                        if (!marks.IsEmpty)
                        {
                            using var markerPanel = TacticalVisorMarkerPanel.Draw(marks, hud.Language);
                            int eyeWidth = image.Width / 2;
                            graphics.DrawImage(markerPanel, 0, 0, eyeWidth, image.Height);
                            graphics.DrawImage(markerPanel, eyeWidth, 0, eyeWidth, image.Height);
                        }
                        if (visorRange is VisorRange { StockHidden: true } range)
                        {
                            using var scan = TacticalVisorLayout.DrawScan(range.Metres, hud.Language);
                            const int scanWidth = 65, scanHeight = 53;
                            int eyeWidth = image.Width / 2;
                            int scanX = (eyeWidth - scanWidth) / 2, scanY = (image.Height - scanHeight) / 2;
                            graphics.DrawImage(scan, scanX, scanY, scanWidth, scanHeight);
                            graphics.DrawImage(scan, scanX + eyeWidth, scanY, scanWidth, scanHeight);
                        }
                        var panelState = drawSubtitles ? overlays.Read(captureNow, hands.ReadVehicleSeat(captureNow)) with
                            { Equipment = default, Status = default } : default;
                        if (!drawOverlays) panelState = new CampaignInterfaceFrame(CampaignPrompt.None, 0, "", Subtitle: panelState.Subtitle);
                        renderedOverlay=panelState;
                        int sceneHint=drawOverlays?CampaignInterfaceLayout.PropHint(panelState.Prompt,hands.Scenery.Hint):0;
                        if(sceneHint!=0)panelState=panelState with {SceneHint=sceneHint,Prompt=sceneHint==8?CampaignPrompt.None:CampaignPrompt.Grab};
                        if (panelState.Prompt != CampaignPrompt.None || panelState.Zoom > 0 ||
                            panelState.AmmoPickup || !string.IsNullOrWhiteSpace(panelState.Notice) ||
                            !string.IsNullOrWhiteSpace(panelState.Subtitle))
                        {
                            using var panel = CampaignInterfaceLayout.Draw(panelState, hud.Language);
                            int width = 194, height = 118, eyeWidth = image.Width / 2;
                            int x0 = (eyeWidth - width) / 2, y0 = (image.Height - height) / 2 + 33;
                            graphics.DrawImage(panel, x0, y0, width, height);
                            graphics.DrawImage(panel, x0 + eyeWidth, y0, width, height);
                        }
                        if (input.WeaponMenuHand && attachmentBridge.StockHidden && source.MenuHand is RenderedMenuHand menuHand &&
                            menuViews.TryGetValue(source.EyeKey, out var menuView) &&
                            attachmentBridge.Read(captureNow) is { IsWeapon: true } weaponMenu)
                        {
                            graphics.Flush();
                            using var proof = (Bitmap)image.Clone();
                            if (UpgradesOverlay.DrawWeaponMenuProof(proof, weaponMenu, menuView.Head, menuView.Weapon,
                                menuView.Left, menuView.Right, menuHand, hud.Language, device, context, menuSceneDepth,
                                hands.ReadWeaponMenuMounts(captureNow)))
                            {
                                image.Save(Path.Combine(directory, "weapon-menu-scene.jpg"), ImageFormat.Jpeg);
                                proof.Save(Path.Combine(directory, "weapon-menu-proof.jpg"), ImageFormat.Jpeg);
                                File.WriteAllText(Path.Combine(directory, "weapon-menu-proof.txt"),
                                    $"Frame {source.LastSerial}, eye pose {source.EyeKey}, scene depth {menuSceneDepth.Eyes.HasValue}");
                            }
                        }
                        if (burst)
                        {
                            string folder = Path.Combine(directory, $"burst-{recording}-{input.Sequence}");
                            Directory.CreateDirectory(folder);
                            image.Save(Path.Combine(folder, $"{now:D7}.jpg"), ImageFormat.Jpeg);
                            File.AppendAllText(Path.Combine(folder, "frames.csv"), $"{now},{latestEyeKey}\n");
                        }
                        string pending = preview + ".tmp";
                        image.Save(pending, compact ? ImageFormat.Jpeg : ImageFormat.Png);
                        try { File.Move(pending, preview, overwrite: true); }
                        catch (IOException) { nextImage = now + 100; }
                        catch (UnauthorizedAccessException) { nextImage = now + 100; }
                        if (!compact && now >= nextArchive)
                        {
                            nextArchive = now + 15000;
                            File.Copy(preview, Path.Combine(directory, $"view-{recording}-{now:D7}.png"));
                        }
                    }
                }

                if (now >= nextStatus)
                {
                    nextStatus = now + 300;
                    int prompt = (int)overlays.ActivePrompt(gameNow);
                    NativeStance? stance = hands.ReadStance(gameNow);
                    string value = JsonSerializer.Serialize(new
                    {
                        input.Sequence, ElapsedMs = now, Position = body is NativeBodyPose p
                            ? new { p.Position.X, p.Position.Y, p.Position.Z, p.Yaw } : null,
                        VehicleSeat = (uint)hands.ReadVehicleSeat(gameNow),
                        Prompt = prompt,
                        EyeAboveActor = stance?.EyeMeters,
                        CrouchToggle = stance?.Toggle,
                        PairCount = pairs, ScopePairs = scopePairs, WorldPairs = worldPairs,
                        LatestEyeKey = latestEyeKey, Flat = source?.Flat, Scoped = source?.Scoped,
                        Equipped = equipped, AttachmentSelected = attachmentSelected,
                        DrawOverlays = drawOverlays, OverlayPrompt = (int)renderedOverlay.Prompt,
                        hud.VideoPlaying, hud.MenuOpen, hud.ScriptedCamera,
                        Subtitle = renderedOverlay.Subtitle,
                        VisorMarkers = visibleVisorMarkers,
                        Active = acting
                    });
                    File.WriteAllText(status + ".tmp", value);
                    try { File.Move(status + ".tmp", status, overwrite: true); }
                        catch (IOException) { nextStatus = now + 80; }
                        catch (UnauthorizedAccessException) { nextStatus = now + 80; }
                }
                Thread.Sleep(10);
            }
        }
        finally
        {

            rawCapture?.Dispose();
            desktopColor?.Dispose();
            filter?.Dispose();
            source?.Dispose();
            menuSceneDepth.Dispose();
            if (staging != 0) Marshal.Release(staging);
            Marshal.Release(context);
            Marshal.Release(device);
        }
        return 0;
    }
}
