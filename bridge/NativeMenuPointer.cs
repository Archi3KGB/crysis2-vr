using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed class NativeMenuPointer
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MenuRect { public int Left,Top,Right,Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MenuPoint { public int X,Y; }
        [DllImport("user32.dll",EntryPoint="GetClientRect")] private static extern bool ReadClientRect(nint window,out MenuRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window,ref MenuPoint point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
        private MenuTriggerLatch trigger;

        private static nint FocusedGame(uint gamePid)
        {
            nint window=GetForegroundWindow();
            GetWindowThreadProcessId(window,out uint owner);
            return gamePid!=0 && gamePid==owner ? window : 0;
        }

        public void Update(uint gamePid, Vector2? target, ButtonState pressed)
        {
            nint window=FocusedGame(gamePid);
            if (window==0 || target is not Vector2 point)
            {
                trigger.TryPress(false,false);
                return;
            }
            if (!ReadClientRect(window,out MenuRect rect) || rect.Right<=1 || rect.Bottom<=1) return;
            var position=new MenuPoint
            {
                X=Math.Clamp((int)(point.X*rect.Right),0,rect.Right-1),
                Y=Math.Clamp((int)(point.Y*rect.Bottom),0,rect.Bottom-1)
            };
            if (!ClientToScreen(window,ref position) || FocusedGame(gamePid)!=window ||
                !SetCursorPos(position.X,position.Y)) return;
            if (!trigger.TryPress(pressed.Active!=0,pressed.Pressed!=0) || FocusedGame(gamePid)!=window) return;
            CampaignMouseInput down=new(){Flags=2}, up=new(){Flags=4};
            if (SendInput(1,in down,sizeof(CampaignMouseInput))==1)
                SendInput(1,in up,sizeof(CampaignMouseInput));
        }

        public void Back(uint gamePid)
            => SendKey(gamePid,0x1B);

        public static void SendKey(uint gamePid,ushort key)
        {
            if (key==0 || FocusedGame(gamePid)==0) return;
            CampaignMouseInput down=new(){Type=1,VirtualKey=key},
                up=new(){Type=1,VirtualKey=key,KeyFlags=2};
            if (SendInput(1,in down,sizeof(CampaignMouseInput))==1)
                SendInput(1,in up,sizeof(CampaignMouseInput));
        }
    }
}
