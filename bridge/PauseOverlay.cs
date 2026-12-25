using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO.MemoryMappedFiles;
using System.Numerics;

internal static unsafe partial class Program
{
    private sealed class PauseBridge : IDisposable
    {
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-XR-Pause-v2", 40);
        private readonly MemoryMappedViewAccessor view;
        private bool requested;
        public PauseBridge() => view = map.CreateViewAccessor();
        public int Screen => (int)view.ReadInt64(32);
        public long Handled => view.ReadInt64(24);

        public long Route(NativePauseCommand action, int screen, long now, int virtualKey = 0)
        {
            if (screen is < 1 or > 65535) return 0;
            if (action == NativePauseCommand.BindKey && (screen > 255 || virtualKey is < 1 or > 255)) return 0;
            long token = (now << 24) | ((long)virtualKey << 16) | ((long)screen << 8) | (byte)action;
            view.Write(16, token);
            return token;
        }

        public void ClearRoute() => view.Write(16, 0L);

        public bool Update(bool visible, long now)
        {
            if (visible || requested) view.Write(0, visible ? now : 0L);
            requested = visible;
            long hidden = view.ReadInt64(8);
            return visible && hidden > 0 && hidden <= now && now - hidden <= 250;
        }

        public void Dispose()
        {
            ClearRoute();
            Update(false, 0);
            view.Dispose();
            map.Dispose();
        }
    }

    private enum NativePauseCommand : byte
    {
        Difficulty = 1, Settings = 2, Game = 3, Sound = 4, Graphics = 5, Advanced = 6,
        Brightness = 7, Controls = 8, Stereo = 9, Back = 10, Exit = 11, Apply = 12, ExitConfirmed = 13,
        CancelBinding = 14, EnterTitle = 15, ContinueOffline = 16, QuitGame = 17,
        StartRecruit = 18, StartSoldier = 19, StartVeteran = 20, StartSupersoldier = 21, TitleHome = 22,
        KeepDisplay = 23, RevertDisplay = 24, BindKey = 25, ApplyBrightness = 26
    }

    private sealed class PauseOverlay : IDisposable
    {
        private const int Width = 1140, Height = 720;
        private const float WidthMeters = 0.98f, HeightMeters = WidthMeters * Height / Width;
        private enum Action
        {
            None, Resume, VrSettings, GameSettings, Difficulty, Exit, Quit, Standing, Seated, Recenter,
            Back, Game, Sound, Graphics, Advanced, Brightness, Stereo, Controls, ConfirmExit, CancelExit,
            SmallerCharacter, LargerCharacter, AutomaticCharacter, ToggleFullBody
        }
        private enum Page { Pause, Settings, Options, Detail, ExitConfirm, QuitConfirm, Stock }
        private readonly record struct Control(Action Action, Rectangle Bounds, string English, string Russian);
        private readonly record struct PendingRoute(long Token, long Deadline, int SourceScreen, Page Destination,
            bool WaitForScreen);
        private static readonly Control[] Home =
        {
            new(Action.Resume, new(82, 151, 976, 76), "Resume", "Продолжить"),
            new(Action.Difficulty, new(82, 242, 976, 76), "Change Difficulty", "Изменить сложность"),
            new(Action.GameSettings, new(82, 333, 976, 76), "Game Settings", "Настройки игры"),
            new(Action.VrSettings, new(82, 424, 976, 76), "VR Settings", "Настройки VR"),
            new(Action.Exit, new(82, 515, 976, 76), "Return to Main Menu", "Выйти в главное меню"),
            new(Action.Quit, new(82, 606, 976, 76), "Quit Game", "Выйти из игры")
        };
        private static readonly Control[] GameOptions =
        {
            new(Action.Game, new(82, 150, 474, 94), "Game", "Игра"),
            new(Action.Sound, new(584, 150, 474, 94), "Sound", "Звук"),
            new(Action.Graphics, new(82, 265, 474, 94), "Graphics", "Изображение"),
            new(Action.Advanced, new(584, 265, 474, 94), "Advanced Graphics", "Дополнительно"),
            new(Action.Brightness, new(82, 380, 474, 94), "Brightness", "Яркость"),
            new(Action.Stereo, new(584, 380, 474, 94), "Stereo 3D", "Настройки 3D"),
            new(Action.Controls, new(82, 495, 474, 94), "Controls", "Управление"),
            new(Action.Back, new(584, 495, 474, 94), "Back", "Назад")
        };
        private static readonly Control[] ExitChoices =
        {
            new(Action.CancelExit, new(464, 420, 190, 51), "Keep Playing", "Продолжить игру"),
            new(Action.ConfirmExit, new(669, 420, 201, 51), "Exit", "Выйти")
        };
        private static readonly Control[] Settings =
        {
            new(Action.Standing, new(82, 138, 474, 65), "Standing", "Стоя"),
            new(Action.Seated, new(584, 138, 474, 65), "Seated", "Сидя"),
            new(Action.SmallerCharacter, new(688, 282, 94, 64), "−", "−"),
            new(Action.AutomaticCharacter, new(796, 282, 154, 64), "Auto", "Авто"),
            new(Action.LargerCharacter, new(964, 282, 94, 64), "+", "+"),
            new(Action.Recenter, new(82, 413, 976, 76), "Reset View", "Сбросить вид"),
            new(Action.ToggleFullBody, new(82, 505, 474, 65), "Show full body", "Показывать тело"),
            new(Action.Back, new(82, 605, 214, 65), "Back", "Назад")
        };

        private readonly PauseBridge bridge;
        private readonly PauseDetailFeed detailFeed;
        private readonly PauseDetailPanel detailPanel = new();
        private readonly VrSettingsMenu settingsMenu = new();
        private int settingsHover;
        private (int Revision, VrFitProfile Fit, int Hover, string Status, VrLanguage Language) settingsUploaded;
        private bool frontend;
        public bool NativeTitleSurface { get; private set; }
        private PauseDetailPage detail;
        private MenuConfirmation confirmation;
        private int detailHover, homeScreen, optionsScreen, bindingRevision = -1;
        private (int Revision, int Page, int Hover, string Status, VrLanguage Language, MenuConfirmation Confirmation) detailUploaded;
        private readonly VrQuadTexture panelTexture, cursorTexture, glowTexture;
        private readonly string profilePath;
        private readonly string proofDirectory;
        private readonly HashSet<string> proofs = new();
        private Vector2? proofTarget;
        private long proofPressAt, proofReleaseAt, nextProofInput;
        private VrFitProfile profile;
        private Page page;
        private Pose? anchor;
        private FoldedMenu geometry;
        private (Page Page, int Screen, string Section, bool Confirming)? visualPage;
        private long openedAt, glowMovedAt;
        private Pose? pointerPose;
        private Rectangle? glowTarget;
        private RectangleF glowStart;
        private bool glowTextureReady;
        private float PanelWidth => WidthMeters * profile.MenuScale / 100f;
        private float PanelHeight => HeightMeters * profile.MenuScale / 100f;
        private MenuTriggerLatch trigger;
        private Vector2? pointer;
        private Action hover;
        private string status = "";
        private bool cursorUploaded;
        private long resumeUntil;
        private PendingRoute? pending;
        private long startupTitleRoute;
        private int stockParentScreen;
        private Page returnFromStock;
        private long exitBackAt;
        private long reachUntil, reachStableSince;
        private float reachSample;
        private (Page Page, VrFitProfile Profile, Action Hover, string Status, VrLanguage Language) uploaded;

        public int EyeHeightCm => profile.OffsetCm;
        public VrFitProfile Fit => profile;
        public bool MeasuringReach(long now) => !profile.Seated && now < reachUntil;

