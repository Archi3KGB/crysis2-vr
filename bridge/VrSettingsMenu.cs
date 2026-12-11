using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;

internal static unsafe partial class Program
{
    private sealed class VrSettingsMenu
    {
        public enum Command { None, Back, Recenter, Calibrate, Save, Restore }
        private enum Section { Fit, Movement, Comfort, Aim, Hud, Performance, Controls, Guide }
        private sealed record Row(string En, string Ru, Func<VrFitProfile, bool, string> Text,
            Func<VrFitProfile, int, VrFitProfile> Change = null, Command Command = Command.None);
        private static readonly (string En, string Ru)[] Titles =
        {
            ("Fit & Calibration", "Рост и калибровка"), ("Movement", "Передвижение"), ("View Comfort", "Комфорт"),
            ("Controllers & Aim", "Управление и прицел"), ("HUD & Menus", "Интерфейс"),
            ("Performance", "Производительность"), ("VR Controls", "Управление VR"), ("How to Play", "Как играть")
        };
        private static readonly string[] EnglishTabs =
            { "Fit", "Movement", "Comfort", "Aim", "HUD & Menus", "Performance", "Controls", "How to Play" };
        private static readonly string[] RussianTabs = { "Калибровка","Передвижение","Комфорт",
            "Контроллеры","Интерфейс","Графика VR","Управление VR","Как играть" };
        private static string Flag(bool value, bool ru) => value ? ru ? "Вкл." : "On" : ru ? "Выкл." : "Off";
        private static string Degrees(int value) => $"{value:+0;-0;0}°";
        private static readonly int[] SprintDelays = { 0, 750, 1000, 1250, 1750, 2500 };
        private static readonly int[] SnapAngles = { 15,30,45,60,90 };
        private static readonly Row[][] Sections =
        {
            new Row[]
            {
                new("Play position", "Положение", (p,r) => p.Seated ? r ? "Сидя" : "Seated" : r ? "Стоя" : "Standing",
                    (p,d) => p with { Seated = d > 0 }),
                new("Eye height trim", "Высота глаз", (p,r) => $"{p.TrimCm:+0;-0;0} {(r ? "см" : "cm")}",
                    (p,d) => p.AdjustHeight(d)),
                new("Character scale", "Масштаб персонажа", (p,r) => $"{p.CharacterSize}%{(p.CharacterSizeTrim == 0 ? r ? " · авто" : " · auto" : "")}",
                    (p,d) => p.AdjustCharacterSize(d)),
                new("Automatic character scale", "Автомасштаб персонажа", null, (p,d) => p with { CharacterSizeTrim = 0 }),
                new("Show full body", "Показывать тело", (p,r) => Flag(p.ShowFullBody,r), (p,d) => p with { ShowFullBody = d > 0 }),
                new("Recenter view", "Выровнять вид", null, Command: Command.Recenter),
                new("Calibrate height and reach", "Калибровка роста и рук", null, Command: Command.Calibrate)
            },
            new Row[]
            {
                new("Movement direction", "Направление движения", (p,r) => p.ControllerRelativeMovement ? r ? "По руке" : "Off hand" : r ? "По голове" : "Head",
                    (p,d) => p with { ControllerRelativeMovement = d > 0 }),
                new("Room-scale walking", "Ходьба в комнате", (p,r) => Flag(p.RoomScaleWalking,r), (p,d) => p with { RoomScaleWalking = d > 0 }),
                new("Physical crouch", "Физический присед", (p,r) => Flag(p.PhysicalCrouchEnabled,r), (p,d) => p with { PhysicalCrouchEnabled = d > 0 }),
                new("Auto-sprint delay", "Задержка автобега", (p,r) => p.AutoSprintDelayMs == 0 ? Flag(false,r) : $"{p.AutoSprintDelayMs / 1000f:0.##} {(r ? "с" : "s")}",
                    (p,d) => p with { AutoSprintDelayMs = SprintDelays[Math.Clamp(Array.IndexOf(SprintDelays, p.AutoSprintDelayMs) + d, 0, SprintDelays.Length - 1)] }),
                new("Turning", "Поворот", (p,r) => p.TurnMode==1 ? r ? "Шагами" : "Snap" :
                    p.TurnMode==2 ? r ? "Вручную" : "Physical only" : r ? "Плавный" : "Smooth",
                    (p,d) => p with { TurnMode=Math.Clamp(p.TurnMode+d,0,2),StickTurning=true }),
                new("Snap turn angle", "Угол шага поворота", (p,r) => $"{p.SnapTurnAngle}°",
                    (p,d) => p with { SnapTurnAngle=SnapAngles[Math.Clamp(Array.IndexOf(SnapAngles,p.SnapTurnAngle)+d,0,SnapAngles.Length-1)] }),
                new("Smooth turn sensitivity", "Чувствительность поворота", (p,r) => $"{p.TurnSensitivity}%",
                    (p,d) => p with { TurnSensitivity=Math.Clamp(p.TurnSensitivity+5*d,50,150) })
            },
            new Row[]
            {
                new("Scripted 3D scenes", "Сценарные сцены 3D", (p,r) => p.ScriptedCinema ? r ? "Экран" : "Cinema screen" : r ? "Свободный обзор" : "Free look",
                    (p,d) => p with { ScriptedCinema = d > 0 }),
                new("Vehicle view", "Вид в транспорте", (p,r) => p.VehicleCinema ? r ? "Экран" : "Cinema screen" : r ? "Ровный горизонт" : "Level horizon",
                    (p,d) => p with { VehicleCinema = d > 0 }),
                new("Movement vignette", "Затемнение краёв", (p,r) => p.Vignette switch {
                    1=>r?"Слабое":"Low",2=>r?"Среднее":"Medium",3=>r?"Сильное":"High",_=>Flag(false,r) },
                    (p,d) => p with { Vignette=Math.Clamp(p.Vignette+d,0,3) })
            },
            new Row[]
            {
                new("Weapon pitch trim", "Наклон оружия", (p,r) => Degrees(p.WeaponPitchTrim), (p,d) => p with { WeaponPitchTrim = Math.Clamp(p.WeaponPitchTrim + d,-30,30) }),
                new("Weapon yaw trim", "Поворот оружия", (p,r) => Degrees(p.WeaponYawTrim), (p,d) => p with { WeaponYawTrim = Math.Clamp(p.WeaponYawTrim + d,-20,20) }),
                new("Suit selection hand", "Рука выбора режима", (p,r) => p.SuitUsesRightHand ? r ? "Правая" : "Right" : r ? "Левая" : "Left",
                    (p,d) => p with { SuitUsesRightHand = d > 0 }),
                new("Movement stick", "Стик движения", (p,r) => p.RightStickMovement ? r ? "Правый" : "Right" : r ? "Левый" : "Left",
                    (p,d) => p with { RightStickMovement=d>0 }),
                new("Weapon aim smoothing", "Сглаживание прицела", (p,r) => p.ControllerSmoothing==0 ? Flag(false,r) :
                    p.ControllerSmoothing==1 ? r ? "Слабое" : "Low" : r ? "Среднее" : "Medium",
                    (p,d) => p with { ControllerSmoothing=Math.Clamp(p.ControllerSmoothing+d,0,2) }),
                new("Controller haptics", "Вибрация контроллеров", (p,r) => p.Haptics==0 ? Flag(false,r) : $"{p.Haptics}%",
                    (p,d) => p with { Haptics=Math.Clamp(p.Haptics+10*d,0,100) })
            },
            new Row[]
            {
                new("Wrist HUD", "Интерфейс на руке", (p,r) => Flag(p.WristHudEnabled,r), (p,d) => p with { WristHudEnabled = d > 0 }),
                new("Wrist HUD opacity", "Яркость интерфейса", (p,r) => $"{p.WristHudOpacity}%", (p,d) => p with { WristHudOpacity = Math.Clamp(p.WristHudOpacity + 5*d,55,100) }),
                new("Menu scale", "Размер меню", (p,r) => $"{p.MenuScale}%", (p,d) => p with { MenuScale = Math.Clamp(p.MenuScale + 5*d,80,130) }),
                new("Menu distance", "Расстояние до меню", (p,r) => $"{p.MenuDistanceCm} {(r ? "см" : "cm")}", (p,d) => p with { MenuDistanceCm = Math.Clamp(p.MenuDistanceCm + 5*d,90,200) }),
                new("Interaction prompts", "Подсказки действий", (p,r) => Flag(p.InteractionPrompts,r), (p,d) => p with { InteractionPrompts = d > 0 })
            },
            new Row[]
            {
                new("Render scale", "Масштаб изображения", (p,r) => $"{p.RenderScalePercent}%", (p,d) => p with { RenderScalePercent = Math.Clamp(p.RenderScalePercent+5*d,70,130) }),
                new("Per-eye render size", "Разрешение на глаз", (p,r) => $"{p.RenderSize(false).Width} × {p.RenderSize(false).Height}"),
                new("Scene sharpening", "Резкость изображения", (p,r) => Flag(p.SceneSharpening,r), (p,d) => p with { SceneSharpening = d > 0 }),
                new("Depth of field", "Глубина резкости", (p,r) => Flag(p.DepthOfField,r), (p,d) => p with { DepthOfField = d > 0 }),
                new("Performance preset", "Быстродействие", null, (p,d) => p with { RenderScalePercent = 80, SceneSharpening = true, DepthOfField = false }),
                new("Balanced preset", "Сбалансированный", null, (p,d) => p with { RenderScalePercent = 100, SceneSharpening = true, DepthOfField = false }),
                new("Quality preset", "Качество", null, (p,d) => p with { RenderScalePercent = 115, SceneSharpening = true, DepthOfField = false }),
                new("Frame timing display", "Частота кадров", (p,r) => Flag(p.FrameTiming,r),(p,d)=>p with { FrameTiming=d>0 })
            },
            new Row[]
            {
                new("Move / Turn", "Ходьба / поворот", (p,r) => p.RightStickMovement ? r ? "Правый / левый стик" : "Right / left stick" :
                    r ? "Левый / правый стик" : "Left / right stick"),
                new("Fire", "Огонь", (p,r) => r ? "Правый курок" : "Right trigger"),
                new("Aim / Visor zoom", "Прицел / зум визора", (p,r) => r ? "Левый курок" : "Left trigger"),
                new("Foregrip / Pick up / Swap / Use", "Цевьё / подбор / смена / действие", (p,r) => r ? "Левый хват" : "Left grip"),
                new("Reload / Weapon Setup", "Перезарядка / оружие", (p,r) => r ? "A / удерж. A" : "Tap A / hold A"),
                new("Suit selector", "Режим костюма", (p,r) => r ? "Удерж. левый стик" : "Hold left stick click"),
                new("Tactical visor / Pause", "Визор / пауза", (p,r) => "X / Y"),
                new("Cycle weapons / explosives", "Оружие / взрывчатка", (p,r) => r ? "B / удерж. B" : "Tap B / hold B")
            }
        };
        private static readonly Rectangle BackBox = new(282, 648, 130, 47);
        private static readonly Rectangle RestoreBox = new(820, 648, 286, 47);
        private static readonly Rectangle CancelBox = new(464, 420, 190, 51);
        private static readonly Rectangle ConfirmBox = new(669, 420, 201, 51);
        private Section section;
        private int guidePage;
        private bool restoring;
        public int Revision { get; private set; }
        public bool Restoring => restoring;
        public string SectionName => section.ToString().ToLowerInvariant();
        public void Reset()
        {
            section = Section.Fit;
            guidePage = 0;
            restoring = false;
            ++Revision;
        }

