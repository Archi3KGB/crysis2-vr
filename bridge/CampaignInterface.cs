using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using System.Text;

internal static unsafe partial class Program
{
    private enum CampaignPrompt : byte
    {
        None, Use, Pickup, Swap, Grab, PowerKick, DetachGun, LeaveGun, Tag, CloseVisor, Look, Crouch, Jump, HoldDoor, Padlock, OpenDoor, OpenVisor, ZoomVisor, Armor, Cloak, Nanovision, Fire, WeaponSetup, Explosives, FindAmmo, Slide, Ledge, LeanLeft, LeanRight, LeanOver, LookAt, Special, ThrowObject, ReloadCheckpoint, OpenGate, SuitModules, VehiclePrimary, VehicleSecondary, EnterVehicle, ReleaseGrab, PullLeft, PullRight, Hang, Haul, CrawlForward, Rise, Doorbell, Revive, Advance, Inject, SceneThrow, Strike, ExitDamaged, Steady, VisionOff, CatalystInfo, WeakSpot, CoverInfo, ReleaseSwarmer
    }

    private readonly record struct EquipmentStatus(bool HasAmmo, int Magazine, int Reserve, int Belt, bool HasEnergy, int Energy, bool LowEnergy = false);
    private readonly record struct CampaignInterfaceFrame(CampaignPrompt Prompt, int Zoom, string Notice, EquipmentStatus Equipment = default, WristStatus Status = default, bool AmmoPickup = false, string Subtitle = "", bool SuitThumbRest = false, VrButtonBindings? ButtonBindings = null, bool RightStickMovement = false, int SceneHint = 0);
    private enum QuestPromptGlyph { Grip, HoldGrip, Punch, HoldStick, X, Y, Trigger, Headset, StickUp, StickDown, RightStickClick, LeftStickClick, LeftTrigger, A, B, ThumbRest, Unbound, PropLeft, PropRight, PropEither, Touch, Helix, Target, Shield }
    private readonly record struct PromptText(string Action, QuestPromptGlyph Control, bool LeftStick = false);

    private sealed class CampaignInterfaceSource : IDisposable
    {
        private const string MapName = @"Local\Crysis2-XR-Interface-v7";
        private const int ByteCount = WristContacts.ByteCount;
        public bool ReadContacts(WristContacts contacts,long now,WristMap level) =>
            level==null ? contacts.Clear() : contacts.Update(view,now,level.Width,level.Height);
        private const int Heartbeat = 0, Prompt = 8, PromptShown = 16, Visor = 24, Zoom = 32, ZoomShown = 40;
        private const int NoticeVersion = 48, NoticeTick = 56, NoticeStart = 64, NoticeCapacity = 192;
        private const int Ammunition = 256, SuitEnergy = 264, EquipmentShown = 272, Modes = 280, AmmoNotice = 288;
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(MapName, ByteCount);
        private readonly MemoryMappedViewAccessor view;
        private readonly byte[] noticeBytes = new byte[NoticeCapacity];
        private readonly CampaignSubtitleSource subtitles = new();
        private long version, noticeTick;
        private string notice = "";

        public CampaignInterfaceSource() => view = map.CreateViewAccessor();

        private static bool Fresh(long tick, long now, int span) => tick > 0 && tick <= now && now - tick <= span;

        public static (bool Available, int Charge, bool Low) DecodeSuitEnergy(long sample, long now)
        {
            int charge = (int)(sample & 0x7F);
            return Fresh(sample >> 8, now, 450) && charge <= 100
                ? (true, charge, (sample & 0x80) != 0) : default;
        }
        public CampaignPrompt ActivePrompt(long now)
        {
            long prompt = view.ReadInt64(Prompt);
            return Fresh(prompt >> 8, now, 450) && (byte)prompt <= (byte)CampaignPrompt.ReleaseSwarmer
                ? (CampaignPrompt)(byte)prompt : CampaignPrompt.None;
        }

        public bool VisorActive(long now)
        {
            long visor = view.ReadInt64(Visor);
            return (visor & 1) != 0 && Fresh(visor >> 1, now, 450);
        }

        public CampaignInterfaceFrame Read(long now, VehicleSeat seat)
        {
            long visor = view.ReadInt64(Visor);
            int zoom = view.ReadInt64(Zoom) is >= 100 and <= 2000 && (visor & 1) != 0 && Fresh(visor >> 1, now, 450)
                ? (int)view.ReadInt64(Zoom) : 0;
            CampaignPrompt current = ActivePrompt(now);
            if (current == CampaignPrompt.None && seat == VehicleSeat.StationaryGun) current = CampaignPrompt.DetachGun;

            long next = view.ReadInt64(NoticeVersion);
            if (next > 0 && next != version && (next & 1) == 0)
            {
                long tick = view.ReadInt64(NoticeTick);
                view.ReadArray(NoticeStart, noticeBytes, 0, noticeBytes.Length);
                if (view.ReadInt64(NoticeVersion) == next)
                {
                    int length = Array.IndexOf(noticeBytes, (byte)0);
                    notice = Encoding.UTF8.GetString(noticeBytes, 0, length < 0 ? noticeBytes.Length : length);
                    noticeTick = tick;
                    version = next;
                }
            }
            long ammo = view.ReadInt64(Ammunition);
            var energy = DecodeSuitEnergy(view.ReadInt64(SuitEnergy), now);
            var equipment = new EquipmentStatus(Fresh(ammo >> 26, now, 450), (int)(ammo & 0x3FF),
                (int)((ammo >> 10) & 0x3FF), (int)((ammo >> 20) & 0x3F),
                energy.Available, energy.Charge, energy.Low);
            long modes = view.ReadInt64(Modes);
            int activeModes = Fresh(modes >> 6, now, 450) ? (int)(modes & 63) : 0;
            var status = new WristStatus((WristFireMode)(activeModes & 7), (WristSuitMode)((activeModes >> 3) & 3),
                (visor & 1) != 0 && Fresh(visor >> 1, now, 450), (activeModes & 32) != 0);
            return new(current, zoom, Fresh(noticeTick, now, 3600) ? notice : "", equipment, status,
                Fresh(view.ReadInt64(AmmoNotice), now, 1900), subtitles.Read(now));
        }

        public void Acknowledge(bool gameplay, CampaignInterfaceFrame displayed, long now, bool subtitlesOnly = false)
        {
            // Claim captions while this surface can draw them, including between lines.
            // Waiting for the first caption to submit briefly draws both the stock and VR text.
            subtitles.Acknowledge(gameplay || subtitlesOnly, now);
            view.Write(Heartbeat, gameplay ? now : 0L);
            view.Write(PromptShown, gameplay && displayed.Prompt != CampaignPrompt.None ? (now << 8) | (byte)displayed.Prompt : 0L);
            view.Write(ZoomShown, gameplay && displayed.Zoom > 0 ? now : 0L);
            int equipment = (displayed.Equipment.HasAmmo ? 1 : 0) | (displayed.Equipment.HasEnergy ? 2 : 0);
            view.Write(EquipmentShown, gameplay && equipment > 0 ? (now << 2) | (uint)equipment : 0L);
        }

        public void Dispose()
        {
            Acknowledge(false, default, 0);
            subtitles.Dispose();
            view.Dispose();
            map.Dispose();
        }
    }

    private sealed class CampaignInterfaceOverlay : IDisposable
    {
        private readonly CampaignInterfaceSource source = new();
        private readonly VrQuadTexture texture, wristTexture;
        private readonly TacticalVisorOverlay visor;
        private CampaignInterfaceFrame last, prepared;
        private bool sceneOverride;
        private EquipmentStatus lastEquipment;
        private WristStatus lastStatus;
        private VrLanguage lastLanguage;
        private bool haveImage, haveWristImage;
        public ScarabReloadMount? AmmoForDisplay;
        private long wristStart,lastVisible;
        private int lastOpen;
        private int radarRoll;
        private long nextRoll;
        private long revealStart, retractStart, lastHudTick;
        private int lastReveal, retractFrom;
        private CampaignPrompt revealed, currentPrompt;
        private int revealedHint;
        private EnergyMeterAnimation energyMeter;
        private float lastDrawnEnergy;
        private int lastWarningPulse;
        private VrLanguage lastWristLanguage;
        private int lastWristOpacity, lastShimmer;
        private long transitionStart=-1000, mapTick;
        private WristSuitMode outgoingSuit;
        private string level;
        private WristMap radar;
        private WristMap.Sample mapSample,lastMap;
        private readonly WristContacts contacts=new();