        private static float? MeasureReach(Pose head, Pose left, Pose right, float bodyScale)
        {
            Vector3 forward = Vector3.Transform(-Vector3.UnitZ, new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw));
            var across = new Vector3(-forward.Z, 0, forward.X);
            if (!(across.LengthSquared() > 0.5f)) return null;
            across = Vector3.Normalize(across);
            Vector3 front = Vector3.Cross(Vector3.UnitY, across);
            Vector3 l = new(left.X - head.X, left.Y - head.Y, left.Z - head.Z);
            Vector3 r = new(right.X - head.X, right.Y - head.Y, right.Z - head.Z);
            float leftExtent = -Vector3.Dot(l, across), rightExtent = Vector3.Dot(r, across);
            if (leftExtent is < 0.42f or > 1.10f || rightExtent is < 0.42f or > 1.10f ||
                MathF.Abs(leftExtent - rightExtent) > 0.10f ||
                MathF.Abs(Vector3.Dot(l, front)) > 0.24f || MathF.Abs(Vector3.Dot(r, front)) > 0.24f ||
                MathF.Abs(l.Y + 0.30f * bodyScale) > 0.19f || MathF.Abs(r.Y + 0.30f * bodyScale) > 0.19f)
                return null;
            // Remove half the shoulder width and the distance from the grip center to the wrist.
            float wristReach = (leftExtent + rightExtent) * 0.5f - 0.18f * bodyScale - 0.055f;
            return wristReach is >= 0.30f and <= 0.95f ? wristReach : null;
        }

        public void ObserveReach(Pose? head, Pose? left, Pose? right, long now, VrLanguage language)
        {
            if (reachUntil == 0) return;
            if (!MeasuringReach(now))
            {
                reachUntil = 0;
                if (page == Page.Settings)
                    status = profile.ArmReachCm == 0
                        ? VrText(language, "View reset. Arm reach follows character size.", "Вид сброшен. Длина рук зависит от размера персонажа.")
                        : VrText(language, "View reset. Using your saved arm reach.", "Вид сброшен. Используется сохранённая длина рук.");
                return;
            }
            if (head is not Pose h || left is not Pose l || right is not Pose r ||
                MeasureReach(h, l, r, profile.AutomaticCharacterSize / 100f) is not float sample)
            {
                reachStableSince = 0;
                return;
            }
            if (reachStableSince == 0 || MathF.Abs(sample - reachSample) > 0.025f)
            {
                reachSample = sample;
                reachStableSince = now;
                return;
            }
            if (now - reachStableSince < 350) return;
            reachUntil = 0;
            if (Save(profile with { ArmReachCm = (int)MathF.Round(100 * sample) }, language))
                status = VrText(language, "View and arm reach calibrated.", "Вид и длина рук откалиброваны.");
        }

        public PauseOverlay(nint instance, nint session, nint context, string profilePath)
        {
            this.profilePath = profilePath;
            string[] args=Environment.GetCommandLineArgs();
            int proof=Array.IndexOf(args,"--menu-proof");
            if(proof>=0 && proof+1<args.Length) proofDirectory=Directory.CreateDirectory(args[proof+1]).FullName;
            profile = VrFitProfile.Load(profilePath);
            panelTexture = new VrQuadTexture(instance, session, context, Width, Height);
            try
            {
                cursorTexture = new VrQuadTexture(instance, session, context, 64, 64);
                glowTexture = new VrQuadTexture(instance, session, context, VrMenuSurface.GlowWidth, VrMenuSurface.GlowHeight);
                bridge = new PauseBridge();
                detailFeed = new PauseDetailFeed(Path.Combine(Path.GetDirectoryName(profilePath)!, "pause_details.txt"));
            }
            catch
            {
                cursorTexture?.Dispose();
                glowTexture?.Dispose();
                panelTexture.Dispose();
                throw;
            }
            Console.WriteLine($"VR fit loaded: {(profile.Seated ? "seated" : "standing")}, eye offset {profile.OffsetCm:+0;-0;0} cm.");
        }

        public bool Begin(bool stockPauseOpen, bool focused, bool sceneReady, Pose? head, long now, VrLanguage language, bool atTitle = false)
        {
            NativeTitleSurface=false;
            if ((!stockPauseOpen || !focused || !sceneReady || !atTitle) && startupTitleRoute != 0 &&
                pending?.Token == startupTitleRoute && bridge.Handled != startupTitleRoute)
                startupTitleRoute = 0;
            if (!stockPauseOpen || atTitle != frontend)
            {
                page = atTitle ? Page.Detail : Page.Pause;
                anchor = null;
                resumeUntil = exitBackAt = 0;
                stockParentScreen = homeScreen = optionsScreen = 0;
                ResetRouting();
                trigger = default;
                confirmation = null;
            }
            frontend = atTitle;
            if (!stockPauseOpen || !focused || !sceneReady)
            {
                ResetRouting();
                trigger = default;
                pointer = null;
                pointerPose = null;
                visualPage = null;
                return bridge.Update(false, now);
            }

            detailFeed.Poll(now);
            if (homeScreen == 0 && page == Page.Pause) homeScreen = bridge.Screen;
            if (pending is PendingRoute next)
            {
                int screen = bridge.Screen;
                if (bridge.Handled == next.Token &&
                    (!next.WaitForScreen || (screen > 0 && screen != next.SourceScreen)))
                {
                    if (next.Destination == Page.Stock)
                    {
                        stockParentScreen = next.WaitForScreen ? next.SourceScreen : 0;
                        returnFromStock = page;
                    }
                    page = next.Destination;
                    if (page == Page.Options) optionsScreen = screen;
                    hover = Action.None;
                    ResetRouting();
                }
                else if (now >= next.Deadline)
                {
                    ResetRouting();
                    status = VrText(language, "The game menu did not open.", "Не удалось открыть меню игры.");
                }
            }
            if (page == Page.Stock)
            {
                bool returned = stockParentScreen > 0 && bridge.Screen == stockParentScreen;
                bool exitDismissed = exitBackAt > 0 && now >= exitBackAt;
                if (!returned && !exitDismissed)
                {
                    trigger = default;
                    pointer = null;
                    pointerPose = null;
                    visualPage = null;
                    return bridge.Update(false, now);
                }
                page = returnFromStock;
                stockParentScreen = 0;
                exitBackAt = 0;
                trigger = default;
            }

            if (page == Page.Detail)
            {
                int screen = bridge.Screen;
                if (!frontend && screen != 0 && screen == homeScreen) page = Page.Pause;
                if (!frontend && screen != 0 && screen == optionsScreen) page = Page.Options;
                detail = detailFeed.Latest?.Screen == screen ? detailFeed.Latest : null;
                if (confirmation is MenuConfirmation c && c.Cancel==0 && (c.Screen != screen || c.Revision != detail?.Revision))
                    confirmation = null;
                if (detailFeed.DisplayDeadline>now && detailFeed.DisplayDeadline-now<=15000 && pending==null)
                {
                    long seconds=(detailFeed.DisplayDeadline-now+999)/1000;
                    confirmation=new(screen,detail?.Revision??0,NativePauseCommand.KeepDisplay,
                        VrText(language,"Keep display settings?","Сохранить параметры экрана?"),
                        VrText(language,$"The previous settings return in {seconds} s.",$"Возврат прежних параметров через {seconds} с."),
                        VrText(language,"Keep","Сохранить"),NativePauseCommand.RevertDisplay);
                }
                else if (confirmation?.Cancel==NativePauseCommand.RevertDisplay && detailFeed.DisplayDeadline<=now)
                    confirmation=null;
                if (bindingRevision >= 0 && detail?.Revision != bindingRevision)
                {
                    bindingRevision = -1;
                    status = "";
                }
                detailPanel.Update(detail);
                if (frontend && startupTitleRoute == 0 && pending == null &&
                    confirmation == null && detail is { Splash: true, Capturing: false, NativeDialog: false })
                {
                    Route(NativePauseCommand.EnterTitle, Page.Detail, now, language);
                    startupTitleRoute = pending?.Token ?? 0;
                }
                if (frontend && confirmation == null && detail?.UsesNativeTitleSurface == true)
                {
                    NativeTitleSurface = true;
                    trigger = default;
                    pointer = null;
                    pointerPose = null;
                    visualPage = null;
                    return bridge.Update(false, now);
                }
            }
            if (anchor == null && head is Pose pose && PlaceLevelPanel(pose, profile.MenuDistanceCm / 100f, -0.03f, out Pose placed, out _))
                anchor = placed;
            if (anchor is Pose origin)
            {
                bool modal = confirmation != null || page is Page.ExitConfirm or Page.QuitConfirm ||
                    page == Page.Settings && settingsMenu.ModalOpen;
                var view = (page, page == Page.Detail ? detail?.Screen ?? 0 : 0,
                    page == Page.Settings ? settingsMenu.SectionName : "",
                    modal);
                if (visualPage != view)
                {
                    visualPage = view;
                    openedAt = now;
                    glowTarget = null;
                    // The previous texture may still be current when only the pose changes.
                    detailUploaded = default;
                    settingsUploaded = default;
                    uploaded = default;
                }
                int fold = page == Page.Settings || page == Page.Detail && frontend ? 264 : 570;
                geometry = FoldedMenu.Create(origin, fold, PanelWidth, PanelHeight, now - openedAt, flat: modal, single: singleMenu);
            }
            return bridge.Update(anchor.HasValue && bridge.Screen > 0, now);
        }

