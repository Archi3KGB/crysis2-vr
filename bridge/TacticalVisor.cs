using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private readonly record struct VisorRange(int Metres, bool StockHidden);

    private sealed class TacticalVisorSource : IDisposable
    {
        private const string Name = @"Local\Crysis2-XR-TacticalVisor-v1";
        private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(Name, 24);
        private readonly MemoryMappedViewAccessor view;

        public TacticalVisorSource() => view = map.CreateViewAccessor();

        public VisorRange? Read(long now)
        {
            long range = view.ReadInt64(0);
            long tick = range >> 16;
            if (tick <= 0 || tick > now || now - tick > 250) return null;
            int metres = (ushort)range - 1;
            if (metres > 9999) return null;
            long hidden = view.ReadInt64(16);
            return new VisorRange(metres, hidden >= tick - 50 && hidden <= now && now - hidden <= 250);
        }

        public void RequestCenter(bool show, long now) => view.Write(8, show ? now : 0L);

        public void Dispose()
        {
            RequestCenter(false, 0);
            view.Dispose();
            map.Dispose();
        }
    }

    private sealed class TacticalVisorOverlay : IDisposable
    {
        private readonly TacticalVisorSource source = new();
        private readonly VrQuadTexture texture, marksTexture;
        private readonly TacticalVisorMarkerSource marks = new();
        private long nextMarksUpload, uploadedMarksRevision;
        private bool marksShown;
        private int lastMetres = int.MinValue;
        private VrLanguage lastLanguage;
        private bool requested;

        public TacticalVisorOverlay(nint instance, nint session, nint context)
        {
            try
            {
                texture = new VrQuadTexture(instance, session, context,
                    TacticalVisorLayout.ScanWidth, TacticalVisorLayout.ScanHeight);
                marksTexture = new VrQuadTexture(instance, session, context,
                    TacticalVisorMarkerPanel.Width, TacticalVisorMarkerPanel.Height);
            }
            catch
            {
                texture?.Dispose();
                marks.Dispose();
                source.Dispose();
                throw;
            }
        }

        public bool Prepare(nint headSpace, bool active, long now, VrLanguage language, Quad* target)
        {
            VisorRange? range = active ? source.Read(now) : null;
            requested = range.HasValue;
            if (range is not VisorRange sample) return false;
            if (lastMetres != sample.Metres || lastLanguage != language)
            {
                using var image = TacticalVisorLayout.DrawScan(sample.Metres, language);
                texture.Upload(image);
                lastMetres = sample.Metres;
                lastLanguage = language;
            }
            if (!sample.StockHidden) return false;
            *target = texture.Place(headSpace,
                new Pose { Qw = 1, Y = -0.0327f, Z = -2.3f }, 0.44f, 0.33f);
            return true;
        }

        public bool PrepareMarkers(nint headSpace, bool active, EyeView eye, long now, VrLanguage language, Quad* target)
        {
            marksShown = false;
            if (!active || eye.Left >= 0 || eye.Right <= 0 || eye.Up <= 0 || eye.Down >= 0)
                return false;

            var frame = marks.Read(now, out long revision);
            if (frame.IsEmpty) return false;
            if (uploadedMarksRevision == 0 || (uploadedMarksRevision != revision && now >= nextMarksUpload))
            {
                using var image = TacticalVisorMarkerPanel.Draw(frame, language);
                marksTexture.Upload(image);
                uploadedMarksRevision = revision;
                nextMarksUpload = now + 33;
            }

            // Use the same symmetric lens as the game's independent eye renders.
            const float depth = 5f;
            float halfWidth = depth * MathF.Tan(MathF.Max(-eye.Left, eye.Right));
            float halfHeight = depth * MathF.Tan(MathF.Max(-eye.Down, eye.Up));
            *target = marksTexture.Place(headSpace, new Pose { Qw = 1, Z = -depth }, 2 * halfWidth, 2 * halfHeight);
            marksShown = true;
            return true;
        }

        public void Commit(bool gameplay, long now)
        {
            source.RequestCenter(gameplay && requested, now);
            marks.Acknowledge(gameplay && marksShown, now);
            requested = marksShown = false;
        }

        public void Dispose()
        {
            source.Dispose();
            texture.Dispose();
            marks.Dispose();
            marksTexture.Dispose();
        }
    }

    private static int CheckTacticalVisor(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Pass a directory for the visor output.");
        string directory = args[1];
        Directory.CreateDirectory(directory);
        foreach (var language in new[] { VrLanguage.English, VrLanguage.Russian })
        {
            using var scan = TacticalVisorLayout.DrawScan(26, language);
            if (scan.GetPixel(128, 77).A != 0 || scan.GetPixel(128, 0).A != 0 || scan.GetPixel(65, 24).A == 0)
                throw new InvalidOperationException("The scan brackets must be open and leave the view clear.");
            scan.Save(Path.Combine(directory, $"scan-{language}.png"), ImageFormat.Png);
        }
        using var noRange = TacticalVisorLayout.DrawScan(-1, VrLanguage.English);
        bool infinityVisible = Enumerable.Range(143, 43).Any(y =>
            Enumerable.Range(100, 56).Any(x => noRange.GetPixel(x, y).A > 128));
        if (!infinityVisible)
            throw new InvalidOperationException("A missing distance must show the native infinity cue.");
        noRange.Save(Path.Combine(directory, "scan-infinity.png"), ImageFormat.Png);
        foreach (var kind in Enum.GetValues<TacticalVisorLayout.MarkerKind>())
        {
            bool[] states = kind is TacticalVisorLayout.MarkerKind.Waypoint or TacticalVisorLayout.MarkerKind.Arrow
                ? new[] { false } : new[] { false, true };
            foreach (bool tagged in states)
            {
                using var marker = TacticalVisorLayout.DrawMarker(kind, tagged);
                bool visible = Enumerable.Range(32, 64).Any(y =>
                    Enumerable.Range(16, 96).Any(x => marker.GetPixel(x, y).A > 128));
                if (!visible || marker.GetPixel(0, 0).A != 0)
                    throw new InvalidOperationException($"The visor {kind} symbol must have visible artwork and transparent edges.");
                string name = "TacticalVisor" + kind + (states.Length == 1 ? "" : tagged ? "Tagged" : "Available");
                marker.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
                WriteVisorMarkerDds(marker, Path.Combine(directory, name + ".dds"));
            }
        }
        Console.WriteLine("Visor range, four target silhouettes, route markers, waypoint and directional arrow checks passed.");
        return 0;
    }

    private static void WriteVisorMarkerDds(Bitmap image, string output)
    {
        // The legacy UI texture loader samples these pixels in RGBA byte order.
        using var file = new BinaryWriter(File.Create(output));
        file.Write(0x20534444u);
        file.Write(124u);
        file.Write(0x100Fu);
        file.Write(image.Height);
        file.Write(image.Width);
        file.Write(image.Width * 4);
        for (int i = 0; i < 13; i++) file.Write(0u);
        file.Write(32u);
        file.Write(0x41u);
        file.Write(0u);
        file.Write(32u);
        file.Write(0x00FF0000u);
        file.Write(0x0000FF00u);
        file.Write(0x000000FFu);
        file.Write(0xFF000000u);
        file.Write(0x1000u);
        for (int i = 0; i < 4; i++) file.Write(0u);
        var bits = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[image.Width * 4];
            for (int y = 0; y < image.Height; y++)
            {
                Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                for (int i = 0; i < row.Length; i += 4)
                    (row[i], row[i + 2]) = (row[i + 2], row[i]);
                file.Write(row);
            }
        }
        finally { image.UnlockBits(bits); }
    }

    private static int PreviewLiveVisorRange(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Pass a capture output path.");
        using var source = new TacticalVisorSource();
        try
        {
            long end = Environment.TickCount64 + 12000;
            bool rendered = false;
            while (Environment.TickCount64 < end)
            {
                long now = Environment.TickCount64;
                var range = source.Read(now);
                source.RequestCenter(range.HasValue, now);
                if (range is VisorRange sample && sample.StockHidden && !rendered)
                {
                    using var image = TacticalVisorLayout.DrawScan(sample.Metres, VrLanguage.English);
                    image.Save(args[1], ImageFormat.Png);
                    Console.WriteLine($"Live native range {sample.Metres} m arrived and the original clip acknowledged the replacement.");
                    rendered = true;
                }
                Thread.Sleep(20);
            }
            return rendered ? 0 : 1;
        }
        finally { source.RequestCenter(false, 0); }
    }
}
