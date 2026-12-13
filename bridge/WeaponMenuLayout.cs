using System.Drawing;
using System.Numerics;

internal static unsafe partial class Program
{
    private sealed partial class UpgradesOverlay
    {
        private static readonly WeaponMenuMounts DefaultMounts = new(
            new(0, 0.11f, -0.18f), new(0, 0.10f, -0.43f),
            new(0, 0.045f, -0.27f), new(0.015f, 0.078f, -0.022f), new(0, -0.035f, -0.135f));

        private static float ModulesPanelWidth(float distance) => 1.18f * Math.Clamp(0.86f * distance, 0.35f, 0.60f);

        private static bool TryPlaceModulesPanel(Pose head, Pose? hand, out Pose panel)
        {
            panel = default;
            if (hand is not Pose grip || !float.IsFinite(grip.X) || !float.IsFinite(grip.Z) ||
                !PlaceLevelPanel(head, 0.42f, 0, out panel, out _))
                return false;
            var away = new Vector2(grip.X - head.X, grip.Z - head.Z);
            if (away.LengthSquared() > 0.04f)
            {
                Vector2 setback = Vector2.Normalize(away) * 0.055f;
                panel.X = grip.X + setback.X;
                panel.Z = grip.Z + setback.Y;
            }
            return true;
        }

