using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Numerics;

internal readonly record struct StereoForearmPose(Vector3 Wrist, Vector3 Elbow, Vector3 Dorsal, float Radius);
internal readonly record struct MenuDepthPair(Vector3 Left, Vector3 Right);
internal readonly record struct RenderedMenuHand(Vector3[] Joints, Vector3 Elbow, float Scale)
{
    public const int JointCount = 21;

    public RenderedMenuHand InTrackingSpace(Vector3 eyePosition, Quaternion eyeRotation)
    {
        var points = new Vector3[Joints.Length];
        for (int i = 0; i < points.Length; i++)
            points[i] = eyePosition + Vector3.Transform(Joints[i], eyeRotation);
        return new(points, eyePosition + Vector3.Transform(Elbow, eyeRotation), Scale);
    }
}

internal sealed unsafe class SharedStereoFrame : IDisposable
{
    private const string FrameMapName = @"Local\Crysis2-TestPad-Frame-v2";
    private const int OwnerPidOffset = 36, SerialOffset = 16, TokenOffset = 0;
    private readonly MemoryMappedFile map;
    private readonly MemoryMappedViewAccessor info;
    private readonly nint device, texture, keyed;
    private nint menuDepthResource;
    private long menuDepthHandle;
    private readonly long openedToken;
    public readonly int Width, Height, Format;
    public nint Resource => texture;
    public long LastSerial { get; private set; }
    public long ObservedEyeTick { get; private set; }
    public long EyeKey { get; private set; }
    public bool Scoped { get; private set; }
    public bool PackedFlat { get; private set; }
    public int FlatImageWidth { get; private set; }
    public int FlatCanvasWidth { get; private set; }
    public bool Replaced
    {
        get
        {
            long observed=info.ReadInt64(TokenOffset);
            return observed!=0 && observed!=openedToken && info.ReadInt64(SerialOffset)>0;
        }
    }
    public bool Flat => EyeKey == 0 && !Scoped;
    public bool IsCurrent()
    {
        long age = Environment.TickCount64 - ObservedEyeTick;
        return ObservedEyeTick > 0 && age is >= 0 and <= 500;
    }
    public StereoForearmPose? Forearm { get; private set; }
    public RenderedMenuHand? MenuHand { get; private set; }
    public MenuDepthPair? MenuDepth { get; private set; }
    public nint MenuDepthResource => menuDepthResource;

    public static bool HasPublishedFrame(int gamePid)
    {
        try
        {
            using var frameMap = MemoryMappedFile.OpenExisting(FrameMapName, MemoryMappedFileRights.Read);
            using var state = frameMap.CreateViewAccessor(0, OwnerPidOffset + sizeof(int), MemoryMappedFileAccess.Read);
            // The render hook assigns the owner and token before publishing its first serial.
            return state.ReadInt32(OwnerPidOffset) == gamePid &&
                state.ReadInt64(TokenOffset) != 0 && state.ReadInt64(SerialOffset) > 0;
        }
        catch (IOException) { return false; }
    }

    public SharedStereoFrame(nint device)
    {
        this.device = device;
        map = MemoryMappedFile.OpenExisting(FrameMapName, MemoryMappedFileRights.Read);
        try
        {
            info = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            try
            {
                nint token = (nint)info.ReadInt64(TokenOffset);
                openedToken=(long)token;
                Width = info.ReadInt32(24);
                Height = info.ReadInt32(28);
                Format = info.ReadInt32(32);
                if (token == 0 || Width < 2 || (Width & 1) != 0 || Height < 1 ||
                    Format is not (28 or 29 or 87 or 91))
                    throw new InvalidOperationException("The TestPad shared texture is unavailable.");

                Guid textureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                var open = (delegate* unmanaged<nint, nint, Guid*, nint*, int>)(*(nint**)device)[28];
                nint resource;
                Marshal.ThrowExceptionForHR(open(device, token, &textureId, &resource));
                try
                {
                    Guid keyedId = new("9d8e1289-d7b3-465f-8126-250e349af85d");
                    Marshal.ThrowExceptionForHR(Marshal.QueryInterface(resource, ref keyedId, out keyed));
                    texture = resource;
                }
                catch { Marshal.Release(resource); throw; }
            }
            catch { info.Dispose(); throw; }
        }
        catch { map.Dispose(); throw; }
    }