        public CampaignInterfaceOverlay(nint instance, nint session, nint context, bool sharpVisor)
        {
            texture = new VrQuadTexture(instance, session, context, CampaignInterfaceLayout.Width, CampaignInterfaceLayout.Height);
            try
            {
                WristHud.WarmSweeps();
                wristTexture = new VrQuadTexture(instance, session, context, WristHud.Width, WristHud.Height);
                if (sharpVisor) visor = new TacticalVisorOverlay(instance, session, context);
            }
            catch
            {
                wristTexture?.Dispose();
                texture.Dispose();
                source.Dispose();
                throw;
            }
        }

        public CampaignPrompt ActivePrompt(long now) => source.ActivePrompt(now);
        public bool VisorActive(long now) => source.VisorActive(now);

        public int Prepare(nint headSpace, nint localSpace, EyeView leftEye, StereoForearmPose? forearm, Quad* target,
            VehicleSeat seat, long now, VrLanguage language, out bool headShown, out bool wristShown, bool promptOnly = false,
            VrFitProfile fit = null, bool suitThumbRest = false, bool scarabBoltPending = false, bool scarabIndexSlider = false, int sceneHint = 0, Pose? otherEye = null, CampaignHudState hudState = null)
        {
            prepared = source.Read(now, seat);
            // Only the rendered card changes. Keep the original ID for the game acknowledgement.
            int prop = !promptOnly && seat == VehicleSeat.OnFoot && fit?.InteractionPrompts != false
                ? CampaignInterfaceLayout.PropHint(prepared.Prompt, sceneHint) : 0;
            if(hudState?.CellReady(now,prepared.Prompt)==true && prop!=8)prop=0;
            sceneOverride = prop != 0;
            if (promptOnly) prepared = new CampaignInterfaceFrame(prepared.Prompt, 0, "", Subtitle: prepared.Subtitle);
            var hud = prepared with { Equipment = default, Status = default, SuitThumbRest = suitThumbRest,
                ButtonBindings = fit?.ButtonBindings,
                RightStickMovement = fit?.RightStickMovement == true,
                SceneHint = prop,
                Prompt = fit?.InteractionPrompts == false || prop == 8 ? CampaignPrompt.None :
                    !promptOnly && !sceneOverride && seat==VehicleSeat.OnFoot && hudState?.CellReady(now,prepared.Prompt)==true ? CampaignPrompt.Use :
                    !promptOnly && seat == VehicleSeat.OnFoot && hudState?.Doorbell(now)==true &&
                    prepared.Prompt is CampaignPrompt.None or CampaignPrompt.Use or CampaignPrompt.LeanLeft or CampaignPrompt.LeanRight or CampaignPrompt.LeanOver
                    ? CampaignPrompt.Doorbell : sceneOverride ? CampaignPrompt.Grab : prepared.Prompt };
            if (!promptOnly && scarabBoltPending && fit?.InteractionPrompts != false && string.IsNullOrWhiteSpace(hud.Notice))
                hud = hud with { Notice = scarabBoltPending && scarabIndexSlider
                    ? VrText(language, "Left Trigger · Drag & release or tap with palm", "Левый курок · Потяните и отпустите или коснитесь ладонью")
                    : VrText(language, "Left Grip · Slide forward", "Левый хват · Сдвиньте затвор вперёд") };
            headShown = hud.Prompt != CampaignPrompt.None || hud.Zoom > 0 || hud.AmmoPickup || !string.IsNullOrWhiteSpace(hud.Notice) ||
                !string.IsNullOrWhiteSpace(hud.Subtitle);
            if(hud.Prompt==CampaignPrompt.Use && !promptOnly && !sceneOverride && seat==VehicleSeat.OnFoot && hudState?.CellReady(now,prepared.Prompt)==true){
                sceneOverride=true;hud=hud with {SceneHint=9};
            }
            if(!promptOnly && !sceneOverride && fit?.InteractionPrompts!=false && hudState!=null && hudState.PanelAck>0 && now-hudState.PanelAck<360 && hud.Prompt is CampaignPrompt.None or CampaignPrompt.Grab or CampaignPrompt.Use){
                hud=hud with {Prompt=CampaignPrompt.Use,SceneHint=10};headShown=true;sceneOverride=true;
            }
            if(hud.Prompt==CampaignPrompt.Doorbell) sceneOverride=true; currentPrompt=hud.Prompt;
            // A fresh cue always takes precedence over the previous cue's exit.
            if(now-lastHudTick>250 || fit?.InteractionPrompts==false || prop==8 || lastLanguage!=language){
                revealed=CampaignPrompt.None;retractStart=0;
            }
            lastHudTick=now;
            int reveal=12;
            if(hud.Prompt!=CampaignPrompt.None){
                // The finale pulses Jump for 200 ms with short gaps between pulses.
                long revealStep = hud.Prompt==CampaignPrompt.Jump ? 10L : 28L;
                if(hud.Prompt!=revealed || hud.SceneHint!=revealedHint){
                    revealStart=now;revealed=hud.Prompt;revealedHint=hud.SceneHint;
                }else if(retractStart!=0){
                    revealStart=now-(lastReveal-1)*revealStep;
                }
                retractStart=0;
                reveal=hud.SceneHint==10?12:1+(int)Math.Clamp((now-revealStart)/revealStep,0L,11L);
                if(hud.Prompt==CampaignPrompt.Revive && reveal==12 && (now-revealStart)%800<115)reveal=10;
            }else if(revealed!=CampaignPrompt.None){
                if(retractStart==0){retractStart=now;retractFrom=lastReveal;}
                // Bridge visual gaps only. Never extend the action's input window.
                long grace = revealed==CampaignPrompt.Jump ? 155L : 0L;
                reveal=retractFrom-(int)(Math.Max(0L,now-retractStart-grace)/15);
                if(reveal>0){
                    hud=hud with {Prompt=revealed,SceneHint=revealedHint};
                    headShown=true;
                }else {revealed=CampaignPrompt.None;retractStart=0;reveal=12;}
            }
            int layers = 0;
            if (headShown)
            {
                if (!haveImage || hud != last || language != lastLanguage || reveal!=lastReveal)
                {
                    using var panel = CampaignInterfaceLayout.Draw(hud, language,reveal);
                    lastReveal=reveal;
                    texture.Upload(panel); if(hud.Prompt==CampaignPrompt.Doorbell && last.Prompt!=hud.Prompt) Console.WriteLine("Doorbell tap prompt uploaded");
                    last = hud;
                    lastLanguage = language;
                    haveImage = true;
                }
                target[layers++] = texture.Place(headSpace, new Pose { Qw = 1, Y = -0.15f, Z = -1.15f }, 0.96f, 0.54f);
            }

            var gear = prepared.Equipment;
            Pose placement = default;
            int opacity = fit?.WristHudOpacity ?? 90;
            wristShown = fit?.WristHudEnabled != false && seat == VehicleSeat.OnFoot && (gear.HasAmmo || gear.HasEnergy) &&
                WristHud.TryPlace(leftEye.Pose, forearm, out placement, otherEye,fit);
            float energy = energyMeter.Update(wristShown ? gear : default, now);
            if (wristShown)
            {
                // The meter's animation accounts for energy changes independently of ammo and mode updates.
                if(lastVisible==0||now-lastVisible>120)wristStart=now;
                lastVisible=now;
                int opening=(int)Math.Clamp((now-wristStart)/24,0,16);
                bool extra=AmmoForDisplay is {} feed && feed.Loaded==gear.Magazine && feed.Loaded==feed.Capacity+1;
                if(now>=nextRoll || opening==0){
                    radarRoll=(int)MathF.Round(WristHud.RadarAngle(leftEye.Pose,otherEye,placement,(fit?.WristSize??100)*.01f)/2)*2;
                    nextRoll=now+33;
                }
                int openKey=opening+(extra?32:0)+64*radarRoll;
                var displayGear = gear with { Energy = 0 };
                int pulse = energyMeter.WarningPulse;
                bool contactsChanged=false;
                if(level!=hudState?.Level){
                    contactsChanged=contacts.Clear();
                    radar?.Dispose();
                    level=hudState?.Level;
                    radar=WristMap.Load(hudState?.GameDirectory,level);
                    mapTick=0;
                }
                if(now>=mapTick){
                    mapSample=radar?.Locate(forearm.Value.MapPose)??default;
                    contactsChanged|=source.ReadContacts(contacts,now,mapSample.Level);
                    mapTick=now+66;
                }
                if(haveWristImage && prepared.Status.Suit!=lastStatus.Suit){
                    outgoingSuit=lastStatus.Suit;
                    transitionStart=now;
                }
                long elapsed=now-transitionStart;
                int shimmer=elapsed>=0 && elapsed<WristHud.SweepFrames*WristHud.FrameMs
                    ? 1+(int)(elapsed/WristHud.FrameMs) : 0;
                if (lastOpen!=openKey || !haveWristImage || contactsChanged || lastMap!=mapSample || shimmer!=lastShimmer || displayGear != lastEquipment || prepared.Status != lastStatus ||
                    energy != lastDrawnEnergy || pulse != lastWarningPulse || opacity != lastWristOpacity ||
                    pulse != 0 && language != lastWristLanguage)
                {
                    using var cuff = WristHud.Draw(gear, prepared.Status, energy, pulse, language, mapSample, shimmer, contacts, outgoingSuit,opening,extra,radarRoll);
                    lastOpen=openKey;
                    lastMap=mapSample;lastShimmer=shimmer;
                    wristTexture.Upload(cuff, opacity);
                    lastEquipment = displayGear;
                    lastStatus = prepared.Status;
                    lastDrawnEnergy = energy;
                    lastWarningPulse = pulse;
                    lastWristLanguage = language;
                    lastWristOpacity = opacity;
                    haveWristImage = true;
                }
                float size=(fit?.WristSize??100)*.01f;
                target[layers++] = wristTexture.Place(localSpace, placement, WristHud.WidthMeters*size, WristHud.HeightMeters*size);
            }
            if (!promptOnly && visor?.PrepareMarkers(headSpace, prepared.Status.Visor, leftEye, now, language, target + layers) == true) layers++;
            if (!promptOnly && visor?.Prepare(headSpace, prepared.Status.Visor, now, language, target + layers) == true) layers++;
            return layers;
        }

