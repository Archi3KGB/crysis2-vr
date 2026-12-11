using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    // Stream measurements from the upper half of both eye textures. Full-frame
    // readbacks stay in memory, so a turning sweep produces only a small CSV.
    private sealed class RenderLabMotion : IDisposable
    {
        private const int Width = 400, Height = 224, Tile = 4;
        private readonly StreamWriter log;
        private uint[] previous = new uint[Width * Height * 2];
        private uint[] current = new uint[Width * Height * 2];
        private int previousPhase;
        private long previousSerial;

        public RenderLabMotion(string folder)
        {
            log = new StreamWriter(Path.Combine(folder, "eye-motion.csv"));
            log.WriteLine("phase,tick,serial,serialStep,strongPixels,strongTiles,eyeLocalPixels,eyeLocalTiles,uploadChangedPixels");
        }

        public int Sample(SharedMappedTexture engine, SharedMappedTexture upload, int eyeWidth, int eyeHeight,
            int phase, long tick, long serial)
        {
            if (phase == previousPhase && serial <= previousSerial) return 0;
            bool previousReady = phase == previousPhase;
            int strong = 0, coarse = 0, local = 0, localCoarse = 0, uploadChanged = 0;
            for (int y = 0; y < Height; y++)
            {
                int row = y * eyeHeight / (Height * 2);
                uint* source = (uint*)((byte*)engine.Data + row * (long)engine.RowPitch);
                uint* target = (uint*)((byte*)upload.Data + row * (long)upload.RowPitch);
                for (int x = 0; x < Width; x++)
                {
                    int index = y * Width + x, other = index + Width * Height;
                    int rx = x * eyeWidth / Width, lx = rx + eyeWidth;
                    uint a = source[lx] & 0x00ffffff, b = source[rx] & 0x00ffffff;
                    current[index] = a;
                    current[other] = b;
                    if (Delta(a, b) >= 32) strong++;
                    if (a != (target[lx] & 0x00ffffff)) uploadChanged++;
                    if (b != (target[rx] & 0x00ffffff)) uploadChanged++;
                    if (previousReady && OneEye(Delta(a, previous[index]), Delta(b, previous[other]), 32, 8)) local++;
                }
            }

            for (int y = 0; y < Height; y += Tile)
            for (int x = 0; x < Width; x += Tile)
            {
                int a = x + y * Width, b = a + Width * Height;
                var left = SumTile(current, a);
                var right = SumTile(current, b);
                if (Delta(left, right) >= 32 * Tile * Tile) coarse++;
                if (previousReady && OneEye(Delta(left, SumTile(previous, a)), Delta(right, SumTile(previous, b)),
                    32 * Tile * Tile, 8 * Tile * Tile)) localCoarse++;
            }

            log.WriteLine(FormattableString.Invariant(
                $"{phase},{tick},{serial},{(previousReady ? serial - previousSerial : 0)},{strong},{coarse},{local},{localCoarse},{uploadChanged}"));
            (previous, current) = (current, previous);
            previousPhase = phase;
            previousSerial = serial;
            return Math.Max(coarse, localCoarse);
        }

        private static bool OneEye(int left, int right, int high, int low) =>
            (left >= high && right <= low) || (right >= high && left <= low);

        private static int Delta(uint a, uint b) => Delta(
            ((int)(a & 255), (int)((a >> 8) & 255), (int)(a >> 16)),
            ((int)(b & 255), (int)((b >> 8) & 255), (int)(b >> 16)));

        private static int Delta((int B, int G, int R) a, (int B, int G, int R) b) =>
            Math.Max(Math.Max(Math.Abs(a.B - b.B), Math.Abs(a.G - b.G)), Math.Abs(a.R - b.R));

        private static (int B, int G, int R) SumTile(uint[] data, int offset)
        {
            int blue = 0, green = 0, red = 0;
            for (int y = 0; y < Tile; y++)
            for (int x = 0; x < Tile; x++)
            {
                uint rgb = data[offset + y * Width + x];
                blue += (int)(rgb & 255);
                green += (int)((rgb >> 8) & 255);
                red += (int)(rgb >> 16);
            }
            return (blue, green, red);
        }

        public void Dispose() => log.Dispose();
    }
}