    public bool TryAcquire()
    {
        var acquire = (delegate* unmanaged<nint, ulong, uint, int>)(*(nint**)keyed)[8];
        int result = acquire(keyed, 1, 0);
        if (result == 258) return false;
        if (result != 0) throw new InvalidOperationException($"Acquire shared stereo texture returned 0x{result:X8}.");
        LastSerial = info.ReadInt64(SerialOffset);
        ObservedEyeTick = info.ReadInt64(8);
        var stamp = info.ReadInt64(40);
        const long duplicatedSideBySideMovie = long.MinValue + 1;
        const long duplicatedFlatBackbuffer = long.MinValue + 2;
        bool duplicatedBackbuffer = stamp is duplicatedFlatBackbuffer or duplicatedSideBySideMovie;
        PackedFlat = stamp == long.MinValue || duplicatedBackbuffer;
        // The canvas sets the screen shape. A packed movie eye uses fewer source pixels.
        FlatCanvasWidth = duplicatedBackbuffer ? Width / 2 : Width;
        FlatImageWidth = stamp == duplicatedSideBySideMovie ? Width / 4 : PackedFlat ? Width / 2 : Width;
        Scoped = stamp < 0 && !PackedFlat;
        EyeKey = PackedFlat ? 0 : Scoped ? -stamp : stamp;
        float radius = info.Capacity >= 88 && !Scoped && !Flat ? info.ReadSingle(84) : 0;
        Forearm = radius is >= 0.015f and <= 0.065f
            ? new StereoForearmPose(ReadVector(48), ReadVector(60), ReadVector(72), radius) : null;
        MenuHand = null;
        const int menuPointsOffset = 88, menuScaleOffset = menuPointsOffset + RenderedMenuHand.JointCount * 12;
        float handScale = info.Capacity >= menuScaleOffset + 4 && Forearm.HasValue ? info.ReadSingle(menuScaleOffset) : 0;
        if (handScale is >= 0.6f and <= 1.4f && Forearm is StereoForearmPose arm)
        {
            var points = new Vector3[RenderedMenuHand.JointCount];
            for (int i = 0; i < points.Length; i++) points[i] = ReadVector(menuPointsOffset + i * 12);
            if (Array.TrueForAll(points, p => p.LengthSquared() < 9)) MenuHand = new(points, arm.Elbow, handScale);
        }
        MenuDepth = null;
        const int menuDepthTokenOffset = 344, menuDepthEyesOffset = 352;
        long handle = info.Capacity >= menuDepthEyesOffset + 24 && !Flat && !Scoped
            ? info.ReadInt64(menuDepthTokenOffset) : 0;
        if (handle != 0)
        {
            Vector3 left = ReadVector(menuDepthEyesOffset), right = ReadVector(menuDepthEyesOffset + 12);
            if (ValidDepth(left) && ValidDepth(right) && OpenMenuDepth(handle))
                MenuDepth = new(left, right);
        }
        return true;
    }

    private static bool ValidDepth(Vector3 depth) =>
        depth.X is > 0.1f and < 5 && depth.Y is > 0.1f and < 5 && depth.Z is >= 1 and < 100000;

    private bool OpenMenuDepth(long handle)
    {
        if (menuDepthHandle == handle) return menuDepthResource != 0;
        if (menuDepthResource != 0) Marshal.Release(menuDepthResource);
        menuDepthResource = 0;
        menuDepthHandle = handle;
        Guid textureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        var open = (delegate* unmanaged<nint, nint, Guid*, nint*, int>)(*(nint**)device)[28];
        nint resource = 0;
        int result = open(device, (nint)handle, &textureId, &resource);
        if (result >= 0)
        {
            menuDepthResource = resource;
            Console.WriteLine("Weapon Setup received matched scene depth for both eyes.");
        }
        else Console.WriteLine($"Weapon Setup scene depth unavailable ({result:X8}).");
        return menuDepthResource != 0;
    }

    private Vector3 ReadVector(long at) =>
        new(info.ReadSingle(at), info.ReadSingle(at + 4), info.ReadSingle(at + 8));

    public void CopyAcquired(nint context, nint destination)
    {
        var copy = (delegate* unmanaged<nint, nint, nint, void>)(*(nint**)context)[47];
        copy(context, destination, texture);
    }

    public void Release(nint context)
    {
        var flush = (delegate* unmanaged<nint, void>)(*(nint**)context)[111];
        flush(context);
        var release = (delegate* unmanaged<nint, ulong, int>)(*(nint**)keyed)[9];
        Marshal.ThrowExceptionForHR(release(keyed, 0));
    }

    public void Dispose()
    {
        if (menuDepthResource != 0) Marshal.Release(menuDepthResource);
        Marshal.Release(keyed);
        Marshal.Release(texture);
        info.Dispose();
        map.Dispose();
    }
}