        public bool ResumeRequested(long now) => now < resumeUntil;

        public void BackPressed(long now, VrLanguage language)
        {
            if (pending.HasValue) return;
            if (confirmation is MenuConfirmation active)
            {
                confirmation=null;
                if (active.Cancel!=0) Route(active.Cancel,Page.Detail,now,language);
                return;
            }
            switch (page)
            {
                case Page.Stock when stockParentScreen == 0: exitBackAt = now + 280; break;
                case Page.Options: Route(NativePauseCommand.Back, Page.Pause, now, language); break;
                case Page.Detail when detail?.Capturing == true:
                    Route(NativePauseCommand.CancelBinding, Page.Detail, now, language);
                    break;
                case Page.Detail when detail?.Splash != true:
                    Route(NativePauseCommand.Back, Page.Detail, now, language);
                    break;
                case Page.Settings:
                    if (settingsMenu.Back(profile) == VrSettingsMenu.Command.Back) CloseVrSettings();
                    break;
                case Page.ExitConfirm: case Page.QuitConfirm: page = Page.Pause; status = ""; break;
                case Page.Pause: resumeUntil = now + 100; break;
            }
        }

        private void Route(NativePauseCommand action, Page destination, long now, VrLanguage language, int virtualKey = 0)
        {
            int screen = bridge.Screen;
            long token = bridge.Route(action, screen, now, virtualKey);
            if (token == 0)
            {
                status = VrText(language, "Game menu is unavailable.", "Меню игры недоступно.");
                return;
            }
            status = "";
            bool waitForScreen = action is not (NativePauseCommand.Exit or NativePauseCommand.ExitConfirmed or
                NativePauseCommand.Apply or NativePauseCommand.CancelBinding or NativePauseCommand.EnterTitle or
                NativePauseCommand.TitleHome or NativePauseCommand.QuitGame or NativePauseCommand.KeepDisplay or
                NativePauseCommand.RevertDisplay or NativePauseCommand.BindKey) && (byte)action < 32;
            pending = new PendingRoute(token, now + 950, screen, destination, waitForScreen);
        }

        private void ResetRouting()
        {
            if (pending == null) return;
            bridge.ClearRoute();
            pending = null;
        }

        public void Point(Pose? aim, ButtonState action, Pose? head, float floorEyeMeters, GameProjection projection, long now, VrLanguage language)
        {
            var hit = aim is Pose hand && anchor.HasValue ? geometry.Hit(hand) : null;
            pointer = hit?.Point;
            pointerPose = hit?.Cursor;
            bool pressed = trigger.TryPress(aim.HasValue && action.Active != 0, action.Pressed != 0);
            if (page == Page.Settings)
            {
                settingsHover = settingsMenu.Hit(pointer);
                if(settingsMenu.DragFit(pointer,pressed,action.Active!=0 && action.Pressed!=0,now,out var fitted)){
                    if(fitted!=null && fitted!=profile) ApplyMenuEdit(fitted,language);
                    return;
                }
                if (!pressed) return;
                VrFitProfile updated = profile;
                var command = settingsMenu.Select(settingsHover, ref updated);
                if (command == VrSettingsMenu.Command.Back) CloseVrSettings();
                if (command is VrSettingsMenu.Command.Save or VrSettingsMenu.Command.Restore)
                {
                    ApplyMenuEdit(updated,language);
                }
                if (command is VrSettingsMenu.Command.Recenter or VrSettingsMenu.Command.Calibrate)
                    Recenter(head, floorEyeMeters, projection, now, language, command == VrSettingsMenu.Command.Calibrate);
                return;
            }
            if (page == Page.Detail)
            {
                detailHover = detailPanel.Hit(detail, pointer, frontend, confirmation);
                if (pending == null && pressed)
                {
                    if (confirmation is MenuConfirmation dialog)
                    {
                        if (detailHover == PauseDetailPanel.CancelConfirmation)
                        {
                            confirmation=null;
                            if (dialog.Cancel!=0) Route(dialog.Cancel,Page.Detail,now,language);
                        }
                        if (detailHover == PauseDetailPanel.AcceptConfirmation)
                        {
                            confirmation=null;
                            Route(dialog.Action,Page.Detail,now,language);
                        }
                        return;
                    }
                    int command = detailPanel.Select(detailHover);
                    if (command == PauseDetailPanel.VrSettings) { OpenVrSettings(); return; }
                    if (command>=PauseDetailPanel.VirtualKeyOffset && detail?.Capturing==true)
                    {
                        Route(NativePauseCommand.BindKey, Page.Detail, now, language,
                            command - PauseDetailPanel.VirtualKeyOffset);
                        return;
                    }
                    if (command > 0)
                    {
                        confirmation=ConfirmDetailAction(detail,command,frontend,language);
                        if (confirmation!=null) return;
                        Route((NativePauseCommand)command, Page.Detail, now, language);
                        if (command >= 32 && detail?.Rows.Any(row => row.Type == PauseRowType.Binding) == true)
                        {
                            bindingRevision = detail.Revision;
                            status = VrText(language,"Choose a key.","Выберите клавишу.");
                        }
                    }
                }
                return;
            }
            hover = pointer is Vector2 point ? HitTest(page, point) : Action.None;
            if (pending == null && pressed)
            {
                switch (hover)
                {
                    case Action.Resume: resumeUntil = now + 100; break;
                    case Action.VrSettings: OpenVrSettings(); break;
                    case Action.Back:
                        if (page == Page.Options) Route(NativePauseCommand.Back, Page.Pause, now, language);
                        else { page = Page.Pause; status = ""; hover = Action.None; }
                        break;
                    case Action.Difficulty: Route(NativePauseCommand.Difficulty, Page.Detail, now, language); break;
                    case Action.GameSettings: Route(NativePauseCommand.Settings, Page.Options, now, language); break;
                    case Action.Exit: page = Page.ExitConfirm; hover = Action.None; status = ""; break;
                    case Action.Quit: page = Page.QuitConfirm; hover = Action.None; status = ""; break;
                    case Action.CancelExit: page = Page.Pause; hover = Action.None; break;
                    case Action.ConfirmExit:
                        if (page == Page.QuitConfirm) Route(NativePauseCommand.QuitGame, Page.QuitConfirm, now, language);
                        else Route(NativePauseCommand.ExitConfirmed, Page.Detail, now, language);
                        break;
                    case Action.Game: Route(NativePauseCommand.Game, Page.Detail, now, language); break;
                    case Action.Sound: Route(NativePauseCommand.Sound, Page.Detail, now, language); break;
                    case Action.Graphics: Route(NativePauseCommand.Graphics, Page.Detail, now, language); break;
                    case Action.Advanced: Route(NativePauseCommand.Advanced, Page.Detail, now, language); break;
                    case Action.Brightness: Route(NativePauseCommand.Brightness, Page.Detail, now, language); break;
                    case Action.Stereo: Route(NativePauseCommand.Stereo, Page.Detail, now, language); break;
                    case Action.Controls: Route(NativePauseCommand.Controls, Page.Detail, now, language); break;
                    case Action.Standing: Save(profile with { Seated = false }, language); break;
                    case Action.Seated: Save(profile with { Seated = true }, language); break;
                    case Action.SmallerCharacter: Save(profile.AdjustCharacterSize(-1), language); break;
                    case Action.LargerCharacter: Save(profile.AdjustCharacterSize(1), language); break;
                    case Action.AutomaticCharacter: Save(profile with { CharacterSizeTrim = 0 }, language); break;
                    case Action.ToggleFullBody: Save(profile with { ShowFullBody = !profile.ShowFullBody }, language); break;
                    case Action.Recenter:
                        Recenter(head, floorEyeMeters, projection, now, language, calibrate: true);
                        break;
                }
            }
        }