        public void Commit(bool gameplay, bool headShown, bool wristShown, long now)
        {
            visor?.Commit(gameplay, now);
            if (!gameplay) energyMeter = default;
            source.Acknowledge(gameplay, prepared with
            {
                Prompt = sceneOverride ? prepared.Prompt : headShown ? currentPrompt : CampaignPrompt.None,
                Zoom = headShown ? prepared.Zoom : 0,
                Subtitle = headShown ? prepared.Subtitle : "",
                Equipment = wristShown ? prepared.Equipment : default
            }, now);
        }

        public void Dispose()
        {
            source.Dispose();
            visor?.Dispose();
            radar?.Dispose();
            wristTexture.Dispose();
            texture.Dispose();
        }
    }

    private struct EnergyMeterAnimation
    {
        // Limit animated texture updates to about 30 fps and stop once the meter settles.
        private const long SampleIntervalMs = 33;
        private const float SettleTimeMs = 47;
        private bool visible;
        private long sampledAt;
        private float displayed;
        private long warningStart;
        public int WarningPulse { get; private set; }

        public float Update(EquipmentStatus equipment, long now)
        {
            if (!equipment.HasEnergy)
            {
                this = default;
                return 0;
            }

            if (equipment.Energy < 15)
            {
                if (WarningPulse == 0) warningStart = now;
                int phase = (int)(((now - warningStart) / 200) % 4);
                WarningPulse = 1 + Math.Abs(phase - 2);
            }
            else WarningPulse = 0;

            float target = Math.Clamp(equipment.Energy, 0, 100);
            if (!visible)
            {
                visible = true;
                sampledAt = now;
                displayed = target;
                return displayed;
            }

            long elapsed = now - sampledAt;
            if (elapsed >= SampleIntervalMs)
            {
                float blend = 1 - MathF.Exp(-elapsed / SettleTimeMs);
                displayed += (target - displayed) * blend;
                if (MathF.Abs(target - displayed) < 0.15f)
                    displayed = target;
                sampledAt = now;
            }
            return displayed;
        }
    }

