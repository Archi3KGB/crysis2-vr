using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    // Adapted from Martin's Advanced AA v1.1 USE routing. Only a recognized,
    // already accepted interaction is eligible. Never invent an action on a free squeeze.
    private sealed class CampaignUse : IDisposable
    {
        public static bool Direct(CampaignPrompt prompt) => prompt is CampaignPrompt.Use
            or CampaignPrompt.HoldDoor or CampaignPrompt.OpenDoor or CampaignPrompt.OpenGate;

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct KeyboardInput
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
        }

        [DllImport("user32.dll", EntryPoint = "SendInput")]
        private static extern uint SendKeyInput(uint count, in KeyboardInput key, int size);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        private static bool InGame(uint pid)
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
            return pid != 0 && foreground == pid;
        }

        private static bool SendKey(bool down)
        {
            // Do not type a shortcut or take ownership of someone's physical F.
            if (down && (GetAsyncKeyState(0x46) < 0 || GetAsyncKeyState(0x10) < 0 ||
                GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 ||
                GetAsyncKeyState(0x5b) < 0 || GetAsyncKeyState(0x5c) < 0)) return false;
            var key = new KeyboardInput { Type = 1, Scan = 0x21, Flags = down ? 8u : 10u };
            return SendKeyInput(1, in key, sizeof(KeyboardInput)) == 1;
        }

        private readonly object gate = new();
        private readonly uint gripMask, sharedMask;
        private readonly Func<uint,bool> foreground;
        private readonly Func<bool,bool> send;
        private System.Threading.Timer watchdog;
        private bool armed, suppressGrip, keyDown, directHold, releasePending;
        private object ticket;
        private long last, earliestUp;
        private uint owner;

        public CampaignUse(uint grip, uint shared, Func<uint,bool> focused = null, Func<bool,bool> dispatch = null)
        {
            gripMask = grip;
            sharedMask = shared;
            foreground = focused ?? InGame;
            send = dispatch ?? SendKey;
        }

        private void Release()
        {
            // Keep retrying a failed key-up even after focus loss or disposal.
            if (!keyDown) return;
            if (!send(false)) { releasePending = true; return; }
            keyDown = false;
            watchdog?.Dispose();
            watchdog = null;
        }

        private void CheckFocus(object state)
        {
            lock (gate)
            {
                if (!keyDown || !ReferenceEquals(state, ticket)) return;
                if (!foreground(owner) || Environment.TickCount64 - last >= 600 || releasePending)
                {
                    armed = false;
                    releasePending = true;
                    Release();
                }
            }
        }

        public void Cancel()
        {
            lock (gate)
            {
                armed = false;
                if (directHold || keyDown) suppressGrip = true;
                directHold = false;
                Release();
            }
        }

        public uint Route(uint buttons, CampaignPrompt prompt, bool enabled, uint pid,
            bool tracked, bool pressed, long now)
        {
            lock (gate)
            {
                // OpenXR can continue reporting a squeeze after losing the hand pose.
                // End a tracked Use hold and require a release before rearming it.
                if (!tracked || (keyDown && (!enabled || owner != pid)))
                {
                    Cancel();
                    return suppressGrip ? buttons & ~gripMask : buttons;
                }
                if (!pressed) directHold = false;
                else if ((buttons & gripMask) != 0 && Direct(prompt)) directHold = true;
                if (!enabled || pid == 0)
                {
                    armed = false;
                    if (!pressed) suppressGrip = false;
                    return suppressGrip ? buttons & ~gripMask : buttons;
                }
                last = now;
                if (keyDown && (releasePending || !foreground(owner)))
                {
                    Cancel();
                    return buttons & ~gripMask;
                }
                if (!pressed)
                {
                    armed = true;
                    if (now >= earliestUp) Release();
                    suppressGrip = false;
                }
                else if (armed)
                {
                    armed = false;
                    // End a short pulse before the next distinct squeeze.
                    Release();
                    if (!keyDown && Direct(prompt) && (buttons & gripMask) != 0 &&
                        (buttons & sharedMask) == 0 && foreground(pid) && send(true))
                    {
                        owner = pid;
                        keyDown = true;
                        releasePending = false;
                        earliestUp = now + 110;
                        ticket = new object();
                        watchdog = new System.Threading.Timer(CheckFocus, ticket, 100, 100);
                        Console.WriteLine($"VR interaction tick={now} prompt={prompt} route=F");
                    }
                    suppressGrip = keyDown;
                }
                // Never switch an accepted press to the other route, even when
                // the prompt fades or the watchdog has already released the key.
                return keyDown ? buttons & ~(gripMask | sharedMask)
                    : suppressGrip ? buttons & ~gripMask : buttons;
            }
        }

        public void Dispose() => Cancel();
    }
}
