using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

internal static unsafe partial class Program
{
    private sealed record MenuArtwork(Bitmap Image, Rectangle? Highlight) : IDisposable
    {
        public void Save(string path, ImageFormat format)
        {
            if (Highlight is not Rectangle row)
            {
                Image.Save(path, format);
                return;
            }

            using var preview = (Bitmap)Image.Clone();
            using (var graphics = Graphics.FromImage(preview))
                VrMenuSurface.DrawGlow(graphics, row);
            preview.Save(path, format);
        }

        public void Dispose() => Image.Dispose();
    }

    private sealed class VrMenuSurface : IDisposable
    {
        public const int Width = 1140, Height = 720;
        public const int GlowWidth = 256, GlowHeight = 48;
        private static readonly Color Mint = Color.FromArgb(171, 236, 204);
        private static readonly Color Steel = Color.FromArgb(100, 139, 163);
        private static readonly Lazy<Bitmap> Backdrop = new(CreateBackdrop);
        private Bitmap image = new(Width, Height, PixelFormat.Format32bppArgb);
        private readonly Graphics graphics;
        private readonly Font text = new("Segoe UI", 25, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font nav = new("Segoe UI", 27, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font compactNav = new("Segoe UI", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font heading = new("Segoe UI", 40, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly SolidBrush ink = new(Color.FromArgb(237, 244, 250));
        private readonly SolidBrush muted = new(Color.FromArgb(174, 194, 211));
        private readonly SolidBrush accent = new(Mint);
        private readonly SolidBrush navInk = new(Color.FromArgb(182, 216, 202));
        private Rectangle? highlight;

        public VrMenuSurface()
        {
            graphics = Graphics.FromImage(image);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.DrawImageUnscaled(Backdrop.Value, 0, 0);
        }

        private static Bitmap CreateBackdrop()
        {
            var image = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(image);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var boundary = new GraphicsPath();
            boundary.AddRectangle(new Rectangle(0, 0, Width, Height));
            using var haze = new PathGradientBrush(boundary)
            {
                CenterColor = Color.FromArgb(247, 8, 16, 26),
                SurroundColors = new[] { Color.FromArgb(0, 8, 16, 26) },
                FocusScales = new(0.86f, 0.86f),
                CenterPoint = new(Width * 0.53f, Height * 0.48f)
            };
            graphics.FillPath(haze, boundary);

            const float radius = 26;
            float spacing = MathF.Sqrt(3) * radius;
            for (int column = 10; column < 31; ++column)
            {
                float x = column * radius * 1.5f;
                for (int row = 0; row < 17; ++row)
                {
                    float y = (row + (column % 2 == 0 ? 0.5f : 0)) * spacing;
                    float dx = (x - Width * 0.78f) / (Width * 0.46f);
                    float dy = (y - Height * 0.44f) / (Height * 0.49f);
                    float edgeFade = Math.Clamp(MathF.Min(Width - x, MathF.Min(y, Height - y)) / 97f, 0, 1);
                    int opacity = (int)(37 * edgeFade * MathF.Max(0, 1 - MathF.Sqrt(dx * dx + dy * dy)));
                    if (opacity == 0) continue;
                    var hex = Hexagon(new RectangleF(x - radius, y - spacing / 2, 2 * radius, spacing));
                    using var edge = new Pen(Color.FromArgb(opacity, 123, 170, 203), 1);
                    graphics.DrawPolygon(edge, hex);
                }
            }
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.FillRectangle(Brushes.Transparent, 0, 0, Width, 2);
            graphics.FillRectangle(Brushes.Transparent, 0, Height - 2, Width, 2);
            graphics.FillRectangle(Brushes.Transparent, 0, 0, 2, Height);
            graphics.FillRectangle(Brushes.Transparent, Width - 2, 0, 2, Height);
            return image;
        }

        public void Header(string context)
        {
            var mark = new Rectangle(26, 18, 42, 36);
            using var markFill = new SolidBrush(Color.FromArgb(73, 107, 173, 210));
            graphics.FillPolygon(markFill, Corners(mark, 7));
            for (int i = 0; i < 3; ++i)
            {
                int x = 36 + 4 * (2 - i), y = 26 + i * 6;
                graphics.FillPolygon(accent, new Point[] { new(x, y), new(x + 14, y),
                    new(x + 12, y + 3), new(x - 2, y + 3) });
            }
            Text("CRYSIS 2 VR", new(83, 10, 315, 53));
            if (context.Length > 0) Text(context, new(402, 10, 704, 53), muted: true, end: true);
        }

        public void Footer(string message)
        {
            if (message.Length > 0) Text(message, new(282, 605, 824, 30), muted: true);
        }

        public void Rail(Rectangle bounds)
        {
            using var rule = new Pen(Color.FromArgb(73, 119, 165, 193));
            graphics.DrawLine(rule, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom);
        }

        public void Section(Rectangle bounds)
        {
            using var fill = new LinearGradientBrush(bounds, Color.FromArgb(145, 22, 40, 57),
                Color.FromArgb(12, 11, 21, 32), LinearGradientMode.Horizontal);
            graphics.FillRectangle(fill, bounds);
            using var edge = new LinearGradientBrush(bounds, Color.FromArgb(136, 156, 210, 233),
                Color.Transparent, LinearGradientMode.Horizontal);
            graphics.FillRectangle(edge, bounds.X, bounds.Y, bounds.Width, 1);
        }

        public void SaveRow(Rectangle box,string title,string file,string date,bool pointed)
        {
            if(pointed)highlight=Rectangle.Inflate(box,0,-2);
            string place=SavePreview.Describe(file,out string time,out string number);
            using var shot=SavePreview.Picture(file);
            var thumb=new Rectangle(box.Left+10,box.Top+3,108,61);
            if(shot!=null)graphics.DrawImage(shot,thumb);
            else{
                using var fill=new SolidBrush(Color.FromArgb(145,23,51,66));
                graphics.FillRectangle(fill,thumb);
                Write(number.Length>0?number:"START",thumb,compactNav,accent,true,false);
            }
            using var small=new Font("Segoe UI",20,FontStyle.Regular,GraphicsUnit.Pixel);
            Write(title,new Rectangle(box.X+131,box.Y,box.Width-355,34),compactNav,pointed?ink:navInk,false,false);
            Write(place,new Rectangle(box.X+131,box.Y+32,box.Width-355,32),small,ink,false,false);
            Write(date,new Rectangle(box.Right-234,box.Y,219,34),small,muted,false,true);
            Write((shot!=null?number+"    ":"")+time,new Rectangle(box.Right-230,box.Y+32,215,32),small,accent,false,true);
        }

        public void Navigation(Rectangle box, string label, bool pointed)
        {
            if (pointed) highlight = Rectangle.Inflate(box, 0, -3);
            Write(label, new Rectangle(box.X + 15, box.Y, box.Width - 29, box.Height),
                box.Width < 270 ? compactNav : nav, pointed ? ink : navInk);
        }

        public void Setting(Rectangle box)
        {
            using var rule = new LinearGradientBrush(box, Color.FromArgb(70, 113, 148, 174),
                Color.FromArgb(8, 113, 148, 174), LinearGradientMode.Horizontal);
            graphics.FillRectangle(rule, box.Left, box.Top, box.Width, 1);
        }

        public void Button(Rectangle box, string label, bool pointed, bool center = false,
            bool badge = false, bool active = false, bool confirm = false)
        {
            var shape = Corners(Rectangle.Inflate(box, -2, -2), Math.Min(9, box.Height / 4));
            Color edge = confirm ? Color.FromArgb(pointed ? 249 : 180, 234, 174, 113) :
                Color.FromArgb(pointed || active ? 242 : 172, pointed || active ? Mint : Steel);
            using var fill = new LinearGradientBrush(box,
                confirm ? Color.FromArgb(pointed ? 235 : 202, 81, 54, 34) :
                    pointed || active ? Color.FromArgb(231, 45, 76, 93) : Color.FromArgb(228, 35, 55, 76),
                confirm ? Color.FromArgb(243, 43, 32, 23) : Color.FromArgb(245, 14, 24, 37),
                LinearGradientMode.Vertical);
            using var border = new Pen(edge, pointed || active ? 2f : 1.25f);
            graphics.FillPolygon(fill, shape);
            graphics.DrawPolygon(border, shape);
            if (badge)
            {
                const int size = 22;
                var socket = new RectangleF(box.X + 16, box.Y + (box.Height - size * 0.866f) / 2,
                    size, size * 0.866f);
                graphics.DrawPolygon(border, Hexagon(socket));
                if (active) graphics.FillPolygon(accent, Hexagon(RectangleF.Inflate(socket, -5, -4.33f)));
            }
            if (label != null)
                Text(label, new(box.X + (badge ? 49 : 11), box.Y,
                    box.Width - (badge ? 60 : 22), box.Height), center: center);
        }

        private static Point[] Corners(Rectangle r, int c) => new Point[] {
            new(r.Left+c,r.Top),new(r.Right-c,r.Top),new(r.Right,r.Top+c),
            new(r.Right,r.Bottom-c),new(r.Right-c,r.Bottom),new(r.Left+c,r.Bottom),
            new(r.Left,r.Bottom-c),new(r.Left,r.Top+c)
        };

        private static PointF[] Hexagon(RectangleF r) => new PointF[] {
            new(r.Left+r.Width*.25f,r.Top),new(r.Left+r.Width*.75f,r.Top),new(r.Right,r.Top+r.Height*.5f),
            new(r.Left+r.Width*.75f,r.Bottom),new(r.Left+r.Width*.25f,r.Bottom),new(r.Left,r.Top+r.Height*.5f)
        };

        public static Bitmap GlowTexture()
        {
            var image = new Bitmap(GlowWidth, GlowHeight, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(image);
            DrawGlow(graphics, new(0, 0, GlowWidth, GlowHeight));
            return image;
        }

        public static void DrawGlow(Graphics graphics, Rectangle bounds)
        {
            using var fill = new LinearGradientBrush(bounds, Color.FromArgb(122, 56, 107, 131),
                Color.FromArgb(0, 30, 49, 74), LinearGradientMode.Horizontal);
            graphics.FillRectangle(fill, bounds);
            using var edge = new LinearGradientBrush(bounds, Color.FromArgb(143, 181, 233, 216),
                Color.FromArgb(0, 120, 174, 202), LinearGradientMode.Horizontal);
            graphics.FillRectangle(edge, bounds.X, bounds.Y, bounds.Width, 1);
            graphics.FillRectangle(edge, bounds.X, bounds.Bottom - 1, bounds.Width, 1);
            using var spine = new SolidBrush(Color.FromArgb(235, Mint));
            graphics.FillRectangle(spine, bounds.X, bounds.Y, 2, bounds.Height);
        }

        public void Text(string value, Rectangle bounds, bool title = false, bool muted = false,
            bool center = false, bool end = false) =>
            Write(value, bounds, title ? heading : text, muted ? this.muted : ink, center, end);

        public void Paragraph(string value, Rectangle bounds)
        {
            using var font = new Font("Segoe UI", 22, FontStyle.Regular, GraphicsUnit.Pixel);
            using var wrap = new StringFormat { Trimming = StringTrimming.Word, FormatFlags = StringFormatFlags.LineLimit };
            graphics.DrawString(value, font, muted, bounds, wrap);
        }

        private void Write(string value, Rectangle bounds, Font font, Brush color, bool center = false, bool end = false)
        {
            using var layout = new StringFormat
            {
                LineAlignment = StringAlignment.Center, Alignment = center ? StringAlignment.Center :
                    end ? StringAlignment.Far : StringAlignment.Near,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap
            };
            graphics.DrawString(value, font, color, bounds, layout);
        }

        public void Dialog(string title, string body, Rectangle cancelBox, Rectangle okBox,
            string cancel, string ok, bool hoverCancel, bool hoverOk)
        {
            highlight = null;
            using var scrim = new SolidBrush(Color.FromArgb(172, 2, 4, 7));
            graphics.FillRectangle(scrim, 0, 0, Width, Height);
            var modal = new Rectangle(250, 230, 638, 264);
            using var fill = new LinearGradientBrush(modal, Color.FromArgb(247, 23, 36, 50),
                Color.FromArgb(251, 12, 20, 31), LinearGradientMode.Vertical);
            graphics.FillRectangle(fill, modal);
            using var rail = new LinearGradientBrush(modal, Color.FromArgb(239, 250, 189, 133),
                Color.Transparent, LinearGradientMode.Horizontal);
            graphics.FillRectangle(rail, modal.X, modal.Y, modal.Width, 2);
            Text(title, new(278, 250, 578, 60), title: true);
            using var wrap = new StringFormat { Trimming = StringTrimming.EllipsisWord };
            graphics.DrawString(body, text, muted, new RectangleF(280, 326, 575, 84), wrap);
            Button(cancelBox, cancel, hoverCancel, center: true);
            Button(okBox, ok, hoverOk, center: true, confirm: true);
        }

        public MenuArtwork Take()
        {
            var result = new MenuArtwork(image, highlight);
            image = null;
            return result;
        }

        public void Dispose()
        {
            graphics.Dispose();
            image?.Dispose();
            text.Dispose();
            nav.Dispose();
            compactNav.Dispose();
            heading.Dispose();
            ink.Dispose();
            muted.Dispose();
            accent.Dispose();
            navInk.Dispose();
        }
    }
}

