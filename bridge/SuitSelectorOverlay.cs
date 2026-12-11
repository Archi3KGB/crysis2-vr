using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed class SuitSelectorOverlay : IDisposable
    {
        private const int Width = 960, Height = 600;
        private const float WidthMeters = 0.9f;
        private readonly nint instance, context, chain;
        private readonly SwapImage[] images;
        private readonly bool rgba;
        private readonly byte[][] art = new byte[16][];
        private (SuitChoice Choice, VrLanguage Language, bool Confirmed)? uploaded;

        public SuitSelectorOverlay(nint instance, nint session, nint context)
        {
            this.instance = instance;
            this.context = context;
            chain = CreateTestSwapchain(instance, session, Width, Height, false, out long format);
            rgba = format is 28 or 29;
            try
            {
                Check(xrEnumerateSwapchainImages(chain, 0, out uint count, null), "Count suit selector images", instance);
                if (count == 0 || count > 64) throw new InvalidOperationException("Invalid suit selector image count.");
                images = new SwapImage[count];
                for (int i = 0; i < images.Length; i++) images[i].Type = 1000027001;
                fixed (SwapImage* target = images)
                    Check(xrEnumerateSwapchainImages(chain, count, out count, target), "Find suit selector images", instance);
            }
            catch
            {
                xrDestroySwapchain(chain);
                throw;
            }
        }

        public void Prepare(nint local, Pose pose, SuitChoice choice, Quad* panel, VrLanguage language, bool confirmed = false)
        {
            if (uploaded != (choice, language, confirmed)) Upload(choice, language, confirmed);
            *panel = new Quad
            {
                Type = 36, Flags = 0x2 | 0x4, Space = local, Eye = 0, Pose = pose,
                Width = WidthMeters, Height = WidthMeters * Height / Width,
                Image = new SubImage { Swapchain = chain, Width = Width, Height = Height }
            };
        }

        private void Upload(SuitChoice choice, VrLanguage language, bool confirmed)
        {
            byte[] pixels = art[8 * (int)language + (confirmed ? 4 : 0) + (int)choice] ??= Rasterize(choice, language, confirmed);
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire suit selector image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for suit selector image", instance);
            try
            {
                var update = (delegate* unmanaged<nint, nint, uint, nint, nint, uint, uint, void>)(*(nint**)context)[48];
                fixed (byte* data = pixels)
                    update(context, images[index].Texture, 0, 0, (nint)data, Width * 4, 0);
            }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release suit selector image", instance);
            }
            uploaded = (choice, language, confirmed);
        }

        private byte[] Rasterize(SuitChoice choice, VrLanguage language, bool confirmed)
        {
            using var image = DrawMenu(choice, language, confirmed);
            var pixels = new byte[Width * Height * 4];
            var bits = image.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(bits.Scan0 + y * bits.Stride, pixels, y * Width * 4, Width * 4);
            }
            finally { image.UnlockBits(bits); }
            if (rgba)
                for (int i = 0; i < pixels.Length; i += 4)
                    (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            return pixels;
        }

        private static readonly PointF Hub = new(480, 300);
        private const float BadgeRadius = 110;
        private const float HexagonHeightRatio = 0.8660254f;

        public static void CheckBadgeEdges()
        {
            PointF[] vertices = Hexagon(0, 0, BadgeRadius);
            for (int i = 0; i < vertices.Length; ++i)
            {
                PointF a = vertices[i], b = vertices[(i + 1) % vertices.Length];
                float x = a.X - b.X, y = a.Y - b.Y;
                if (MathF.Abs(MathF.Sqrt(x * x + y * y) - BadgeRadius) > 0.001f)
                    throw new InvalidOperationException("The suit badge sides must be equal.");
            }
        }

        public static Bitmap DrawMenu(SuitChoice choice, VrLanguage language = VrLanguage.English, bool confirmed = false)
        {
            var image = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(image);
            using var label = new Font("Bahnschrift", 32, FontStyle.Bold, GraphicsUnit.Pixel);
            using var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            DrawOption(graphics, label, align, new PointF(172, 300), new PointF(291, 300), SuitChoice.Armor, choice, language, confirmed);
            DrawOption(graphics, label, align, new PointF(480, 119), new PointF(480, 225), SuitChoice.Upgrades, choice, language, confirmed);
            DrawOption(graphics, label, align, new PointF(632, 474), new PointF(555, 386), SuitChoice.Cloak, choice, language, confirmed);

            Color hubColor = choice == SuitChoice.None ? Color.FromArgb(179, 206, 208) : ModeColor(choice);
            using var hubEdge = new Pen(Color.FromArgb(143, hubColor), 2);
            using var hubCenter = new SolidBrush(Color.FromArgb(224, hubColor));
            graphics.DrawPolygon(hubEdge, Hexagon(Hub.X, Hub.Y, 18));
            graphics.FillPolygon(hubCenter, Hexagon(Hub.X, Hub.Y, 5));
            return image;
        }

        private static Color ModeColor(SuitChoice option) => option switch
        {
            SuitChoice.Armor => Color.FromArgb(120, 199, 235),
            SuitChoice.Cloak => Color.FromArgb(235, 184, 117),
            _ => Color.FromArgb(184, 212, 151)
        };

        private static void DrawOption(Graphics graphics, Font label, StringFormat align, PointF center,
            PointF spokeEnd, SuitChoice option, SuitChoice choice, VrLanguage language, bool confirmed)
        {
            bool selected = option == choice;
            Color accent = ModeColor(option);
            const float halfHeight = BadgeRadius * HexagonHeightRatio;
            PointF[] frame = Hexagon(center.X, center.Y, BadgeRadius);
            var bounds = new RectangleF(center.X - BadgeRadius, center.Y - halfHeight,
                BadgeRadius * 2, halfHeight * 2);

            var spoke = new PointF(spokeEnd.X - Hub.X, spokeEnd.Y - Hub.Y);
            float distance = MathF.Sqrt(spoke.X * spoke.X + spoke.Y * spoke.Y);
            var spokeStart = new PointF(Hub.X + 24 * spoke.X / distance, Hub.Y + 24 * spoke.Y / distance);
            using var connector = new Pen(Color.FromArgb(selected ? 176 : 74, accent), selected ? 2.5f : 1.5f);
            graphics.DrawLine(connector, spokeStart, spokeEnd);
            using var node = new SolidBrush(Color.FromArgb(selected ? 246 : 118, accent));
            graphics.FillPolygon(node, Hexagon(spokeEnd.X, spokeEnd.Y, 4));

            Color top = selected ? Color.FromArgb(124, accent.R / 4, accent.G / 4, accent.B / 4)
                : Color.FromArgb(74, 20, 32, 37);
            Color bottom = selected ? Color.FromArgb(213, 15, 23, 25) : Color.FromArgb(184, 12, 19, 23);
            using var fill = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical);
            graphics.FillPolygon(fill, frame);
            using var outline = new Pen(Color.FromArgb(selected ? 204 : 112, accent), selected ? 2.5f : 1.5f);
            graphics.DrawPolygon(outline, frame);

            // Reinforce two corners at opposite ends so the highlight reads through bright scenery.
            PointF[] trim = Hexagon(center.X, center.Y, BadgeRadius - 7);
            using var corner = new Pen(Color.FromArgb(selected ? 248 : 138, accent), selected ? 4f : 2f);
            DrawCorner(graphics, corner, trim[0], trim[5], trim[1]);
            DrawCorner(graphics, corner, trim[3], trim[2], trim[4]);

            var transform = graphics.Save();
            graphics.TranslateTransform(center.X, center.Y - 23);
            if (selected && confirmed)
            {
                using var rim = new Pen(Color.FromArgb(244, 238, 252, 255), 4.5f);
                graphics.DrawPolygon(rim, Hexagon(center.X, center.Y, BadgeRadius + 4));
            }
            DrawModeIcon(graphics, option, accent, selected);
            graphics.Restore(transform);

            var textBounds = new RectangleF(center.X - 90, center.Y + 16, 180, 36);
            using var shadow = new SolidBrush(Color.FromArgb(194, 4, 9, 12));
            using var foreground = new SolidBrush(selected ? Color.FromArgb(247, 252, 249) : Color.FromArgb(222, 232, 234));
            string caption = option switch
            {
                SuitChoice.Armor => VrText(language, "ARMOR", "БРОНЯ"),
                SuitChoice.Cloak => VrText(language, "CLOAK", "СКРЫТНОСТЬ"),
                _ => VrText(language, "UPGRADES", "МОДУЛИ")
            };
            using var captionFont = new Font(label.FontFamily, language == VrLanguage.Russian ? 25 : label.Size,
                label.Style, GraphicsUnit.Pixel);
            textBounds.Offset(0, 2);
            graphics.DrawString(caption, captionFont, shadow, textBounds, align);
            textBounds.Offset(0, -2);
            graphics.DrawString(caption, captionFont, foreground, textBounds, align);
        }

        private static void DrawCorner(Graphics graphics, Pen pen, PointF point, PointF previous, PointF next)
        {
            const float portion = 0.24f;
            graphics.DrawLines(pen, new PointF[]
            {
                new(point.X + (previous.X - point.X) * portion, point.Y + (previous.Y - point.Y) * portion),
                point,
                new(point.X + (next.X - point.X) * portion, point.Y + (next.Y - point.Y) * portion)
            });
        }

        private static PointF[] Hexagon(float x, float y, float radius)
        {
            float halfHeight = radius * HexagonHeightRatio;
            return new PointF[]
            {
                new(x - radius / 2, y - halfHeight), new(x + radius / 2, y - halfHeight),
                new(x + radius, y), new(x + radius / 2, y + halfHeight),
                new(x - radius / 2, y + halfHeight), new(x - radius, y)
            };
        }

        private static void DrawModeIcon(Graphics graphics, SuitChoice option, Color accent, bool selected)
        {
            using var underlay = new Pen(Color.FromArgb(144, 7, 13, 17), 6);
            using var stroke = new Pen(Color.FromArgb(selected ? 255 : 222, accent), 3);
            using var solid = new SolidBrush(Color.FromArgb(selected ? 255 : 222, accent));

            if (option == SuitChoice.Armor)
            {
                PointF[] shield =
                {
                    new(-25, -18), new(0, -25), new(25, -18), new(21, 7), new(13, 18),
                    new(0, 26), new(-13, 18), new(-21, 7)
                };
                graphics.DrawPolygon(underlay, shield);
                graphics.DrawPolygon(stroke, shield);
                graphics.FillPolygon(solid, new PointF[]
                {
                    new(-15, -10), new(0, -15), new(15, -10), new(0, -1)
                });
                graphics.DrawLines(stroke, new PointF[] { new(-13, 2), new(0, 10), new(13, 2) });
                return;
            }

            if (option == SuitChoice.Cloak)
            {
                PointF[] figure =
                {
                    new(-23, 19), new(-20, 6), new(-11, -1), new(-6, -2),
                    new(-11, -8), new(-11, -17), new(-5, -24), new(5, -24), new(11, -18), new(11, -10)
                };
                graphics.DrawLines(underlay, figure);
                graphics.DrawLines(stroke, figure);
                graphics.DrawLine(stroke, -11, 11, -13, 21);
                graphics.FillPolygon(solid, Hexagon(6, 0, 5));
                graphics.DrawPolygon(stroke, Hexagon(20, 7, 7));
                using var fade = new SolidBrush(Color.FromArgb(selected ? 170 : 128, accent));
                graphics.FillPolygon(fade, Hexagon(9, 15, 6));
                graphics.FillPolygon(fade, Hexagon(26, -8, 4));
                return;
            }

            PointF[] module = Hexagon(0, 0, 26);
            graphics.DrawPolygon(underlay, module);
            graphics.DrawPolygon(stroke, module);
            graphics.DrawLines(stroke, new PointF[] { new(-10, 0), new(0, -8), new(10, 0) });
            graphics.DrawLines(stroke, new PointF[] { new(-10, 10), new(0, 2), new(10, 10) });
        }

        public void Dispose() => xrDestroySwapchain(chain);
    }
}