        private static Rectangle Tab(int i) => new(26, 102 + i * 66, 228, 55);
        private Rectangle RowAt(int i)
        {
            if (section == Section.Performance)
            {
                if (i is >= 4 and <= 6) return new(295 + (i - 4) * 250, 378, 237, 51);
                if (i == 7) return new(282, 454, 824, 49);
            }
            return new(282, 145 + i * 57, 824, 49);
        }
        private static Rectangle Minus(Rectangle r) => new(r.Right - 300, r.Y + 4, 48, r.Height - 8);
        private static Rectangle Plus(Rectangle r) => new(r.Right - 53, r.Y + 4, 48, r.Height - 8);
        public int Hit(Vector2? point)
        {
            if (point is not Vector2 xy) return 0;
            int x = (int)(xy.X * VrMenuSurface.Width), y = (int)(xy.Y * VrMenuSurface.Height);
            if (restoring) return CancelBox.Contains(x,y) ? 1 : ConfirmBox.Contains(x,y) ? 3 : 0;
            if (BackBox.Contains(x,y)) return 1;
            if (section != Section.Guide && RestoreBox.Contains(x,y)) return 2;
            for (int i = 0; i < Titles.Length; ++i)
                if (Tab(i).Contains(x,y)) return 10 + i;
            if (section == Section.Guide) return VrPlayGuide.Hit(guidePage, x, y);
            var rows = Sections[(int)section];
            for (int i = 0; i < rows.Length; ++i)
            {
                var row = rows[i];
                var box = RowAt(i);
                if (!box.Contains(x,y)) continue;
                if (row.Text == null) return 100 + 2*i + 1;
                if (row.Change == null) return 0;
                if (Minus(box).Contains(x,y)) return 100 + 2*i;
                if (Plus(box).Contains(x,y)) return 100 + 2*i + 1;
            }
            return 0;
        }

