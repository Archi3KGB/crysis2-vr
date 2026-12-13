using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Channels;

internal static unsafe partial class Program
{
    private sealed class StereoPairCapture : IDisposable
    {
        private const int IntervalMs = 125;
        private const int DurationMs = 24000;
        private const int BurstIntervalMs = 500;
        private const int FramesPerBurst = 4;
        private const int StillDrawing = unchecked((int)0x887A000A);
        private const string Option = "--stereo-capture-dir";
        public const string BurstOption = "--stereo-capture-bursts";
        public const string CompactOption = "--stereo-capture-compact";
        public const string GrabOption = "--stereo-grab-capture";
        private const long CompactByteBudget = 4 * 1024 * 1024;

        private readonly nint context;
        private readonly CaptureSlot[] slots;
        private readonly int width, height, stride, pixelBytes, sampleStep;
        private readonly bool rgba;
        private readonly bool bursts, continuous, compact, grabCapture;
        private long ByteBudget => grabCapture ? 48 * 1024 * 1024 : CompactByteBudget;
        private readonly string directory, trigger;
        private readonly Channel<Frame> pending = Channel.CreateBounded<Frame>(2);
        private readonly Task writer;
        private long nextCheck, endAt, nextFrame;
        private bool stopped;
        private int dropped, burstFramesRemaining, continuousSamples;
        private long compactBytes;

        private readonly record struct Stamp(long Tick, long Qpc, long Serial, long EyeKey);
        private readonly record struct Frame(Stamp Stamp, byte[] Pixels);
        private sealed class CaptureSlot
        {
            public nint Texture;
            public Stamp? Copy;
        }