        private static MenuConfirmation ConfirmDetailAction(PauseDetailPage detail, int command, bool frontend, VrLanguage language)
        {
            if (detail == null) return null;
            int index=(command-32)/3;
            if (!frontend || command<32 || (command-32)%3!=0 || index>=detail.Rows.Length) return null;
            var row=detail.Rows[index];
            if (row.Id=="exit")
                return new(detail.Screen,detail.Revision,NativePauseCommand.QuitGame,
                    VrText(language,"Quit Crysis 2 VR?","Выйти из Crysis 2 VR?"),
                    VrText(language,"You can continue from your last saved checkpoint.","Можно продолжить с последней контрольной точки."),
                    VrText(language,"Quit Game","Выйти"));
            if (row.Id=="select_difficulty")
            {
                NativePauseCommand action=row.Parameter switch
                {
                    "easy"=>NativePauseCommand.StartRecruit, "medium"=>NativePauseCommand.StartSoldier,
                    "hard"=>NativePauseCommand.StartVeteran, "delta"=>NativePauseCommand.StartSupersoldier, _=>0
                };
                if (action!=0)
                    return new(detail.Screen,detail.Revision,action,
                        VrText(language,"Start this mission?","Начать эту миссию?"),
                        VrText(language,"This can replace your active checkpoint. ","Текущая контрольная точка может быть заменена. ")+
                            PauseMenuText(row.Label,language),
                        VrText(language,"Start","Начать"));
            }
            if (row.Id is "load_savegame" or "vr_load_checkpoint")
                return new(detail.Screen,detail.Revision,(NativePauseCommand)command,
                    VrText(language,"Load this checkpoint?","Загрузить эту точку?"),
                    PauseMenuText(row.Label,language),VrText(language,"Load","Загрузить"));
            return null;
        }

        private void OpenVrSettings()
        {
            page = Page.Settings;
            settingsMenu.Reset();
            status = "";
            hover = Action.None;
        }

        private void CloseVrSettings()
        {
            page = frontend ? Page.Detail : Page.Pause;
            status = "";
        }

        private void Recenter(Pose? head, float floorEyeMeters, GameProjection projection, long now, VrLanguage language, bool calibrate)
        {
            if (head is not Pose pose || !projection.Recenter(pose)) return;
            if (!calibrate || profile.Seated)
            {
                status = VrText(language,"View recentered.","Вид выровнен.");
                return;
            }
            if (floorEyeMeters is < 0.85f or > 2.35f || !float.IsFinite(floorEyeMeters))
            {
                status = VrText(language,"View centered. Floor height unavailable.","Вид выровнен. Высота пола недоступна.");
                return;
            }
            if (!Save(profile.ResetView(floorEyeMeters), language)) return;
            reachStableSince = 0;
            reachUntil = now + 9000;
            status = VrText(language,"Hold both arms straight out at shoulder height.","Вытяните обе руки в стороны на уровне плеч.");
        }

        public bool AaDirty { get; set; }
        public void AaOffline(VrLanguage language) =>
            status=VrText(language,"AA saved. Restart the game to apply it.","Сглаживание сохранено. Перезапустите игру.");
        public void AaStartupFallback(int mode,int hint)
        {
            // Reflect the active session without rewriting preferences at launch.
            Console.WriteLine($"AA startup fallback {profile.AntiAliasing} -> {mode}");
            profile=profile with { AntiAliasing=mode, StereoSmaaEnabled=mode==1,
                NgxPreset=mode<2?profile.NgxPreset:hint };
        }
        public void AaResult(int mode,int hint,int error,VrLanguage language)
        {
            bool applied=error==0 && profile.AntiAliasing==mode && (mode<2 || profile.NgxPreset==hint);
            string name=VrSettingsMenu.ModeName(mode);
            Console.WriteLine($"Live AA result mode={mode} hint={hint} error={error} applied={applied}");
            if(!applied && !Save(profile with { AntiAliasing=mode, StereoSmaaEnabled=mode==1,
                NgxPreset=mode<2?profile.NgxPreset:hint },language))return;
            status=applied ? VrText(language,$"Active AA: {name}",$"Сглаживание: {name}") :
                VrText(language,$"Change unavailable. Active AA: {name}",$"Не удалось применить. Сглаживание: {name}");
        }
        private void ApplyMenuEdit(VrFitProfile updated,VrLanguage language)
        {
            bool aa=updated.AntiAliasing!=profile.AntiAliasing || updated.NgxPreset!=profile.NgxPreset;
            bool distance=updated.MenuDistanceCm!=profile.MenuDistanceCm;
            bool restart=updated.RenderScalePercent!=profile.RenderScalePercent || updated.DepthOfField!=profile.DepthOfField ||
                updated.DxTessellation!=profile.DxTessellation || updated.SsdoEnabled!=profile.SsdoEnabled ||
                updated.PomEnabled!=profile.PomEnabled;
            if(!Save(updated,language))return;
            if(distance){anchor=null;visualPage=null;}
            if(restart)status=VrText(language,"Saved. Restart to apply scene or resolution changes.","Сохранено. Перезапустите игру для смены эффектов или масштаба.");
            if(aa){
                AaDirty=true;
                status=VrText(language,"AA queued. Resume play to finish switching.","Сглаживание меняется. Продолжите игру.");
            }
        }
        private bool Save(VrFitProfile updated, VrLanguage language)
        {
            try
            {
                updated.Save(profilePath);
                profile = updated;
                status = VrText(language, "Saved.", "Сохранено.");
                Console.WriteLine($"VR fit saved: {(profile.Seated ? "seated" : "standing")}, eye offset {profile.OffsetCm:+0;-0;0} cm, character {profile.CharacterSize}%, arm reach {profile.ArmReachCm} cm.");
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status = VrText(language, "Could not save VR settings.", "Не удалось сохранить настройки VR.");
                Console.Error.WriteLine($"{status} {error.Message}");
                return false;
            }
        }

        public int Prepare(nint space, Quad* layers, long now, VrLanguage language)
        {
            if (page == Page.Stock || !anchor.HasValue) return 0;
            if (page == Page.Detail)
            {
                var appearance = (detail?.Revision ?? 0, detailPanel.PageNumber, detailHover, status, language, confirmation);
                if (detailUploaded != appearance || uploaded != default)
                {
                    using var art = detailPanel.Draw(detail, detailHover, language, status, frontend, confirmation);
                    Upload(art, now);
                    SaveProof(art,$"{(frontend?"title":"pause")}-{detail?.Screen??0}"+
                        (confirmation!=null?"-confirmation":detail?.Capturing==true?"-key-capture":""));
                    detailUploaded = appearance;
                    uploaded = default;
                }
            }
            else if (page == Page.Settings)
            {
                var appearance = (settingsMenu.Revision, profile, settingsHover, status, language);
                if (settingsUploaded != appearance)
                {
                    using var art = settingsMenu.Draw(profile, settingsHover, language, status);
                    Upload(art, now);
                    SaveProof(art,$"vr-settings-{settingsMenu.SectionName}");
                    settingsUploaded = appearance;
                }
                uploaded = default;
                detailUploaded = default;
            }
            else
            {
                var appearance = (page, profile, hover, status, language);
                if (uploaded != appearance)
                {
                    using var art = Draw(page, profile, hover, status, language);
                    Upload(art, now);
                    SaveProof(art,page.ToString().ToLowerInvariant());
                    uploaded = appearance;
                }
            }
            if (page != Page.Settings) settingsUploaded = default;
            int count = 0;
            if (geometry.Single)
            {
                if (baseArt == null) return 0;
                UpdateSingle(now);
                layers[0] = geometry.Left.Place(space, panelTexture);
                return 1;
            }
            layers[count++] = geometry.Left.Place(space, panelTexture);
            layers[count++] = geometry.Right.Place(space, panelTexture);
            if (glowTarget.HasValue)
            {
                if (!glowTextureReady)
                {
                    using var glow = VrMenuSurface.GlowTexture();
                    glowTexture.Upload(glow);
                    glowTextureReady = true;
                }
                RectangleF area = GlowAt(now);
                if (geometry.Left.PlaceGlow(space, glowTexture, area, out Quad left)) layers[count++] = left;
                if (geometry.Right.PlaceGlow(space, glowTexture, area, out Quad right)) layers[count++] = right;
            }
            if (pointerPose is Pose marker)
                layers[count++] = PlacePointer(space, marker, 0.024f);
            return count;
        }

