using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct VisorMarker(int Icon, float X, float Y, float Width,
        float Height, float Angle, float Alpha, float Distance);

    private sealed class TacticalVisorMarkerSource : IDisposable
    {
        private const string Name = @"Local\Crysis2-XR-VisorMarks-v2";
        private const int Revision = 0, Tick = 8, Acknowledged = 16, Count = 24, Data = 32;
        private const int Capacity = 128;
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(Name, Data + Capacity * sizeof(VisorMarker));
        private readonly MemoryMappedViewAccessor view;
        private readonly VisorMarker[] markers = new VisorMarker[Capacity];

        public TacticalVisorMarkerSource() => view = map.CreateViewAccessor();

        public ReadOnlySpan<VisorMarker> Read(long now, out long revision)
        {
            revision = view.ReadInt64(Revision);
            long tick = view.ReadInt64(Tick);
            int count = view.ReadInt32(Count);
            if (revision <= 0 || (revision & 1) != 0 || tick <= 0 || tick > now ||
                now - tick > 250 || count is <= 0 or > Capacity)
                return default;
            view.ReadArray(Data, markers, 0, count);
            return view.ReadInt64(Revision) == revision ? markers.AsSpan(0, count) : default;
        }

        public void Acknowledge(bool displayed, long now) =>
            view.Write(Acknowledged, displayed ? now : 0L);

        public void Dispose()
        {
            Acknowledge(false, 0);
            view.Dispose();
            map.Dispose();
        }
    }

    private static class TacticalVisorMarkerPanel
    {
        private const float StockWidth = 800, StockHeight = 600;
        public const int Width = 1200, Height = 900;
        private static readonly Lazy<Bitmap[]> icons = new(() => new[]
        {
            Icon(TacticalVisorLayout.MarkerKind.Item), Icon(TacticalVisorLayout.MarkerKind.Enemy),
            Icon(TacticalVisorLayout.MarkerKind.Ammo), Icon(TacticalVisorLayout.MarkerKind.Weapon),
            Icon(TacticalVisorLayout.MarkerKind.Item, true), Icon(TacticalVisorLayout.MarkerKind.Enemy, true),
            Icon(TacticalVisorLayout.MarkerKind.Ammo, true), Icon(TacticalVisorLayout.MarkerKind.Weapon, true),
            Icon(TacticalVisorLayout.MarkerKind.Waypoint), Icon(TacticalVisorLayout.MarkerKind.Route),
            Icon(TacticalVisorLayout.MarkerKind.Route, true), Icon(TacticalVisorLayout.MarkerKind.Arrow)
        });

        private static Bitmap Icon(TacticalVisorLayout.MarkerKind kind, bool tagged = false) =>
            TacticalVisorLayout.DrawMarker(kind, tagged);

        public static Bitmap Draw(ReadOnlySpan<VisorMarker> markers, VrLanguage language)
        {
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.ScaleTransform(Width / StockWidth, Height / StockHeight);
            using var opacity = new ImageAttributes();
            var colour = new ColorMatrix();
            Bitmap[] sprites = icons.Value;
            using var font = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel);
            using var ink = new SolidBrush(Color.FromArgb(174, 241, 253));
            using var shadow = new SolidBrush(Color.FromArgb(230, 5, 15, 19));
            using var labelFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far };
            foreach (VisorMarker marker in markers)
            {
                if ((uint)marker.Icon >= sprites.Length || marker.Alpha <= 0) continue;
                var sprite = sprites[marker.Icon];
                var state = graphics.Save();
                graphics.TranslateTransform(marker.X + marker.Width / 2, marker.Y + marker.Height / 2);
                graphics.RotateTransform(marker.Angle);
                colour.Matrix33 = marker.Alpha;
                opacity.SetColorMatrix(colour);
                var bounds = Rectangle.Round(new RectangleF(-marker.Width / 2, -marker.Height / 2,
                    marker.Width, marker.Height));
                graphics.DrawImage(sprite, bounds, 0, 0, sprite.Width, sprite.Height, GraphicsUnit.Pixel, opacity);
                graphics.Restore(state);
            }

            var occupied = new List<RectangleF>();
            string unit = VrText(language, "m", "м");
            foreach (VisorMarker marker in markers.ToArray().Where(marker => marker.Distance > 0)
                .OrderBy(marker => marker.Distance))
            {
                string distance = FormattableString.Invariant($"{marker.Distance:0.0} {unit}");
                var at = new PointF(marker.X + marker.Width / 2, marker.Y + 3);
                SizeF size = graphics.MeasureString(distance, font);
                var bounds = new RectangleF(at.X - size.Width / 2 - 2, at.Y - size.Height,
                    size.Width + 4, size.Height + 1);
                if (occupied.Any(label => label.IntersectsWith(bounds))) continue;
                occupied.Add(bounds);
                graphics.DrawString(distance, font, shadow, new PointF(at.X + 1, at.Y + 1), labelFormat);
                graphics.DrawString(distance, font, ink, at, labelFormat);
            }
            return bitmap;
        }
    }
}
