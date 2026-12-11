using System.Numerics;

internal static unsafe partial class Program
{
    private static int CheckRoomTurn()
    {
        using var projection = new GameProjection(0, 0, 0, 0, live: true, symmetricEyes: true);
        if (!projection.Recenter(new Pose { Qw = 1 })) throw new InvalidOperationException("Could not center test view.");
        var room = new RoomScaleMovement(projection) { Enabled = true };
        room.Reconcile(new NativeBodyPose(100, Vector3.Zero, 0), 100);

        (Vector2 Walk, float Turn) At(float degrees, bool manual = false, float x = 0)
        {
            Quaternion q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -degrees * MathF.PI / 180);
            return room.Request(new Pose { Qx = q.X, Qy = q.Y, Qz = q.Z, Qw = q.W, X = x },
                sticksReady: true, manualWalk: false, manualTurn: manual, now: 110);
        }

        if (At(46).Turn != 0 || At(48).Turn <= 0 || At(35).Turn <= 0 || At(24).Turn != 0 ||
            At(-48).Turn >= 0 || At(-80, manual: true).Turn != 0)
            throw new InvalidOperationException("Automatic turn threshold, release threshold or manual override failed.");

        room.FollowHeadYaw = false;
        var suppressed = At(90, x: .24f);
        if (suppressed.Turn != 0 || suppressed.Walk.X <= 0 || At(-90).Turn != 0 ||
            MathF.Abs(room.HeadYaw + MathF.PI / 2) > .001f)
            throw new InvalidOperationException("Disabling automatic turns interfered with walking or head tracking.");

        room.FollowHeadYaw = true;
        if (At(90).Turn <= 0) throw new InvalidOperationException("Could not restore automatic turns.");
        Console.WriteLine("Room turn thresholds, manual override, wide headset angles and room-scale stepping passed.");
        return 0;
    }
}