        private static bool FaceMenuTowardHead(Pose head, Vector3 center, out Pose panel)
        {
            panel = default;
            Vector3 facing = new Vector3(head.X, head.Y, head.Z) - center;
            if (!(facing.LengthSquared() > 0.0225f)) return false;
            facing = Vector3.Normalize(facing);
            Vector3 across = Vector3.Cross(Vector3.UnitY, facing);
            if (!(across.LengthSquared() > 0.01f)) return false;
            across = Vector3.Normalize(across);
            Vector3 up = Vector3.Cross(facing, across);
            var rotation = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                across.X, across.Y, across.Z, 0, up.X, up.Y, up.Z, 0,
                facing.X, facing.Y, facing.Z, 0, 0, 0, 0, 1));
            panel = new Pose { X = center.X, Y = center.Y, Z = center.Z,
                Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W };
            return true;
        }

        private static int PlaceWeaponSections(Pose head, Pose grip, WeaponMenuMounts? mounts, UpgradeSnapshot state,
            Span<MenuSection> sections)
        {
            if (state == null) return 0;
            Quaternion weapon = new(grip.Qx, grip.Qy, grip.Qz, grip.Qw);
            if (!(weapon.LengthSquared() is >= 0.5f and <= 1.5f)) return 0;
            weapon = Quaternion.Normalize(weapon);
            Vector3 hand = new(grip.X, grip.Y, grip.Z);
            Vector3 eye = new(head.X, head.Y, head.Z);
            WeaponMenuMounts model = mounts ?? DefaultMounts;
            Vector3 center = hand + Vector3.Transform(model.Sight, weapon) + 0.10f * Vector3.UnitY;
            if (!FaceMenuTowardHead(head, center, out Pose facing)) return 0;
            Quaternion rotation = new(facing.Qx, facing.Qy, facing.Qz, facing.Qw);
            Quaternion fromView = Quaternion.Conjugate(rotation);
            float distance = Math.Clamp(Vector3.Distance(eye, center), 0.26f, 0.72f);
            float metersPerPixel = Math.Clamp(distance * 0.00078f, 0.00033f, 0.00048f);

            ReadOnlySpan<int> order = stackalloc int[] { 3, 0, 4 };
            Span<RectangleF> placed = stackalloc RectangleF[3];
            Span<float> depths = stackalloc float[3];
            int count = 0;
            foreach (int group in order)
            {
                Rectangle bounds = group == 4 ? new Rectangle(50, 756, 930, 114) : WeaponGroupBounds(state, group);
                if (bounds.IsEmpty) continue;
                Vector3 mount = group switch
                {
                    0 => model.Sight, 3 => model.Selector, _ => model.Magazine
                };
                Vector3 at = Vector3.Transform(hand + Vector3.Transform(mount, weapon) - eye, fromView);
                float anchorDistance = Math.Max(0.18f, -at.Z);
                at *= distance / anchorDistance;
                float width = bounds.Width * metersPerPixel, height = bounds.Height * metersPerPixel;
                float rise = group switch { 0 => 0.035f, 3 => 0.014f, _ => -0.5f * height - 0.055f };
                var box = new RectangleF((at.X - width * 0.5f) / distance, (at.Y + rise) / distance,
                    width / distance, height / distance);
                bool close = group == 4;
                float panelDistance = close ? Math.Clamp(anchorDistance - 0.065f, 0.24f, distance) : distance;

                for (int attempt = 0; attempt < count; attempt++)
                    for (int previous = 0; previous < count; previous++)
                    {
                        RectangleF other = RectangleF.Inflate(placed[previous], 0.045f, close ? 0.08f : 0.026f);
                        if (close) box.Y = Math.Min(box.Y, other.Top - box.Height);
                        else if (box.IntersectsWith(other)) box.Y = other.Bottom;
                    }
                int index = count++;
                placed[index] = box;
                depths[index] = panelDistance;
                float x = (box.Left + box.Width * 0.5f) * panelDistance;
                float y = (box.Top + box.Height * 0.5f) * panelDistance;
                Vector3 position = eye + Vector3.Transform(new Vector3(x, y, -panelDistance), rotation);
                Pose panel = facing with { X = position.X, Y = position.Y, Z = position.Z };
                if (close) panel = AngleWeaponPanel(head, panel, rotation);
                float size = panelDistance / distance;
                sections[index] = new MenuSection(panel, bounds.X, bounds.Width, width * size, height * size, bounds.Y, bounds.Height);
            }
            Rectangle silencer = WeaponGroupBounds(state, 1), underbarrel = WeaponGroupBounds(state, 2);
            if (silencer.IsEmpty && underbarrel.IsEmpty) return count;

            // Both front cards follow the same point on the handguard and use one plane.
            Vector3 frontMount = Vector3.Lerp(model.Underbarrel, model.Barrel, underbarrel.IsEmpty ? 0.40f : 0.16f);
            frontMount.X -= 0.035f;
            Vector3 front = Vector3.Transform(hand + Vector3.Transform(frontMount, weapon) - eye, fromView);
            float frontDepth = Math.Max(0.18f, -front.Z);
            float pairDepth = Math.Clamp(frontDepth - 0.055f, Math.Max(0.24f, distance - 0.13f), distance + 0.13f);
            float units = metersPerPixel / distance;
            float silencerHeight = silencer.Height * units * pairDepth, underbarrelHeight = underbarrel.Height * units * pairDepth;
            float gap = silencer.IsEmpty || underbarrel.IsEmpty ? 0 : FrontCardGap;
            float pairHeight = silencerHeight + underbarrelHeight + gap;
            float pairWidth = Math.Max(silencer.Width, underbarrel.Width) * units;
            float pairBottom = front.Y / frontDepth + (underbarrel.IsEmpty ? 0.045f : -0.012f - underbarrelHeight) / pairDepth;
            var pair = new RectangleF(front.X / frontDepth - pairWidth / 2, pairBottom, pairWidth, pairHeight / pairDepth);
            for (int attempt = 0; attempt < count; attempt++)
                for (int previous = 0; previous < count; previous++)
                {
                    float parallax = Math.Min(0.14f, 0.26f * MathF.Abs(1 / pairDepth - 1 / depths[previous]));
                    RectangleF other = RectangleF.Inflate(placed[previous], 0.045f + 0.45f * parallax, 0.026f + parallax);
                    if (pair.IntersectsWith(other)) pair.X = other.Left - pair.Width;
                }
            Vector3 pairCenter = eye + Vector3.Transform(new Vector3(
                (pair.X + pair.Width / 2) * pairDepth, (pair.Y + pair.Height / 2) * pairDepth, -pairDepth), rotation);
            Pose pairPose = AngleWeaponPanel(head, facing with { X = pairCenter.X, Y = pairCenter.Y, Z = pairCenter.Z }, rotation);
            Vector3 pairUp = Vector3.Transform(Vector3.UnitY, new Quaternion(pairPose.Qx, pairPose.Qy, pairPose.Qz, pairPose.Qw));
            float panelUnits = units * pairDepth;
            if (!silencer.IsEmpty)
                sections[count++] = AtFrontCard(silencer, pairPose, pairCenter + pairUp * ((underbarrelHeight + gap) / 2), panelUnits);
            if (!underbarrel.IsEmpty)
                sections[count++] = AtFrontCard(underbarrel, pairPose, pairCenter - pairUp * ((silencerHeight + gap) / 2), panelUnits);
            return count;
        }

        private const float FrontCardGap = 0.014f;

        private static MenuSection AtFrontCard(Rectangle bounds, Pose plane, Vector3 center, float units) =>
            new(plane with { X = center.X, Y = center.Y, Z = center.Z }, bounds.X, bounds.Width,
                bounds.Width * units, bounds.Height * units, bounds.Y, bounds.Height);

        private static Pose AngleWeaponPanel(Pose head, Pose panel, Quaternion rotation)
        {
            if (!FaceMenuTowardHead(head, new Vector3(panel.X, panel.Y, panel.Z), out Pose facingEye)) return panel;
            var towardEye = new Quaternion(facingEye.Qx, facingEye.Qy, facingEye.Qz, facingEye.Qw);
            const float maxTurn = 12 * MathF.PI / 180;
            float turn = 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(rotation, towardEye))));
            Quaternion angled = Quaternion.Slerp(rotation, towardEye, turn > maxTurn ? maxTurn / turn : 1);
            return panel with { Qx = angled.X, Qy = angled.Y, Qz = angled.Z, Qw = angled.W };
        }

        private static Rectangle WeaponGroupBounds(UpgradeSnapshot state, int slot)
        {
            int count = state.Rows.Count(row => row.Slot == slot);
            if (count == 0) return Rectangle.Empty;
            RectangleF first = RowBounds(state, slot, 0), last = RowBounds(state, slot, count - 1);
            return Rectangle.Ceiling(RectangleF.FromLTRB(first.Left - 7, first.Top - 50, last.Right + 7, last.Bottom + 5));
        }

        private static void CheckGroupedWeaponTargets(UpgradeSnapshot state)
        {
            Pose head = new() { Qw = 1, Y = 1.65f };
            Pose grip = new() { Qw = 1, X = 0.19f, Y = 1.31f, Z = -0.43f };
            Span<MenuSection> panels = stackalloc MenuSection[5];
            foreach (var (yaw, pitch, roll) in new[] { (-1.30f, -0.3f, 0f), (0f, 0.25f, 0f), (1.20f, -0.15f, -0.45f), (1.42f, 0.42f, 0.35f) })
            {
                Quaternion angle = Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);
                int count = PlaceWeaponSections(head, grip with { Qx = angle.X, Qy = angle.Y, Qz = angle.Z, Qw = angle.W },
                    null, state, panels);
                if (count != 5) throw new InvalidOperationException("Weapon Setup did not place all attachment groups.");
                CheckMenuTargets(state, panels[..count], new Vector3(-0.16f, 1.26f, -0.17f));
                MenuSection close = panels[2], silencer = panels[3], underbarrel = panels[4];
                Pose plane = underbarrel.Pose, upper = silencer.Pose;
                Quaternion orientation = new(plane.Qx, plane.Qy, plane.Qz, plane.Qw);
                Vector3 offset = Vector3.Transform(new Vector3(upper.X - plane.X, upper.Y - plane.Y, upper.Z - plane.Z),
                    Quaternion.Conjugate(orientation));
                if (Quaternion.Dot(orientation, new Quaternion(upper.Qx, upper.Qy, upper.Qz, upper.Qw)) < 0.9999f ||
                    MathF.Abs(offset.X) > 0.001f || MathF.Abs(offset.Z) > 0.001f ||
                    MathF.Abs(offset.Y - (silencer.Height + underbarrel.Height) / 2 - FrontCardGap) > 0.001f)
                    throw new InvalidOperationException("Silencer drifted from Underbarrel as the weapon turned.");
                if (ProjectedHeight(close, panels[0], head, 0) >= ProjectedHeight(panels[0], panels[0], head, 1))
                    throw new InvalidOperationException("Close overlapped the fire selector.");
            }

            Span<MenuSection> forward = stackalloc MenuSection[5];
            PlaceWeaponSections(head, grip, null, state, forward);
            Quaternion side = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.53f);
            PlaceWeaponSections(head, grip with { Qy = side.Y, Qw = side.W }, null, state, panels);
            foreach (int front in new[] { 3, 4 })
            {
                if (DistanceToViewer(panels[front], panels[0], head) + 0.08f >= DistanceToViewer(forward[front], forward[0], head))
                    throw new InvalidOperationException("A front card did not move closer when the muzzle turned toward the viewer.");
            }

            static float DistanceToViewer(MenuSection section, MenuSection facing, Pose head)
            {
                Pose plane = facing.Pose, card = section.Pose;
                Vector3 normal = Vector3.Transform(Vector3.UnitZ, new Quaternion(plane.Qx, plane.Qy, plane.Qz, plane.Qw));
                return Vector3.Dot(new Vector3(head.X - card.X, head.Y - card.Y, head.Z - card.Z), normal);
            }

            static float ProjectedHeight(MenuSection section, MenuSection facing, Pose head, float edge)
            {
                Pose plane = facing.Pose;
                Vector3 point = SectionPoint(section, new Vector2(0.5f, edge)) - new Vector3(head.X, head.Y, head.Z);
                var inView = Vector3.Transform(point, Quaternion.Conjugate(new Quaternion(plane.Qx, plane.Qy, plane.Qz, plane.Qw)));
                return inView.Y / -inView.Z;
            }
        }

        private static void CheckModulesHandTargets(UpgradeSnapshot state)
        {
            Pose head = new() { Qw = 1, Y = 1.65f };
            Pose hand = new() { Qw = 1, X = -0.24f, Y = 1.24f, Z = -0.43f };
            if (!TryPlaceModulesPanel(head, hand, out Pose panel) || panel.Y != head.Y ||
                MathF.Abs(new Vector2(panel.X - hand.X, panel.Z - hand.Z).Length() - 0.055f) > 0.001f)
                throw new InvalidOperationException("Modules did not open above the hand at the requested reach.");
            var distance = Vector3.Distance(new Vector3(panel.X, panel.Y, panel.Z), new Vector3(head.X, head.Y, head.Z));
            float width = ModulesPanelWidth(distance);
            var (left, right) = ModulesSurfaces(panel, width, 0);
            if (MathF.Abs(width / Math.Clamp(0.86f * distance, 0.35f, 0.60f) - 1.18f) > 0.001f)
                throw new InvalidOperationException("Modules did not scale up by 18 percent.");
            Vector3 leftEdge = SectionPoint(left, new Vector2(0, 0));
            Vector3 seam = SectionPoint(left, new Vector2(1, 0));
            Vector3 rightEdge = SectionPoint(right, new Vector2(1, 0));
            if (leftEdge.Y != rightEdge.Y || leftEdge.Z <= seam.Z || rightEdge.Z <= seam.Z)
                throw new InvalidOperationException("Modules did not have level, inward-facing edges.");
            CheckMenuTargets(state, stackalloc MenuSection[] { left, right }, new Vector3(-0.22f, 1.22f, -0.16f));
        }
    }
}
