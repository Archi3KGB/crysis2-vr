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
        private enum Confirmation { None, Restore, ReplaceBinding, LeaveUnbound }
        private sealed record Row(string En, string Ru, Func<VrFitProfile, bool, string> Text,
            Func<VrFitProfile, int, VrFitProfile> Change = null, Command Command = Command.None, VrControl? Binding = null);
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
                new("Suit selector height", "Высота меню костюма", (p,r) => $"+{p.SuitSelectorRaiseCm} {(r ? "см" : "cm")}",
                    (p,d) => p with { SuitSelectorRaiseCm = Math.Clamp(p.SuitSelectorRaiseCm + 2*d, 0, VrFitProfile.MaxSuitSelectorRaiseCm) }),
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
                new("Move / Turn", "Ходьба / поворот", (p,r) => p.RightStickMovement ? r ? "Правый / левый" : "Right / left" :
                    r ? "Левый / правый" : "Left / right", (p,d) => p with { RightStickMovement = d > 0 }),
                new("Fire / Aim or visor zoom", "Огонь / прицел или зум", (p,r) => r ? "Правый / левый курок" : "Right / left trigger"),
                new("Foregrip / Pick up / Swap / Use", "Цевьё / подбор / смена / действие", (p,r) => r ? "Левый хват" : "Left grip"),
                new("Suit selector", "Режим костюма", (p,r) => r ? "Сенсор слева" : "Left thumb rest"),
                new("Reload / Weapon Setup", "Перезарядка / оружие", null, Binding: VrControl.Reload),
                new("Cycle weapons / explosives", "Оружие / взрывчатка", null, Binding: VrControl.Cycle),
                new("Tactical visor", "Визор", null, Binding: VrControl.Visor),
                new("Pause", "Пауза", null, Binding: VrControl.Pause),
                new("Sprint while moving", "Бег на ходу", null, Binding: VrControl.Sprint),
                new("Fire mode / Contextual melee", "Режим огня / контекстный удар", null, Binding: VrControl.FireMode)
            }
        };
        private static readonly Rectangle BackBox = new(282, 648, 130, 47);
        private static readonly Rectangle RestoreBox = new(820, 648, 286, 47);
        private static readonly Rectangle CancelBox = new(464, 420, 190, 51);
        private static readonly Rectangle ConfirmBox = new(669, 420, 201, 51);
        private Section section;
        private int guidePage;
        private Confirmation confirmation;
        private Row selectedBinding;
        private VrButton pendingButton;
        public int Revision { get; private set; }
        public bool ModalOpen => confirmation != Confirmation.None;
        public string SectionName => section.ToString().ToLowerInvariant();
        public void Reset()
        {
            section = Section.Fit;
            guidePage = 0;
            confirmation = Confirmation.None;
            selectedBinding = null;
            ++Revision;
        }

        private static Rectangle Tab(int i) => new(26, 102 + i * 66, 228, 55);
        private Rectangle RowAt(int i)
        {
            if (section == Section.Controls) return new(282, 145 + i * 44, 824, 40);
            if (section == Section.Performance)
            {
                if (i is >= 4 and <= 6) return new(295 + (i - 4) * 250, 378, 237, 51);
                if (i == 7) return new(282, 454, 824, 49);
            }
            return new(282, 145 + i * 57, 824, 49);
        }
        private static Rectangle Minus(Rectangle r) => new(r.Right - 300, r.Y + 4, 48, r.Height - 8);
        private static Rectangle Plus(Rectangle r) => new(r.Right - 53, r.Y + 4, 48, r.Height - 8);
        private static Rectangle BindingChoice(int i) => i == VrButtonBindings.Choices.Length - 1
            ? new(540, 465, 310, 51) : new(306 + i % 2 * 402, 208 + i / 2 * 76, 378, 51);
        public int Hit(Vector2? point)
        {
            if (point is not Vector2 xy) return 0;
            int x = (int)(xy.X * VrMenuSurface.Width), y = (int)(xy.Y * VrMenuSurface.Height);
            if (ModalOpen) return CancelBox.Contains(x,y) ? 1 : ConfirmBox.Contains(x,y) ? 3 : 0;
            if (BackBox.Contains(x,y)) return 1;
            if (selectedBinding != null)
            {
                for (int i = 0; i < VrButtonBindings.Choices.Length; i++)
                    if (BindingChoice(i).Contains(x,y)) return 200 + i;
                return 0;
            }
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
                if (row.Binding.HasValue) return 100 + 2*i + 1;
                if (row.Text == null) return 100 + 2*i + 1;
                if (row.Change == null) return 0;
                if (Minus(box).Contains(x,y)) return 100 + 2*i;
                if (Plus(box).Contains(x,y)) return 100 + 2*i + 1;
            }
            return 0;
        }

        public Command Back(VrFitProfile profile)
        {
            if (ModalOpen) confirmation = Confirmation.None;
            else if (selectedBinding != null) selectedBinding = null;
            else if (VrButtonBindings.Actions.Any(action => profile.Controls.For(action) == VrButton.Unbound))
                confirmation = Confirmation.LeaveUnbound;
            else return Command.Back;
            ++Revision;
            return Command.None;
        }

        public Command Select(int hit, ref VrFitProfile profile)
        {
            if (hit == 1) return Back(profile);
            if (ModalOpen)
            {
                if (hit != 3) return Command.None;
                var accepted = confirmation;
                confirmation = Confirmation.None;
                ++Revision;
                if (accepted == Confirmation.LeaveUnbound) return Command.Back;
                if (accepted == Confirmation.ReplaceBinding) return ApplyBinding(pendingButton, ref profile);
                if (section == Section.Controls)
                {
                    profile = profile with { ButtonBindings = null, RightStickMovement = false };
                    return Command.Save;
                }
                profile = new();
                return Command.Restore;
            }
            if (selectedBinding != null)
            {
                int option = hit - 200;
                if (option < 0 || option >= VrButtonBindings.Choices.Length) return Command.None;
                var button = VrButtonBindings.Choices[option];
                if (profile.Controls.BindingFor(button) is VrControl owner && owner != selectedBinding.Binding)
                {
                    pendingButton = button;
                    confirmation = Confirmation.ReplaceBinding;
                    ++Revision;
                    return Command.None;
                }
                return ApplyBinding(button, ref profile);
            }
            if (hit == 2) { confirmation = Confirmation.Restore; ++Revision; return Command.None; }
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
            if (row.Binding.HasValue)
            {
                selectedBinding = row;
                ++Revision;
                return Command.None;
            }
            if (row.Change == null) return row.Command;
            VrFitProfile updated = row.Change(profile, (hit & 1) == 0 ? -1 : 1);
            if (updated == profile) return Command.None;
            profile = updated;
            return Command.Save;
        }

        private Command ApplyBinding(VrButton button, ref VrFitProfile profile)
        {
            var original = profile.Controls;
            var updated = original.Assign(selectedBinding.Binding.Value, button);
            selectedBinding = null;
            ++Revision;
            if (updated == original) return Command.None;
            profile = profile with { ButtonBindings = updated == VrButtonBindings.Default ? null : updated };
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
                DrawConfirmation(surface, profile, hover, language);
                return surface.Take();
            }

            if (selectedBinding != null)
            {
                surface.Text(ru ? selectedBinding.Ru : selectedBinding.En, new(300, 86, 798, 51), title: true);
                surface.Text(VrText(language, "Choose a controller button", "Выберите кнопку контроллера"),
                    new(306, 152, 768, 42), muted: true);
                for (int i = 0; i < VrButtonBindings.Choices.Length; i++)
                {
                    var option = VrButtonBindings.Choices[i];
                    string label = option == VrButton.Unbound ? VrText(language, "Clear binding", "Убрать назначение") :
                        VrButtonBindings.Name(option, ru);
                    surface.Button(BindingChoice(i), label, hover == 200 + i, center: true,
                        active: profile.Controls.For(selectedBinding.Binding.Value) == option);
                }
                surface.Button(BackBox, VrText(language, "Cancel", "Отмена"), hover == 1, center: true);
                DrawConfirmation(surface, profile, hover, language);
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
                if (row.Binding is VrControl binding)
                {
                    surface.Setting(box);
                    surface.Text(label, new(box.X + 13, box.Y, box.Width - 312, box.Height));
                    surface.Button(new(box.Right - 251, box.Y + 1, 246, box.Height - 2),
                        VrButtonBindings.Name(profile.Controls.For(binding), ru), hover == choice + 1, center: true);
                    continue;
                }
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
                    "Масштаб и глубина резкости — после перезапуска.") : section == Section.Controls
                ? VrText(language, "Select a binding to edit it. Menu and vehicle buttons stay fixed.",
                    "Выберите назначение. Кнопки меню и транспорта постоянны.") : "");
            surface.Button(BackBox, VrText(language, "Back", "Назад"), hover == 1, center: true);
            surface.Button(RestoreBox, section == Section.Controls ? VrText(language, "Reset controls", "Сброс управления") :
                VrText(language, "Restore Defaults", "Сброс настроек"), hover == 2, center: true);
            DrawConfirmation(surface, profile, hover, language);
            return surface.Take();
        }

        private void DrawConfirmation(VrMenuSurface surface, VrFitProfile profile, int hover, VrLanguage language)
        {
            bool ru = language == VrLanguage.Russian;
            string title, body, cancel, accept;
            switch (confirmation)
            {
                case Confirmation.ReplaceBinding:
                    var owner = profile.Controls.BindingFor(pendingButton).Value;
                    string button = VrButtonBindings.Name(pendingButton, ru);
                    string action = VrButtonBindings.ActionName(owner, ru);
                    title = VrText(language, "Button already assigned", "Кнопка уже назначена");
                    body = ru ? $"Кнопка «{button}» используется для действия «{action}». После замены у этого действия не будет кнопки."
                        : $"{button} is assigned to {action}. Reassigning it leaves {action} unbound.";
                    cancel = VrText(language, "Cancel", "Отмена");
                    accept = VrText(language, "Reassign", "Заменить");
                    break;
                case Confirmation.LeaveUnbound:
                    string names = string.Join(", ", VrButtonBindings.Actions.Where(action => profile.Controls.For(action) == VrButton.Unbound)
                        .Select(action => VrButtonBindings.ActionName(action, ru)));
                    title = VrText(language, "Some controls are unbound", "Есть действия без кнопок");
                    body = names;
                    cancel = VrText(language, "Keep editing", "Продолжить настройку");
                    accept = VrText(language, "Leave anyway", "Выйти");
                    break;
                case Confirmation.Restore:
                    title = section == Section.Controls ? VrText(language, "Reset controls?", "Сбросить управление?") :
                        VrText(language, "Restore VR defaults?", "Сбросить настройки VR?");
                    body = section == Section.Controls ? VrText(language, "Restore the default button and stick assignments.",
                        "Восстановить стандартные назначения кнопок и стиков.") :
                        VrText(language, "Your campaign saves will remain available.", "Сохранения кампании останутся доступны.");
                    cancel = VrText(language, "Cancel", "Отмена");
                    accept = VrText(language, "Restore", "Сбросить");
                    break;
                default: return;
            }
            surface.Dialog(title, body, CancelBox, ConfirmBox, cancel, accept, hover == 1, hover == 3);
        }
    }
}