        public Quad PrepareNativePointer(nint space, Quad panel, Vector2 hit)
            => PlacePointer(space, NativeMenuPointer.CursorPose(panel, hit), 0.036f);

        private Quad PlacePointer(nint space, Pose marker, float size)
        {
            if (!cursorUploaded)
            {
                using var art = DrawVrPointer();
                cursorTexture.Upload(art);
                cursorUploaded = true;
            }
            return cursorTexture.Place(space, marker, size, size);
        }

        private RectangleF GlowAt(long now)
        {
            if (glowTarget is not Rectangle next) return RectangleF.Empty;
            var last = glowStart;
            float remaining = 1 - Math.Clamp((now - glowMovedAt) / 150f, 0, 1);
            float blend = remaining * remaining * remaining;
            return new(next.X + (last.X - next.X) * blend, next.Y + (last.Y - next.Y) * blend,
                next.Width + (last.Width - next.Width) * blend, next.Height + (last.Height - next.Height) * blend);
        }

        public int ProbeMenu(nint local, Quad* layers, Pose origin, int frame)
        {
            anchor = origin;
            page = Page.Pause;
            geometry = FoldedMenu.Create(origin, 570, PanelWidth, PanelHeight, frame * 14, single: singleMenu);
            var target = new Vector2((240 + 30 * frame) / (float)Width, 190f / Height);
            var hit = geometry.Hit(geometry.AimAt(target));
            if (hit == null || Vector2.Distance(hit.Value.Point, target) > 0.0003f)
                throw new InvalidOperationException("Controller target mismatch.");
            pointer = hit.Value.Point;
            pointerPose = hit.Value.Cursor;
            hover = HitTest(page, hit.Value.Point);
            int count = Prepare(local, layers, Environment.TickCount64, VrLanguage.English);
            if (hover != Action.Resume || count != (singleMenu ? 1 : 5))
                throw new InvalidOperationException($"Unexpected menu selection or quad count {count}.");
            return count;
        }

        private Bitmap baseArt, composite, markerArt;
        private (Rectangle Glow, Rectangle Marker)? previousArt;

        private void UpdateSingle(long now)
        {
            Rectangle glow = Rectangle.Round(GlowAt(now));
            Rectangle marker = Rectangle.Empty;
            if (pointer is Vector2 uv)
            {
                float w = 0.024f * Width / geometry.Left.Width;
                float h = 0.024f * Height / geometry.Left.Height;
                marker = Rectangle.Round(new RectangleF(uv.X * Width - w / 2, uv.Y * Height - h / 2, w, h));
            }
            if (previousArt == (glow, marker)) return;
            composite ??= new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            ComposeSingleArtwork(composite, baseArt, glow, marker,
                marker.IsEmpty ? null : (markerArt ??= DrawVrPointer()));
            panelTexture.Upload(composite);
            previousArt = (glow, marker);
        }

        // Shared by the real Pimax single-quad path and the offline regression test.
        public static void ComposeSingleArtwork(Bitmap destination, Bitmap source,
            Rectangle glow, Rectangle marker, Bitmap cursor)
        {
            if (destination.Width != Width || destination.Height != Height ||
                source.Width != destination.Width || source.Height != destination.Height)
                throw new InvalidOperationException("UI HD single-quad raster mismatch.");
            using var g = Graphics.FromImage(destination);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.DrawImageUnscaled(source, 0, 0);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;

            if (glow.Width > 0 && glow.Height > 0) VrMenuSurface.DrawGlow(g, glow);
            if (!marker.IsEmpty && cursor != null) g.DrawImage(cursor, marker);
        }

        private void Upload(MenuArtwork art, long now)
        {
            if (geometry.Single)
            {
                baseArt?.Dispose();
                baseArt = (Bitmap)art.Image.Clone();
                previousArt = null;
            }
            else panelTexture.Upload(art.Image);

            if (art.Highlight == glowTarget) return;
            glowStart = glowTarget.HasValue ? GlowAt(now) : art.Highlight.GetValueOrDefault();
            glowTarget = art.Highlight;
            glowMovedAt = now;
        }

        private void SaveProof(MenuArtwork art,string label)
        {
            if(proofDirectory==null || proofs.Count>=48 || !proofs.Add(label)) return;
            try { art.Save(Path.Combine(proofDirectory,label+".png"),ImageFormat.Png); }
            catch(IOException error) { Console.WriteLine($"Menu screenshot could not be saved. {error.Message}"); }
        }

        public bool ReplayProofInput(long now,out Pose? aim,out ButtonState button)
        {
            aim=null;
            button=default;
            if(proofDirectory==null || !anchor.HasValue) return false;
            if(now>=nextProofInput)
            {
                nextProofInput=now+45;
                string file=Path.Combine(proofDirectory,"point.txt");
                try
                {
                    if(File.Exists(file))
                    {
                        string[] words=File.ReadAllText(file).Split(' ',StringSplitOptions.RemoveEmptyEntries);
                        File.Delete(file);
                        if(words.Length==2 && int.TryParse(words[0],out int x) && int.TryParse(words[1],out int y) &&
                            x>=0 && x<Width && y>=0 && y<Height)
                        {
                            proofTarget=new Vector2((float)x/Width,(float)y/Height);
                            proofPressAt=now+70;
                            proofReleaseAt=now+220;
                        }
                    }
                }
                catch(IOException) { }
            }
            if(proofTarget is not Vector2 target) return false;
            if(now>=proofReleaseAt)
            {
                proofTarget=null;
                return true;
            }
            aim = geometry.AimAt(target);
            button=new ButtonState { Active=1,Pressed=now>=proofPressAt?1u:0u };
            return true;
        }

