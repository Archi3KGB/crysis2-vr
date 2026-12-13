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
        None, Use, Pickup, Swap, Grab, PowerKick, DetachGun, LeaveGun, Tag, CloseVisor, Look, Crouch, Jump, HoldDoor, Padlock, OpenDoor, OpenVisor, ZoomVisor, Armor, Cloak, Nanovision, Fire, WeaponSetup, Explosives, FindAmmo, Slide, Ledge, LeanLeft, LeanRight, LeanOver, LookAt, Special, ThrowObject, ReloadCheckpoint, OpenGate, SuitModules, VehiclePrimary, VehicleSecondary, EnterVehicle, ReleaseGrab
    }

    private readonly record struct EquipmentStatus(bool HasAmmo, int Magazine, int Reserve, int Belt, bool HasEnergy, int Energy, bool LowEnergy = false);
    private readonly record struct CampaignInterfaceFrame(CampaignPrompt Prompt, int Zoom, string Notice, EquipmentStatus Equipment = default, WristStatus Status = default, bool AmmoPickup = false, string Subtitle = "", bool SuitThumbRest = false, VrButtonBindings? ButtonBindings = null, bool RightStickMovement = false);
    private enum QuestPromptGlyph { Grip, HoldGrip, Punch, HoldStick, X, Y, Trigger, Headset, StickUp, StickDown, RightStickClick, LeftStickClick, LeftTrigger, A, B, ThumbRest, Unbound }
    private readonly record struct PromptText(string Action, QuestPromptGlyph Control, bool LeftStick = false);

    private sealed class CampaignInterfaceSource : IDisposable
    {
        private const string MapName = @"Local\Crysis2-XR-Interface-v5";
        private const int ByteCount = 296;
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
            return Fresh(prompt >> 8, now, 450) && (byte)prompt <= (byte)CampaignPrompt.ReleaseGrab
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
        private EquipmentStatus lastEquipment;
        private WristStatus lastStatus;
        private VrLanguage lastLanguage;
        private bool haveImage, haveWristImage;
        private EnergyMeterAnimation energyMeter;
        private float lastDrawnEnergy;
        private int lastWarningPulse;
        private VrLanguage lastWristLanguage;
        private int lastWristOpacity;

        public CampaignInterfaceOverlay(nint instance, nint session, nint context, bool sharpVisor)
        {
            texture = new VrQuadTexture(instance, session, context, CampaignInterfaceLayout.Width, CampaignInterfaceLayout.Height);
            try
            {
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
            VrFitProfile fit = null, bool suitThumbRest = false)
        {
            prepared = source.Read(now, seat);
            if (promptOnly) prepared = new CampaignInterfaceFrame(prepared.Prompt, 0, "", Subtitle: prepared.Subtitle);
            var hud = prepared with { Equipment = default, Status = default, SuitThumbRest = suitThumbRest,
                ButtonBindings = fit?.ButtonBindings,
                RightStickMovement = fit?.RightStickMovement == true,
                Prompt = fit?.InteractionPrompts == false ? CampaignPrompt.None : prepared.Prompt };
            headShown = hud.Prompt != CampaignPrompt.None || hud.Zoom > 0 || hud.AmmoPickup || !string.IsNullOrWhiteSpace(hud.Notice) ||
                !string.IsNullOrWhiteSpace(hud.Subtitle);
            int layers = 0;
            if (headShown)
            {
                if (!haveImage || hud != last || language != lastLanguage)
                {
                    using var panel = CampaignInterfaceLayout.Draw(hud, language);
                    texture.Upload(panel);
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
                WristHud.TryPlace(leftEye.Pose, forearm, out placement);
            float energy = energyMeter.Update(wristShown ? gear : default, now);
            if (wristShown)
            {
                // The meter's animation accounts for energy changes independently of ammo and mode updates.
                var displayGear = gear with { Energy = 0 };
                int pulse = energyMeter.WarningPulse;
                if (!haveWristImage || displayGear != lastEquipment || prepared.Status != lastStatus ||
                    energy != lastDrawnEnergy || pulse != lastWarningPulse || opacity != lastWristOpacity ||
                    pulse != 0 && language != lastWristLanguage)
                {
                    using var cuff = WristHud.Draw(gear, prepared.Status, energy, pulse, language);
                    wristTexture.Upload(cuff, opacity);
                    lastEquipment = displayGear;
                    lastStatus = prepared.Status;
                    lastDrawnEnergy = energy;
                    lastWarningPulse = pulse;
                    lastWristLanguage = language;
                    lastWristOpacity = opacity;
                    haveWristImage = true;
                }
                target[layers++] = wristTexture.Place(localSpace, placement, WristHud.WidthMeters, WristHud.HeightMeters);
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
                Prompt = headShown ? last.Prompt : CampaignPrompt.None,
                Zoom = headShown ? prepared.Zoom : 0,
                Subtitle = headShown ? prepared.Subtitle : "",
                Equipment = wristShown ? prepared.Equipment : default
            }, now);
        }

        public void Dispose()
        {
            source.Dispose();
            visor?.Dispose();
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

            if (equipment.LowEnergy)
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
        private static readonly Color PromptTeal = Color.FromArgb(64, 164, 153);
        private static readonly Bitmap GripGlyph = LoadGlyph("quest_grip_left");
        private static readonly Bitmap StickGlyph = LoadGlyph("quest_stick_l_press");
        private static readonly Bitmap XGlyph = LoadGlyph("quest_button_x");
        private static readonly Bitmap TriggerGlyph = LoadGlyph("quest_trigger_right");

        private static Bitmap LoadGlyph(string name)
        {
            using var stream = typeof(Program).Assembly.GetManifestResourceStream($"QuestGlyphs.{name}.png")
                ?? throw new InvalidOperationException($"Missing embedded Quest glyph {name}.");
            using var image = Image.FromStream(stream);
            return new Bitmap(image);
        }

        private static void DrawPrompt(Graphics graphics, PromptText label)
        {
            using var fill = new SolidBrush(PromptTeal);
            using var ink = new SolidBrush(VrHudTheme.Text);
            using var font = new Font("Segoe UI", 29, FontStyle.Bold, GraphicsUnit.Pixel);
            using var shadow = new SolidBrush(Color.FromArgb(165, 0, 10, 15));
            using var center = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

            float width = graphics.MeasureString(label.Action, font).Width;
            float x = PromptBounds.X + (PromptBounds.Width - (63 + 14 + width)) * 0.5f;
            float y = PromptBounds.Y + PromptBounds.Height * 0.5f;
            const float r = 32, h = 27.713f;
            graphics.FillPolygon(fill, new PointF[] {
                new(x, y), new(x + r * 0.5f, y - h), new(x + r * 1.5f, y - h),
                new(x + r * 2, y), new(x + r * 1.5f, y + h), new(x + r * 0.5f, y + h)
            });

            if (label.Control == QuestPromptGlyph.Punch)
                DrawPunchGlyph(graphics, ink, x + 32, y);
            else if (label.Control == QuestPromptGlyph.Headset)
                DrawHeadsetGlyph(graphics, ink, x + 32, y);
            else if (label.Control == QuestPromptGlyph.ThumbRest)
            {
                using var outline = new Pen(VrHudTheme.Text, 2);
                graphics.DrawEllipse(outline, x + 19, y - 10, 26, 23);
                graphics.FillEllipse(ink, x + 28, y - 4, 8, 8);
            }
            else if (label.Control is QuestPromptGlyph.RightStickClick or
                QuestPromptGlyph.LeftTrigger or QuestPromptGlyph.A or QuestPromptGlyph.B or
                QuestPromptGlyph.Y or QuestPromptGlyph.Unbound)
                DrawControlMonogram(graphics, ink, x + 32, y, label.Control);
            else if (label.Control is QuestPromptGlyph.StickUp or QuestPromptGlyph.StickDown)
                DrawStickDirection(graphics, ink, x + 32, y, label.Control, label.LeftStick);
            else
            {
                Image icon = label.Control switch
                {
                    QuestPromptGlyph.Grip or QuestPromptGlyph.HoldGrip => GripGlyph,
                    QuestPromptGlyph.HoldStick or QuestPromptGlyph.LeftStickClick => StickGlyph,
                    QuestPromptGlyph.X => XGlyph,
                    _ => TriggerGlyph
                };
                bool hold = label.Control is QuestPromptGlyph.HoldStick or QuestPromptGlyph.HoldGrip;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(icon, new RectangleF(x + 10, y - (hold ? 25 : 22), 44, 44));
                if (hold)
                    for (int i = -1; i <= 1; i++)
                        graphics.FillEllipse(ink, x + 30.5f + 6 * i, y + 15, 3, 3);
            }

            RectangleF labelBounds = new(x + 77, y - 31, width + 10, 62);
            RectangleF shadowBounds = labelBounds;
            shadowBounds.Offset(1, 1);
            graphics.DrawString(label.Action, font, shadow, shadowBounds, center);
            graphics.DrawString(label.Action, font, ink, labelBounds, center);
        }

        private static void DrawControlMonogram(Graphics graphics, Brush ink, float x, float y, QuestPromptGlyph control)
        {
            string text = control switch
            {
                QuestPromptGlyph.RightStickClick => "R",
                QuestPromptGlyph.LeftTrigger => "LT",
                QuestPromptGlyph.A => "A",
                QuestPromptGlyph.Y => "Y",
                QuestPromptGlyph.Unbound => "–",
                _ => "B"
            };
            using var pen = new Pen(ink, 2.5f);
            using var font = new Font("Bahnschrift", 19, FontStyle.Bold, GraphicsUnit.Pixel);
            using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawEllipse(pen, x - 14, y - 14, 28, 28);
            if (control == QuestPromptGlyph.RightStickClick)
            {
                graphics.DrawLine(pen, x, y + 14, x, y + 20);
                graphics.DrawLine(pen, x - 10, y + 20, x + 10, y + 20);
            }
            graphics.DrawString(text, font, ink, new PointF(x, y), centered);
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
                CampaignPrompt.Armor when suitThumbRest => new(VrText(language, "Thumb rest + wave left for Armor", "Броня · касание и взмах влево"), QuestPromptGlyph.ThumbRest),
                CampaignPrompt.Cloak when suitThumbRest => new(VrText(language, "Thumb rest + wave down-right for Cloak", "Маскировка · касание и взмах вниз-вправо"), QuestPromptGlyph.ThumbRest),
                CampaignPrompt.SuitModules when suitThumbRest => new(VrText(language, "Thumb rest + lift hand for Modules", "Модули · касание и взмах вверх"), QuestPromptGlyph.ThumbRest),
                CampaignPrompt.Armor => Bound("Tap for Armor", "Нажмите для брони", bindings.Sprint),
                CampaignPrompt.Cloak => Bound("Hold, then select Cloak", "Удерживайте и выберите маскировку", bindings.Sprint),
                CampaignPrompt.SuitModules => Bound("Hold, lift hand, release for Modules", "Модули · удержать, поднять руку, отпустить", bindings.Sprint),
                CampaignPrompt.Nanovision => new(VrText(language, "Squeeze near your temple", "Сожмите у виска"), QuestPromptGlyph.Grip),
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
                CampaignPrompt.ReleaseGrab => new(VrText(language, "Release grip to throw", "Отпустите хват для броска"), QuestPromptGlyph.Grip),
                CampaignPrompt.ThrowObject => new(VrText(language, "Throw object", "Бросьте предмет"), QuestPromptGlyph.Trigger),
                CampaignPrompt.ReloadCheckpoint => new(VrText(language, "Reload checkpoint", "Загрузите контрольную точку"), QuestPromptGlyph.Grip),
                _ => default
            };
        }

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
                    Label(CampaignPrompt.VehiclePrimary, language).Control != QuestPromptGlyph.Trigger ||
                    Label(CampaignPrompt.VehicleSecondary, language).Control != QuestPromptGlyph.LeftTrigger)
                    throw new InvalidOperationException($"Hatch and zoom prompt glyphs are wrong in {language}.");
                var modules = Label(CampaignPrompt.SuitModules, language);
                if (modules.Control != QuestPromptGlyph.LeftStickClick ||
                    graphics.MeasureString(modules.Action, font).Width + 77 > PromptBounds.Width)
                    throw new InvalidOperationException($"The Modules prompt must fit with its left-stick glyph in {language}.");
                foreach (var suitPrompt in new[] { CampaignPrompt.Armor, CampaignPrompt.Cloak, CampaignPrompt.SuitModules })
                {
                    var touch = Label(suitPrompt, language, suitThumbRest: true);
                    if (touch.Control != QuestPromptGlyph.ThumbRest ||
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
                    (CampaignPrompt.SuitModules, QuestPromptGlyph.A), (CampaignPrompt.LeaveGun, QuestPromptGlyph.X),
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

        public static Bitmap Draw(CampaignInterfaceFrame frame, VrLanguage language)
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
                DrawPrompt(graphics, Label(frame.Prompt, language, frame.SuitThumbRest, frame.ButtonBindings, frame.RightStickMovement));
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
            if (preview.GetPixel(0, 0).A != 0 || preview.GetPixel(200, 500).A != 0 || preview.GetPixel(440, 525).A == 0)
                throw new InvalidOperationException("Interface transparency or prompt bounds changed.");
            preview.Save($"{args[1]}-{language}.png", ImageFormat.Png);
        }
        WristHud.CheckPlacement();
        foreach (var example in new[] {
            (new WristStatus(WristFireMode.Auto, WristSuitMode.Armor, false, false), 100f),
            (new WristStatus(WristFireMode.Burst, WristSuitMode.Cloak, false, false), 67f),
            (new WristStatus(WristFireMode.Single, WristSuitMode.None, true, true), 20f)
        })
        {
            using var strip = WristHud.Draw(full, example.Item1, example.Item2);
            var left = strip.GetPixel(96, 190);
            var right = strip.GetPixel(591, 190);
            if (strip.GetPixel(0, 0).A != 0 || left.A != 230 || left.B < 220 ||
                (example.Item2 < 100 && right.B >= 220))
                throw new InvalidOperationException("Wrist transparency or hand-to-elbow drain failed.");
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
        Color lowSegment = lowBright.GetPixel(96, 190);
        Color emptyOn = emptyBright.GetPixel(96, 190);
        Color emptyOff = emptyDim.GetPixel(96, 190);
        Color restoredSegment = restored.GetPixel(96, 190);
        if (lowSegment.R <= 230 || emptyOn.R >= lowSegment.R || emptyOn.R <= emptyOff.R ||
            restoredSegment.B <= 220 || !HasWristWarningLabel(emptyBright) || !HasWristWarningLabel(emptyDim) ||
            HasWristWarningLabel(restored) || emptyBright.GetPixel(0, 0).A != 0)
            throw new InvalidOperationException("Wrong wrist warning colors, label, or transparency.");

        lowBright.Save($"{output}-wrist-low-english.png", ImageFormat.Png);
        emptyBright.Save($"{output}-wrist-empty-english.png", ImageFormat.Png);
        emptyDim.Save($"{output}-wrist-empty-russian.png", ImageFormat.Png);
        restored.Save($"{output}-wrist-recharged.png", ImageFormat.Png);
    }

    private static bool HasWristWarningLabel(Bitmap cuff)
    {
        for (int y = 124; y < 170; y++)
        {
            for (int x = 130; x < 570; x++)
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
