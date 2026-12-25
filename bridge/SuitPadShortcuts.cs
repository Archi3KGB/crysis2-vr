internal static unsafe partial class Program
{
    // The physical thumb rests are separate capacitive inputs. A button or stick
    // touch from finger animation must never count as either of these taps.
    private struct SuitPadShortcuts
    {
        private const int MinTouchMs = 25, MinGapMs = 35, MaxGapMs = 330;
        public const int HoldMs = 220;
        private Pad left, right;
        private long lastPoll, pulseEnd, inhibitUntil;
        private SuitChoice pulse;

        private struct Pad
        {
            private bool armed, down, firstTap;
            private long start, released;

            public bool Sample(bool active, bool touch, long now)
            {
                if (!active) { this = default; return false; }
                if (!armed) { armed = !touch; return false; }
                if (touch == down) return false;
                down = touch;
                if (touch) { start = now; return false; }
                long duration = now - start;
                long gap = start - released;
                if (duration < MinTouchMs || duration >= HoldMs || (firstTap && gap < MinGapMs))
                {
                    firstTap = false;
                    return false;
                }
                bool pair = firstTap && gap <= MaxGapMs;
                firstTap = !pair;
                released = now;
                return pair;
            }
        }

        public SuitChoice Update(long now, bool leftActive, bool leftTouched, bool rightActive, bool rightTouched)
        {
            // Start on a clean lift after focus loss or a long stall.
            if (now < lastPoll || now - lastPoll > 200) this = default;
            lastPoll = now;
            if (now < inhibitUntil) return now < pulseEnd ? pulse : SuitChoice.None;
            bool armor = left.Sample(leftActive, leftTouched, now);
            bool cloak = right.Sample(rightActive, rightTouched, now);
            if (!armor && !cloak) return SuitChoice.None;
            left = right = default;
            // Don't send two mode requests for a simultaneous gesture.
            pulse = armor == cloak ? SuitChoice.None : armor ? SuitChoice.Armor : SuitChoice.Cloak;
            pulseEnd = now + 100;
            inhibitUntil = now + 165;
            if (pulse != SuitChoice.None) Console.WriteLine($"Suit pad double tap {pulse} tick={now}.");
            return pulse;
        }

        public static void Verify()
        {
            SuitPadShortcuts pads = default;
            long t = 1000;
            void Check(int elapsed, bool l = false, bool r = false, SuitChoice expected = SuitChoice.None, bool active = true)
            {
                t += elapsed;
                var got = pads.Update(t,active,l,active,r);
                if (got != expected) throw new InvalidOperationException($"At {t} expected {expected}, got {got}");
            }
            Check(0,true,true); Check(60); // started with both resting
            Check(60,true); Check(70); Check(50,false,true); Check(60); // opposite sides
            Check(180); Check(190);
            Check(30,true); Check(80); Check(130,true); Check(75,expected:SuitChoice.Armor);
            Check(90,expected:SuitChoice.Armor); Check(12); Check(95);
            Check(45,false,true); Check(100); Check(75,false,true); Check(100,expected:SuitChoice.Cloak);
            Check(180);
            Check(30,true); Check(20); Check(60,true); Check(60); // bounce then one tap
            Check(15,true); Check(60); // too little gap
            Check(100,true); Check(110,true); Check(115,true); Check(10); // hold
            Check(30,true); Check(50); Check(60,active:false); Check(10); Check(40,true); Check(60);
            Check(300,true); Check(30); // tracking gap with thumb down
            Check(30,true,true); Check(60); Check(60,true,true); Check(60); Check(180);
            Check(30,true); Check(50); Check(200); Check(150,true); Check(75); // too slow
            pads = default;
            Check(1); Check(30,true); Check(100); pads = default; // pause
            Check(30); Check(50,true); Check(60);
            Console.WriteLine("Suit pad checks passed for separate taps, pulse length, holds, bounce, simultaneous input, tracking loss and pause.");
        }
    }
}