    private static class CampaignInterfaceLayout
    {
        public const int Width = 1080, Height = 608;
        private static readonly RectangleF PromptBounds = new(148, 472, 784, 104);
        private static readonly RectangleF NoticeBounds = new(190, 25, 700, 82);
        private static readonly RectangleF ZoomBounds = new(862, 140, 166, 110);
        private static readonly Color PromptTeal = Color.FromArgb(4,28,30);
        // Preserve the prompt's width budget even for long translations.
        private static void DrawPrompt(Graphics g, PromptText label) => DrawHexPrompt(g,label,12);
        private static void DrawHexPrompt(Graphics g, PromptText label,int phase)
        {
            string action=label.Action.ToUpperInvariant();
            using var regular=new Font("Bahnschrift",28,FontStyle.Bold,GraphicsUnit.Pixel);
            float available=PromptBounds.Width-124;
            float measured=g.MeasureString(action,regular).Width;
            using var font=new Font("Bahnschrift",28*Math.Min(1,available/Math.Max(1,measured)),FontStyle.Bold,GraphicsUnit.Pixel);
            float w=g.MeasureString(action,font).Width;
            float x=PromptBounds.X+(PromptBounds.Width-78-w)/2, y=PromptBounds.Y+PromptBounds.Height/2;
            var saved=g.Save();
            try {
                g.TranslateTransform(x+32,y);
                float end=46+w;
                static float Smooth(float t){t=Math.Clamp(t,0f,1f);return t*t*(3-2*t);}
                float open=Smooth(phase/6f), slide=Smooth((phase-4)/8f);
                using var border=new Pen(Color.FromArgb(220,0,18,24),4.5f){LineJoin=LineJoin.Round};
                using var halo=new Pen(Color.FromArgb(40,38,250,215),7){LineJoin=LineJoin.Round};
                using var edge=new Pen(Color.FromArgb(153,255,228),2.4f){LineJoin=LineJoin.Round};
                using var dim=new Pen(Color.FromArgb(170,98,235,211),1.4f);
                void Outline(string value,Font type,float cx,float cy,Brush inkBrush){
                    using var shape=new GraphicsPath(FillMode.Winding);
                    shape.AddString(value,type.FontFamily,(int)type.Style,type.Size,PointF.Empty,StringFormat.GenericTypographic);
                    if(shape.PointCount==0)return;
                    var box=shape.GetBounds();
                    using var move=new Matrix();move.Translate(cx-box.X-box.Width/2,cy-box.Y-box.Height/2);
                    shape.Transform(move);
                    using var outline=new Pen(Color.FromArgb(210,0,18,24),2.3f){LineJoin=LineJoin.Round};
                    g.DrawPath(outline,shape);g.FillPath(inkBrush,shape);
                }
                foreach(int s in new[]{-1,1}){
                    float k=s*(.08f+.92f*open), h=12+17*open;
                    var half=new PointF[]{new(k*6,-h),new(k*16,-h),new(k*33,0),new(k*16,h),new(k*6,h)};
                    g.DrawLines(border,half);g.DrawLines(halo,half);g.DrawLines(edge,half);
                    if(open>.35f)g.DrawLines(dim,new PointF[]{new(k*15,-h*.72f),new(k*27,0),new(k*15,h*.72f)});
                }
                using var ink=new SolidBrush(Color.FromArgb(161,255,227));
                if(slide>0){
                    var strip=g.Save();
                    g.SetClip(new RectangleF(26,-27,w+70,54),CombineMode.Intersect);
                    g.TranslateTransform(-(end+30)*(1-slide),0);
                    using var rail=new Pen(Color.FromArgb(115,249,215),1.65f);
                    var tail=new PointF[]{new(29,20),new(end,20),new(end+7,13),new(end+16,13)};
                    g.DrawLines(border,tail);g.DrawLines(halo,tail);g.DrawLines(rail,tail);
                    for(int i=0;i<3;i++)g.DrawLine(dim,end+13+i*6,19,end+18+i*6,13);
                    g.Restore(strip);
                    g.DrawLine(edge,38,16,38+24*slide,16);
                    var mask=g.Save();
                    g.SetClip(new RectangleF(36,-23,w+22,39),CombineMode.Intersect);
                    using var text=new SolidBrush(Color.FromArgb(211,255,246));
                    Outline(action,font,44+w/2-(w+12)*(1-slide),-2,text);
                    g.Restore(mask);
                }
                float gap=26*Smooth((phase-1)/4f);
                if(gap<=0)return;
                g.SetClip(new RectangleF(-gap,-24,2*gap,48),CombineMode.Intersect);
                switch(label.Control){
                    case QuestPromptGlyph.StickUp: case QuestPromptGlyph.StickDown:
                        DrawStickDirection(g,ink,0,0,label.Control,label.LeftStick);break;
                    case QuestPromptGlyph.Helix:
                        for(int i=-14;i<=14;i+=2){
                            float a=9*MathF.Sin(i*.21f),b=9*MathF.Sin((i+2)*.21f);
                            g.DrawLine(edge,a,i,b,i+2);g.DrawLine(edge,-a,i,-b,i+2);
                            if(i%4==0)g.DrawLine(dim,-a,i,a,i);
                        }break;
                    case QuestPromptGlyph.Target:
                        g.DrawEllipse(edge,-11,-11,22,22);g.FillEllipse(ink,-2,-2,4,4);
                        foreach(int k in new[]{-1,1}){g.DrawLine(edge,k*7,0,k*16,0);g.DrawLine(edge,0,k*7,0,k*16);}break;
                    case QuestPromptGlyph.Shield:
                        g.DrawPolygon(edge,new PointF[]{new(0,-14),new(12,-9),new(10,5),new(0,15),new(-10,5),new(-12,-9)});
                        g.DrawLine(dim,0,-12,0,12);break;
                    case QuestPromptGlyph.Punch: DrawPunchGlyph(g,ink,0,0);break;
                    case QuestPromptGlyph.Headset: DrawHeadsetGlyph(g,ink,0,0);break;
                    case QuestPromptGlyph.ThumbRest:
                        g.DrawEllipse(edge,-13,-10,26,20);g.FillEllipse(ink,-4,-4,8,8);break;
                    default: {
                        bool hold=label.Control is QuestPromptGlyph.HoldGrip or QuestPromptGlyph.HoldStick;
                        bool stick=label.Control is QuestPromptGlyph.LeftStickClick or QuestPromptGlyph.HoldStick or QuestPromptGlyph.RightStickClick;
                        string key=label.Control switch{
                            QuestPromptGlyph.Grip or QuestPromptGlyph.HoldGrip or QuestPromptGlyph.PropLeft=>"LG",
                            QuestPromptGlyph.Touch=>"TAP",QuestPromptGlyph.PropRight=>"RG",QuestPromptGlyph.PropEither=>"LG/RG",
                            QuestPromptGlyph.LeftStickClick or QuestPromptGlyph.HoldStick=>"L",
                            QuestPromptGlyph.RightStickClick=>"R",QuestPromptGlyph.Trigger=>"RT",
                            QuestPromptGlyph.LeftTrigger=>"LT", QuestPromptGlyph.Unbound=>"–",
                            _=>label.Control.ToString()};
                        using var type=new Font("Bahnschrift",key.Length>2?14:stick?18:key.Length==1?26:23,FontStyle.Bold,GraphicsUnit.Pixel);

                        float cy=hold?-4:0;
                        if(stick){
                            g.DrawEllipse(edge,-12,cy-14,24,24);
                            g.DrawLine(edge,-8,cy+14,8,cy+14);
                        }
                        Outline(key,type,0,cy+(stick?-2:0),ink);
                        if(hold)for(int i=-1;i<=1;i++)g.FillEllipse(ink,i*7-2,stick?16:11,4,4);
                        break;
                    }
                }
            }finally{g.Restore(saved);}
        }


        private static void DrawStickDirection(Graphics graphics, Brush ink, float x, float y, QuestPromptGlyph control, bool leftStick)
        {
            using var outline = new Pen(ink, 2.6f) { LineJoin = LineJoin.Round };
            using var font = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawEllipse(outline, x - 11, y - 11, 22, 22);
            graphics.DrawString(leftStick ? "L" : "R", font, ink, new RectangleF(x - 10, y - 10, 20, 20), center);
            float direction = control == QuestPromptGlyph.StickUp ? -1 : 1;
            graphics.DrawLines(outline, new PointF[] { new(x - 6, y + 16 * direction),
                new(x, y + 21 * direction), new(x + 6, y + 16 * direction) });
        }

        private static void DrawHeadsetGlyph(Graphics graphics, Brush ink, float x, float y)
        {
            using var line = new Pen(ink, 2.7f) { LineJoin = LineJoin.Round };
            graphics.DrawPolygon(line, new PointF[] { new(x - 15, y - 7), new(x + 15, y - 7), new(x + 17, y + 3),
                new(x + 12, y + 8), new(x + 5, y + 8), new(x, y + 4), new(x - 5, y + 8),
                new(x - 12, y + 8), new(x - 17, y + 3) });
            graphics.DrawArc(line, x - 19, y - 21, 38, 33, 224, 110);
            graphics.DrawLines(line, new PointF[] { new(x + 18, y - 15), new(x + 18, y - 9), new(x + 12, y - 11) });
        }

        private static void DrawPunchGlyph(Graphics graphics, Brush ink, float x, float y)
        {
            var state = graphics.Save();
            graphics.TranslateTransform(x, y);
            graphics.FillPolygon(ink, new PointF[]
            {
                new(-14, -9), new(-11, -14), new(-6, -14), new(-3, -16),
                new(3, -16), new(6, -14), new(11, -14), new(15, -9),
                new(15, 4), new(10, 10), new(9, 15), new(-8, 15),
                new(-10, 9), new(-16, 3), new(-16, -4)
            });
            using var details = new Pen(PromptTeal, 1.8f) { LineJoin = LineJoin.Round };
            foreach (int division in new[] { -6, 0, 6 })
                graphics.DrawLine(details, division, -14, division, -4);
            graphics.DrawLines(details, new PointF[] { new(-15, -4), new(-8, -4), new(-3, 1), new(-3, 5), new(-9, 5) });
            graphics.Restore(state);
        }

