using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;

internal static unsafe partial class Program
{
    private enum WristFireMode : byte { None, Single, Burst, Auto, Alternate }
    private enum WristSuitMode : byte { None, Armor, Cloak }
    private readonly record struct WristStatus(WristFireMode Fire, WristSuitMode Suit, bool Visor, bool Nanovision);

    private static class WristHud
    {
        public const int Width = 840, Height = 288;
        public const float WidthMeters = 0.134f, HeightMeters = WidthMeters * Height / Width;
        private static readonly Color Ink = Color.FromArgb(230, 244, 250, 252);
        private static readonly Color CyanInk = Color.FromArgb(230, 128, 221, 240);
        private static readonly Color Track = Color.FromArgb(230, 35, 71, 93);
        private static readonly Color Edge = Color.FromArgb(230, 112, 184, 208);

        public static bool TryPlace(Pose eye, StereoForearmPose? forearm, out Pose panel)
        {
            panel = default;
            if (forearm is not StereoForearmPose arm) return false;
            Vector3 direction = arm.Wrist - arm.Elbow;
            float length = direction.Length();
            if (!(length is >= 0.09f and <= 0.65f && arm.Radius is >= 0.015f and <= 0.065f)) return false;
            Vector3 along = direction / length;
            // Place the display on the upper side of the forearm, a quarter-turn from the hand-back normal.
            Vector3 outward = Vector3.Cross(along, arm.Dorsal);
            if (!(outward.LengthSquared() >= 0.04f && outward.LengthSquared() <= 1.6f)) return false;
            outward = Vector3.Normalize(outward);
            Vector3 center = arm.Wrist - along * MathF.Min(0.074f, length * 0.42f) + outward * (arm.Radius + 0.001f);
            if (!(center.LengthSquared() is >= 0.015f and <= 2.25f) || Vector3.Dot(outward, -center) <= 0.005f)
                return false;

            Vector3 up = Vector3.Cross(outward, along);
            Quaternion surface = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                along.X, along.Y, along.Z, 0, up.X, up.Y, up.Z, 0, outward.X, outward.Y, outward.Z, 0, 0, 0, 0, 1));
            Quaternion eyeRotation = new(eye.Qx, eye.Qy, eye.Qz, eye.Qw);
            if (!(eyeRotation.LengthSquared() is >= 0.95f and <= 1.05f)) return false;
            Vector3 point = Vector3.Transform(center, eyeRotation) + new Vector3(eye.X, eye.Y, eye.Z);
            if (!float.IsFinite(point.LengthSquared())) return false;
            Quaternion rotation = Quaternion.Normalize(eyeRotation * surface);
            panel = new Pose { X = point.X, Y = point.Y, Z = point.Z, Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W };
            return true;
        }

        public static void CheckPlacement()
        {
            Pose eye = new() { Qw = 1, Y = 1.6f };
            StereoForearmPose arm = new(new Vector3(-0.14f, -0.24f, -0.53f),
                new Vector3(-0.40f, -0.24f, -0.53f), -Vector3.UnitZ, 0.031f);
            if (!TryPlace(eye, arm, out Pose cuff) || TryPlace(eye, null, out _) ||
                TryPlace(eye, arm with { Dorsal = Vector3.UnitZ }, out _) ||
                MathF.Abs(cuff.X - (arm.Wrist.X - 0.074f)) > 0.0001f ||
                MathF.Abs(cuff.Y - (eye.Y + arm.Wrist.Y + arm.Radius + 0.001f)) > 0.0001f ||
                MathF.Abs(cuff.Z - arm.Wrist.Z) > 0.0001f)
                throw new InvalidOperationException("Forearm surface placement or occlusion failed.");
            Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f);
            Pose turned = eye with { Qy = turn.Y, Qw = turn.W };
            if (!TryPlace(turned, arm, out Pose transformed) ||
                Vector3.Distance(new Vector3(transformed.X, transformed.Y - eye.Y, transformed.Z),
                    Vector3.Transform(new Vector3(cuff.X, cuff.Y - eye.Y, cuff.Z), turn)) > 0.0001f)
                throw new InvalidOperationException("Forearm did not follow the stereo frame's camera pose.");
        }

        public static Bitmap Draw(EquipmentStatus equipment, WristStatus status, float energy,
            int warningPulse = 0, VrLanguage language = VrLanguage.English)
        {
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(3, 3);
            using var white = new SolidBrush(Ink);
            using var cyan = new SolidBrush(CyanInk);
            using var outline = new Pen(Edge, 2);
            using var pen = new Pen(CyanInk, 2.05f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var dark = new SolidBrush(Color.FromArgb(155, 6, 15, 22));
            g.DrawLines(outline, new PointF[] { new(24, 8), new(3, 8), new(3, 84), new(24, 84) });
            if (equipment.HasAmmo)
            {
                string rounds = equipment.Magazine.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string reserve = FormattableString.Invariant($"/ {equipment.Reserve}");
                using var first = new Font("Segoe UI", rounds.Length > 2 ? 32 : 41, FontStyle.Bold, GraphicsUnit.Pixel);
                using var second = new Font("Segoe UI", reserve.Length > 5 ? 23 : 28, FontStyle.Bold, GraphicsUnit.Pixel);
                using var count = new Font("Segoe UI", 27, FontStyle.Bold, GraphicsUnit.Pixel);
                g.DrawString(rounds, first, dark, 29, 2, StringFormat.GenericTypographic);
                g.DrawString(rounds, first, white, 28, 1, StringFormat.GenericTypographic);
                float reserveX = 31 + g.MeasureString(rounds, first, 128, StringFormat.GenericTypographic).Width;
                g.DrawString(reserve, second, cyan, reserveX, 12, StringFormat.GenericTypographic);
                g.DrawEllipse(pen, 212, 18, 15, 19);
                g.DrawLines(pen, new PointF[] { new(215, 17), new(215, 12), new(221, 12), new(224, 18), new(227, 16), new(225, 10) });
                g.DrawString(equipment.Belt.ToString(System.Globalization.CultureInfo.InvariantCulture), count, white, 237, 9, StringFormat.GenericTypographic);
                DrawFire(g, cyan, pen, status.Fire);
            }

            if (equipment.HasEnergy)
            {
                DrawEnergy(g, energy, warningPulse, language);
            }

            if (status.Suit != WristSuitMode.None)
                DrawStatus(g, cyan, pen, (int)status.Suit, 211, 53);
            if (status.Visor)
                DrawStatus(g, cyan, pen, 3, 235, 53);
            if (status.Nanovision)
                DrawStatus(g, cyan, pen, 4, 259, 53);
            return bitmap;
        }

        private static void DrawEnergy(Graphics g, float energy, int pulse, VrLanguage language)
        {
            bool warning = pulse > 0;
            using var fill = new SolidBrush(warning ? Color.FromArgb(230, 164 + pulse * 27, 56 + pulse * 14, 53 + pulse * 8) : CyanInk);
            using var empty = new SolidBrush(warning ? Color.FromArgb(230, 47 + pulse * 29, 29, 41) : Track);
            float filled = 18 * Math.Clamp(energy, 0, 100) / 100f;
            for (int i = 0; i < 18; i++)
            {
                float x = 30 + i * 9.7f;
                // Index zero is at the elbow end, so the wrist-end bars empty first.
                float width = 7 * Math.Clamp(filled - i, 0, 1);
                if (width > 0) g.FillRectangle(fill, x, 58, width, 25);
                if (width < 7) g.FillRectangle(empty, x + width, 58, 7 - width, 25);
            }

            if (!warning) return;
            string text = VrText(language, "LOW ENERGY", "МАЛО ЭНЕРГИИ");
            using var font = new Font("Segoe UI", 14, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center };
            using var shadow = new SolidBrush(Color.FromArgb(220, 15, 6, 11));
            using var notice = new SolidBrush(Color.FromArgb(230, 255, 155, 146));
            g.DrawString(text, font, shadow, 116, 43, format);
            g.DrawString(text, font, notice, 116, 42, format);
        }
        private static void DrawFire(Graphics g, Brush ink, Pen pen, WristFireMode mode)
        {
            if (mode == WristFireMode.Alternate)
            {
                g.DrawPolygon(pen, new PointF[] { new(183, 18), new(191, 27), new(183, 36), new(175, 27) });
                return;
            }
            int count = mode switch { WristFireMode.Single => 1, WristFireMode.Burst => 3, WristFireMode.Auto => 5, _ => 0 };
            for (int i = 0; i < count; i++)
            {
                float x = 184 + (i - (count - 1) * 0.5f) * 7;
                g.FillPolygon(ink, new PointF[] { new(x, 18), new(x + 2.6f, 22), new(x + 2.6f, 33), new(x - 2.6f, 33), new(x - 2.6f, 22) });
            }
        }

        private static void DrawStatus(Graphics g, Brush ink, Pen pen, int icon, float x, float y)
        {
            var placement = g.Save();
            g.TranslateTransform(x, y);
            switch (icon)
            {
                case 1:
                    g.DrawPolygon(pen, new PointF[] { new(1, 4), new(11, 1), new(21, 4), new(19, 13), new(16, 18), new(11, 22), new(6, 18), new(3, 13) });
                    g.DrawLines(pen, new PointF[] { new(5, 8), new(11, 12), new(17, 8) });
                    g.DrawLines(pen, new PointF[] { new(7, 13), new(11, 16), new(15, 13) });
                    break;
                case 2:
                    g.DrawLines(pen, new PointF[] { new(2, 20), new(3, 15), new(8, 12), new(6, 9), new(6, 5), new(9, 2), new(13, 2), new(16, 5), new(16, 8) });
                    g.FillRectangle(ink, 12, 11, 3, 3);
                    g.FillRectangle(ink, 17, 15, 4, 4);
                    g.FillRectangle(ink, 20, 8, 2.5f, 2.5f);
                    g.FillRectangle(ink, 10, 18, 2.5f, 2.5f);
                    break;
                case 3:
                    g.DrawLines(pen, new PointF[] { new(2, 8), new(2, 3), new(6, 3) });
                    g.DrawLines(pen, new PointF[] { new(17, 3), new(21, 3), new(21, 8) });
                    g.DrawLines(pen, new PointF[] { new(2, 15), new(2, 20), new(6, 20) });
                    g.DrawLines(pen, new PointF[] { new(17, 20), new(21, 20), new(21, 15) });
                    g.DrawEllipse(pen, 7, 7, 9, 9);
                    g.FillEllipse(ink, 10, 10, 3, 3);
                    break;
                case 4:
                    for (int offset = 3; offset < 18; offset += 7)
                        g.DrawLines(pen, new PointF[] { new(offset, 17), new(offset - 1.4f, 13), new(offset + 1.6f, 8), new(offset, 4) });
                    g.DrawLine(pen, 2, 21, 21, 21);
                    break;
            }
            g.Restore(placement);
        }
    }
}

