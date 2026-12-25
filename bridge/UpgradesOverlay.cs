using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;

internal static unsafe partial class Program
{
    private static LinearGradientBrush MenuPanelFill(RectangleF bounds, Color accent, bool active = false)
    {
        Color top = active ? Color.FromArgb(183, accent.R / 5, accent.G / 5, accent.B / 5)
            : Color.FromArgb(156, 22, 33, 38);
        Color bottom = active ? Color.FromArgb(231, 13, 24, 27) : Color.FromArgb(213, 12, 18, 22);
        return new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical);
    }

    private static Pose WeaponInspectionPose(Pose panel, Pose? heldWeapon, float progress)
    {
        var orientation = new Quaternion(panel.Qx, panel.Qy, panel.Qz, panel.Qw);
        var destination = new Vector3(panel.X, panel.Y, panel.Z) +
            Vector3.Transform(new Vector3(0.16f, 0.19f, 0.91f), orientation);
        var sideOn = orientation * Quaternion.CreateFromYawPitchRoll(MathF.PI * 0.41f, 0.02f, -0.09f);
        if (heldWeapon is Pose held && progress < 1)
        {
            float blend = 1 - MathF.Pow(1 - progress, 3);
            destination = Vector3.Lerp(new Vector3(held.X, held.Y, held.Z), destination, blend);
            sideOn = Quaternion.Slerp(new Quaternion(held.Qx, held.Qy, held.Qz, held.Qw), sideOn, blend);
        }
        return new Pose { X = destination.X, Y = destination.Y, Z = destination.Z,
            Qx = sideOn.X, Qy = sideOn.Y, Qz = sideOn.Z, Qw = sideOn.W };
    }
    private static int CheckUpgradesPanel(string[] args)
    {
        bool weaponSample = args.Length > 1 && args[1] == "--weapon-sample";
        bool sample = weaponSample || args.Length > 1 && args[1] == "--sample";
        using var bridge = sample ? null : new UpgradesBridge();
        var state = sample ? new UpgradeSnapshot(1, 1, 900, 3, 25, Enumerable.Range(0, 12)
            .Select(i => new UpgradeRow(i / 3, 100, 2, $"Sample{i}", $"Module {i + 1}")).ToArray(), weaponSample)
            : bridge.Read(Environment.TickCount64);
        if (state == null) throw new InvalidOperationException("Open Upgrades in the campaign test first.");
        int imageArg = sample ? 2 : 1;
        UpgradesOverlay.CheckPointer(state, args.Length > imageArg ? args[imageArg] : null);
        Console.WriteLine(state.IsWeapon
            ? $"Passed Weapon Setup ray, fingertip, grip anchor, hand depth, and Close checks for {state.Rows.Length} choices."
            : $"Passed Upgrades depth and pointer checks for {state.Rows.Length} modules, purchase confirmation, and Close.");
        return 0;
    }

    private sealed partial class UpgradesOverlay : IDisposable
    {
        private const int Width = 1440, Height = 900, FoldX = 744;
        private const float WidthMeters = 1.18f, WeaponWidthMeters = 0.60f;
        private const int NoTarget = -1, ConfirmTarget = -2, CloseTarget = -3;
        private static readonly Color BadgeText = Color.FromArgb(236, 245, 246);
        private static readonly Color[] Accent =
        {
            Color.FromArgb(104, 202, 239), Color.FromArgb(243, 174, 100),
            Color.FromArgb(151, 151, 240), Color.FromArgb(147, 222, 117)
        };
        private static readonly string[] Category = { "VISOR", "ARMOR", "POWER", "STEALTH" };
        private static readonly string[] RussianCategory = { "ВИЗОР", "БРОНЯ", "СИЛА", "СКРЫТНОСТЬ" };
        private static readonly string[] WeaponCategories = { "SIGHTS", "ATTACHMENTS", "UNDERBARREL", "FIRE MODE" };
        private static readonly string[] RussianWeaponCategories = { "ПРИЦЕЛ", "ОСНАЩЕНИЕ", "ПОДСТВОЛЬНОЕ", "РЕЖИМ ОГНЯ" };
        private static readonly RectangleF Confirm = new(1000, 760, 390, 90);
        private static readonly RectangleF Close = new(763, 760, 208, 90);

        private readonly UpgradesBridge bridge = new();
        private readonly VrQuadTexture menuTexture, cursorTexture;
        private readonly nint instance, session, device, context;
        private readonly bool splitWeaponMenu;
        public const int MaxOverlayLayers = 12;
        private readonly MenuSection[] sections = new MenuSection[5];
        private int sectionCount;
        private ReadOnlySpan<MenuSection> Sections => sections.AsSpan(0, sectionCount);
        private UpgradeSnapshot snapshot;
        private Pose? anchor;
        private float moduleWidth;
        private long openedAt;
        private MenuHit? pointer;
        private int hover = NoTarget, selected = NoTarget;
        private bool cursorUploaded;
        private MenuTriggerLatch triggerLatch;
        private MenuTouchLatch touchLatch;
        private UpgradeCommand? command;
        private long commandAt;
        private uint commandRevision;
        private (UpgradeSnapshot Snapshot, int Hover, int Selected, VrLanguage Language) uploaded;
        public bool IsWeapon => snapshot?.IsWeapon == true;

        public void PlaceWeapon(Pose? head, Pose? weaponGrip, WeaponMenuMounts? mounts)
        {
            sectionCount = 0;
            readoutEye=head; if (head is Pose eyes && weaponGrip is Pose hand)
            {
                if (splitWeaponMenu)
                    sectionCount = PlaceWeaponSections(eyes, hand, mounts, snapshot, sections);
                if (sectionCount == 0 && TryPlaceWeaponPanel(eyes, hand, out var left, out var right))
                    SetSections(left, right);
            }
        }

        private static bool TryPlaceWeaponPanel(Pose head, Pose hand, out MenuSection left, out MenuSection right)
        {
            left = right = default;
            var aim = new Quaternion(hand.Qx, hand.Qy, hand.Qz, hand.Qw);
            if (!(aim.LengthSquared() is >= 0.5f and <= 1.5f)) return false;
            Vector3 barrel = Vector3.Transform(-Vector3.UnitZ, Quaternion.Normalize(aim));
            var center = new Vector3(hand.X, hand.Y + 0.22f, hand.Z) + 0.17f * barrel;
            if (!FaceMenuTowardHead(head, center, out var panel)) return false;
            (left, right) = PlaceMenu(panel, 1, 0, WeaponWidthMeters, 0);
            return true;
        }

        public UpgradesOverlay(nint instance, nint session, nint device, nint context, bool splitWeaponMenu)
        {
            this.instance = instance;
            this.session = session;
            this.device = device;
            this.context = context;
            this.splitWeaponMenu = splitWeaponMenu;
            menuTexture = new VrQuadTexture(instance, session, context, Width, Height);
            try
            {
                cursorTexture = new VrQuadTexture(instance, session, context, 64, 64);

            }
            catch
            {
                cursorTexture?.Dispose();
                menuTexture.Dispose();
                bridge.Dispose();
                throw;
            }
        }

        public bool Begin(bool open, bool focused, long now)
        {
            if (!open || !focused)
            {
                Reset();
                return false;
            }
            var next = bridge.Read(now);
            if (next == null)
            {
                Reset();
                return false;
            }
            if (snapshot?.Session != next.Session)
            {
                Reset();
                openedAt = now;
                Console.WriteLine(next.IsWeapon ? $"Weapon setup received {next.Rows.Length} choices."
                    : $"Campaign Upgrades received {next.Rows.Length} modules, {next.Catalyst} catalyst.");
            }
            else if (snapshot.Revision != next.Revision)
            {
                command = null;
                if (selected >= next.Rows.Length || (selected >= 0 && !next.CanBuy(next.Rows[selected])))
                    selected = NoTarget;
            }
            snapshot = next;
            return true;
        }

        public void PlaceModules(Pose? head, Pose? hand, long now)
        {
            if (!anchor.HasValue && head is Pose eyes && TryPlaceModulesPanel(eyes, hand, out Pose placed))
            {
                // Leave the panel at its opening pose so that the same hand can reach it.
                readoutEye=eyes; anchor = placed;
                var toPanel = new Vector3(placed.X - eyes.X, placed.Y - eyes.Y, placed.Z - eyes.Z);
                moduleWidth = ModulesPanelWidth(toPanel.Length());
            }
            if (anchor is not Pose fixedPose) return;
            float remaining = 1 - Math.Clamp((now - openedAt) / 250f, 0, 1);
            float eased = remaining * remaining * remaining;
            var (left, right) = ModulesSurfaces(fixedPose, moduleWidth, eased);
            SetSections(left, right);
        }

        private static (MenuSection Left, MenuSection Right) ModulesSurfaces(Pose pose, float width, float easing) =>
            PlaceMenu(pose, 1 - 0.12f * easing, 0.03f * easing, width, 0, 7, -7);

        private void SetSections(MenuSection left, MenuSection right)
        {
            sections[0] = left;
            sections[1] = right;
            sectionCount = 2;
        }

        public bool Point(Pose? aim, ButtonState trigger, long now, Vector3? indexTip = null)
        {
            bool visible = bridge.StockHidden && sectionCount != 0;
            bool rayPress = triggerLatch.TryPress(visible && aim.HasValue && trigger.Active != 0, trigger.Pressed != 0);
            var touch = visible && indexTip is Vector3 tip ? FingerAtMenu(Sections, tip, snapshot, selected) : null;
            bool tap = touchLatch.Update(touch, indexTip.GetValueOrDefault());
            var ray = visible && aim is Pose hand ? PointAtMenu(Sections, hand, snapshot, selected) : null;
            pointer = !rayPress && touch is FingerHit contact && MathF.Abs(contact.Depth) < 0.035f
                ? contact.Hit : ray;
            hover = pointer is MenuHit hit ? HitTest(snapshot, selected, hit.MenuPoint) : NoTarget;
            if (!tap && !rayPress) return false;
            if (hover == CloseTarget) return true;
            // A press can only select the object the pointer currently touches.
            if (hover == ConfirmTarget)
            {
                command = new UpgradeCommand(selected, 2);
                selected = NoTarget;
            }
            else if (hover >= 0)
            {
                selected = hover;
                if(!snapshot.IsWeapon)inspected=snapshot.Rows[hover].Id;
                if (snapshot.Rows[hover].Owned) command = new UpgradeCommand(hover, 1);
            }
            if (command != null)
            {
                commandAt = now;
                commandRevision = snapshot.Revision;
            }
            return false;
        }

        public void RequestWeaponClose(long now)
        {
            command = new UpgradeCommand(-1, 3);
            commandAt = now;
            commandRevision = snapshot.Revision;
        }

        public int Prepare(nint space, Quad* layers, long now, VrLanguage language,
            RenderedMenuHand? menuHand = null, ProjectionView* eyes = null, WeaponMenuSceneDepth sceneDepth = null)
        {
            if (sectionCount == 0) return 0;
            var appearance = (snapshot, hover, selected, language);
            if (uploaded != appearance)
            {
                using var art = DrawMenu(snapshot, hover, selected, language);
                menuTexture.Upload(art);
                if(nativePimax) ++artVersion;
                weaponArt?.Dispose();
                weaponArt = menuTexture.CopyUploadBitmap();
                menuDepthPainter?.InvalidateArt();
                uploaded = appearance;
            }

            if (commandAt <= 0 || now - commandAt > 150 || commandRevision != snapshot.Revision) command = null;
            if (bridge.Publish(snapshot, command, now)) command = null;
            if (!bridge.StockHidden) return 0;

            int result=PrepareMenuOnly(space,layers,menuHand,eyes,sceneDepth);
            return WithDetails(result,space,layers,language);
        }

        private int PrepareMenuOnly(nint space,Quad* layers,RenderedMenuHand? menuHand,ProjectionView* eyes,WeaponMenuSceneDepth sceneDepth)
        {
            if (eyes != null)
            {
                if (PrepareSceneDepth(space, layers, sceneDepth, eyes)) return sectionCount * 2;
                if (menuHand is RenderedMenuHand hand)
                {
                    int maskedLayers = PrepareHandDepth(space, layers, hand, eyes);
                    if (maskedLayers != 0) return maskedLayers;
                }
            }

            for (int i = 0; i < sectionCount; i++) layers[i] = nativePimax ? PlaceTile(space,i,0,null) : PlaceSection(space, sections[i]);
            if (pointer is not MenuHit hit) return sectionCount;
            layers[sectionCount] = PlaceCursor(space, hit);
            return sectionCount + 1;
        }

        private Quad PlaceCursor(nint space, MenuHit hit)
        {
            if (!cursorUploaded)
            {
                using var bitmap = DrawVrPointer();
                cursorTexture.Upload(bitmap);
                cursorUploaded = true;
            }
            var marker = hit.Section.Pose;
            OffsetPanel(ref marker, hit.Section.LocalPoint(hit.Point, 0.004f));
            return cursorTexture.Place(space, marker, 0.024f, 0.024f);
        }

        private readonly record struct MenuSection(Pose Pose, int Start, int Pixels, float Width, float Height,
            int Top = 0, int Rows = UpgradesOverlay.Height)
        {
            public Rectangle Bounds => new(Start, Top, Pixels, Rows);
            public Vector3 LocalPoint(Vector2 point, float depth = 0) =>
                new((point.X - 0.5f) * Width, (0.5f - point.Y) * Height, depth);
        }

        private readonly record struct MenuHit(MenuSection Section, Vector2 Point)
        {
            public Vector2 MenuPoint => new((Section.Start + Point.X * Section.Pixels) / Width,
                (Section.Top + Point.Y * Section.Rows) / Height);
        }

        private static (MenuSection Left, MenuSection Right) PlaceMenu(Pose anchor, float scale, float setback,
            float widthMeters = WidthMeters, float lateral = -0.17f, float leftBend = -10, float rightBend = -22)
        {
            float metersPerPixel = widthMeters * scale / Width;
            OffsetPanel(ref anchor, new Vector3(lateral + (FoldX - Width / 2f) * metersPerPixel, 0, -setback));
            return (BendSection(anchor, 0, FoldX, leftBend, metersPerPixel),
                BendSection(anchor, FoldX, Width - FoldX, rightBend, metersPerPixel));
        }

        private static MenuSection BendSection(Pose seam, int start, int pixels, float degrees, float metersPerPixel)
        {
            var baseRotation = new Quaternion(seam.Qx, seam.Qy, seam.Qz, seam.Qw);
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180);
            var rotation = Quaternion.Normalize(baseRotation * turn);
            var center = seam;
            center.Qx = rotation.X; center.Qy = rotation.Y; center.Qz = rotation.Z; center.Qw = rotation.W;
            OffsetPanel(ref center, new Vector3((start + pixels / 2f - FoldX) * metersPerPixel, 0, 0));
            return new MenuSection(center, start, pixels, pixels * metersPerPixel, Height * metersPerPixel);
        }

        private Quad PlaceSection(nint space, MenuSection section, VrQuadTexture texture = null)
        {
            Quad quad = (texture ?? menuTexture).Place(space, section.Pose, section.Width, section.Height);
            quad.Image.X = section.Start;
            quad.Image.Y = section.Top;
            quad.Image.Width = section.Pixels;
            quad.Image.Height = section.Rows;
            return quad;
        }

        private static MenuHit? PointAtMenu(MenuSection left, MenuSection right, Pose aim)
            => PointAtMenu(stackalloc MenuSection[] { left, right }, aim);

        private static MenuHit? PointAtMenu(ReadOnlySpan<MenuSection> sections, Pose aim,
            UpgradeSnapshot state = null, int selection = NoTarget)
        {
            float nearest = float.PositiveInfinity, nearestButton = float.PositiveInfinity;
            MenuHit? hit = null, button = null;
            foreach (var section in sections)
            {
                if (PointAtPanel(section.Pose, aim, section.Width, section.Height, out float distance) is not Vector2 point)
                    continue;
                var candidate = new MenuHit(section, point);
                if (distance < nearest)
                {
                    nearest = distance;
                    hit = candidate;
                }
                if (state != null && distance < nearestButton && HitTest(state, selection, candidate.MenuPoint) != NoTarget)
                {
                    nearestButton = distance;
                    button = candidate;
                }
            }
            return button ?? hit;
        }

        private readonly record struct FingerHit(MenuHit Hit, float Depth, Vector3 Normal);

        private static FingerHit? FingerAtSection(MenuSection section, Vector3 tip)
        {
            Pose pose = section.Pose;
            var q = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
            var local = Vector3.Transform(tip - new Vector3(pose.X, pose.Y, pose.Z), Quaternion.Conjugate(q));
            var point = new Vector2(0.5f + local.X / section.Width, 0.5f - local.Y / section.Height);
            if (!(point.X is >= 0 and <= 1 && point.Y is >= 0 and <= 1 && local.Z is >= -0.05f and <= 0.15f))
                return null;
            return new FingerHit(new MenuHit(section, point), local.Z, Vector3.Transform(Vector3.UnitZ, q));
        }

        private static FingerHit? FingerAtMenu(ReadOnlySpan<MenuSection> sections, Vector3 tip, UpgradeSnapshot state, int selection)
        {
            FingerHit? hit = null;
            foreach (var section in sections)
                if (FingerAtSection(section, tip) is FingerHit candidate &&
                    HitTest(state, selection, candidate.Hit.MenuPoint) != NoTarget &&
                    (!hit.HasValue || MathF.Abs(candidate.Depth) < MathF.Abs(hit.Value.Depth)))
                    hit = candidate;
            return hit;
        }

        private struct MenuTouchLatch
        {
            private bool armed;
            private Vector3 approach, previous;
            private Rectangle section;

            public bool Update(FingerHit? observation, Vector3 tip)
            {
                if (observation is not FingerHit contact)
                {
                    armed = false;
                    return false;
                }
                if (contact.Depth >= 0.028f)
                {
                    approach = previous = tip;
                    section = contact.Hit.Section.Bounds;
                    armed = true;
                    return false;
                }
                if (!armed || section != contact.Hit.Section.Bounds)
                {
                    armed = false;
                    return false;
                }
                if (Vector3.DistanceSquared(tip, previous) > 0.09f * 0.09f)
                {
                    armed = false;
                    return false;
                }
                previous = tip;
                if (contact.Depth > 0.004f) return false;
                armed = false;
                // Bringing the menu toward a stationary finger must not pick an attachment.
                return Vector3.Dot(approach - tip, contact.Normal) >= 0.008f;
            }
        }

        public void Reset()
        {
            bridge.Clear();
            snapshot = null;
            anchor = null;
            inspected=null; detailKey=default;
            pointer = null;
            hover = selected = NoTarget;
            command = null;
            commandAt = 0;
            triggerLatch = default;
            touchLatch = default;
            sectionCount = 0;
        }

        private static void OffsetPanel(ref Pose pose, Vector3 local)
        {
            var offset = Vector3.Transform(local, new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw));
            pose.X += offset.X;
            pose.Y += offset.Y;
            pose.Z += offset.Z;
        }

        private static readonly PointF[] GroupStart =
        {
            new(56, 180), new(764, 222), new(112, 469), new(754, 511)
        };
        private const float StripCorner = 15;

        private static RectangleF RowBounds(UpgradeSnapshot state, int slot, int index)
        {
            PointF start = GroupStart[slot];
            int count = state.IsWeapon ? state.Rows.Count(row => row.Slot == slot) : 0;
            if (count <= 3) return new RectangleF(start.X + 19 * index, start.Y + 70 * index, 588, 56);
            float bottom = slot < 2 ? GroupStart[slot + 2].Y - 50 : 750;
            float step = MathF.Min(70, (bottom - start.Y) / count);
            return new RectangleF(start.X + 38f * index / (count - 1),
                start.Y + step * index, 588, MathF.Min(56, step - 9));
        }

        private static bool ContainsStrip(RectangleF bounds, PointF point)
        {
            if (!bounds.Contains(point)) return false;
            float trim = MathF.Max(0, StripCorner - MathF.Min(point.Y - bounds.Top, bounds.Bottom - point.Y));
            return point.X >= bounds.Left + trim && point.X < bounds.Right - trim;
        }

        private static int HitTest(UpgradeSnapshot state, int selection, Vector2 hit)
        {
            var point = new PointF(hit.X * Width, hit.Y * Height);
            if (ContainsStrip(Close, point)) return CloseTarget;
            if (selection >= 0 && state.CanBuy(state.Rows[selection]) && ContainsStrip(Confirm, point)) return ConfirmTarget;
            Span<int> slotRows = stackalloc int[4];
            for (int i = 0; i < state.Rows.Length; ++i)
            {
                int slot = state.Rows[i].Slot;
                if (ContainsStrip(RowBounds(state, slot, slotRows[slot]++), point)) return i;
            }
            return NoTarget;
        }

        private static Vector3 SectionPoint(MenuSection section, Vector2 point)
        {
            Pose pose = section.Pose;
            return new Vector3(pose.X, pose.Y, pose.Z) + Vector3.Transform(section.LocalPoint(point),
                new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw));
        }

        private static Pose AimAt(MenuSection section, PointF pixel, Vector3 origin)
        {
            var point = new Vector2((pixel.X - section.Start) / section.Pixels, (pixel.Y - section.Top) / section.Rows);
            var direction = Vector3.Normalize(SectionPoint(section, point) - origin);
            var aim = Quaternion.Normalize(new Quaternion(Vector3.Cross(-Vector3.UnitZ, direction), 1 - direction.Z));
            return new Pose { X = origin.X, Y = origin.Y, Z = origin.Z, Qx = aim.X, Qy = aim.Y, Qz = aim.Z, Qw = aim.W };
        }

        private static int AimAtMenuTarget(UpgradeSnapshot state, int selection, MenuSection left, MenuSection right,
            PointF pixel, Vector3 origin)
        {
            var section = pixel.X < FoldX ? left : right;
            return PointAtMenu(left, right, AimAt(section, pixel, origin)) is MenuHit hit ?
                HitTest(state, selection, hit.MenuPoint) : NoTarget;
        }

        public static int SimulatedWeaponHit(UpgradeSnapshot state, int targetRow)
        {
            if (!state.IsWeapon || (uint)targetRow >= (uint)state.Rows.Length ||
                !PlaceLevelPanel(new Pose { Qw = 1 }, 1.45f, -0.03f, out Pose panel, out _))
                return NoTarget;
            OffsetPanel(ref panel, new Vector3(0, -0.17f, 0));
            var (left, right) = PlaceMenu(panel, 1, 0);
            int slot = state.Rows[targetRow].Slot;
            int index = 0;
            for (int i = 0; i < targetRow; ++i)
                if (state.Rows[i].Slot == slot) ++index;
            RectangleF bounds = RowBounds(state, slot, index);
            return AimAtMenuTarget(state, NoTarget, left, right,
                new PointF(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), new Vector3(0.22f, -0.24f, -0.27f));
        }

        private static void CheckWeaponTouch(UpgradeSnapshot state)
        {
            Pose head = new() { Qw = 1, Y = 1.65f };
            Pose hand = new() { Qw = 1, X = 0.21f, Y = 1.15f, Z = -0.53f };
            if (!TryPlaceWeaponPanel(head, hand, out var left, out var right))
                throw new InvalidOperationException("Could not place Weapon Setup at the tracked grip.");
            Vector3 center = SectionPoint(left, new Vector2(1, 0.5f));
            if (center.Z > hand.Z - 0.15f)
                throw new InvalidOperationException("Weapon Setup did not sit forward of the grip.");
            Quaternion turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2);
            if (!TryPlaceWeaponPanel(head, hand with { Qy = turned.Y, Qw = turned.W }, out var turnedLeft, out _) ||
                SectionPoint(turnedLeft, new Vector2(1, 0.5f)).X < center.X + 0.14f)
                throw new InvalidOperationException("Weapon Setup did not follow the turn of the barrel.");
            if (!TryPlaceWeaponPanel(head, hand with { Z = -0.37f }, out var closer, out _) ||
                SectionPoint(closer, new Vector2(1, 0.5f)).Z - center.Z < 0.14f)
                throw new InvalidOperationException("Weapon Setup did not come closer with the right hand.");

            CheckMenuTargets(state, stackalloc MenuSection[] { left, right }, new Vector3(-0.12f, 1.28f, -0.16f));
        }

        private static void CheckMenuTargets(UpgradeSnapshot state, ReadOnlySpan<MenuSection> panels, Vector3 leftHand)
        {
            Span<int> slotRows = stackalloc int[4];
            for (int i = 0; i <= state.Rows.Length; i++)
            {
                bool closing = i == state.Rows.Length;
                int slot = closing ? 0 : state.Rows[i].Slot;
                var row = closing ? Close : RowBounds(state, slot, slotRows[slot]++);
                int target = closing ? CloseTarget : i;
                var pixel = new PointF(row.X + row.Width / 2, row.Y + row.Height / 2);
                MenuSection section = default;
                foreach (var candidate in panels)
                    if (candidate.Bounds.Contains((int)pixel.X, (int)pixel.Y)) { section = candidate; break; }
                if (section.Pixels == 0) throw new InvalidOperationException($"Missing menu panel for target {target}.");
                var point = new Vector2((pixel.X - section.Start) / section.Pixels, (pixel.Y - section.Top) / section.Rows);
                Vector3 surface = SectionPoint(section, point);
                Pose pose = section.Pose;
                var normal = Vector3.Transform(Vector3.UnitZ, new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw));
                if (PointAtMenu(panels, AimAt(section, pixel, leftHand), state, NoTarget) is not MenuHit pointer ||
                    HitTest(state, NoTarget, pointer.MenuPoint) != target ||
                    FingerAtMenu(panels, surface, state, NoTarget) is not FingerHit hit ||
                    HitTest(state, NoTarget, hit.Hit.MenuPoint) != target)
                    throw new InvalidOperationException($"The ray and fingertip disagreed on target {target}.");

                MenuTouchLatch tap = default;
                Vector3 approach = surface + normal * 0.06f;
                FingerHit? approachHit = FingerAtMenu(panels, approach, state, NoTarget);
                if (tap.Update(hit, surface) || tap.Update(approachHit, approach) || !tap.Update(hit, surface) ||
                    tap.Update(hit, surface) || tap.Update(approachHit, approach) || !tap.Update(hit, surface))
                    throw new InvalidOperationException($"A touch must fire once per approach for target {target}.");

                tap = default;
                if (tap.Update(approachHit, approach) || tap.Update(hit, approach) ||
                    tap.Update(approachHit, approach) || tap.Update(null, approach) || tap.Update(hit, surface))
                    throw new InvalidOperationException("Panel motion or lost tracking caused an unintended touch.");
            }
        }

        public static void CheckPointer(UpgradeSnapshot state, string imagePath)
        {
            if (!PlaceLevelPanel(new Pose { Qw = 1 }, 1.45f, -0.03f, out Pose panel, out _))
                throw new InvalidOperationException("Could not place an upright upgrades panel.");

            var (left, right) = PlaceMenu(panel, 1, 0);
            var leftSeam = SectionPoint(left, new Vector2(1, 0.5f));
            var rightSeam = SectionPoint(right, new Vector2(0, 0.5f));
            var far = SectionPoint(left, new Vector2(0, 0.5f));
            var near = SectionPoint(right, new Vector2(1, 0.5f));
            if (Vector3.DistanceSquared(leftSeam, rightSeam) > 0.000001f ||
                !(far.Z < leftSeam.Z && leftSeam.Z < near.Z && leftSeam.X < panel.X) ||
                MathF.Abs(left.Pose.Qy - right.Pose.Qy) < 0.05f)
                throw new InvalidOperationException("The Upgrades surfaces did not join with the right side closer.");
            if (PointAtMenu(left, right, new Pose { Qy = 1 }).HasValue)
                throw new InvalidOperationException("A pointer facing away should miss the menu.");

            Quaternion turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.48f);
            var head = new Pose { X = 0.6f, Y = 1.2f, Z = -0.2f, Qy = turned.Y, Qw = turned.W };
            if (!PlaceLevelPanel(head, 1.45f, -0.03f, out Pose turnedPanel, out _))
                throw new InvalidOperationException("Could not place Upgrades at a turned heading.");
            var (openingLeft, openingRight) = PlaceMenu(turnedPanel, 0.88f, 0.08f);
            var hand = new Vector3(0.22f, -0.24f, -0.27f);
            var turnedHand = new Vector3(head.X, head.Y, head.Z) + Vector3.Transform(hand, turned);
            Span<int> slotRows = stackalloc int[4];
            for (int i = 0; i < state.Rows.Length; ++i)
            {
                int slot = state.Rows[i].Slot;
                var row = RowBounds(state, slot, slotRows[slot]++);
                if (row.Left < FoldX && row.Right > FoldX)
                    throw new InvalidOperationException($"Module {state.Rows[i].Id} crossed the fold.");
                var center = new PointF(row.X + row.Width / 2, row.Y + row.Height / 2);
                if (AimAtMenuTarget(state, NoTarget, left, right, center, hand) != i ||
                    AimAtMenuTarget(state, NoTarget, openingLeft, openingRight, center, turnedHand) != i)
                    throw new InvalidOperationException($"The pointer missed module {state.Rows[i].Id}.");
                var trimmedCorner = new PointF(row.X + 2, row.Y + 2);
                var belowStrip = new PointF(center.X, row.Bottom + 7);
                if (AimAtMenuTarget(state, NoTarget, left, right, trimmedCorner, hand) != NoTarget ||
                    AimAtMenuTarget(state, NoTarget, left, right, belowStrip, hand) != NoTarget)
                    throw new InvalidOperationException($"The pointer selected transparent space near {state.Rows[i].Id}.");
            }

            if (!state.IsWeapon)
            {
                CheckModulesHandTargets(state);
                var close = new PointF(Close.X + Close.Width / 2, Close.Y + Close.Height / 2);
                var closeCorner = new PointF(Close.X + 2, Close.Y + 2);
                if (AimAtMenuTarget(state, NoTarget, left, right, close, hand) != CloseTarget ||
                    AimAtMenuTarget(state, 0, openingLeft, openingRight, close, turnedHand) != CloseTarget ||
                    AimAtMenuTarget(state, NoTarget, left, right, closeCorner, hand) != NoTarget)
                    throw new InvalidOperationException("The Modules close button did not match its pointer region.");
                var row0 = state.Rows[0];
                var availableRows = (UpgradeRow[])state.Rows.Clone();
                availableRows[0] = row0 with { Flags = 2 };
                var affordable = state with { Catalyst = row0.Price, Purchases = 1, Rows = availableRows };
                var confirm = new PointF(Confirm.X + Confirm.Width / 2, Confirm.Y + Confirm.Height / 2);
                if (AimAtMenuTarget(affordable, NoTarget, left, right, confirm, hand) != NoTarget ||
                    AimAtMenuTarget(affordable, 0, left, right, confirm, hand) != ConfirmTarget ||
                    AimAtMenuTarget(affordable, 0, openingLeft, openingRight, confirm, turnedHand) != ConfirmTarget ||
                    AimAtMenuTarget(affordable with { Purchases = 0 }, 0, left, right, confirm, hand) != NoTarget)
                    throw new InvalidOperationException("Buy confirmation was available for the wrong state.");
            }

            if (state.IsWeapon)
            {
                CheckWeaponTouch(state);
                CheckGroupedWeaponTargets(state);
                CheckWeaponHandDepth();
                MenuRenderPose.Check();
            }

            MenuTriggerLatch trigger = default;
            if (trigger.TryPress(true, true) || trigger.TryPress(true, false) || !trigger.TryPress(true, true) ||
                trigger.TryPress(true, true) || trigger.TryPress(false, true) || trigger.TryPress(true, true) ||
                trigger.TryPress(true, false) || !trigger.TryPress(true, true))
                throw new InvalidOperationException("The pointer accepted a held trigger or repeated a press.");
            if (imagePath != null)
            {
                using var bitmap = DrawMenu(state, 0, NoTarget);
                bitmap.Save(imagePath, ImageFormat.Png);
            }
        }

        private static Bitmap DrawMenu(UpgradeSnapshot state, int hovered, int selection, VrLanguage language = VrLanguage.English)
        {
            var image = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(image);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var title = new Font("Bahnschrift", 42, FontStyle.Bold, GraphicsUnit.Pixel);
            using var label = new Font("Bahnschrift", 28, FontStyle.Bold, GraphicsUnit.Pixel);
            using var rowText = new Font("Bahnschrift SemiCondensed", 32, FontStyle.Regular, GraphicsUnit.Pixel);
            using var compactText = new Font("Bahnschrift SemiCondensed", 26, FontStyle.Regular, GraphicsUnit.Pixel);
            using var rowData = new Font("Bahnschrift", 28, FontStyle.Bold, GraphicsUnit.Pixel);
            using var light = new SolidBrush(BadgeText);
            var mint = Color.FromArgb(177, 225, 193);
            using var meter = new SolidBrush(mint);
            using var center = new StringFormat
            {
                LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            };
            using var far = new StringFormat(center) { Alignment = StringAlignment.Far };
            using var middle = new StringFormat(center) { Alignment = StringAlignment.Center };

            var nameplate = new RectangleF(56, 51, language == VrLanguage.Russian ? 466 : 380, 64);
            DrawStrip(graphics, nameplate, mint, false);
            graphics.DrawString(state.IsWeapon ? VrText(language, "WEAPON SETUP", "НАСТРОЙКА ОРУЖИЯ")
                : VrText(language, "SUIT MODULES", "МОДУЛИ КОСТЮМА"), title, light, nameplate, middle);

            if (!state.IsWeapon)
            {
                var readout = new RectangleF(933, 51, 449, 92);
                DrawStrip(graphics, readout, mint, false);
                graphics.DrawString($"{state.Catalyst:N0}  {VrText(language, "CATALYST", "КАТАЛИЗАТОР")}", rowText, meter,
                    new RectangleF(951, 52, 411, 42), far);
                string purchases = language == VrLanguage.Russian ? $"Доступно покупок: {state.Purchases}"
                    : state.Purchases == 1 ? "1 purchase available" : $"{state.Purchases} purchases available";
                graphics.DrawString(purchases, label, light, new RectangleF(951, 92, 411, 36), far);
                using var meterTrack = new SolidBrush(Color.FromArgb(100, mint));
                graphics.FillRectangle(meterTrack, 958, 132, 399, 3);
                graphics.FillRectangle(meter, 958, 132, 399 * state.Progress / 100f, 3);
            }

            for (int slot = 0; slot < Category.Length; ++slot)
            {
                if (state.IsWeapon && !state.Rows.Any(row => row.Slot == slot)) continue;
                var first = RowBounds(state, slot, 0);
                var tab = new RectangleF(first.X + 22, first.Y - 43, state.IsWeapon ? 225 :
                    language == VrLanguage.Russian ? 192 : 157, 36);
                DrawStrip(graphics, tab, Accent[slot], false);
                using var accent = new SolidBrush(Accent[slot]);
                graphics.DrawString(state.IsWeapon ? VrText(language, WeaponCategories[slot], RussianWeaponCategories[slot])
                    : VrText(language, Category[slot], RussianCategory[slot]), label, accent, tab, middle);
                using var rail = new Pen(Color.FromArgb(104, Accent[slot]), 1.5f);
                graphics.DrawLines(rail, new PointF[]
                {
                    new(tab.Right + 8, tab.Y + 18), new(first.Right - 34, tab.Y + 18),
                    new(first.Right - 17, first.Y - 8)
                });
            }

            Span<int> slotRows = stackalloc int[4];
            for (int i = 0; i < state.Rows.Length; ++i)
            {
                var row = state.Rows[i];
                var bounds = RowBounds(state, row.Slot, slotRows[row.Slot]++);
                Color accentColor = Accent[row.Slot];
                DrawStrip(graphics, bounds, accentColor, i == hovered || i == selection);
                using var accent = new SolidBrush(accentColor);
                using var badge = new Pen(Color.FromArgb(row.Equipped ? 247 : 152, accentColor), 2);
                float socketSize = MathF.Min(22, bounds.Height * 0.65f);
                var socket = new RectangleF(bounds.X + 17, bounds.Y + (bounds.Height - socketSize) * 0.5f, socketSize, socketSize);
                graphics.DrawPolygon(badge, ModuleSocket(socket));
                if (row.Equipped)
                    graphics.FillPolygon(accent, ModuleSocket(RectangleF.Inflate(socket, -socketSize * 0.22f, -socketSize * 0.22f)));
                graphics.DrawString(state.IsWeapon ? WeaponLabel(row, language) : row.Label, bounds.Height < 42 ? compactText : rowText, light,
                    new RectangleF(bounds.X + 47, bounds.Y, bounds.Width - 193, bounds.Height), center);
                string value = state.IsWeapon && row.Id == "CycleFireMode" ? "" :
                    row.Equipped ? VrText(language, "ON", "ВКЛ") :
                    state.IsWeapon ? row.Owned ? "" : VrText(language, "LOCKED", "ЗАКРЫТО") :
                    row.Owned ? VrText(language, "OWNED", "КУПЛЕН") : row.Price.ToString("N0");
                graphics.DrawString(value, rowData, row.Equipped || state.CanBuy(row) ? accent : light,
                    new RectangleF(bounds.Right - 137, bounds.Y, 121, bounds.Height), far);
            }

            bool canBuy = selection >= 0 && state.CanBuy(state.Rows[selection]);
            string footer = selection < 0 ? VrText(language, "Point + left trigger or tap with index finger", "Наведите и нажмите левый курок или коснитесь пальцем") :
                canBuy ? state.Rows[selection].Label :
                state.Rows[selection].Owned ? VrText(language, "Select to toggle the module", "Выберите модуль для переключения") :
                state.Catalyst < state.Rows[selection].Price ? VrText(language, "More catalyst required", "Нужно больше катализатора") : VrText(language, "No upgrade purchase available", "Покупка недоступна");
            if (state.IsWeapon)
                footer = selection >= 0 && !state.Rows[selection].Owned
                    ? VrText(language, "Attachment locked", "Оснащение закрыто")
                    : VrText(language, "Point + left trigger or tap with index finger", "Наведите и нажмите левый курок или коснитесь пальцем");
            var controls = new RectangleF(56, 768, 680, 96);
            DrawStrip(graphics, controls, mint, false);
            graphics.DrawString(footer, rowText, light, new RectangleF(83, 770, 627, 52), center);
            string close = state.IsWeapon
                ? VrText(language, "Right-stick click to close", "Нажмите правый стик, чтобы закрыть")
                : VrText(language, "Left-stick click to close", "Нажмите левый стик, чтобы закрыть");
            graphics.DrawString(close, label, meter, new RectangleF(83, 818, 627, 37), center);
            DrawStrip(graphics, Close, mint, hovered == CloseTarget);
            graphics.DrawString(VrText(language, "CLOSE", "ЗАКРЫТЬ"), label, light, Close, middle);
            if (canBuy)
            {
                DrawStrip(graphics, Confirm, mint, hovered == ConfirmTarget);
                graphics.DrawString($"{VrText(language, "BUY", "КУПИТЬ")}  {state.Rows[selection].Price:N0}", title, light, Confirm, middle);
            }
            return image;
        }

        private static string WeaponLabel(UpgradeRow row, VrLanguage language) => row.Id switch
        {
            "CycleFireMode" => row.Equipped
                ? VrText(language, "Switch mode on close", "Смена режима при закрытии")
                : VrText(language, "Switch firing mode", "Сменить режим огня"),
            "SemiAutomaticFire" => VrText(language, "No underbarrel", "Без подствольного"),
            "Ironsight" => VrText(language, "Iron sights", "Открытый прицел"),
            "GrenadeLauncher" => VrText(language, "Grenade launcher", "Гранатомёт"),
            "LightShotgun" => VrText(language, "Light shotgun", "Лёгкий дробовик"),
            "Reflex" => VrText(language, "Reflex sight", "Коллиматор"),
            "AssaultScope" => VrText(language, "Assault scope", "Штурмовой прицел"),
            "LaserSight" or "PistolLaserSight" => VrText(language, "Laser sight", "Лазерный прицел"),
            _ => System.Text.RegularExpressions.Regex.Replace(row.Id, "([a-z])([A-Z])", "$1 $2")
        };

        private VrQuadTexture details;
        private (UpgradeSnapshot State,int Row,VrLanguage Language) detailKey;
        private string inspected;
        private const int CardW=576,CardH=720;
        private int WithDetails(int count,nint space,Quad* layers,VrLanguage language)
        {
            if(count>=MaxOverlayLayers || sectionCount==0) return count;
            int row=-1;
            if(snapshot.IsWeapon) {
                if(snapshot.Ratings==null || snapshot.Model.Length==0)return count;
            } else {
                row=hover>=0 ? hover : Array.FindIndex(snapshot.Rows,r=>r.Id==inspected);
                if(row<0 || string.IsNullOrWhiteSpace(snapshot.Rows[row].Info))return count;
            }
            var key=(snapshot,row,language);
            if(detailKey!=key){
                using var bitmap=DrawReadout(snapshot,row,language);
                details??=new VrQuadTexture(instance,session,context,CardW,CardH);
                details.Upload(bitmap);
                detailKey=key;
            }
            if(readoutEye is not Pose eye || !ReadoutPose(eye,Sections,snapshot.IsWeapon,out var pose,out float width))return count;
            layers[count]=details.Place(space,pose,width,width*CardH/CardW);
            return count+1;
        }

        private Pose? readoutEye;
        // Use the outermost visible corner, even when the attachment cards fold.
        // Only yaw follows the menu. Both display axes stay independent of gun roll.
        private static bool ReadoutPose(Pose eye,ReadOnlySpan<MenuSection> panels,bool weapon,out Pose pose,out float width)
        {
            pose=default; width=0;
            if(panels.IsEmpty)return false;
            var origin=new Vector3(eye.X,eye.Y,eye.Z);
            var mean=Vector3.Zero;
            foreach(var s in panels)mean+=new Vector3(s.Pose.X,s.Pose.Y,s.Pose.Z)-origin;
            mean/=panels.Length;
            float depth=new Vector2(mean.X,mean.Z).Length();
            if(!(depth>0.12f))return false;
            var ahead=new Vector3(mean.X,0,mean.Z)/depth;
            var right=Vector3.Cross(ahead,Vector3.UnitY);
            float side=weapon?-1:1, edge=0;
            foreach(var s in panels)
                for(int i=0;i<4;i++){
                    var corner=s.Pose;
                    OffsetPanel(ref corner,new Vector3((i%2-.5f)*s.Width,(i/2-.5f)*s.Height,0));
                    var delta=new Vector3(corner.X,corner.Y,corner.Z)-origin;
                    edge=Math.Max(edge,MathF.Atan2(side*Vector3.Dot(delta,right),Vector3.Dot(delta,ahead)));
                }
            width=depth*(weapon?.35f:.43f);
            float angle=side*(edge+0.035f+MathF.Atan(.5f*width/depth));
            var center=origin+depth*(MathF.Cos(angle)*ahead+MathF.Sin(angle)*right);
            if(!FaceMenuTowardHead(eye,center,out pose))return false;
            pose.Y+=mean.Y;
            return true;
        }

        // The installed game's Scaleform library supplies the vectors. Only the
        // known library has this shape table. Other revisions keep text-only UI.
        internal static class ModuleArt
        {
            private static readonly Dictionary<string,int> ids=new(StringComparer.OrdinalIgnoreCase){
                ["Stamp"]=5,["Mobility"]=17,["SilentFeet"]=29,["Phantom"]=35,
                ["CloakAwareness"]=53,["Tracker"]=65,["ThreatDetector"]=83,["ProximityAlarm"]=89,
                ["Regen"]=101,["ArmorEfficiency"]=107,["Deflection"]=151
            };
            private static Dictionary<int,GraphicsPath> shapes=new();
            internal static void Load(byte[] bytes)
            {
                if(shapes.Count!=0 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))!=
                    "D320DEBB233C88B9D7527727564E043D3CB581976A237740076CAD91DD6892B2")return;
                using var compressed=new MemoryStream(bytes,8,bytes.Length-8);
                using var stream=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionMode.Decompress);
                using var expanded=new MemoryStream();
                stream.CopyTo(expanded);
                byte[] data=expanded.ToArray();
                var result=new Dictionary<int,GraphicsPath>();
                for(int i=4+(5+4*(data[0]>>3)+7)/8;i+2<=data.Length;){
                    int tag=BitConverter.ToUInt16(data,i);i+=2;
                    int size=tag&63;
                    if(size==63){size=BitConverter.ToInt32(data,i);i+=4;}
                    if((tag>>6)==2){
                        int id=BitConverter.ToUInt16(data,i);
                        if(ids.ContainsValue(id))result[id]=Decode(data,i+2);
                    }
                    i+=size;
                }
                shapes=result;
            }
            // DefineShape, single flat fill, straight and quadratic edges.
            private static GraphicsPath Decode(byte[] data,int start){
                int bit=start*8;
                int Bits(int count,bool signed=false){
                    int n=0;
                    for(int i=0;i<count;i++,bit++)n=n*2+((data[bit/8]>>(7-bit%8))&1);
                    return signed && count>0 && n>=(1<<(count-1))?n-(1<<count):n;
                }
                int bounds=Bits(5);bit=((bit+4*bounds+7)/8+6)*8;
                int fills=Bits(4),lines=Bits(4);
                var path=new GraphicsPath(FillMode.Alternate);
                PointF pt=default;
                while(true){
                    if(Bits(1)==0){
                        int flags=Bits(5);
                        if(flags==0)break;
                        if((flags&1)!=0){int m=Bits(5);pt=new PointF(Bits(m,true),Bits(m,true));path.StartFigure();}
                        if((flags&2)!=0)Bits(fills);
                        if((flags&4)!=0)Bits(fills);
                        if((flags&8)!=0)Bits(lines);
                        if((flags&16)!=0)break;
                        continue;
                    }
                    bool straight=Bits(1)!=0;
                    int n=Bits(4)+2;
                    if(straight){
                        bool both=Bits(1)!=0,vertical=!both && Bits(1)!=0;
                        var next=new PointF(pt.X+(vertical?0:Bits(n,true)),pt.Y+(both||vertical?Bits(n,true):0));
                        path.AddLine(pt,next);pt=next;
                    }else{
                        var c=new PointF(pt.X+Bits(n,true),pt.Y+Bits(n,true));
                        var next=new PointF(c.X+Bits(n,true),c.Y+Bits(n,true));
                        path.AddBezier(pt,new PointF((pt.X+2*c.X)/3,(pt.Y+2*c.Y)/3),
                            new PointF((next.X+2*c.X)/3,(next.Y+2*c.Y)/3),next);
                        pt=next;
                    }
                }
                return path;
            }
            internal static bool Draw(Graphics g,string name,Brush ink,RectangleF box){
                if(!ids.TryGetValue(name,out int id)||!shapes.TryGetValue(id,out var path))return false;
                var b=path.GetBounds();
                float scale=Math.Min(box.Width/b.Width,box.Height/b.Height);
                var saved=g.Save();
                g.TranslateTransform(box.X+box.Width/2,box.Y+box.Height/2);
                g.ScaleTransform(scale,scale);
                g.TranslateTransform(-b.X-b.Width/2,-b.Y-b.Height/2);
                g.FillPath(ink,path);
                g.Restore(saved);
                return true;
            }
        }

        private static Bitmap DrawReadout(UpgradeSnapshot state,int row,VrLanguage language)
        {
            bool weapon=state.IsWeapon;
            var image=new Bitmap(CardW,CardH,PixelFormat.Format32bppArgb);
            using var g=Graphics.FromImage(image);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            var heading=weapon ? Color.FromArgb(158,213,188) : Accent[state.Rows[row].Slot];
            using var titleInk=new SolidBrush(heading);
            using var ink=new SolidBrush(BadgeText);
            using var shadow=new SolidBrush(Color.FromArgb(190,0,14,15));
            using var rail=new Pen(weapon ? heading : BadgeText,4);
            using var shade=new Pen(shadow.Color,6);
            string title=weapon?state.Model:state.Rows[row].Label;
            if(weapon && state.Rows.Any(r=>r.Equipped && r.Id=="Reflex") && !title.StartsWith("Reflex ",StringComparison.OrdinalIgnoreCase))
                title="REFLEX "+title;
            string body=(weapon?state.Overview:state.Rows[row].Info)??"";
            body=body.Replace("\\n","\n").Replace("\r","").Trim();
            using var agency=new Font("Agency FB",44,FontStyle.Bold,GraphicsUnit.Pixel);
            bool match=agency.Name=="Agency FB";
            void Text(string value,float y,int w,int h,int size,bool wrap=false,bool header=false){
                if(string.IsNullOrWhiteSpace(value))return;
                bool narrow=match && !value.Any(c=>c>=0x400);
                for(int px=size;px>=15;px--){
                    using var f=new Font(narrow?"Agency FB":"Bahnschrift Condensed",px,FontStyle.Bold,GraphicsUnit.Pixel);
                    var measured=wrap?g.MeasureString(value,f,w):g.MeasureString(value,f);
                    if(px>15 && (measured.Width>w || measured.Height>h))continue;
                    float baseline=y+(h-measured.Height)*.5f;
                    g.DrawString(value,f,shadow,new RectangleF(46,baseline+3,w,h+4));
                    g.DrawString(value,f,header ? titleInk : ink,new RectangleF(44,baseline,w,h+4));
                    break;
                }
            }
            int moduleHeight=0;
            if(!weapon){
                using var description=new Font(match && !body.Any(c=>c>=0x400)?"Agency FB":"Bahnschrift Condensed",38,FontStyle.Bold,GraphicsUnit.Pixel);
                moduleHeight=Math.Clamp((int)Math.Ceiling(g.MeasureString(body,description,524).Height)+4,56,320);
            }
            int top=weapon?18:(CardH-moduleHeight-100)/2, bottom=weapon?701:CardH-top;
            g.DrawLine(shade,40,top+2,40,bottom+2);
            g.DrawLine(rail,38,top,38,bottom);
            g.FillPolygon(weapon ? titleInk : ink,new PointF[]{new(16,top),new(40,top),new(40,top+74),new(16,top+51)});
            bool icon=!weapon && ModuleArt.Draw(g,state.Rows[row].Id,titleInk,new RectangleF(48,top,70,70));
            if(icon)g.TranslateTransform(84,0);
            Text(title.ToUpperInvariant(),top-6,icon?442:526,68,53,header:true);
            if(icon)g.ResetTransform();
            if(!weapon){
                Text(body,top+82,524,moduleHeight,38,true);
                return image;
            }
            var lines=body.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            int step=278/Math.Max(5,lines.Length);
            for(int i=0;i<lines.Length;i++)Text(lines[i],92+i*step,526,step,46);
            string[] labels=language==VrLanguage.Russian ?
                new[]{"ТОЧНОСТЬ","ТЕМП ОГНЯ","МОБИЛЬНОСТЬ","УРОН","ДАЛЬНОСТЬ"} :
                new[]{"ACCURACY","RATE OF FIRE","MOBILITY","DAMAGE","RANGE"};
            int[] order={1,3,4,0,2};
            using var off=new SolidBrush(Color.FromArgb(90,BadgeText));
            for(int i=0;i<5;i++){
                int y=397+57*i;
                Text(labels[i],y-3,321,56,45);
                for(int j=0;j<10;j++){
                    int x=390+17*j;
                    g.FillRectangle(shadow,x+1,y+12,9,34);
                    g.FillRectangle(j<state.Ratings[order[i]]?ink:off,x,y+10,9,34);
                }
            }
            return image;
        }

        private static void DrawStrip(Graphics graphics, RectangleF bounds, Color accent, bool active)
        {
            using var fill = MenuPanelFill(bounds, accent, active);
            using var edge = new Pen(Color.FromArgb(active ? 235 : 117, accent), active ? 2.5f : 1.25f);
            PointF[] strip =
            {
                new(bounds.Left + StripCorner, bounds.Top), new(bounds.Right - StripCorner, bounds.Top),
                new(bounds.Right, bounds.Top + StripCorner), new(bounds.Right, bounds.Bottom - StripCorner),
                new(bounds.Right - StripCorner, bounds.Bottom), new(bounds.Left + StripCorner, bounds.Bottom),
                new(bounds.Left, bounds.Bottom - StripCorner), new(bounds.Left, bounds.Top + StripCorner)
            };
            graphics.FillPolygon(fill, strip);
            graphics.DrawPolygon(edge, strip);
        }

        private static PointF[] ModuleSocket(RectangleF bounds) => new PointF[]
        {
            new(bounds.Left + bounds.Width * 0.25f, bounds.Top),
            new(bounds.Right - bounds.Width * 0.25f, bounds.Top),
            new(bounds.Right, bounds.Top + bounds.Height * 0.5f),
            new(bounds.Right - bounds.Width * 0.25f, bounds.Bottom),
            new(bounds.Left + bounds.Width * 0.25f, bounds.Bottom),
            new(bounds.Left, bounds.Top + bounds.Height * 0.5f)
        };



        public void Dispose()
        {
            details?.Dispose();
            DisposeHandDepth();
            foreach(var tile in tiles)tile.Dispose();
            bridge.Dispose();
            cursorTexture.Dispose();
            menuTexture.Dispose();
        }
    }
}