        private static PromptText Label(CampaignPrompt prompt, VrLanguage language, bool suitThumbRest = false,
            VrButtonBindings? buttonBindings = null, bool rightStickMovement = false)
        {
            var bindings = buttonBindings ?? VrButtonBindings.Default;
            PromptText Bound(string english, string russian, VrButton button)
            {
                var glyph = button switch
                {
                    VrButton.A => QuestPromptGlyph.A,
                    VrButton.B => QuestPromptGlyph.B,
                    VrButton.X => QuestPromptGlyph.X,
                    VrButton.Y => QuestPromptGlyph.Y,
                    VrButton.LeftStick => QuestPromptGlyph.LeftStickClick,
                    VrButton.RightStick => QuestPromptGlyph.RightStickClick,
                    _ => QuestPromptGlyph.Unbound
                };
                string action = glyph == QuestPromptGlyph.Unbound
                    ? VrText(language, "Set a button in VR Controls", "Назначьте кнопку в настройках VR")
                    : VrText(language, english, russian);
                return new(action, glyph);
            }
            return prompt switch
            {
                CampaignPrompt.Use => new(VrText(language, "Use", "Использовать"), QuestPromptGlyph.Grip),
                CampaignPrompt.ReleaseSwarmer => new("Release Swarmer", QuestPromptGlyph.Grip),
                CampaignPrompt.Pickup => new(VrText(language, "Pick up", "Подобрать"), QuestPromptGlyph.Grip),
                CampaignPrompt.Swap => new(VrText(language, "Swap weapon", "Сменить оружие"), QuestPromptGlyph.Grip),
                CampaignPrompt.Grab => new(VrText(language, "Grab", "Схватить"), QuestPromptGlyph.Grip),
                CampaignPrompt.PowerKick => new(VrText(language, "Punch", "Ударить"), QuestPromptGlyph.Punch),
                CampaignPrompt.DetachGun => new(VrText(language, "Detach gun", "Снять пулемёт"), QuestPromptGlyph.HoldStick),
                CampaignPrompt.LeaveGun => new(VrText(language, "Leave gun", "Отпустить пулемёт"), QuestPromptGlyph.X),
                CampaignPrompt.Tag => new(VrText(language, "Tag target", "Отметить цель"), QuestPromptGlyph.Trigger),
                CampaignPrompt.CloseVisor => Bound("Close visor", "Закрыть визор", bindings.Visor),
                CampaignPrompt.Look => new(VrText(language, "Turn your head", "Поверните голову"), QuestPromptGlyph.Headset),
                CampaignPrompt.Crouch => new(VrText(language, "Crouch", "Присядьте"), QuestPromptGlyph.StickDown, rightStickMovement),
                CampaignPrompt.Jump => new(VrText(language, "Jump", "Прыгните"), QuestPromptGlyph.StickUp, rightStickMovement),
                CampaignPrompt.HoldDoor => new(VrText(language, "Hold to open hatch", "Удерживайте, чтобы открыть люк"), QuestPromptGlyph.HoldGrip),
                CampaignPrompt.Padlock => Bound("Break the lock", "Сбейте замок", bindings.FireMode),
                CampaignPrompt.OpenDoor => new(VrText(language, "Open door", "Открыть дверь"), QuestPromptGlyph.Grip),
                CampaignPrompt.OpenGate => new(VrText(language, "Open gate", "Открыть ворота"), QuestPromptGlyph.Grip),
                CampaignPrompt.OpenVisor => Bound("Open visor", "Включите визор", bindings.Visor),
                CampaignPrompt.ZoomVisor => new(VrText(language, "Zoom visor", "Приблизьте визор"), QuestPromptGlyph.LeftTrigger),
                CampaignPrompt.Armor when suitThumbRest => new(VrText(language, "Double-tap left pad for Armor", "Броня · два касания слева"), QuestPromptGlyph.ThumbRest),
                CampaignPrompt.Cloak when suitThumbRest => new(VrText(language, "Double-tap right pad for Cloak", "Маскировка · два касания справа"), QuestPromptGlyph.ThumbRest),
                CampaignPrompt.SuitModules => new(VrText(language, "Double-click for Modules", "Модули · двойное нажатие"), QuestPromptGlyph.LeftStickClick),
                CampaignPrompt.Armor => Bound("Tap for Armor", "Нажмите для брони", bindings.Sprint),
                CampaignPrompt.Cloak => Bound("Hold for Cloak", "Удерживайте для маскировки", bindings.Sprint),
                CampaignPrompt.Nanovision => new(VrText(language, "Nanovision at your left temple", "Нанозрение у левого виска"), QuestPromptGlyph.LeftTrigger),
                CampaignPrompt.Fire => new(VrText(language, "Fire", "Стреляйте"), QuestPromptGlyph.Trigger),
                CampaignPrompt.EnterVehicle => new(VrText(language, "Enter vehicle", "Сесть в машину"), QuestPromptGlyph.Grip),
                CampaignPrompt.VehiclePrimary => new(VrText(language, "Fire primary weapon", "Огонь из основного оружия"), QuestPromptGlyph.Trigger),
                CampaignPrompt.VehicleSecondary => new(VrText(language, "Fire secondary weapon", "Огонь из дополнительного оружия"), QuestPromptGlyph.LeftTrigger),
                CampaignPrompt.WeaponSetup => Bound("Hold to set up weapon", "Удерживайте для настройки оружия", bindings.Reload),
                CampaignPrompt.Explosives => Bound("Hold to cycle explosives", "Удерживайте для смены взрывчатки", bindings.Cycle),
                CampaignPrompt.FindAmmo => new(VrText(language, "Find pistol ammo", "Найдите боеприпасы для пистолета"), QuestPromptGlyph.Grip),
                CampaignPrompt.Slide => new(VrText(language, "Crouch while sprinting", "Присядьте во время бега"), QuestPromptGlyph.StickDown, rightStickMovement),
                CampaignPrompt.Ledge => new(VrText(language, "Jump to grab the ledge", "Прыгните, чтобы ухватиться за уступ"), QuestPromptGlyph.StickUp, rightStickMovement),
                CampaignPrompt.LeanLeft => new(VrText(language, "Lean left", "Наклонитесь влево"), QuestPromptGlyph.Headset),
                CampaignPrompt.LeanRight => new(VrText(language, "Lean right", "Наклонитесь вправо"), QuestPromptGlyph.Headset),
                CampaignPrompt.LeanOver => new(VrText(language, "Look over cover", "Выгляните из-за укрытия"), QuestPromptGlyph.Headset),
                CampaignPrompt.LookAt => new(VrText(language, "Look at the target", "Посмотрите на цель"), QuestPromptGlyph.Headset),
                CampaignPrompt.Special => Bound("Stealth takedown", "Тихое устранение", bindings.FireMode),
                CampaignPrompt.Revive => new("Restart heart · fist to chest",QuestPromptGlyph.StickUp,rightStickMovement),
                CampaignPrompt.Advance => new("Pull to crawl",QuestPromptGlyph.StickUp,!rightStickMovement),
                CampaignPrompt.Inject => new("Inject · left fist to chest",QuestPromptGlyph.A),
                CampaignPrompt.SceneThrow => new("Throw · swing and release",QuestPromptGlyph.Trigger),
                CampaignPrompt.Strike => Bound("Strike","Strike",bindings.FireMode),
                CampaignPrompt.ExitDamaged => new("Exit damaged vehicle",QuestPromptGlyph.X),
                CampaignPrompt.Steady => new("Steady aim",QuestPromptGlyph.HoldGrip),
                CampaignPrompt.VisionOff => new("Disable vision at left temple",QuestPromptGlyph.LeftTrigger),
                CampaignPrompt.CatalystInfo => new("Collect Nano Catalyst",QuestPromptGlyph.Helix),
                CampaignPrompt.WeakSpot => new("Target Pinger weak point",QuestPromptGlyph.Target),
                CampaignPrompt.CoverInfo => new("Take cover",QuestPromptGlyph.Shield),
                CampaignPrompt.PullLeft => new("Grip and pull left",QuestPromptGlyph.PropLeft),
                CampaignPrompt.PullRight => new("Grip and pull right",QuestPromptGlyph.PropRight),
                CampaignPrompt.Hang => new("Grab hold",QuestPromptGlyph.PropEither),
                CampaignPrompt.Haul => new("Pull down to climb",QuestPromptGlyph.PropEither),
                CampaignPrompt.CrawlForward => new("Pull to crawl",QuestPromptGlyph.PropEither),
                CampaignPrompt.Doorbell => new("Ring doorbell", QuestPromptGlyph.Touch), CampaignPrompt.Rise => new("Pull to get up",QuestPromptGlyph.PropEither),
                CampaignPrompt.ReleaseGrab => new(VrText(language, "Release grip to throw", "Отпустите хват для броска"), QuestPromptGlyph.Grip),
                CampaignPrompt.ThrowObject => new(VrText(language, "Throw object", "Бросьте предмет"), QuestPromptGlyph.Trigger),
                CampaignPrompt.ReloadCheckpoint => new(VrText(language, "Reload checkpoint", "Загрузите контрольную точку"), QuestPromptGlyph.Grip),
                _ => default
            };
        }

