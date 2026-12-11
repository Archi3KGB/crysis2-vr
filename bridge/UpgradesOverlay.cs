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
        using var bridge = new UpgradesBridge();
        bool sample = args.Length > 1 && args[1] == "--sample";
        var state = sample ? new UpgradeSnapshot(1, 1, 900, 3, 25, Enumerable.Range(0, 12)
            .Select(i => new UpgradeRow(i / 3, 100, 2, $"Sample{i}", $"Module {i + 1}")).ToArray())
            : bridge.Read(Environment.TickCount64);
        if (state == null) throw new InvalidOperationException("Open Upgrades in the campaign test first.");
        int imageArg = sample ? 2 : 1;
        UpgradesOverlay.CheckPointer(state, args.Length > imageArg ? args[imageArg] : null);
        Console.WriteLine(state.IsWeapon
            ? $"Passed weapon menu depth and pointer checks for {state.Rows.Length} choices."
            : $"Passed Upgrades depth and pointer checks for {state.Rows.Length} modules, purchase confirmation, and Close.");
        return 0;
    }

    private sealed class UpgradesOverlay : IDisposable
    {
        private const int Width = 1440, Height = 900, FoldX = 744;
        private const float WidthMeters = 1.18f, HeightMeters = WidthMeters * Height / Width;
        private const int NoTarget = -1, ConfirmTarget = -2, CloseTarget = -3;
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
        private UpgradeSnapshot snapshot;
        private Pose? anchor;
        private MenuSection left, right;
        private long openedAt;
        private MenuHit? pointer;
        private int hover = NoTarget, selected = NoTarget;
        private bool cursorUploaded;
        private MenuTriggerLatch triggerLatch;
        private UpgradeCommand? command;
        private long commandAt;
        private uint commandRevision;
        private (UpgradeSnapshot Snapshot, int Hover, int Selected, VrLanguage Language) uploaded;
        public bool IsWeapon => snapshot?.IsWeapon == true;

        public Pose? InspectionPose(Pose? heldWeapon, long now) => IsWeapon && anchor is Pose panel
            ? WeaponInspectionPose(panel, heldWeapon, Math.Clamp((now - openedAt) / 280f, 0, 1)) : null;

        public UpgradesOverlay(nint instance, nint session, nint context)
        {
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

        public bool Begin(bool open, bool focused, Pose? head, long now)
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
            if (!anchor.HasValue && head is Pose pose && PlaceLevelPanel(pose, 1.45f, -0.03f, out var placed, out _))
                anchor = placed;
            if (anchor is not Pose fixedPose) return false;
            float phase = Math.Clamp((now - openedAt) / 250f, 0, 1);
            float remaining = 1 - phase;
            float eased = remaining * remaining * remaining;
            if (next.IsWeapon) OffsetPanel(ref fixedPose, new Vector3(0, -0.17f, 0));
            (left, right) = PlaceMenu(fixedPose, 1 - 0.12f * eased, 0.08f * eased);
            return true;
        }

        public bool Point(Pose? aim, ButtonState trigger, long now)
        {
            pointer = aim is Pose hand ? PointAtMenu(left, right, hand) : null;
            hover = pointer is MenuHit hit ? HitTest(snapshot, selected, hit.MenuPoint) : NoTarget;
            if (!triggerLatch.TryPress(aim.HasValue && bridge.StockHidden && trigger.Active != 0, trigger.Pressed != 0))
                return false;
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
                if (snapshot.Rows[hover].Owned) command = new UpgradeCommand(hover, 1);
            }
            if (command != null)
            {
                commandAt = now;
                commandRevision = snapshot.Revision;
            }
            return false;
        }

        public int Prepare(nint space, Quad* layers, long now, VrLanguage language)
        {
            var appearance = (snapshot, hover, selected, language);
            if (uploaded != appearance)
            {
                using var art = DrawMenu(snapshot, hover, selected, language);
                menuTexture.Upload(art);
                uploaded = appearance;
            }

            if (commandAt <= 0 || now - commandAt > 150 || commandRevision != snapshot.Revision) command = null;
            if (bridge.Publish(snapshot, command, now)) command = null;
            if (!bridge.StockHidden) return 0;

            layers[0] = PlaceSection(space, left);
            layers[1] = PlaceSection(space, right);
            if (pointer is not MenuHit hit) return 2;
            if (!cursorUploaded)
            {
                using var bitmap = DrawVrPointer();
                cursorTexture.Upload(bitmap);
                cursorUploaded = true;
            }
            var marker = hit.Section.Pose;
            OffsetPanel(ref marker, hit.Section.LocalPoint(hit.Point, 0.004f));
            layers[2] = cursorTexture.Place(space, marker, 0.024f, 0.024f);
            return 3;
        }

        private readonly record struct MenuSection(Pose Pose, int Start, int Pixels, float Width, float Height)
        {
            public Vector3 LocalPoint(Vector2 point, float depth = 0) =>
                new((point.X - 0.5f) * Width, (0.5f - point.Y) * Height, depth);
        }

        private readonly record struct MenuHit(MenuSection Section, Vector2 Point)
        {
            public Vector2 MenuPoint => new((Section.Start + Point.X * Section.Pixels) / Width, Point.Y);
        }

        private static (MenuSection Left, MenuSection Right) PlaceMenu(Pose anchor, float scale, float setback)
        {
            float metersPerPixel = WidthMeters * scale / Width;
            OffsetPanel(ref anchor, new Vector3(-0.17f + (FoldX - Width / 2f) * metersPerPixel, 0, -setback));
            return (BendSection(anchor, 0, FoldX, -10, metersPerPixel),
                BendSection(anchor, FoldX, Width - FoldX, -22, metersPerPixel));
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

        private Quad PlaceSection(nint space, MenuSection section)
        {
            Quad quad = menuTexture.Place(space, section.Pose, section.Width, section.Height);
            quad.Image.X = section.Start;
            quad.Image.Width = section.Pixels;
            return quad;
        }

        private static MenuHit? PointAtMenu(MenuSection left, MenuSection right, Pose aim)
        {
            var leftPoint = PointAtPanel(left.Pose, aim, left.Width, left.Height, out float leftDistance);
            var rightPoint = PointAtPanel(right.Pose, aim, right.Width, right.Height, out float rightDistance);
            if (leftPoint is Vector2 hit && leftDistance <= rightDistance)
                return new MenuHit(left, hit);
            return rightPoint is Vector2 other ? new MenuHit(right, other) : null;
        }

        public void Reset()
        {
            bridge.Clear();
            snapshot = null;
            anchor = null;
            pointer = null;
            hover = selected = NoTarget;
            command = null;
            commandAt = 0;
            triggerLatch = default;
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
            if (!state.IsWeapon && ContainsStrip(Close, point)) return CloseTarget;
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
            var point = new Vector2((pixel.X - section.Start) / section.Pixels, pixel.Y / Height);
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
            using var light = new SolidBrush(Color.FromArgb(236, 245, 246));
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
                string value = row.Equipped ? VrText(language, "ON", "ВКЛ") :
                    state.IsWeapon ? row.Owned ? "" : VrText(language, "LOCKED", "ЗАКРЫТО") :
                    row.Owned ? VrText(language, "OWNED", "КУПЛЕН") : row.Price.ToString("N0");
                graphics.DrawString(value, rowData, row.Equipped || state.CanBuy(row) ? accent : light,
                    new RectangleF(bounds.Right - 137, bounds.Y, 121, bounds.Height), far);
            }

            bool canBuy = selection >= 0 && state.CanBuy(state.Rows[selection]);
            string footer = selection < 0 ? VrText(language, "Point at a module and pull the trigger", "Наведите на модуль и нажмите курок") :
                canBuy ? state.Rows[selection].Label :
                state.Rows[selection].Owned ? VrText(language, "Trigger to toggle an owned module", "Нажмите курок, чтобы сменить модуль") :
                state.Catalyst < state.Rows[selection].Price ? VrText(language, "More catalyst required", "Нужно больше катализатора") : VrText(language, "No upgrade purchase available", "Покупка недоступна");
            if (state.IsWeapon)
                footer = selection >= 0 && !state.Rows[selection].Owned
                    ? VrText(language, "Attachment locked", "Оснащение закрыто")
                    : VrText(language, "Point and press trigger or A", "Наведите и нажмите курок или A");
            var controls = new RectangleF(56, 768, 680, 96);
            DrawStrip(graphics, controls, mint, false);
            graphics.DrawString(footer, rowText, light, new RectangleF(83, 770, 627, 52), center);
            string close = state.IsWeapon
                ? VrText(language, "Right-stick click to close", "Нажмите правый стик, чтобы закрыть")
                : VrText(language, "Left-stick click to close", "Нажмите левый стик, чтобы закрыть");
            graphics.DrawString(close, label, meter, new RectangleF(83, 818, 627, 37), center);
            if (!state.IsWeapon)
            {
                DrawStrip(graphics, Close, mint, hovered == CloseTarget);
                graphics.DrawString(VrText(language, "CLOSE", "ЗАКРЫТЬ"), label, light, Close, middle);
            }
            if (canBuy)
            {
                DrawStrip(graphics, Confirm, mint, hovered == ConfirmTarget);
                graphics.DrawString($"{VrText(language, "BUY", "КУПИТЬ")}  {state.Rows[selection].Price:N0}", title, light, Confirm, middle);
            }
            return image;
        }

        private static string WeaponLabel(UpgradeRow row, VrLanguage language) => row.Id switch
        {
            "CycleFireMode" => VrText(language, "Switch firing mode", "Сменить режим огня"),
            "SemiAutomaticFire" => VrText(language, "No underbarrel", "Без подствольного"),
            "Ironsight" => VrText(language, "Iron sights", "Открытый прицел"),
            "GrenadeLauncher" => VrText(language, "Grenade launcher", "Гранатомёт"),
            "LightShotgun" => VrText(language, "Light shotgun", "Лёгкий дробовик"),
            "Reflex" => VrText(language, "Reflex sight", "Коллиматор"),
            "AssaultScope" => VrText(language, "Assault scope", "Штурмовой прицел"),
            "LaserSight" or "PistolLaserSight" => VrText(language, "Laser sight", "Лазерный прицел"),
            _ => System.Text.RegularExpressions.Regex.Replace(row.Id, "([a-z])([A-Z])", "$1 $2")
        };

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
            bridge.Dispose();
            cursorTexture.Dispose();
            menuTexture.Dispose();
        }
    }
}
