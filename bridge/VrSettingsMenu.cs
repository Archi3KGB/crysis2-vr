using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;

internal static unsafe partial class Program
{
    private sealed partial class VrSettingsMenu
    {
        public enum Command { None, Back, Recenter, Calibrate, Save, Restore }
        private static readonly string[] AaModes = { "Off", "SMAA", "DLAA", "DLSS Quality", "DLSS Balanced", "DLSS Perf.", "DLSS Ultra Perf." };
        public static string ModeName(int mode) => AaModes[mode];
        private static readonly int[] Presets = { 0, 11, 12, 13 };
        private enum Section { Fit, Movement, Comfort, Aim, Hud, Performance, Controls, Experimental, Guide }
        private enum Confirmation { None, Restore, ReplaceBinding, LeaveUnbound }
        private sealed record Row(string En, string Ru, Func<VrFitProfile, bool, string> Text,
            Func<VrFitProfile, int, VrFitProfile> Change = null, Command Command = Command.None, VrControl? Binding = null);
        private static readonly (string En, string Ru)[] Titles =
        {
            ("Fit & Calibration", "Рост и калибровка"), ("Movement", "Передвижение"), ("View Comfort", "Комфорт"),
            ("Controllers & Aim", "Управление и прицел"), ("HUD & Menus", "Интерфейс"),
            ("Performance", "Производительность"), ("VR Controls", "Управление VR"), ("Experimental", "Экспериментальные функции"), ("How to Play", "Как играть")
        };
        private static readonly string[] EnglishTabs =
            { "Fit", "Movement", "Comfort", "Aim", "HUD & Menus", "Performance", "Controls", "Experimental", "How to Play" };
        private static readonly string[] RussianTabs = { "Калибровка","Передвижение","Комфорт",
            "Контроллеры","Интерфейс","Графика VR","Управление VR","Эксперимент","Как играть" };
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
                new("Weapon aim smoothing", "Сглаживание прицела", (p,r) => p.ControllerSmoothing==0 ? Flag(false,r) :
                    p.ControllerSmoothing==1 ? r ? "Слабое" : "Low" : r ? "Среднее" : "Medium",
                    (p,d) => p with { ControllerSmoothing=Math.Clamp(p.ControllerSmoothing+d,0,2) }),
                new("Controller haptics", "Вибрация контроллеров", (p,r) => p.Haptics==0 ? Flag(false,r) : $"{p.Haptics}%",
                    (p,d) => p with { Haptics=Math.Clamp(p.Haptics+10*d,0,100) }),
            },
            new Row[]
            {
                new("Wrist HUD", "Интерфейс на руке", (p,r) => Flag(p.WristHudEnabled,r), (p,d) => p with { WristHudEnabled = d > 0 }),
                new("Wrist HUD size", "Размер на запястье", (p,r) => $"{p.WristSize}%", (p,d) => p with { WristSize = Math.Clamp(p.WristSize + 5*d,50,160) }),
                new("Wrist HUD opacity", "Яркость интерфейса", (p,r) => $"{p.WristHudOpacity}%", (p,d) => p with { WristHudOpacity = Math.Clamp(p.WristHudOpacity + 5*d,15,100) }),
                new("Menu scale", "Размер меню", (p,r) => $"{p.MenuScale}%", (p,d) => p with { MenuScale = Math.Clamp(p.MenuScale + 5*d,80,130) }),
                new("Menu distance", "Расстояние до меню", (p,r) => $"{p.MenuDistanceCm} {(r ? "см" : "cm")}", (p,d) => p with { MenuDistanceCm = Math.Clamp(p.MenuDistanceCm + 5*d,90,200) }),
                new("Interaction prompts", "Подсказки действий", (p,r) => Flag(p.InteractionPrompts,r), (p,d) => p with { InteractionPrompts = d > 0 })
            },
            new Row[]
            {
                new("Render scale", "Масштаб изображения", (p,r) => $"{p.RenderScalePercent}%", (p,d) => p with { RenderScalePercent = Math.Clamp(p.RenderScalePercent+5*d,70,130) }),
                new("Output per eye", "Вывод на глаз", (p,r) => Environment.GetEnvironmentVariable("C2VR_OUTPUT_SIZE") ??
                    $"{p.RenderSize(false).Width} × {p.RenderSize(false).Height}"),
                new("Scene sharpening", "Резкость изображения", (p,r) => p.SceneSharpening && p.Sharpness > 0 ? $"{p.Sharpness}%" : Flag(false,r),
                    (p,d) => {
                        int level = Math.Clamp((p.SceneSharpening ? p.Sharpness : 0) + 10*d, 0, 100);
                        return p with { SceneSharpening = level > 0, Sharpness = level };
                    }),
                new("Depth of field", "Глубина резкости", (p,r) => Flag(p.DepthOfField,r), (p,d) => p with { DepthOfField = d > 0 }),
                new("Performance preset", "Быстродействие", null, (p,d) => p with { RenderScalePercent = 80, SceneSharpening = true, Sharpness = 100, DepthOfField = false }),
                new("Balanced preset", "Сбалансированный", null, (p,d) => p with { RenderScalePercent = 100, SceneSharpening = true, Sharpness = 100, DepthOfField = false }),
                new("Quality preset", "Качество", null, (p,d) => p with { RenderScalePercent = 115, SceneSharpening = true, Sharpness = 100, DepthOfField = false }),
                new("Frame timing display", "Частота кадров", (p,r) => Flag(p.FrameTiming,r),(p,d)=>p with { FrameTiming=d>0 }),
                new("Anti-aliasing", "Сглаживание", (p,r) => AaModes[p.AntiAliasing],
                    (p,d) => {
                        int mode = Math.Clamp(p.AntiAliasing + d, 0, AaModes.Length - 1);
                        return p with { AntiAliasing = mode, StereoSmaaEnabled = mode == 1 };
                    }),
                new("DLAA / DLSS preset", "Профиль DLAA / DLSS",
                    (p,r) => p.NgxPreset == 0 ? (r ? "Авто" : "Auto") : ((char)('A' + p.NgxPreset - 1)).ToString(),
                    (p,d) => p with { NgxPreset = Presets[Math.Clamp(Array.IndexOf(Presets,p.NgxPreset) + d, 0, Presets.Length - 1)] }),
                new("Tessellation", "Тесселяция", (p,r) => Flag(p.DxTessellation,r), (p,d) => p with { DxTessellation = d > 0 }),
                new("Surface relief (POM)", "Рельеф поверхностей (POM)", (p,r) => Flag(p.PomEnabled,r), (p,d) => p with { PomEnabled = d > 0 }),
                new("Contact shadows (SSDO)", "Контактные тени (SSDO)", (p,r) => Flag(p.SsdoEnabled,r), (p,d) => p with { SsdoEnabled = d > 0 })
            },
            new Row[]
            {
                new("Move / Turn", "Ходьба / поворот", (p,r) => p.RightStickMovement ? r ? "Правый / левый" : "Right / left" :
                    r ? "Левый / правый" : "Left / right", (p,d) => p with { RightStickMovement = d > 0 }),
                new("Fire / Aim, zoom or Nanovision", "Огонь / прицел, зум или нанозрение", (p,r) => r ? "Правый / левый курок" : "Right / left trigger"),
                new("Foregrip / Pick up / Swap / Use", "Цевьё / подбор / смена / действие", (p,r) => r ? "Левый хват" : "Left grip"),
                new("Modules", "Модули", (p,r) => r ? "Левый стик ×2" : "Left stick ×2"),
                new("Reload / Weapon Setup", "Перезарядка / оружие", null, Binding: VrControl.Reload),
                new("Cycle weapons / explosives", "Оружие / взрывчатка", null, Binding: VrControl.Cycle),
                new("Tactical visor", "Визор", null, Binding: VrControl.Visor),
                new("Pause", "Пауза", null, Binding: VrControl.Pause),
                new("Sprint while moving", "Бег на ходу", null, Binding: VrControl.Sprint),
                new("Fire mode / Contextual melee", "Режим огня / контекстный удар", null, Binding: VrControl.FireMode),
                new("Use via keyboard (F)", "Действие через клавишу F", (p,r) => Flag(p.KeyboardUse,r),
                    (p,d) => p with { KeyboardUse = d > 0 })
            },
            new Row[]
            {
                new("Independent hands", "Независимые руки", (p,r) => Flag(p.IndependentHands,r),
                    (p,d) => p with { IndependentHands = d > 0 }),
                new("Pick up and release props", "Взять или отпустить предмет", (p,r) => r ? "Любой рукой" : "Either hand"),
                new("Hold two separate props", "Держать два предмета", (p,r) => r ? "По одному" : "One per hand"),
                new("Pass a prop between hands", "Передать предмет", (p,r) => r ? "В обе стороны" : "Both ways"),
                new("Manual weapons", "Ручная перезарядка", (p,r) => Flag(p.ScarabManualReload,r),
                    (p,d) => p with { ScarabManualReload = d > 0 }),
                new("SCARAB, SCAR, Feline, Grendel", "SCARAB, SCAR, Feline, Grendel", (p,r) => r ? "Проверено" : "Tested"),
                new("CELL SCAR, CELL Feline", "CELL SCAR, CELL Feline", (p,r) => r ? "Проверено" : "Tested"),
                new("M12 Nova, Hammer, AY-69", "M12 Nova, Hammer, AY-69", (p,r) => r ? "Пистолеты" : "Sidearms"),
                new("DSG-1", "DSG-1", (p,r) => r ? "Частично" : "Partial")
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
        public static void CheckGraphics(string folder)
        {
            Directory.CreateDirectory(folder);
            TestFitMenu(folder);
            string file = Path.Combine(folder, "test-graphics.json");
            File.WriteAllText(file, "{\"StereoSmaaEnabled\":true}");
            var fit = VrFitProfile.Load(file);
            var menu = new VrSettingsMenu();
            menu.Select(10 + (int)Section.Performance,ref fit);
            if (fit.IndependentHands || fit.ScarabManualReload) throw new Exception("Legacy defaults");
            (fit with { IndependentHands=true, ScarabManualReload=true }).Save(file);
            if (VrFitProfile.Load(file) is not { IndependentHands:true, ScarabManualReload:true }) throw new Exception("Experimental save");
            if (fit.AntiAliasing != 1 || fit.KeyboardUse) throw new Exception("Profile migration");
            void Change(int row, bool plus)
            {
                var r = plus ? Plus(menu.RowAt(row)) : Minus(menu.RowAt(row));
                int hit = menu.Hit(new Vector2((r.X + r.Width * .5f) / VrMenuSurface.Width, (r.Y + r.Height * .5f) / VrMenuSurface.Height));
                if (hit != 100 + 2 * row + (plus ? 1 : 0) || menu.Select(hit,ref fit) != Command.Save)
                    throw new Exception($"Performance row {row} hit {hit}");
            }
            Change(8,false);
            fit.Save(file);
            if (VrFitProfile.Load(file).AntiAliasing != 0) throw new Exception("Disabled SMAA restored itself");
            for (int i = 1; i <= 6; i++) { Change(8,true); if (fit.AntiAliasing != i) throw new Exception("AA mode order"); }
            for (int i = 11; i <= 13; i++) { Change(9,true); if (fit.NgxPreset != i) throw new Exception("Preset order"); }
            fit = fit with { SceneSharpening = false, Sharpness = 0 };
            Change(2,true);
            for (int row=10;row<=12;row++) Change(row,false);
            fit.Save(file);
            var read = VrFitProfile.Load(file);
            if (read.KeyboardUse || read.AntiAliasing != 6 || read.NgxPreset != 13 || read.DxTessellation || read.PomEnabled ||
                read.SsdoEnabled || !read.SceneSharpening || read.Sharpness != 10) throw new Exception("Graphics settings round trip");
            foreach (var language in new[] { VrLanguage.English, VrLanguage.Russian })
            {
                using var image = menu.Draw(read,0,language,"");
                image.Image.Save(Path.Combine(folder, $"graphics-{language}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            Console.WriteLine("Mode, preset, effects, sharpening, SMAA migration, hit tests and profile round trip passed.");
        }

        public string SectionName => section.ToString().ToLowerInvariant();
        public void Reset()
        {
            fitting=false;origin=null;ghost=null;section=Section.Fit;
            guidePage = 0;
            confirmation = Confirmation.None;
            selectedBinding = null;
            ++Revision;
        }

        private static Rectangle Tab(int i) => new(26, 101 + i * 58, 228, 51);
        private Rectangle RowAt(int i)
        {
            if (section == Section.Experimental) return new(282, 145 + i * 54, 824, 49);
            if (section == Section.Controls) return new(282, 145 + i * 41, 824, 38);
            if (section == Section.Performance)
            {
                const int pitch = 41;
                if (i is >= 4 and <= 6) return new(295 + (i - 4) * 250, 145 + 4 * pitch, 237, 39);
                return new(282, 145 + (i >= 7 ? i - 2 : i) * pitch, 824, 39);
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
            if(fitting)return FitHit(x,y);
            if(section==Section.Experimental && FitButton.Contains(x,y))return 400;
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
            if(fitting){fitting=false;origin=null;ghost=null;}
            else if (ModalOpen) confirmation = Confirmation.None;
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
            if(fitting)return FitChange(hit,ref profile);
            if(hit==400 && section==Section.Experimental && !ModalOpen){fitting=true;currentFit=profile;++Revision;return Command.None;}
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
                    profile = profile with { ButtonBindings = null, RightStickMovement = false, KeyboardUse = false };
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
            if(fitting)return DrawFit(surface,profile,hover,ru,status);
            if(section==Section.Experimental)surface.Button(FitButton,ru?"Настройка браслета":"Forearm fit",hover==400,center:true);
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
                        label = i switch { 4 => VrText(language, "Performance", "Скорость"),
                            5 => VrText(language, "Balanced", "Баланс"), _ => VrText(language, "Quality", "Качество") };
                    bool active = isPreset && profile.RenderScalePercent == preset &&
                        profile.SceneSharpening && profile.Sharpness == 100 && !profile.DepthOfField;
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
            surface.Footer(status.Length > 0 ? status : section == Section.Experimental
                ? VrText(language, "Both options start off. Other models keep their standard animations.",
                    "Обе функции изначально выключены. У остальных моделей стандартная анимация.")
                : section == Section.Performance
                ? VrText(language, "AA changes on resume. Restart for resolution or scene effects.",
                    "Сглаживание меняется при продолжении. Масштаб и эффекты требуют перезапуска.") : section == Section.Controls
                ? hover is 120 or 121
                    ? VrText(language, "If grip fails at doors or switches, try this with Use bound to F.",
                        "Для дверей и выключателей. В игре назначьте действие на F.")
                    : VrText(language, "Select a binding to edit it. Menu and vehicle buttons stay fixed.",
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