        public static int CheckCandidate(string directory)
        {
            Directory.CreateDirectory(directory);
            var settings = new VrSettingsMenu();
            VrFitProfile fit = new();
            static Vector2 At(int x,int y)=>new(x/(float)Width,y/(float)Height);
            var head = new Pose { Y = 1.58f, Qy = MathF.Sin(0.24f), Qw = MathF.Cos(0.24f) };
            if (!PlaceLevelPanel(head, 1.48f, -0.03f, out Pose panel, out _))
                throw new InvalidOperationException("Could not position the styled menu.");
            foreach (int fold in new[] { 264, 570 })
            {
                foreach (long time in new long[] { 0, 75, 125, 250 })
                {
                    var geometry = FoldedMenu.Create(panel, fold, WidthMeters, HeightMeters, time);
                    foreach (Vector2 target in new[] { At(128, 125), At(fold - 2, 350), At(fold + 2, 350),
                        At(420, 175), At(770, 445), At(1080, 175) })
                    {
                        var hit = geometry.Hit(geometry.AimAt(target));
                        if (hit == null || Vector2.Distance(hit.Value.Point, target) > 0.0003f)
                            throw new InvalidOperationException($"Pointer missed a styled menu target at {target}, {time} ms.");
                    }
                }
            }
            for (int tab = 0; tab < 9; ++tab)
            {
                int hit=settings.Hit(At(128,125+58*tab));
                if(hit!=10+tab) throw new InvalidOperationException($"Cannot point at VR settings tab {tab}.");
                settings.Select(hit,ref fit);
                foreach (VrLanguage language in Enum.GetValues<VrLanguage>())
                {
                    using var preview=settings.Draw(fit,hit,language,"");
                    preview.Save(Path.Combine(directory,$"{settings.SectionName}-{language}.png"),ImageFormat.Png);
                }
            }
            int guidePages = 1;
            var nextGuide = At(950, 670);
            var previousGuide = At(715, 670);
            while (settings.Hit(nextGuide) != 0)
            {
                if (guidePages >= 5) throw new InvalidOperationException("Guide navigation failed to reach the last page.");
                settings.Select(settings.Hit(nextGuide), ref fit);
                ++guidePages;
                foreach (VrLanguage language in Enum.GetValues<VrLanguage>())
                {
                    using var preview = settings.Draw(fit, 0, language, "");
                    preview.Save(Path.Combine(directory, $"guide-{guidePages}-{language}.png"), ImageFormat.Png);
                }
            }
            if (guidePages != 5 || settings.Hit(previousGuide) == 0)
                throw new InvalidOperationException("Guide navigation did not cover all five topics.");
            settings.Select(settings.Hit(previousGuide), ref fit);
            if (settings.Hit(nextGuide) == 0) throw new InvalidOperationException("Guide Previous did not go back a page.");
            settings.Select(settings.Hit(At(128, 125 + 58 * 4)), ref fit);
            settings.Select(settings.Hit(At(128,125+58*7)),ref fit);
            if (fit.IndependentHands || fit.ScarabManualReload) throw new Exception("Experimental defaults");
            void ToggleTest(int row, bool enable)
            {
                int hit = settings.Hit(At(enable ? 1077 : 831, 169+57*row));
                if (settings.Select(hit,ref fit)!=VrSettingsMenu.Command.Save) throw new Exception("Experimental switch");
            }
            ToggleTest(0,true);
            if (!fit.IndependentHands || fit.ScarabManualReload) throw new Exception("Hands switch");
            ToggleTest(4,true);
            if (!fit.IndependentHands || !fit.ScarabManualReload) throw new Exception("Independent flags");
            ToggleTest(0,false);
            if (fit.IndependentHands || !fit.ScarabManualReload) throw new Exception("Hands reset");
            ToggleTest(4,false);
            if (fit.IndependentHands || fit.ScarabManualReload) throw new Exception("Experimental reset");
            settings.Select(settings.Hit(At(128,125+58*5)),ref fit);
            settings.Select(settings.Hit(At(928, 327)), ref fit);
            if (fit.RenderScalePercent != 115) throw new InvalidOperationException("The Quality badge did not select its preset.");
            settings.Select(settings.Hit(At(660, 327)), ref fit);
            if (fit.RenderScalePercent != 100) throw new InvalidOperationException("The Balanced badge did not select its preset.");
            settings.Select(settings.Hit(At(1080,175)),ref fit);
            if(fit.RenderScalePercent!=105) throw new InvalidOperationException("Render scale did not accept the plus control.");
            settings.Select(settings.Hit(At(1000,670)),ref fit);
            if(settings.Hit(At(1080,175))!=0 || settings.Select(settings.Hit(At(560,445)),ref fit)!=VrSettingsMenu.Command.None ||
                fit.RenderScalePercent!=105) throw new InvalidOperationException("Restore confirmation did not block or cancel.");
            settings.Select(settings.Hit(At(1000,670)),ref fit);
            if(settings.Select(settings.Hit(At(770,445)),ref fit)!=VrSettingsMenu.Command.Restore || fit!=new VrFitProfile())
                throw new InvalidOperationException("Restore confirmation did not reset preferences.");
            settings.Select(settings.Hit(At(128, 473)), ref fit);
            if (fit.KeyboardUse ||
                settings.Select(settings.Hit(At(1077, 573)), ref fit) != VrSettingsMenu.Command.Save || !fit.KeyboardUse ||
                settings.Select(settings.Hit(At(831, 573)), ref fit) != VrSettingsMenu.Command.Save || fit.KeyboardUse)
                throw new InvalidOperationException("Keyboard Use must default off and respond to both controls.");
            settings.Select(settings.Hit(At(1077, 573)), ref fit);
            settings.Select(settings.Hit(At(660, 492)), ref fit);
            int chooseB = settings.Hit(At(900, 230));
            if (chooseB == 0) throw new InvalidOperationException("Sprint row did not open the button picker.");
            using (var preview = settings.Draw(fit, chooseB, VrLanguage.English, ""))
                preview.Save(Path.Combine(directory, "rebind-picker.png"), ImageFormat.Png);
            if (settings.Select(chooseB, ref fit) != VrSettingsMenu.Command.None || !settings.ModalOpen ||
                fit.Controls != VrButtonBindings.Default)
                throw new InvalidOperationException("An occupied button must ask before changing either action.");
            using (var preview = settings.Draw(fit, 0, VrLanguage.English, ""))
                preview.Save(Path.Combine(directory, "rebind-conflict.png"), ImageFormat.Png);
            settings.Select(settings.Hit(At(560, 445)), ref fit);
            if (settings.ModalOpen || fit.Controls != VrButtonBindings.Default || settings.Hit(At(900, 230)) != chooseB)
                throw new InvalidOperationException("Cancel must leave both controls assigned and return to the picker.");
            settings.Select(chooseB, ref fit);
            if (settings.Select(settings.Hit(At(770, 445)), ref fit) != VrSettingsMenu.Command.Save ||
                fit.Controls.Sprint != VrButton.B || fit.Controls.Cycle != VrButton.Unbound)
                throw new InvalidOperationException("Confirm must reassign the button and clear its previous action.");
            if (settings.Select(settings.Hit(At(340, 668)), ref fit) != VrSettingsMenu.Command.None || !settings.ModalOpen)
                throw new InvalidOperationException("Back must warn before leaving with an unbound action.");
            using (var preview = settings.Draw(fit, 0, VrLanguage.English, ""))
                preview.Save(Path.Combine(directory, "rebind-unbound.png"), ImageFormat.Png);
            if (settings.Select(settings.Hit(At(770, 445)), ref fit) != VrSettingsMenu.Command.Back)
                throw new InvalidOperationException("Leave anyway must close settings.");
            string profilePath = Path.Combine(directory, $"rebind-profile-{Environment.ProcessId}.json");
            fit = fit with { SuitSelectorRaiseCm = 8 };
            try
            {
                fit.Save(profilePath);
                var saved = VrFitProfile.Load(profilePath);
                if (!saved.KeyboardUse || saved.Controls != fit.Controls || saved.SuitSelectorRaiseCm != fit.SuitSelectorRaiseCm)
                    throw new InvalidOperationException("Button assignments and selector height must survive a settings reload.");
                (fit with { RenderScalePercent = 105, SuitSelectorRaiseCm = 100,
                    ButtonBindings = fit.Controls with { Cycle = VrButton.B } }).Save(profilePath);
                var recovered = VrFitProfile.Load(profilePath);
                if (recovered.Controls != VrButtonBindings.Default || recovered.RenderScalePercent != 105 ||
                    recovered.SuitSelectorRaiseCm != VrFitProfile.MaxSuitSelectorRaiseCm)
                    throw new InvalidOperationException("An invalid binding map must leave unrelated settings intact.");
            }
            finally { File.Delete(profilePath); }
            settings.Select(settings.Hit(At(660, 369)), ref fit);
            if (settings.Select(settings.Hit(At(475, 381)), ref fit) != VrSettingsMenu.Command.Save ||
                fit.Controls.Cycle != VrButton.LeftStick || settings.Back(fit) != VrSettingsMenu.Command.Back)
                throw new InvalidOperationException("Assigning a free button must resolve the exit warning.");
            fit = fit with { RenderScalePercent = 105, RightStickMovement = true };
            settings.Select(settings.Hit(At(1000, 670)), ref fit);
            if (settings.Select(settings.Hit(At(770, 445)), ref fit) != VrSettingsMenu.Command.Save ||
                fit.Controls != VrButtonBindings.Default || fit.RightStickMovement || fit.KeyboardUse || fit.RenderScalePercent != 105 ||
                fit.SuitSelectorRaiseCm != 8)
                throw new InvalidOperationException("Reset controls must preserve non-control settings.");
            using var feed=new PauseDetailFeed("");
            foreach (string line in new[]{
                "reset","addScreen\t-500\t0\t\t10\t@menu_header_loadmenu","saveRow\tdefault_11_AlienVessel_474.CSF\t2026-11-29 13:47","commit\t29\t100"})
                feed.Read(line);
            var game = new PauseDetailPanel();
            int load = game.Hit(feed.Latest,At(420,175),true);
            var modal = ConfirmDetailAction(feed.Latest,load,true,VrLanguage.English);
            if(load!=32 || modal?.Action!=(NativePauseCommand)32 || game.Hit(feed.Latest,At(420,175),true,modal)!=0 ||
                game.Hit(feed.Latest,At(550,445),true,modal)!=PauseDetailPanel.CancelConfirmation ||
                game.Hit(feed.Latest,At(760,445),true,modal)!=PauseDetailPanel.AcceptConfirmation)
                throw new InvalidOperationException("The checkpoint confirmation did not preserve row identity or controller hit targets.");
            using var confirmation = game.Draw(feed.Latest,PauseDetailPanel.AcceptConfirmation,VrLanguage.English,"",true,modal);
            confirmation.Save(Path.Combine(directory,"checkpoint-confirm.png"),ImageFormat.Png);
            foreach (string line in new[] { "reset", "addScreen\t-500\t0\t\t0\t",
                "addSubScreen\tGeneral/SplashScreen.gfx", "commit\t1\t100" })
                feed.Read(line);
            if (feed.Latest?.Splash != true ||
                game.Hit(feed.Latest, At(680, 202), true) != (int)NativePauseCommand.EnterTitle)
                throw new InvalidOperationException("The title splash must route Enter Main Menu.");
            foreach (string line in new[] { "reset", "addScreen\t-500\t0\t\t0\t", "commit\t4\t101" })
                feed.Read(line);
            if (feed.Latest is not { StartupLogin: true, UsesNativeTitleSurface: false } ||
                game.Hit(feed.Latest, At(680, 202), true) != (int)NativePauseCommand.ContinueOffline)
                throw new InvalidOperationException("Startup must offer Continue Offline before the login movie is reported.");
            foreach (string line in new[] { "addSubScreen\tGeneralAndPC/cw2_MPLoading.gfx",
                "fadeMenuOut", "commit\t4\t102" })
                feed.Read(line);
            if (feed.Latest is not { StartupLogin: true, UsesNativeTitleSurface: true })
                throw new InvalidOperationException("A native login dialog must stay visible for the VR pointer.");
            feed.Read("fadeMenuIn");
            feed.Read("commit\t4\t103");
            if (feed.Latest is not { StartupLogin: true, UsesNativeTitleSurface: false })
                throw new InvalidOperationException("Dismissing the login dialog must restore Continue Offline.");
            var nativePanel = new Quad { Width = 1.72f, Height = 0.97f, Pose = new Pose { Qw = 1, Z = -2.2f } };
            var point = new Vector2(0.65f, 0.75f);
            var nativeCursor = NativeMenuPointer.CursorPose(nativePanel, point);
            var testRay = nativeCursor;
            testRay.Z = 0;
            if (PointAtPanel(nativePanel.Pose, testRay, nativePanel.Width, nativePanel.Height, out _) is not Vector2 nativeHit ||
                Vector2.Distance(nativeHit, point) > 0.0001f || nativeCursor.Z <= nativePanel.Pose.Z)
                throw new InvalidOperationException("The native menu cursor must be visible at the selected point.");
            foreach (string line in new[] { "reset", "addScreen\t-500\t0\t\t0\t@menu_header_gamma",
                "addSubScreen\tGeneral/GammaSetup.gfx", "addSlider\t@menu_btn_gamma\t\tGamma\t0.8\t1.25\t0.0225\t\t1.0025",
                "addApplyNoCmdButton", "commit\t2\t101" })
                feed.Read(line);
            int apply = game.Hit(feed.Latest, At(951, 671), true);
            if (apply != (int)NativePauseCommand.ApplyBrightness || feed.Latest.Apply ||
                game.Hit(feed.Latest, At(951, 671)) != 0)
                throw new InvalidOperationException("First-run brightness must use its own Apply action.");
            using var brightness = game.Draw(feed.Latest, apply, VrLanguage.English, "", true);
            brightness.Save(Path.Combine(directory,"first-run-brightness.png"), ImageFormat.Png);
            Console.WriteLine("Passed VR settings, guide, button reassignment and exit warnings, settings persistence, first-run brightness Apply, bilingual rendering, controller hit targets, presets, and confirmations.");
            return 0;
        }