        public static int PropHint(CampaignPrompt prompt, int hint)
        {
            // Bit 16 identifies a specific focused scenery prop for generic Use/Pickup prompts.
            if (prompt is not (CampaignPrompt.Grab or CampaignPrompt.None) &&
                !((hint & 16) != 0 && prompt is CampaignPrompt.Pickup or CampaignPrompt.Use)) return 0;
            int action = hint & ~16;
            return action is 1 or 2 or 3 or 5 or 6 or 8 ? action : 0;
        }

        private static PromptText PropLabel(int hint, VrLanguage language) => hint switch
        {
            1 => new(VrText(language, "Grab with left hand", "Взять левой рукой"), QuestPromptGlyph.PropLeft),
            2 => new(VrText(language, "Grab with right hand", "Взять правой рукой"), QuestPromptGlyph.PropRight),
            3 => new(VrText(language, "Grab with either hand", "Взять любой рукой"), QuestPromptGlyph.PropEither),
            5 => new(VrText(language, "Take with left hand", "Перехватить левой рукой"), QuestPromptGlyph.PropLeft),
            6 => new(VrText(language, "Take with right hand", "Перехватить правой рукой"), QuestPromptGlyph.PropRight),
            _ => throw new ArgumentOutOfRangeException(nameof(hint))
        };

        public static void CheckGripPrompts()
        {
            using var sample = new Bitmap(Width, Height);
            using var graphics = Graphics.FromImage(sample);
            using var font = new Font("Segoe UI", 29, FontStyle.Bold, GraphicsUnit.Pixel);
            foreach (var language in new[] { VrLanguage.English, VrLanguage.Russian })
            {
                foreach (var prompt in new[] { CampaignPrompt.Pickup, CampaignPrompt.Swap, CampaignPrompt.Use,
                    CampaignPrompt.Grab, CampaignPrompt.OpenDoor, CampaignPrompt.OpenGate, CampaignPrompt.FindAmmo, CampaignPrompt.EnterVehicle })
                {
                    if (Label(prompt, language).Control != QuestPromptGlyph.Grip)
                        throw new InvalidOperationException($"{prompt} must show the left grip in {language}.");
                }
                if (Label(CampaignPrompt.HoldDoor, language).Control != QuestPromptGlyph.HoldGrip ||
                    Label(CampaignPrompt.ZoomVisor, language).Control != QuestPromptGlyph.LeftTrigger ||
                    Label(CampaignPrompt.Nanovision, language).Control != QuestPromptGlyph.LeftTrigger ||
                    Label(CampaignPrompt.VehiclePrimary, language).Control != QuestPromptGlyph.Trigger ||
                    Label(CampaignPrompt.VehicleSecondary, language).Control != QuestPromptGlyph.LeftTrigger)
                    throw new InvalidOperationException($"Incorrect hatch, visor, Nanovision or vehicle prompt in {language}.");
                if (PropHint(CampaignPrompt.Use, 3) != 0 || PropHint(CampaignPrompt.Pickup, 2) != 0 ||
                    PropHint(CampaignPrompt.OpenDoor, 19) != 0 || PropHint(CampaignPrompt.Grab, 8) != 8 ||
                    PropHint(CampaignPrompt.Use, 19) != 3 || PropHint(CampaignPrompt.Pickup, 18) != 2)
                    throw new InvalidOperationException("Scenery hints must be limited to eligible props.");
                foreach (int hint in new[]{ 1, 2, 3, 5, 6 })
                {
                    var label = PropLabel(hint, language);
                    if (PropHint(CampaignPrompt.None, hint) != hint || PropHint(CampaignPrompt.Grab, hint) != hint ||
                        graphics.MeasureString(label.Action, font).Width + 77 > PromptBounds.Width)
                        throw new InvalidOperationException($"Invalid scenery prompt {hint} in {language}.");
                    DrawPrompt(graphics, label);
                }
                var modules = Label(CampaignPrompt.SuitModules, language);
                if (modules.Control != QuestPromptGlyph.LeftStickClick ||
                    graphics.MeasureString(modules.Action, font).Width + 77 > PromptBounds.Width)
                    throw new InvalidOperationException($"The Modules prompt must fit with its left-stick glyph in {language}.");
                foreach (var suitPrompt in new[] { CampaignPrompt.Armor, CampaignPrompt.Cloak, CampaignPrompt.SuitModules })
                {
                    var touch = Label(suitPrompt, language, suitThumbRest: true);
                    if (touch.Control != (suitPrompt == CampaignPrompt.SuitModules ? QuestPromptGlyph.LeftStickClick : QuestPromptGlyph.ThumbRest) ||
                        graphics.MeasureString(touch.Action, font).Width + 77 > PromptBounds.Width)
                        throw new InvalidOperationException($"The {suitPrompt} prompt must fit with its thumb-rest glyph in {language}.");
                }
                var mapped = VrButtonBindings.Default.Assign(VrControl.Visor, VrButton.Y)
                    .Assign(VrControl.Cycle, VrButton.Unbound).Assign(VrControl.Reload, VrButton.RightStick)
                    .Assign(VrControl.FireMode, VrButton.B).Assign(VrControl.Sprint, VrButton.A);
                foreach (var (prompt, glyph) in new[]
                {
                    (CampaignPrompt.OpenVisor, QuestPromptGlyph.Y), (CampaignPrompt.CloseVisor, QuestPromptGlyph.Y),
                    (CampaignPrompt.WeaponSetup, QuestPromptGlyph.RightStickClick), (CampaignPrompt.Explosives, QuestPromptGlyph.Unbound),
                    (CampaignPrompt.Padlock, QuestPromptGlyph.B), (CampaignPrompt.Special, QuestPromptGlyph.B),
                    (CampaignPrompt.SuitModules, QuestPromptGlyph.LeftStickClick), (CampaignPrompt.LeaveGun, QuestPromptGlyph.X),
                    (CampaignPrompt.EnterVehicle, QuestPromptGlyph.Grip)
                })
                {
                    var label = Label(prompt, language, buttonBindings: mapped);
                    if (label.Control != glyph || graphics.MeasureString(label.Action, font).Width + 77 > PromptBounds.Width)
                        throw new InvalidOperationException($"The remapped {prompt} prompt must show {glyph} and fit in {language}.");
                }
                if (Label(CampaignPrompt.Jump, language).LeftStick ||
                    !Label(CampaignPrompt.Jump, language, rightStickMovement: true).LeftStick ||
                    !Label(CampaignPrompt.Crouch, language, rightStickMovement: true).LeftStick)
                    throw new InvalidOperationException("Stance prompts must follow the turn stick.");
            }
        }

