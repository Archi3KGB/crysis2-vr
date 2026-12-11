using System.Numerics;

internal static unsafe partial class Program
{
    private enum VehicleSeat : uint { OnFoot, Driver, Gunner, Passenger, StationaryGun, ArmedDriver }

    private struct VehicleSticks
    {
        private bool leftReady, rightReady;

        public (Vector2 Drive, Vector2 Aim) Route(VehicleSeat seat, Vector2 left, bool leftActive,
            Vector2 right, bool rightActive)
        {
            leftReady = leftActive && (leftReady || left.LengthSquared() <= 0.16f * 0.16f);
            rightReady = rightActive && (rightReady || right.LengthSquared() <= 0.16f * 0.16f);
            return (leftReady && (seat is VehicleSeat.Driver or VehicleSeat.ArmedDriver) ? DeadZone(left) : Vector2.Zero,
                rightReady ? DeadZone(right) : Vector2.Zero);
        }

        private static Vector2 DeadZone(Vector2 input)
        {
            float magnitude = input.Length();
            return magnitude > 0.16f ? input / magnitude * Math.Clamp((magnitude - 0.16f) / 0.84f, 0, 1) : Vector2.Zero;
        }
    }

    private static int VerifyVehicleSticks()
    {
        VehicleSticks controls = default;
        Vector2 forward = new(0, 1);
        Vector2 reverse = new(0, -1);
        Vector2 aim = new(0, 1);
        if (controls.Route(VehicleSeat.Driver, forward, true, aim, true) != default)
            throw new InvalidOperationException("A held stick carried across the seat change.");
        controls.Route(VehicleSeat.Driver, Vector2.Zero, true, Vector2.Zero, true);
        if (controls.Route(VehicleSeat.Driver, forward, true, aim, true) != (forward, aim) ||
            controls.Route(VehicleSeat.Driver, reverse, true, Vector2.Zero, true).Drive != reverse)
            throw new InvalidOperationException("Driver analog axes were routed incorrectly.");
        if (controls.Route(VehicleSeat.Gunner, forward, true, aim, true) != (Vector2.Zero, aim) ||
            controls.Route(VehicleSeat.Driver, forward, false, aim, false) != default)
            throw new InvalidOperationException("Gun seat or tracking-loss input leaked into driving.");
        if (controls.Route(VehicleSeat.ArmedDriver, Vector2.Zero, true, Vector2.Zero, false).Aim != Vector2.Zero ||
            controls.Route(VehicleSeat.ArmedDriver, forward, true, aim, false) != (forward, Vector2.Zero))
            throw new InvalidOperationException("Armed driver stick input reached the gun or lost throttle.");
        Console.WriteLine("Vehicle stick neutral gate, throttle, reverse, independent pitch, and gun-seat routing passed.");
        return 0;
    }

    private static int VerifyVehicleSeatsInGame(params VehicleSeat[] expected)
    {
        using var rifle = new RiflePosePublisher();
        VehicleSeat previous = VehicleSeat.OnFoot;
        int matched = 0;
        long deadline = Environment.TickCount64 + 65000;
        while (Environment.TickCount64 < deadline)
        {
            long now = Environment.TickCount64;
            var seat = rifle.ReadVehicleSeat(now);
            if (seat != previous)
            {
                Console.WriteLine($"Tracked native seat tick={now}: {seat}.");
                previous = seat;
                if (seat == expected[matched] && ++matched == expected.Length) return 0;
            }
            Thread.Sleep(15);
        }
        Console.Error.WriteLine($"Received {matched} of {expected.Length} expected seat transitions within 65 seconds.");
        return 1;
    }
}
