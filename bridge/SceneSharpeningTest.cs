using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private static int CheckWeaponLens()
    {
        VerifyScopeFade();
        Pose head = new() { Qw = 1 };
        Pose hand = new() { Y = -0.095f, Z = -0.25f, Qw = 1 };
        Pose movedHead = head with { X = 0.025f };
        ScopeMount mount = new(new System.Numerics.Vector3(0, 0.095f, -0.086f), 0.032f, 2);
        if (!TryPlaceScopeLens(head, hand, mount, out Pose first) ||
            !TryPlaceScopeLens(movedHead, hand, mount, out Pose moved) ||
            first.X != moved.X || first.Y != moved.Y || first.Z != moved.Z ||
            TryPlaceScopeLens(head with { X = 0.6f }, hand, mount, out _))
            throw new InvalidOperationException("The weapon lens followed the head or remained visible outside its viewing angle.");

        ProjectionView sampleEye = new()
        {
            Pose = head, Left = -0.78f, Right = 0.78f, Up = 0.78f, Down = -0.78f,
            Image = new SubImage { X = 70, Y = 20, Width = 900, Height = 900 }
        };
        Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.16f);
        Pose movedWeapon = hand with { Qy = turn.Y, Qw = turn.W };
        if (!TryGetScopeCrop(sampleEye, hand, mount, out Vector4 crop) ||
            MathF.Abs(crop.X - 520) > 0.1f || MathF.Abs(crop.Y - 470) > 0.1f ||
            !TryGetScopeCrop(sampleEye, movedWeapon, mount, out Vector4 movedCrop) ||
            movedCrop.X <= crop.X + 60 ||
            !TryGetScopeCrop(sampleEye, hand, mount with { Kind = 1 }, out Vector4 sniperCrop) ||
            sniperCrop.Z >= crop.Z ||
            TryGetScopeCrop(sampleEye with { Right = 0.025f }, movedWeapon, mount, out _))
            throw new InvalidOperationException("The measured-eye crop failed to follow the weapon or crossed the eye rectangle.");

        Pose close = hand with { Z = -0.16f };
        if (!ScopeEyeIsAligned(head, close, mount, false, out Vector2 centeredMask) ||
            centeredMask.LengthSquared() > 0.00001f ||
            !ScopeEyeIsAligned(head with { X = -0.024f }, close, mount, false, out Vector2 movedMask) ||
            movedMask.X <= 0.02f ||
            ScopeEyeIsAligned(head, hand, mount, false, out _) ||
            !ScopeEyeIsAligned(head, hand, mount, true, out _))
            throw new InvalidOperationException("Scope eye relief did not provide entry and exit hysteresis.");

        EyeView leftEye = new() { Left = -0.942f, Right = 0.698f };
        EyeView rightEye = new() { Left = -leftEye.Right, Right = -leftEye.Left };
        float apertureTangent = HalfViewScopeTangent(leftEye, rightEye);
        float eyeWidth = MathF.Tan(leftEye.Right) - MathF.Tan(leftEye.Left);
        float nearDiameter = ImmersiveLensDiameter(head, head with { Z = -0.18f }, apertureTangent);
        float farDiameter = ImmersiveLensDiameter(head, head with { Z = -0.32f }, apertureTangent);
        if (MathF.Abs(nearDiameter / 0.18f / eyeWidth - 0.5f) > 0.0001f ||
            MathF.Abs(farDiameter / 0.32f / eyeWidth - 0.5f) > 0.0001f)
            throw new InvalidOperationException("The opening did not retain half the view width as the head moved.");

        ScopeMount reflex = mount with { Kind = 3, ReflexTarget = new Vector3(0,0,-10) };
        Pose offsetEye = head with { X = 0.006f };
        if (!TryProjectHoloDot(head, hand, reflex, out Pose centeredDot, out float dotSize) ||
            !TryProjectHoloDot(offsetEye, hand, reflex, out Pose movedDot, out _) ||
            MathF.Abs(centeredDot.X) > 0.0001f || movedDot.X is not (>= 0.0055f and <= 0.006f) ||
            MathF.Abs(dotSize / (head.Z - first.Z) - 0.0096f) > 0.00001f ||
            TryProjectHoloDot(head with { X = 0.035f }, hand, reflex, out _, out _) ||
            TryProjectHoloDot(head with { Z = -0.70f }, hand, reflex, out _, out _))
            throw new InvalidOperationException("The reflex dot must shift on the window and disappear outside the aperture.");

        if (TryProjectHoloDot(head, hand, reflex with { ReflexTarget=default }, out _, out _) ||
            TryProjectHoloDot(head, hand, reflex with { ReflexTarget=Vector3.UnitZ }, out _, out _) ||
            TryProjectHoloDot(head, hand, reflex with { ReflexTarget=new Vector3(float.NaN,0,-1) }, out _, out _))
            throw new InvalidOperationException("Invalid or stale reflex target.");
        foreach (float distance in new[]{ 2f, 5f, 10f, 30f, 100f, 3000f })
        foreach (float lateral in new[]{-0.005f, 0f, 0.005f})
        foreach (float roll in new[]{0f,0.65f,-0.9f})
        {
            var rotation=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,roll);
            Vector3 glass = new(0,0,-0.336f);
            Vector3 wrist=glass-Vector3.Transform(mount.Offset,rotation);
            var rotated = new Pose{X=wrist.X,Y=wrist.Y,Z=wrist.Z,Qz=rotation.Z,Qw=rotation.W};
            var point = new Vector3(0.002f,-0.094f,-distance);
            Vector3 eyeAt=Vector3.Transform(new Vector3(lateral,0.094f*0.336f/distance,0),rotation);
            var viewer = head with {X=eyeAt.X,Y=eyeAt.Y};
            if(!TryProjectHoloDot(viewer,rotated,reflex with {ReflexTarget=point},out Pose q,out _))
                throw new InvalidOperationException("Visible reflex target rejected.");
            Vector3 ray=new Vector3(q.X,q.Y,q.Z)-eyeAt;
            var error=eyeAt+ray*((distance+0.336f)/-ray.Z)-(glass+Vector3.Transform(point,rotation));
            if(error.Length()>0.00001f+distance*0.000001f)
                throw new InvalidOperationException("Reflex reprojection missed the predicted point.");
        }
        foreach(float z in new[]{0.50f,0.6856506f,0.82f,1f}){
            Pose e=head with {X=0.006f,Y=0.003f};
            if(!TryProjectHoloDot(e,hand,reflex with {ViewScale=z},out Pose dot,out _))
                throw new InvalidOperationException("Zoom lost the reflex dot");
            var slopes=new Vector2(dot.X-e.X,dot.Y-e.Y)*z/(e.Z-dot.Z);
            if(Vector2.Distance(slopes,new Vector2(-e.X,-e.Y)/10.336f)>0.00001f)
                throw new InvalidOperationException("Zoomed projection no longer matches hit.");
        }
        using var holo = CreateHoloDot();
        var core = holo.GetPixel(16, 16);
        var glow = holo.GetPixel(24, 16);
        var redCore = holo.GetPixel(22, 16);
        if (core.A != 255 || core.R != 255 || core.G < 240 || core.B < 200 || holo.GetPixel(19,16) != core || redCore.A != 255 || redCore.R != 255 ||
            redCore.G > 40 || redCore.B > 30 || glow.A is < 180 or >= 255 || holo.GetPixel(29,16).A is <= 0 or > 50 ||
            holo.GetPixel(0, 0).A != 0 || glow != holo.GetPixel(8, 16))
            throw new InvalidOperationException("The holo dot needs an opaque bright core and a symmetric glow.");

        const uint width = 128, height = 64, size = 96;
        uint[] source = new uint[width * height];
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
                source[y * width + x] = x is >= 46 and <= 55 ? 0xFF1122CC :
                    x < width / 2 ? 0xFF443322 : 0xFFAA9988;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out nint device, out _, out nint context));
        nint input = 0, output = 0, staging = 0;
        try
        {
            var create = (delegate* unmanaged<nint, SharedTextureDesc*, SharpeningUpload*, out nint, int>)(*(nint**)device)[5];
            var desc = new SharedTextureDesc { Width = width, Height = height, Mips = 1, ArraySize = 1, Format = 28,
                Samples = 1, BindFlags = 8 };
            fixed (uint* data = source)
            {
                var upload = new SharpeningUpload { Data = (byte*)data, RowPitch = width * 4 };
                Marshal.ThrowExceptionForHR(create(device, &desc, &upload, out input));
            }
            desc.Width = desc.Height = size;
            desc.Format = 29;
            desc.BindFlags = 0x20;
            Marshal.ThrowExceptionForHR(create(device, &desc, null, out output));
            desc.Format = 28;
            desc.BindFlags = 0;
            desc.Usage = 3;
            desc.CpuAccess = 0x20000;
            Marshal.ThrowExceptionForHR(create(device, &desc, null, out staging));
            using var lens = new SceneSharpening(device, context, input, size, size, scopeLens: true);
            lens.CopySharpened(output);
            var methods = *(nint**)context;
            ((delegate* unmanaged<nint, nint, nint, void>)methods[47])(context, staging, output);
            var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)methods[14];
            var unmap = (delegate* unmanaged<nint, nint, uint, void>)methods[15];
            SharedMappedTexture pixels;
            Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &pixels));
            try
            {
                var edge = (uint*)pixels.Data;
                var middle = (uint*)((byte*)pixels.Data + 40 * pixels.RowPitch);
                var center = (uint*)((byte*)pixels.Data + 48 * pixels.RowPitch);
                if ((edge[0] >> 24) != 0 || middle[40] != 0xFF443322u || (center[48] & 255) <= ((center[48] >> 8) & 255))
                    throw new InvalidOperationException($"Unexpected lens samples: rim {edge[0]:X8}, center {center[48]:X8}, image {middle[40]:X8}.");
            }
            finally { unmap(context, staging, 0); }

            lens.CopySharpened(output, new Vector4(51, 32, 4, 4));
            ((delegate* unmanaged<nint, nint, nint, void>)methods[47])(context, staging, output);
            Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &pixels));
            try
            {
                var rim = (uint*)pixels.Data;
                var image = (uint*)((byte*)pixels.Data + 40 * pixels.RowPitch);
                if ((rim[0] >> 24) != 0 || image[40] != 0xFF1122CCu)
                    throw new InvalidOperationException($"GPU crop read the wrong region: rim {rim[0]:X8}, image {image[40]:X8}.");
            }
            finally { unmap(context, staging, 0); }

            using var immersive = new SceneSharpening(device, context, input, size, size,
                scopeLens: true, blackScopeBorder: true);
            immersive.CopySharpened(output);
            ((delegate* unmanaged<nint, nint, nint, void>)methods[47])(context, staging, output);
            Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &pixels));
            try
            {
                var corner = (uint*)pixels.Data;
                var lower = (uint*)((byte*)pixels.Data + 87 * pixels.RowPitch);
                var image = (uint*)((byte*)pixels.Data + 40 * pixels.RowPitch);
                if (corner[0] != 0xFF000000u || lower[87] != 0xFF000000u || image[40] != 0xFF443322u)
                    throw new InvalidOperationException("The wide scope did not keep its circular opening on opaque black.");
            }
            finally { unmap(context, staging, 0); }
        }
        finally
        {
            if (staging != 0) Marshal.Release(staging);
            if (output != 0) Marshal.Release(output);
            if (input != 0) Marshal.Release(input);
            Marshal.Release(context);
            Marshal.Release(device);
        }
        Console.WriteLine("Scope fade, half-view aperture, GPU circle and opaque corners, crop sampling, reticle and per-eye holo projection passed.");
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SharpeningUpload { public byte* Data; public uint RowPitch, SlicePitch; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SharpeningQuery { public uint Type, Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SharpeningClock { public ulong Frequency; public uint Disjoint; }

    private static int CheckSceneSharpening(string inputPath)
    {
        byte[] bmp = File.ReadAllBytes(inputPath);
        int offset = BitConverter.ToInt32(bmp, 10);
        int width = BitConverter.ToInt32(bmp, 18), height = -BitConverter.ToInt32(bmp, 22);
        if (width < 16 || (width & 1) != 0 || height < 16 || BitConverter.ToInt16(bmp, 28) != 32 ||
            offset < 54 || bmp.Length - offset != checked(width * height * 4))
            throw new InvalidDataException("Use a top-down 32-bit stereo capture.");

        // Make a hard stereo seam across four otherwise flat rows to detect cross-eye reads.
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < width; x++)
            {
                int i = offset + 4 * (y * width + x);
                bmp[i] = bmp[i + 1] = bmp[i + 2] = x < width / 2 ? (byte)111 : (byte)147;
            }

        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out nint device, out _, out nint context));
        nint input = 0, output = 0, readable = 0;
        try
        {
            var createTexture = (delegate* unmanaged<nint, SharedTextureDesc*, SharpeningUpload*, out nint, int>)(*(nint**)device)[5];
            var desc = new SharedTextureDesc
            {
                Width = (uint)width, Height = (uint)height, Mips = 1, ArraySize = 1, Format = 28,
                Samples = 1, BindFlags = 8
            };
            fixed (byte* data = bmp)
            {
                var upload = new SharpeningUpload { Data = data + offset, RowPitch = (uint)width * 4 };
                Marshal.ThrowExceptionForHR(createTexture(device, &desc, &upload, out input));
            }
            desc.Format = 29; // Exercise the same bit-preserving copy into an sRGB target as OpenXR.
            desc.BindFlags = 0x20;
            Marshal.ThrowExceptionForHR(createTexture(device, &desc, null, out output));
            desc.Format = 28;
            desc.BindFlags = 0;
            desc.Usage = 3;
            desc.CpuAccess = 0x20000;
            Marshal.ThrowExceptionForHR(createTexture(device, &desc, null, out readable));

            using var filter = new SceneSharpening(device, context, input, (uint)width, (uint)height);
            var methods = *(nint**)context;
            var copy = (delegate* unmanaged<nint, nint, nint, void>)methods[47];
            var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)methods[14];
            var unmap = (delegate* unmanaged<nint, nint, uint, void>)methods[15];
            filter.CopySharpened(output);
            if (Environment.GetEnvironmentVariable("CRYSIS2_CAPTURE_CHECK_DIR") is string captureDirectory)
            {
                bool bursts = Environment.GetEnvironmentVariable("CRYSIS2_CAPTURE_CHECK_BURSTS") == "1";
                using var capture = new StereoPairCapture(device, context, width, height, 28, captureDirectory, bursts);
                var flushCapture = (delegate* unmanaged<nint, void>)methods[111];
                int frames = bursts ? 45 : 1;
                for (int frame = 0; frame < frames; frame++)
                {
                    capture.ReadPending();
                    capture.Queue(filter.FilteredResource, 123 + frame, 456);
                    flushCapture(context);
                    if (bursts) Thread.Sleep(25);
                }
                for (int attempt = 0; attempt < 30; attempt++)
                {
                    capture.ReadPending();
                    Thread.Sleep(5);
                }
            }
            copy(context, readable, output);
            SharedMappedTexture pixels;
            Marshal.ThrowExceptionForHR(map(context, readable, 0, 1, 0, &pixels));
            int[] changed = new int[2];
            int maxDifference = 0;
            try
            {
                for (int y = 0; y < height; y++)
                {
                    var row = new ReadOnlySpan<byte>((byte*)pixels.Data + y * pixels.RowPitch, width * 4);
                    for (int x = 0; x < width; x++)
                    {
                        int source = offset + 4 * (y * width + x), destination = x * 4;
                        if (bmp[source + 3] != row[destination + 3])
                            throw new InvalidOperationException("The filter changed alpha.");
                        int difference = 0;
                        for (int channel = 0; channel < 3; channel++)
                            difference = Math.Max(difference, Math.Abs(row[destination + channel] - bmp[source + channel]));
                        if (y < 2 && difference != 0)
                            throw new InvalidOperationException("The filter modified the flat seam test.");
                        if (difference > 0) changed[x < width / 2 ? 0 : 1]++;
                        maxDifference = Math.Max(maxDifference, difference);
                    }
                }
            }
            finally { unmap(context, readable, 0); }
            if (maxDifference > 8 || changed[0] == 0 || changed[1] == 0)
                throw new InvalidOperationException("The filter failed its bounded-change check.");
            Console.WriteLine($"{width} × {height}. Right/left pixels changed: {changed[0]:N0}/{changed[1]:N0}. Maximum channel change: {maxDifference}/255. Flat seam and alpha passed.");

            var plainMs = new double[5];
            var filteredMs = new double[5];
            for (int i = 0; i < plainMs.Length; i++)
            {
                plainMs[i] = MeasureSharpening(device, context, () => copy(context, output, input));
                filteredMs[i] = MeasureSharpening(device, context, () => filter.CopySharpened(output));
            }
            Console.WriteLine($"GPU per frame across five 80-frame batches. Plain copy median: {Median(plainMs):F3} ms. Filter plus copy median: {Median(filteredMs):F3} ms.");
            return 0;
        }
        finally
        {
            if (readable != 0) Marshal.Release(readable);
            if (output != 0) Marshal.Release(output);
            if (input != 0) Marshal.Release(input);
            Marshal.Release(context);
            Marshal.Release(device);
        }
    }

    private static double Median(double[] samples)
    {
        Array.Sort(samples);
        return samples[samples.Length / 2];
    }

    private static double MeasureSharpening(nint device, nint context, Action draw)
    {
        const int frames = 80;
        var create = (delegate* unmanaged<nint, SharpeningQuery*, out nint, int>)(*(nint**)device)[24];
        var methods = *(nint**)context;
        var begin = (delegate* unmanaged<nint, nint, void>)methods[27];
        var end = (delegate* unmanaged<nint, nint, void>)methods[28];
        var data = (delegate* unmanaged<nint, nint, void*, uint, uint, int>)methods[29];
        var flush = (delegate* unmanaged<nint, void>)methods[111];
        nint clock = 0, start = 0, finish = 0;
        try
        {
            var info = new SharpeningQuery { Type = 3 };
            Marshal.ThrowExceptionForHR(create(device, &info, out clock));
            info.Type = 2;
            Marshal.ThrowExceptionForHR(create(device, &info, out start));
            Marshal.ThrowExceptionForHR(create(device, &info, out finish));
            begin(context, clock);
            end(context, start);
            for (int i = 0; i < frames; i++) draw();
            end(context, finish);
            end(context, clock);
            flush(context);

            SharpeningClock result;
            int status;
            Stopwatch timeout = Stopwatch.StartNew();
            while ((status = data(context, clock, &result, (uint)sizeof(SharpeningClock), 1)) == 1)
            {
                if (timeout.Elapsed > TimeSpan.FromSeconds(3))
                    throw new TimeoutException("GPU did not return sharpening timings.");
                Thread.Sleep(1);
            }
            Marshal.ThrowExceptionForHR(status);
            ulong first, last;
            if (result.Disjoint != 0 || result.Frequency == 0 ||
                data(context, start, &first, sizeof(ulong), 1) != 0 ||
                data(context, finish, &last, sizeof(ulong), 1) != 0 || last < first)
                throw new InvalidOperationException("GPU timestamps were unavailable.");
            return 1000.0 * (last - first) / (result.Frequency * frames);
        }
        finally
        {
            if (finish != 0) Marshal.Release(finish);
            if (start != 0) Marshal.Release(start);
            if (clock != 0) Marshal.Release(clock);
        }
    }
}