        public static string ReadOption()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, Option);
            return index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
        }

        public StereoPairCapture(nint device, nint context, int width, int height, int format, string directory, bool bursts,
            int sampleStep = 1, bool continuous = false, bool compact = false, bool grabCapture = false)
        {
            this.context = context;
            this.sampleStep = sampleStep;
            this.width = width / sampleStep;
            this.height = height / sampleStep;
            stride = checked(this.width * 4);
            pixelBytes = checked(stride * this.height);
            rgba = format is 28 or 29;
            this.bursts = bursts;
            this.continuous = continuous;
            this.compact = compact;
            this.grabCapture = grabCapture;
            this.directory = directory;
            Directory.CreateDirectory(directory);
            trigger = Path.Combine(directory, "capture.start");
            SharedTextureDesc desc = new()
            {
                Width = (uint)width, Height = (uint)height, Mips = 1, ArraySize = 1, Format = (uint)format,
                Samples = 1, Usage = 3, CpuAccess = 0x20000
            };
            var create = (delegate* unmanaged<nint, SharedTextureDesc*, nint, out nint, int>)(*(nint**)device)[5];
            slots = new CaptureSlot[bursts ? FramesPerBurst : 1];
            try
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    var slot = new CaptureSlot();
                    Marshal.ThrowExceptionForHR(create(device, &desc, 0, out slot.Texture));
                    slots[i] = slot;
                }
            }
            catch
            {
                foreach (var slot in slots)
                    if (slot != null) Marshal.Release(slot.Texture);
                throw;
            }
            writer = Task.Run(WriteFrames);
        }

        public void Queue(nint texture, long serial, long eyeKey)
        {
            if (stopped || writer.IsCompleted) return;
            long now = Environment.TickCount64;
            if (endAt == 0)
            {
                if (now < nextCheck) return;
                nextCheck = now + 250;
                if (!File.Exists(trigger)) return;
                endAt = now + (grabCapture ? 180000 : compact ? 115000 : DurationMs);
                Console.WriteLine($"Stereo capture started tick={now}. Burst mode: {bursts}.");
            }
            if (now >= endAt || continuousSamples >= 1024)
            {
                Stop();
                return;
            }
            if (!continuous && burstFramesRemaining == 0)
            {
                if (now < nextFrame) return;
                nextFrame = now + (grabCapture ? 95 : compact ? 1000 : bursts ? BurstIntervalMs : IntervalMs);
                if (bursts) burstFramesRemaining = FramesPerBurst;
            }
            CaptureSlot available = Array.Find(slots, static slot => !slot.Copy.HasValue);
            if (available == null) { dropped++; return; }
            var copyResource = (delegate* unmanaged<nint, nint, nint, void>)(*(nint**)context)[47];
            copyResource(context, available.Texture, texture);
            available.Copy = new Stamp(now, Stopwatch.GetTimestamp(), serial, eyeKey);
            if (continuous) continuousSamples++;
            else if (bursts) burstFramesRemaining--;
        }

        public void ReadPending()
        {
            foreach (var slot in slots)
                if (slot.Copy is Stamp stamp) ReadPending(slot, stamp);
        }

        private void ReadPending(CaptureSlot slot, Stamp stamp)
        {
            var methods = *(nint**)context;
            var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)methods[14];
            var unmap = (delegate* unmanaged<nint, nint, uint, void>)methods[15];
            SharedMappedTexture pixels;
            int result = map(context, slot.Texture, 0, 1, 0x100000, &pixels);
            if (result == StillDrawing) return;
            slot.Copy = null;
            if (result != 0)
            {
                Console.WriteLine($"Stereo capture readback ended with 0x{result:X8}.");
                Stop();
                return;
            }
            byte[] buffer = ArrayPool<byte>.Shared.Rent(pixelBytes);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    byte* row = (byte*)pixels.Data + y * sampleStep * pixels.RowPitch;
                    if (sampleStep == 1)
                    {
                        new ReadOnlySpan<byte>(row, stride).CopyTo(buffer.AsSpan(y * stride, stride));
                        continue;
                    }
                    fixed (byte* target = &buffer[y * stride])
                        for (int x = 0; x < width; x++)
                            ((uint*)target)[x] = ((uint*)row)[x * sampleStep];
                }
            }
            finally { unmap(context, slot.Texture, 0); }
            if (!pending.Writer.TryWrite(new Frame(stamp, buffer)))
            {
                dropped++;
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private void WriteFrames()
        {
            try
            {
                while (pending.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                    while (pending.Reader.TryRead(out Frame frame)) WriteFrame(frame);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Could not write stereo capture. {error.Message}");
                pending.Writer.TryComplete();
                while (pending.Reader.TryRead(out Frame frame)) ArrayPool<byte>.Shared.Return(frame.Pixels);
            }
        }

        private void WriteFrame(Frame frame)
        {
            try
            {
                byte[] pixels = frame.Pixels;
                if (rgba)
                    for (int i = 0; i < pixelBytes; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                Stamp time = frame.Stamp;
                string name = $"right-left_{time.Serial:D8}_{time.Tick}_{time.Qpc}_{time.EyeKey}";
                if (compact)
                {
                    if (compactBytes >= ByteBudget) return;
                    using var compressed = new MemoryStream();
                    ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
                    using var settings = new EncoderParameters(1);
                    settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 60L);
                    fixed (byte* data = pixels)
                    {
                        using var bitmap = new Bitmap(width, height, stride, PixelFormat.Format32bppRgb, (nint)data);
                        bitmap.Save(compressed, encoder, settings);
                    }
                    if (compressed.Length <= ByteBudget - compactBytes)
                    {
                        using var jpeg = new FileStream(Path.Combine(directory, name + ".jpg"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        compressed.WriteTo(jpeg);
                        compactBytes += compressed.Length;
                    }
                    else
                    {
                        compactBytes = ByteBudget;
                        pending.Writer.TryComplete();
                        Console.WriteLine("Stereo snapshots reached the compact capture disk budget.");
                    }
                    return;
                }
                string path = Path.Combine(directory, name + ".bmp");
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                Span<byte> header = stackalloc byte[54];
                header.Clear();
                header[0] = (byte)'B';
                header[1] = (byte)'M';
                BinaryPrimitives.WriteInt32LittleEndian(header[2..], pixelBytes + header.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header[10..], header.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header[14..], 40);
                BinaryPrimitives.WriteInt32LittleEndian(header[18..], width);
                BinaryPrimitives.WriteInt32LittleEndian(header[22..], -height);
                BinaryPrimitives.WriteInt16LittleEndian(header[26..], 1);
                BinaryPrimitives.WriteInt16LittleEndian(header[28..], 32);
                output.Write(header);
                output.Write(pixels.AsSpan(0, pixelBytes));
            }
            finally { ArrayPool<byte>.Shared.Return(frame.Pixels); }
        }

        private void Stop()
        {
            if (stopped) return;
            stopped = true;
            pending.Writer.TryComplete();
            if (endAt != 0) Console.WriteLine($"Stereo capture finished. Skipped {dropped} samples.");
        }

        public void Dispose()
        {
            Stop();
            writer.GetAwaiter().GetResult();
            foreach (var slot in slots) Marshal.Release(slot.Texture);
        }
    }
}

