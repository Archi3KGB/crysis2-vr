using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static unsafe partial class Program
{
    private static class TacticalVisorLayout
    {
        public const int ScanWidth = 256, ScanHeight = 192, MarkerSize = 128;
        private static readonly Color Scan = Color.FromArgb(169, 230, 209);
        private static readonly Color Available = Color.FromArgb(158, 209, 189);
        private static readonly Color Tagged = Color.FromArgb(184, 243, 218);
        private static readonly Color RangeInk = Color.FromArgb(223, 237, 232);
        private static readonly Color Shadow = Color.FromArgb(216, 5, 18, 17);

        public static Bitmap DrawScan(int metres, VrLanguage language)
        {
            var bitmap = new Bitmap(ScanWidth, ScanHeight, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            const int halfWidth = 78, halfHeight = 53, arm = 28, chamfer = 10;
            for (int x = -1; x <= 1; x += 2)
            {
                for (int y = -1; y <= 1; y += 2)
                {
                    Stroke(graphics, Scan, 5, new PointF[]
                    {
                        new(128 + x * (halfWidth - arm), 77 + y * halfHeight),
                        new(128 + x * (halfWidth - chamfer), 77 + y * halfHeight),
                        new(128 + x * halfWidth, 77 + y * (halfHeight - chamfer)),
                        new(128 + x * halfWidth, 77 + y * (halfHeight - arm))
                    });
                }
            }
            if (metres >= -1)
            {
                string label = metres == -1 ? "∞" : FormattableString.Invariant($"{metres} {VrText(language, "m", "м")}");
                using var font = new FontFamily("Consolas");
                using var format = new StringFormat(StringFormat.GenericTypographic)
                {
                    Alignment = StringAlignment.Center
                };
                using var path = new GraphicsPath();
                path.AddString(label, font, (int)FontStyle.Bold, 37, new PointF(128, 137), format);
                using var ink = new SolidBrush(RangeInk);
                using var outline = new Pen(Shadow, 5) { LineJoin = LineJoin.Round };
                graphics.DrawPath(outline, path);
                graphics.FillPath(ink, path);
            }
            return bitmap;
        }

        public enum MarkerKind
        {
            Item, Enemy, Ammo, Weapon, Waypoint, Route, Arrow
        }

        private static readonly Color Amber = Color.FromArgb(255, 208, 113);

        public static Bitmap DrawMarker(MarkerKind kind, bool tagged)
        {
            var bitmap = new Bitmap(MarkerSize, MarkerSize, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (kind >= MarkerKind.Waypoint)
            {
                // Navigation is drawn in pixel-aspect-correct coordinates by the native HUD.
                g.ScaleTransform(MarkerSize / 96f, MarkerSize / 96f);
                DrawNavigation(g, kind, tagged);
                return bitmap;
            }

            // The stock side-by-side icon slots are about twice as tall as they are wide.
            g.TranslateTransform(MarkerSize / 2f, MarkerSize / 2f);
            g.ScaleTransform(MarkerSize / 96f * 0.88f, MarkerSize / 96f * 0.48f);
            g.TranslateTransform(-48, -48);
            Color ink = tagged ? Tagged : Available;
            int lift = tagged ? -7 : 0;
            var position = g.Save();
            g.TranslateTransform(0, lift);
            switch (kind)
            {
                case MarkerKind.Weapon:
                    Stroke(g, ink, 5, new PointF[]
                    {
                        new(13, 43), new(29, 43), new(36, 35), new(59, 35),
                        new(65, 41), new(84, 41), new(84, 49), new(58, 49),
                        new(49, 61), new(37, 61), new(39, 49), new(26, 52), new(13, 52), new(13, 43)
                    });
                    break;
                case MarkerKind.Ammo:
                    for (int x = 29; x <= 67; x += 19)
                    {
                        Stroke(g, ink, 4.5f, new PointF[]
                        {
                            new(x - 5, 60), new(x - 5, 40), new(x, 31), new(x + 5, 40),
                            new(x + 5, 60), new(x - 5, 60)
                        });
                    }
                    break;
                case MarkerKind.Item:
                    Stroke(g, ink, 5, new PointF[]
                    {
                        new(22, 37), new(33, 27), new(63, 27), new(74, 37), new(74, 61),
                        new(64, 69), new(32, 69), new(22, 61), new(22, 37)
                    });
                    Stroke(g, ink, 5, new PointF[] { new(24, 42), new(72, 42) });
                    Stroke(g, ink, 5, new PointF[] { new(43, 49), new(53, 49) });
                    break;
                case MarkerKind.Enemy:
                    Stroke(g, ink, 5, new PointF[]
                    {
                        new(38, 27), new(58, 27), new(64, 35), new(62, 48),
                        new(55, 54), new(41, 54), new(34, 48), new(32, 35), new(38, 27)
                    });
                    Stroke(g, ink, 6, new PointF[] { new(23, 71), new(31, 62), new(41, 60) });
                    Stroke(g, ink, 6, new PointF[] { new(55, 60), new(65, 62), new(73, 71) });
                    break;
            }
            g.Restore(position);
            if (tagged) FillTag(g, ink, 48, 75, 7);
            return bitmap;
        }

        private static void DrawNavigation(Graphics g, MarkerKind kind, bool tagged)
        {
            switch (kind)
            {
                case MarkerKind.Waypoint:
                    Stroke(g, Amber, 5, new PointF[]
                    {
                        new(48, 13), new(71, 35), new(71, 60), new(48, 83),
                        new(25, 60), new(25, 35), new(48, 13)
                    });
                    FillTag(g, Amber, 48, 48, 9);
                    break;
                case MarkerKind.Route:
                    Stroke(g, Amber, 7, new PointF[] { new(25, 72), new(25, 52), new(60, 52), new(60, 24) });
                    Stroke(g, Amber, 7, new PointF[] { new(47, 37), new(60, 24), new(73, 37) });
                    if (tagged) FillTag(g, Amber, 68, 69, 8);
                    break;
                case MarkerKind.Arrow:
                    // The artwork points right at zero degrees. The engine supplies the heading.
                    Stroke(g, Amber, 8, new PointF[] { new(36, 21), new(66, 48), new(36, 75) });
                    break;
            }
        }

        private static void FillTag(Graphics g, Color ink, int x, int y, int size)
        {
            PointF[] points = { new(x, y - size), new(x + size, y), new(x, y + size), new(x - size, y) };
            using var backing = new Pen(Shadow, 4) { LineJoin = LineJoin.Round };
            using var fill = new SolidBrush(ink);
            g.DrawPolygon(backing, points);
            g.FillPolygon(fill, points);
        }

        private static void Outline(Graphics g, Color ink, float width, PointF[] polygon) =>
            Stroke(g, ink, width, polygon);
        private static void Stroke(Graphics graphics, Color color, float width, PointF[] points)
        {
            using var backing = new Pen(Shadow, width + 4) { LineJoin = LineJoin.Round };
            using var line = new Pen(color, width) { LineJoin = LineJoin.Round };
            graphics.DrawLines(backing, points);
            graphics.DrawLines(line, points);
        }
    }
}