        public Command Back()
        {
            if (!restoring) return Command.Back;
            restoring = false;
            ++Revision;
            return Command.None;
        }

        public Command Select(int hit, ref VrFitProfile profile)
        {
            if (hit == 1) return Back();
            if (restoring)
            {
                if (hit != 3) return Command.None;
                restoring = false;
                ++Revision;
                profile = new();
                return Command.Restore;
            }
            if (hit == 2) { restoring = true; ++Revision; return Command.None; }
            if (hit >= 10 && hit < 10 + Titles.Length)
            {
                section = (Section)(hit - 10);
                ++Revision;
                return Command.None;
            }
            if (section == Section.Guide)
            {
                int next = VrPlayGuide.Select(guidePage, hit);
                if (guidePage != next) { guidePage = next; ++Revision; }
                return Command.None;
            }
            int index = (hit - 100) / 2;
            if (hit < 100 || index >= Sections[(int)section].Length) return Command.None;
            var row = Sections[(int)section][index];
            if (row.Change == null) return row.Command;
            VrFitProfile updated = row.Change(profile, (hit & 1) == 0 ? -1 : 1);
            if (updated == profile) return Command.None;
            profile = updated;
            return Command.Save;
        }

        public MenuArtwork Draw(VrFitProfile profile, int hover, VrLanguage language, string status)
        {
            bool ru = language == VrLanguage.Russian;
            using var surface = new VrMenuSurface();
            surface.Header("");
            surface.Text(VrText(language, "VR Settings", "Настройки VR"), new(26, 66, 228, 31));
            surface.Rail(new(26, 102, 228, 517));
            int lit = hover >= 10 && hover < 10 + Titles.Length ? hover - 10 : (int)section;
            for (int i = 0; i < Titles.Length; ++i)
                surface.Navigation(Tab(i), ru ? RussianTabs[i] : EnglishTabs[i], i == lit);

            surface.Section(new(282, 76, 824, 516));
            if (section == Section.Guide)
            {
                VrPlayGuide.Draw(surface, guidePage, profile, hover, language);
                surface.Button(BackBox, VrText(language, "Back", "Назад"), hover == 1, center: true);
                return surface.Take();
            }

            var title = Titles[(int)section];
            surface.Text(ru ? title.Ru : title.En, new(300, 86, 798, 51), title: true);
            var rows = Sections[(int)section];
            for (int i = 0; i < rows.Length; ++i)
            {
                var row = rows[i];
                var box = RowAt(i);
                int choice = 100 + 2 * i;
                string label = ru ? row.Ru : row.En;
                if (row.Text == null)
                {
                    int preset = i switch { 4 => 80, 5 => 100, 6 => 115, _ => 0 };
                    bool isPreset = section == Section.Performance;
                    if (isPreset)
                        label = i switch { 4 => VrText(language, "Performance", "Быстродействие"),
                            5 => VrText(language, "Balanced", "Баланс"), _ => VrText(language, "Quality", "Качество") };
                    bool active = isPreset && profile.RenderScalePercent == preset &&
                        profile.SceneSharpening && !profile.DepthOfField;
                    surface.Button(box, label, hover == choice + 1, badge: isPreset, active: active);
                    continue;
                }

                surface.Setting(box);
                surface.Text(label, new(box.X + 13, box.Y, box.Width - 312, box.Height));
                if (row.Change != null)
                {
                    surface.Button(Minus(box), "−", hover == choice, center: true);
                    surface.Button(Plus(box), "+", hover == choice + 1, center: true);
                }
                var value = new Rectangle(box.Right - 246, box.Y, row.Change == null ? 241 : 190, box.Height);
                surface.Text(row.Text(profile, ru), value, muted: true,
                    center: row.Change != null, end: row.Change == null);
            }
            surface.Footer(status.Length > 0 ? status : section == Section.Performance
                ? VrText(language, "Render scale and depth of field take effect after restart.",
                    "Масштаб и глубина резкости — после перезапуска.") : "");
            surface.Button(BackBox, VrText(language, "Back", "Назад"), hover == 1, center: true);
            surface.Button(RestoreBox, VrText(language, "Restore Defaults", "Сброс настроек"), hover == 2, center: true);
            if (restoring)
                surface.Dialog(VrText(language, "Restore VR defaults?", "Сбросить настройки VR?"),
                    VrText(language, "Your campaign saves will remain available.", "Сохранения кампании останутся доступны."),
                    CancelBox, ConfirmBox, VrText(language, "Cancel", "Отмена"),
                    VrText(language, "Restore", "Сбросить"), hover == 1, hover == 3);
            return surface.Take();
        }
    }
}