        private static Control[] Controls(Page page) => page switch
        {
            Page.Settings => Settings,
            Page.Options => GameOptions,
            Page.ExitConfirm or Page.QuitConfirm => ExitChoices,
            _ => Home
        };

        private static Action HitTest(Page page, Vector2 point)
        {
            foreach (Control control in Controls(page))
                if (((RectangleF)control.Bounds).Contains(point.X * Width, point.Y * Height)) return control.Action;
            return Action.None;
        }

        private static MenuArtwork Draw(Page page, VrFitProfile settings, Action hover, string status,
            VrLanguage language = VrLanguage.English)
        {
            using var surface = new VrMenuSurface();
            surface.Header("");
            if (page is Page.ExitConfirm or Page.QuitConfirm)
            {
                bool quitting = page == Page.QuitConfirm;
                surface.Dialog(quitting ? VrText(language, "Quit Crysis 2 VR?", "Выйти из Crysis 2 VR?") :
                    VrText(language, "Return to Main Menu?", "Выйти в главное меню?"),
                    VrText(language, "Any unsaved progress will be lost.", "Несохранённый прогресс будет потерян."),
                    ExitChoices[0].Bounds, ExitChoices[1].Bounds, VrText(language, "Keep Playing", "Продолжить"),
                    quitting ? VrText(language, "Quit Game", "Выйти из игры") : VrText(language, "Main Menu", "Главное меню"), hover == Action.CancelExit, hover == Action.ConfirmExit);
                return surface.Take();
            }

            string heading = page switch
            {
                Page.Options => VrText(language, "Game Settings", "Настройки игры"),
                Page.Settings => VrText(language, "VR Settings", "Настройки VR"),
                _ => VrText(language, "Pause", "Пауза")
            };
            surface.Text(heading, new(81, 73, 980, 59), title: true);
            if (page == Page.Pause) surface.Rail(new(82, 151, 976, 531));
            if (page == Page.Options)
            {
                surface.Rail(new(82, 150, 474, 439));
                surface.Rail(new(584, 150, 474, 439));
            }
            if (page == Page.Settings)
            {
                string floor = settings.StandingEyeCm == 0 ? VrText(language, "Standing eye height not measured",
                    "Высота глаз стоя не измерена") : VrText(language, $"Standing eye height {settings.StandingEyeCm} cm",
                    $"Высота глаз стоя {settings.StandingEyeCm} см");
                surface.Text(floor, new(82, 244, 975, 38));
                surface.Text(VrText(language, $"Character size  ·  {settings.CharacterSize}%",
                    $"Размер персонажа  ·  {settings.CharacterSize}%"), new(82, 289, 575, 47));
                surface.Text(settings.Seated ? VrText(language, "Seated reset uses your saved standing size.",
                    "Сброс сидя сохраняет размер, измеренный стоя.") :
                    VrText(language, "Stand upright and look ahead when you reset.",
                        "Встаньте прямо и смотрите вперёд при сбросе."), new(82, 356, 975, 35), muted: true);
                surface.Text(status, new(82, 573, 975, 32), muted: true);
            }

            foreach (Control control in Controls(page))
            {
                bool pointed = control.Action == hover || page == Page.Pause && hover == Action.None &&
                    control.Action == Action.Resume;
                string label = control.Action == Action.ToggleFullBody
                    ? VrText(language, settings.ShowFullBody ? "Full body  ·  On" : "Full body  ·  Off",
                        settings.ShowFullBody ? "Тело  ·  Вкл." : "Тело  ·  Выкл.")
                    : VrText(language, control.English, control.Russian);
                if (page == Page.Settings || control.Action == Action.Back)
                {
                    bool active = control.Action == (settings.Seated ? Action.Seated : Action.Standing) ||
                        control.Action == Action.AutomaticCharacter && settings.CharacterSizeTrim == 0 ||
                        control.Action == Action.ToggleFullBody && settings.ShowFullBody;
                    surface.Button(control.Bounds, label, pointed, active: active);
                }
                else
                    surface.Navigation(control.Bounds, label, pointed);
            }

            string footer = page == Page.Settings
                ? VrText(language, "Y to resume and check your fit", "Y — продолжить и проверить настройки")
                : status.Length != 0 ? status : VrText(language, "Point and pull the right trigger  ·  Y to resume",
                    "Наведите и нажмите правый курок  ·  Y — продолжить");
            surface.Text(footer, new(page == Page.Settings ? 330 : 82, 605, 960, 39), muted: true);
            return surface.Take();
        }