        public static Bitmap Draw(CampaignInterfaceFrame frame, VrLanguage language,int reveal=12)
        {
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            if (!string.IsNullOrWhiteSpace(frame.Notice))
            {
                VrHudTheme.DrawCard(graphics, NoticeBounds, VrHudTheme.Gold);
                VrHudTheme.DrawLabel(graphics, frame.Notice, NoticeBounds, 31, VrHudTheme.Text);
            }
            if (frame.Zoom > 0)
            {
                VrHudTheme.DrawCard(graphics, ZoomBounds, VrHudTheme.Cyan);
                VrHudTheme.DrawLabel(graphics, VrText(language, "VISOR", "ВИЗОР"),
                    new(ZoomBounds.X, ZoomBounds.Y + 13, ZoomBounds.Width, 24), 19, VrHudTheme.Cyan);
                VrHudTheme.DrawLabel(graphics, FormattableString.Invariant($"{frame.Zoom / 100f:0.##}×"),
                    new(ZoomBounds.X, ZoomBounds.Y + 37, ZoomBounds.Width, 57), 40, VrHudTheme.Text);
            }
            if (frame.AmmoPickup)
            {
                RectangleF position = new(190, 557, 700, 42);
                string message = VrText(language, "Ammo picked up", "Боеприпасы подобраны");
                VrHudTheme.DrawLabel(graphics, message, new RectangleF(position.X + 1, position.Y + 1,
                    position.Width, position.Height), 22, Color.FromArgb(185, 0, 12, 18));
                VrHudTheme.DrawLabel(graphics, message, position, 22, VrHudTheme.Cyan);
            }
            if (!string.IsNullOrWhiteSpace(frame.Subtitle))
            {
                using var font = new Font("Segoe UI", 32, FontStyle.Bold, GraphicsUnit.Pixel);
                using var ink = new SolidBrush(VrHudTheme.Text);
                using var shadow = new SolidBrush(Color.FromArgb(220, 0, 8, 12));
                using var format = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Far,
                    Trimming = StringTrimming.EllipsisWord
                };
                var bounds = new RectangleF(92, 236, 896, 218);
                var shadowBounds = bounds;
                shadowBounds.Offset(2, 2);
                graphics.DrawString(frame.Subtitle, font, shadow, shadowBounds, format);
                graphics.DrawString(frame.Subtitle, font, ink, bounds, format);
            }
            if (frame.Prompt != CampaignPrompt.None)
                DrawHexPrompt(graphics, frame.SceneHint==10 ? new PromptText("Activated",QuestPromptGlyph.Touch) : frame.SceneHint==9 ? new PromptText("Tap or press switch",QuestPromptGlyph.Grip) : frame.SceneHint is 1 or 2 or 3 or 5 or 6
                    ? PropLabel(frame.SceneHint, language)
                    : Label(frame.Prompt, language, frame.SuitThumbRest, frame.ButtonBindings, frame.RightStickMovement),reveal);
            return bitmap;
        }

    }

    private static class VrHudTheme
    {
        public static readonly Color Text = Color.FromArgb(242, 247, 241);
        public static readonly Color Cyan = Color.FromArgb(141, 220, 205);
        public static readonly Color Gold = Color.FromArgb(245, 201, 112);

        public static void DrawCard(Graphics graphics, RectangleF area, Color accent)
        {
            PointF[] outline = {
                new(area.Left + 18, area.Top), new(area.Right, area.Top),
                new(area.Right, area.Bottom - 18), new(area.Right - 18, area.Bottom),
                new(area.Left, area.Bottom), new(area.Left, area.Top + 18)
            };
            using var background = new LinearGradientBrush(area,
                Color.FromArgb(230, 12, 26, 28), Color.FromArgb(220, 9, 13, 16), LinearGradientMode.ForwardDiagonal);
            using var border = new Pen(Color.FromArgb(174, accent), 2);
            using var edge = new Pen(accent, 5);
            graphics.FillPolygon(background, outline);
            graphics.DrawPolygon(border, outline);
            graphics.DrawLine(edge, area.Left + 19, area.Top + 1, area.Left + 88, area.Top + 1);
        }

        public static void DrawLabel(Graphics graphics, string label, RectangleF area, float size, Color color)
        {
            using var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(color);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap
            };
            graphics.DrawString(label, font, ink, RectangleF.Inflate(area, -10, 0), format);
        }
    }

    private static int CheckCampaignInterface(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Pass the interface preview file prefix.");
        CampaignInterfaceLayout.CheckGripPrompts();
        using var source = new CampaignInterfaceSource();
        if (source.Read(Environment.TickCount64, VehicleSeat.StationaryGun).Prompt != CampaignPrompt.DetachGun ||
            source.Read(Environment.TickCount64, VehicleSeat.OnFoot).Prompt != CampaignPrompt.None)
            throw new InvalidOperationException("Stationary context fallback leaked out of its seat.");
        var meter = new EnergyMeterAnimation();
        var full = new EquipmentStatus(true, 18, 92, 2, true, 100);
        var low = full with { Energy = 12 };
        if (meter.Update(full, 1000) != 100 || meter.Update(low, 1010) != 100)
            throw new InvalidOperationException("Energy meter did not follow its update interval.");
        float draining = meter.Update(low, 1066);
        if (draining <= 12 || draining >= 100 || meter.Update(low, 1500) != 12)
            throw new InvalidOperationException("Energy meter did not animate and settle during drain.");
        float recharging = meter.Update(full, 1566);
        if (recharging <= 12 || recharging >= 100 || meter.Update(full, 2000) != 100 ||
            meter.Update(default, 2010) != 0 || meter.Update(low, 2020) != 12)
            throw new InvalidOperationException("Energy meter did not recharge or reset after hiding.");
        foreach (var language in new[] { VrLanguage.English, VrLanguage.Russian })
        {
            string notice = VrText(language, "New objective", "Новое задание");
            using var preview = CampaignInterfaceLayout.Draw(new(CampaignPrompt.DetachGun, 200, notice,
                new EquipmentStatus(true, 18, 92, 2, true, 67)), language);
            // The gap between letters and the open center of the hex are intentionally transparent.
            int visible=0,clear=0;
            for(int y=490;y<=558;y++)for(int x=148;x<932;x++){
                int alpha=preview.GetPixel(x,y).A;
                if(alpha>160)visible++;
                if(alpha==0 && x>=485 && x<=595 && y>=508 && y<=539)clear++;
            }
            if(preview.GetPixel(0,0).A!=0 || preview.GetPixel(200,500).A!=0 || visible<500 || clear<500)
                throw new InvalidOperationException("Interface transparency or prompt bounds changed.");
            preview.Save($"{args[1]}-{language}.png", ImageFormat.Png);
        }
        WristHud.CheckPlacement();
        WristContacts.Check();
        // Same charge and ammo on every frame. The effect should reach the
        // readout, but it must never change the 96 energy segments.
        foreach(var mode in new[]{WristSuitMode.Armor,WristSuitMode.Cloak}){
            var statusForCheck=new WristStatus(WristFireMode.Auto,mode,false,false);
            using var still=WristHud.Draw(full,statusForCheck,67);
            bool upper=false,lower=false;
            for(int i=1;i<=WristHud.SweepFrames;i++){
                using var frame=WristHud.Draw(full,statusForCheck,67,shimmer:i);
                for(int k=0;k<96;k++){
                    var pos=WristHud.EnergyPixel(k);
                    if(frame.GetPixel(pos.X,pos.Y)!=still.GetPixel(pos.X,pos.Y))
                        throw new InvalidDataException("Wrist animation changed the energy ring");
                }
                for(int y=100;y<296;y+=4)for(int x=136;x<248;x+=4){
                    var px=still.GetPixel(x,y);var fx=frame.GetPixel(x,y);
                    if(y>234 && px.R>245 && px.G>245 && px.B>245 && fx.G<225)
                        throw new InvalidDataException("Animation covered ammo text");
                    if(Math.Abs(px.R-fx.R)+Math.Abs(px.G-fx.G)+Math.Abs(px.B-fx.B)>75){
                        upper|=y<160;lower|=y>236;
                    }
                }
            }
            if(!upper || !lower)throw new InvalidDataException($"Incomplete {mode} coverage");
            Console.WriteLine($"{mode} sweep, readout and 96 energy segments passed.");
        }
        string home = Environment.GetEnvironmentVariable("C2_WATCH_MAP_TEST");
        if(home!=null){
            foreach(var folder in Directory.EnumerateDirectories(Path.Combine(home,"GameCrysis2","Levels"))){
                string id=Path.GetFileName(folder);
                if(!Directory.Exists(Path.Combine(folder,"Minimap")))continue;
                using var map=WristMap.Load(home,id);
                if(map==null)continue;
                Console.WriteLine($"Map loaded: {id}");
                if(id=="BatteryPark"){
                    using var preview=WristHud.Draw(full,new(WristFireMode.Auto,WristSuitMode.Armor,false,false),100,map:map.Locate(new(612.84f,199f,0,1)));
                    preview.Save(args[1]+"-park.png",ImageFormat.Png);
                }
            }
        }
        foreach (var example in new[] {
            (new WristStatus(WristFireMode.Auto, WristSuitMode.Armor, false, false), 100f),
            (new WristStatus(WristFireMode.Burst, WristSuitMode.Cloak, false, false), 67f),
            (new WristStatus(WristFireMode.Single, WristSuitMode.None, true, true), 20f)
        })
        {
            using var strip = WristHud.Draw(full, example.Item1, example.Item2);
            int active=0;
            for(int i=0;i<96;i++){
                var xy=WristHud.EnergyPixel(i);var color=strip.GetPixel(xy.X,xy.Y);
                if(color.G>145)active++;
            }
            if(strip.GetPixel(0,0).A!=0||active!=(int)Math.Ceiling(.96*example.Item2))
                throw new InvalidOperationException($"Watch transparency or drain failed: {active}");
            strip.Save($"{args[1]}-wrist-{example.Item2}.png", ImageFormat.Png);
        }
        CheckWristEnergyWarning(args[1]);
        Console.WriteLine("VR interface checks passed for localized Quest prompts, wrist placement, transparency, energy drain, and the low-energy pulse.");
        return 0;
    }

    private static void CheckWristEnergyWarning(string output)
    {
        const long tick = 3000;
        if (CampaignInterfaceSource.DecodeSuitEnergy(tick << 8 | 100, tick) != (true, 100, false) ||
            CampaignInterfaceSource.DecodeSuitEnergy(tick << 8 | 0x80 | 12, tick) != (true, 12, true) ||
            CampaignInterfaceSource.DecodeSuitEnergy(tick << 8 | 0x80, tick) != (true, 0, true) ||
            CampaignInterfaceSource.DecodeSuitEnergy(tick << 8 | 0x80, tick + 451) != default)
            throw new InvalidOperationException("Invalid wrist low-energy signal or freshness.");

        var low = new EquipmentStatus(true, 18, 92, 2, true, 12, true);
        var empty = low with { Energy = 0 };
        var recovered = low with { Energy = 25, LowEnergy = false };
        var meter = new EnergyMeterAnimation();
        if (meter.Update(low, 1000) != 12 || meter.WarningPulse != 3 ||
            meter.Update(empty, 1200) >= 12 || meter.WarningPulse != 2 ||
            meter.Update(empty, 1400) != 0 || meter.WarningPulse != 1 ||
            meter.Update(empty, 1800) != 0 || meter.WarningPulse != 3 ||
            meter.Update(recovered, 2000) <= 0 || meter.WarningPulse != 0 ||
            meter.Update(default, 2100) != 0 || meter.WarningPulse != 0 ||
            meter.Update(empty, 2200) != 0 || meter.WarningPulse != 3)
            throw new InvalidOperationException("Wrong low-energy pulse, depletion, recovery, or reset.");

        var status = new WristStatus(WristFireMode.Auto, WristSuitMode.Cloak, false, false);
        using var lowBright = WristHud.Draw(low, status, 12, 3);
        using var emptyBright = WristHud.Draw(empty, status, 0, 3);
        using var emptyDim = WristHud.Draw(empty, status, 0, 1, VrLanguage.Russian);
        using var restored = WristHud.Draw(recovered, status, 25);
        var pt=WristHud.EnergyPixel(0);
        Color lowSegment = lowBright.GetPixel(pt.X,pt.Y);
        Color emptyOn = emptyBright.GetPixel(pt.X,pt.Y);
        Color emptyOff = emptyDim.GetPixel(pt.X,pt.Y);
        Color restoredSegment = restored.GetPixel(pt.X,pt.Y);
        if (lowSegment.R <= 230 || emptyOn.R >= lowSegment.R || emptyOn.R <= emptyOff.R ||
            restoredSegment.R < 220 || restoredSegment.G < 135 || restoredSegment.B > 140 || !HasWristWarningLabel(emptyBright) || !HasWristWarningLabel(emptyDim) ||
            HasWristWarningLabel(restored) || emptyBright.GetPixel(0, 0).A != 0)
            throw new InvalidOperationException("Wrong wrist warning colors, label, or transparency.");

        lowBright.Save($"{output}-wrist-low-english.png", ImageFormat.Png);
        emptyBright.Save($"{output}-wrist-empty-english.png", ImageFormat.Png);
        emptyDim.Save($"{output}-wrist-empty-russian.png", ImageFormat.Png);
        restored.Save($"{output}-wrist-recharged.png", ImageFormat.Png);
    }

    private static bool HasWristWarningLabel(Bitmap cuff)
    {
        for (int y = 98; y < 124; y++)
        {
            for (int x = 90; x < 230; x++)
            {
                Color pixel = cuff.GetPixel(x, y);
                if (pixel.A > 128 && pixel.R > 215 && pixel.G < 180) return true;
            }
        }
        return false;
    }
    private static int InspectCampaignNotice()
    {
        using var source = new CampaignInterfaceSource();
        Console.OutputEncoding = new UTF8Encoding(false);
        long limit = Environment.TickCount64 + 50000;
        while (Environment.TickCount64 < limit)
        {
            long now = Environment.TickCount64;
            var frame = source.Read(now, VehicleSeat.OnFoot);
            if (!string.IsNullOrWhiteSpace(frame.Notice))
            {
                Console.WriteLine($"Native objective alert: {frame.Notice}");
                return 0;
            }
            source.Acknowledge(true, default, now);
            Thread.Sleep(35);
        }
        Console.Error.WriteLine("No objective alert arrived.");
        return 1;
    }

    private static int InspectCampaignEquipment()
    {
        using var source = new CampaignInterfaceSource();
        long limit = Environment.TickCount64 + 18000;
        EquipmentStatus last = default;
        bool found = false;
        int recentZoom = -1;
        while (Environment.TickCount64 < limit)
        {
            long now = Environment.TickCount64;
            var frame = source.Read(now, VehicleSeat.OnFoot);
            var current = frame.Equipment;
            if (frame.Zoom != recentZoom)
            {
                Console.WriteLine($"Visor readout: {frame.Zoom / 100.0:0.##}x.");
                recentZoom = frame.Zoom;
            }
            if (current.HasAmmo && current.HasEnergy)
            {
                found = true;
                if (current != last)
                    Console.WriteLine($"Ammo {current.Magazine}/{current.Reserve}, belt {current.Belt}, suit {current.Energy}%.");
            }
            if (Environment.GetEnvironmentVariable("CRYSIS2_INTERFACE_PROBE_HIDE") != null)
                source.Acknowledge(true, frame, now);
            last = current;
            Thread.Sleep(35);
        }
        return found ? 0 : 1;
    }

    private static int InspectCampaignPrompt(string[] args)
    {
        if (args.Length != 2 || !Enum.TryParse(args[1], true, out CampaignPrompt expected) || expected == CampaignPrompt.None)
            throw new ArgumentException("Pass an expected nonempty native prompt.");
        using var source = new CampaignInterfaceSource();
        using var rifle = new RiflePosePublisher();
        long limit = Environment.TickCount64 + 25000;
        while (Environment.TickCount64 < limit)
        {
            long now = Environment.TickCount64;
            // Use the raw on-foot selector so the native HMG prompt must actually arrive.
            CampaignInterfaceFrame frame = source.Read(now, VehicleSeat.OnFoot);
            if (frame.Prompt == expected)
            {
                Console.WriteLine($"Native prompt {expected} observed at {now}; current seat {rifle.ReadVehicleSeat(now)}.");
                if (Environment.GetEnvironmentVariable("CRYSIS2_INTERFACE_PROBE_HIDE") != null)
                {
                    long end = now + 9500;
                    while (Environment.TickCount64 < end)
                    {
                        now = Environment.TickCount64;
                        source.Acknowledge(true, source.Read(now, VehicleSeat.OnFoot), now);
                        Thread.Sleep(30);
                    }
                }
                return 0;
            }
            Thread.Sleep(25);
        }
        Console.Error.WriteLine($"Native prompt {expected} did not arrive.");
        return 1;
    }
}



// Forearm03








