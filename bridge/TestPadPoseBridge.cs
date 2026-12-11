using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.Versioning;

[SupportedOSPlatform("windows")]
internal sealed class TestPadPoseBridge : IDisposable
{
    private readonly MemoryMappedFile map = MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-TestPad-Pose-v1", 56);
    private readonly Mutex mutex = new(false, @"Local\Crysis2-TestPad-PoseLock-v1");
    private readonly MemoryMappedViewAccessor view;
    private Vector3 origin;
    private Quaternion neutral;
    private bool calibrated;
    private readonly float[] transform = new float[12];

    public TestPadPoseBridge() => view = map.CreateViewAccessor();

    public void Publish(Vector3 position, Quaternion orientation)
    {
        if (!float.IsFinite(position.LengthSquared()) ||
            !float.IsFinite(orientation.LengthSquared()) ||
            orientation.LengthSquared() < 0.5f) return;

        orientation = Quaternion.Normalize(orientation);
        if (!calibrated)
        {
            origin = position;
            neutral = orientation;
            calibrated = true;
        }

        var inverse = Quaternion.Conjugate(neutral);
        var displacement = Vector3.Transform(position - origin, inverse);
        if (displacement.LengthSquared() > 0.25f) return;
        var rotation = inverse * orientation;

        // OpenXR right/up/back becomes CryEngine right/forward/up.
        var matrix = Matrix4x4.CreateFromQuaternion(new Quaternion(rotation.X, -rotation.Z, rotation.Y, rotation.W));
        transform[0] = matrix.M11; transform[1] = matrix.M21; transform[2] = matrix.M31; transform[3] = displacement.X;
        transform[4] = matrix.M12; transform[5] = matrix.M22; transform[6] = matrix.M32; transform[7] = -displacement.Z;
        transform[8] = matrix.M13; transform[9] = matrix.M23; transform[10] = matrix.M33; transform[11] = displacement.Y;
        try { if (!mutex.WaitOne(0)) return; }
        catch (AbandonedMutexException) { }
        try
        {
            view.WriteArray(8, transform, 0, transform.Length);
            view.Write(0, Environment.TickCount64);
        }
        finally { mutex.ReleaseMutex(); }
    }

    public void Dispose()
    {
        view.Dispose();
        map.Dispose();
        mutex.Dispose();
    }
}