        public static int Check(string[] args)
        {
            if (args.Length < 2) throw new ArgumentException("Supply a temporary VR settings path.");
            string path = args[1];
            if (File.Exists(path)) throw new InvalidOperationException("Use a fresh test path for VR settings.");
            var standing = new VrFitProfile(StandingTrimCm: 20).ResetView(1.57f);
            var seated = standing with { Seated = true, SeatedTrimCm = -12, ShowFullBody = true,
                RoomScaleWalking = false, PhysicalCrouchEnabled = false, AutoSprintDelayMs = 750, RenderScalePercent = 115,
                ScarabManualReload = true };
            seated.Save(path);
            if (seated.OffsetCm != -12 || standing.OffsetCm != 12 || VrFitProfile.Load(path) != seated ||
                (seated with { Seated = false }).OffsetCm != 12 || standing.ResetView(float.NaN) != standing ||
                seated.ResetView(1.12f) != seated || standing.ResetView(1.32f).CharacterSize != 80 ||
                standing.CharacterSize != 95 || seated.CharacterSize != 95)
                throw new InvalidOperationException("Height calibration or profile round trip failed.");
            File.WriteAllText(path, "{\"StandingEyeCm\":156,\"StandingTrimCm\":16,\"ArmSizeOverride\":101,\"CharacterSizeOverride\":93}");
            if (VrFitProfile.Load(path) is not { CharacterSize: 95, OffsetCm: 7, ShowFullBody: false,
                RoomScaleWalking: true, PhysicalCrouchEnabled: true, AutoSprintDelayMs: 1250, RenderScalePercent: 100,
                ScarabManualReload: false })
                throw new InvalidOperationException("Legacy size overrides must be ignored.");
            if (seated.RenderSize(false) != (1288, 1450) || seated.RenderSize(true) != (2576, 1450) ||
                new VrFitProfile().RenderSize(false) != (1120, 1260))
                throw new InvalidOperationException("VR render scale did not produce the expected launch dimensions.");
            var adjusted = (standing with { ArmReachCm = 57 }).AdjustCharacterSize(5);
            adjusted.Save(path);
            if (VrFitProfile.Load(path) != adjusted || adjusted.CharacterSize != 100 || adjusted.ScaledArmReachCm != 60 ||
                adjusted.ResetView(1.65f).CharacterSize != 105 || (adjusted with { CharacterSizeTrim = 0 }).CharacterSize != 95 ||
                adjusted.AdjustCharacterSize(-100).CharacterSize != VrFitProfile.MinCharacterSize ||
                adjusted.AdjustCharacterSize(100).CharacterSize != VrFitProfile.MaxCharacterSize)
                throw new InvalidOperationException("Character size preference, arm reach scaling, or scale limits failed.");
            if (args.Contains("--profile-only"))
            {
                Console.WriteLine("Passed VR profile migration, preference persistence, calibration, and render dimensions.");
                return 0;
            }
            Pose left = new() { X = -0.80f, Y = -0.29f, Qw = 1 };
            Pose right = new() { X = 0.80f, Y = -0.29f, Qw = 1 };
            Pose head = new() { Qw = 1 };
            if (MeasureReach(head, left, right, 0.95f) is not float reach || MathF.Abs(reach - 0.574f) > 0.001f ||
                MeasureReach(head, new Pose { X = -0.22f, Qw = 1 }, right, 0.95f).HasValue)
                throw new InvalidOperationException("Arm reach must use a valid extended-arm pose.");
            CheckSharedHeight(standing.OffsetCm / 100f);
            if (!PlaceLevelPanel(new Pose { Qw = 1 }, 1.48f, 0, out Pose panel, out _) ||
                PointAtPanel(panel, new Pose { Qw = 1, X = 0.7f }, WidthMeters, HeightMeters, out _).HasValue)
                throw new InvalidOperationException("Pause panel pose or off-panel pointer failed.");
            foreach (var (page, controls) in new[] { (Page.Pause, Home), (Page.Settings, Settings), (Page.Options, GameOptions) })
            {
                foreach (Control expected in controls)
                {
                    var hit = new Vector2((expected.Bounds.Left + expected.Bounds.Width * 0.5f) / Width,
                        (expected.Bounds.Top + expected.Bounds.Height * 0.5f) / Height);
                    Pose aim = new() { Qw = 1, X = (hit.X - 0.5f) * WidthMeters, Y = (0.5f - hit.Y) * HeightMeters };
                    if (PointAtPanel(panel, aim, WidthMeters, HeightMeters, out _) is not Vector2 sample ||
                        HitTest(page, sample) != expected.Action)
                        throw new InvalidOperationException($"Could not point at {expected.English}.");
                }
            }
            if (!CampaignHudState.TryReadGameLanguage("<00:00:00> CGameStartup::LoadLocalizationData() is loading localization file=localization_Russian.xml", out var ru) ||
                ru != VrLanguage.Russian ||
                !CampaignHudState.TryReadGameLanguage("CGameStartup::LoadLocalizationData() is loading localization file=localization_English.xml", out var en) ||
                en != VrLanguage.English || CampaignHudState.TryReadGameLanguage("System language: English", out _))
                throw new InvalidOperationException("VR text must follow the game localization, not Windows.");
            MenuTriggerLatch click = default;
            if (click.TryPress(true, true) || click.TryPress(true, false) ||
                !click.TryPress(true, true) || click.TryPress(true, true))
                throw new InvalidOperationException("Pause trigger repeat protection failed.");
            if (args.Length > 2)
            {
                using var pause = Draw(Page.Pause, standing, Action.VrSettings, "");
                using var settings = Draw(Page.Settings, standing, Action.Recenter, "Standing view calibrated.");
                using var russian = Draw(Page.Settings, seated, Action.Recenter, "Вид откалиброван для игры сидя.", VrLanguage.Russian);
                russian.Save(args[2] + "-settings-ru.png", ImageFormat.Png);
                pause.Save(args[2] + "-pause.png", ImageFormat.Png);
                using var options = Draw(Page.Options, standing, Action.Sound, "", VrLanguage.Russian);
                options.Save(args[2] + "-game-options-ru.png", ImageFormat.Png);
                settings.Save(args[2] + "-settings.png", ImageFormat.Png);
            }
            Console.WriteLine("Passed profile persistence, standing and seated offsets, menu targets, and trigger checks.");
            return 0;
        }

        private static void CheckSharedHeight(float height)
        {
            using var poses = new TestPadEyeBridge();
            using var read = MemoryMappedFile.OpenExisting(TestPadEyeBridge.MapName);
            using var view = read.CreateViewAccessor();
            Pose head = new() { Qw = 1, Y = 1.6f };
            Pose hand = new() { Qw = 1, Y = head.Y - 0.23f, Z = -0.28f };
            EyeView* eyes = stackalloc EyeView[2];
            eyes[0].Pose = new Pose { Qw = 1, X = -0.031f, Y = head.Y };
            eyes[1].Pose = new Pose { Qw = 1, X = 0.031f, Y = head.Y };
            Span<float> rifle = stackalloc float[12];
            if (!poses.Publish(head, eyes) || !poses.TryRifleTransform(head, hand, rifle))
                throw new InvalidOperationException("Baseline poses unavailable.");
            float oldEye = view.ReadSingle(60);
            float oldRifle = rifle[11];
            poses.EyeHeightOffset = height;
            if (!poses.Publish(head, eyes) || !poses.TryRifleTransform(head, hand, rifle) ||
                MathF.Abs(view.ReadSingle(60) - oldEye - height) > 0.0001f ||
                MathF.Abs(rifle[11] - oldRifle - height) > 0.0001f || view.ReadSingle(28) >= 0)
                throw new InvalidOperationException("Eye height adjustment moved the tracked weapon out of alignment.");
            head.Y -= 0.21f;
            eyes[0].Pose.Y = eyes[1].Pose.Y = head.Y;
            if (!poses.Publish(head, eyes) || MathF.Abs(view.ReadSingle(60) - height + 0.21f) > 0.0001f ||
                !poses.Recenter(head) || !poses.Publish(head, eyes) || MathF.Abs(view.ReadSingle(60) - height) > 0.0001f)
                throw new InvalidOperationException("Physical movement or recenter failed.");
        }

        public void Dispose()
        {
            bridge.Dispose();
            detailFeed.Dispose();
            cursorTexture.Dispose();
            glowTexture.Dispose();
            panelTexture.Dispose();
            baseArt?.Dispose(); composite?.Dispose(); markerArt?.Dispose();
        }
    }
}

