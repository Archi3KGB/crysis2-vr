internal static unsafe partial class Program
{
    // The click is physical left-stick input regardless of locomotion bindings.
    private struct ModuleClicks
    {
        private const int Gap = 330;
        private bool ready, down, open, pending;
        private long last, start, released, until;
        private uint action;

        public uint Update(long now, bool active, bool pressed, bool panel, bool stationaryFallback = false)
        {
            if (!active || panel != open || now < last || now-last > 250)
            {
                this = default;
                open = panel;
                ready = active && !pressed;
                last = now;
                return 0;
            }
            last = now;
            if (now < until) { down = pressed; return action; }
            if (!ready) { ready = !pressed; down = pressed; return 0; }
            if (pending && now-released > Gap)
            {
                pending = false;
                if (stationaryFallback && !pressed) return Pulse(now, SuitChoice.Armor);
            }
            if (pressed != down)
            {
                down = pressed;
                if (down)
                {
                    start = now;
                    if (panel || (pending && now-released >= 25))
                        return Pulse(now, SuitChoice.Upgrades);
                    pending = false;
                }
                else if (!panel && now-start >= 20 && now-start < 330)
                {
                    pending = true;
                    released = now;
                }
            }
            if (down && stationaryFallback && now-start >= 330)
                return Pulse(now, SuitChoice.Cloak);
            return 0;
        }
        public static void Check()
        {
            ModuleClicks m = default;
            long t=1000;
            void Step(int dt, bool down, uint expected=0, bool open=false, bool active=true, bool fallback=false)
            {
                uint result=m.Update(t+=dt,active,down,open,fallback);
                if(result!=expected) throw new System.InvalidOperationException($"Stick at {t}: {result} != {expected}");
            }
            Step(0,false); Step(70,true); Step(60,false); Step(170,true,32); Step(45,false,32);
            Step(15,false,0,true); Step(150,false,0,true); Step(100,true,32,true);
            Step(20,true); Step(50,false);
            Step(100,true); Step(200,true); Step(190,true); Step(90,false); Step(70,true); Step(70,false);
            Step(20,false,0,false,false); Step(10,false); Step(80,true); Step(55,false);
            Step(190,false); Step(175,true); Step(90,false); Step(160,false); Step(190,false); Step(40,true);
            Step(30,false); Step(75,true,32); Step(40,true,32); Step(110,true); Step(80,false);
            Step(100,true); Step(45,false); Step(100,false); Step(100,false); Step(140,false,256,fallback:true);
            Step(140,false); Step(75,true); Step(200,true); Step(140,true,512,fallback:true);
            Step(130,true); Step(90,false);
            System.Console.WriteLine("Modules passed for double click, close, pulse, hold, timeout, focus and no-pad controls.");
        }
        private uint Pulse(long now, SuitChoice choice)
        {
            pending = false;
            if (down) ready = false;
            action = SuitGesture.Mask(choice);
            until = now+100;
            System.Console.WriteLine($"Direct suit command {choice} tick={now}.");
            return action;
        }
    }
}
