internal static unsafe partial class Program
{
    private struct SnapSteering
    {
        private int direction;
        private bool ready;
        private float start,target;
        private long stopAt;
        public bool Turning => direction!=0;

        public float Update(bool enabled,bool stickReady,float stick,float yaw,int angle,long now)
        {
            if(!enabled || !stickReady || !float.IsFinite(yaw)) { this=default; return 0; }
            if(MathF.Abs(stick)<0.25f) ready=true;
            if(direction==0 && ready && MathF.Abs(stick)>=0.72f)
            {
                ready=false;
                direction=stick>0?1:-1;
                start=yaw;
                target=angle*MathF.PI/180;
                stopAt=now+800;
            }
            if(direction==0) return 0;
            float delta=yaw-start;
            float progress=direction*MathF.Atan2(MathF.Sin(delta),MathF.Cos(delta));
            float remaining=target-progress;
            if(now>=stopAt || remaining<0.026f || progress< -0.18f) { direction=0; return 0; }
            return direction*Math.Clamp(remaining*5,0.24f,1f);
        }

        public static void Check()
        {
            SnapSteering snap=default;
            if(snap.Update(true,true,1,3.1f,30,1000)!=0 ||
                snap.Update(true,true,0,3.1f,30,1010)!=0 ||
                snap.Update(true,true,1,3.1f,30,1020)<=0 ||
                snap.Update(true,true,1,-2.66f,30,1140)!=0 ||
                snap.Update(true,true,1,-2.66f,30,1150)!=0)
                throw new InvalidOperationException("Snap turning did not arm, wrap, stop or require a neutral stick.");
            snap.Update(true,true,0,-2.66f,30,1160);
            if(snap.Update(true,true,-1,-2.66f,30,1170)>=0 ||
                snap.Update(true,true,-1,-2.66f,30,2130)!=0)
                throw new InvalidOperationException("Snap turning failed to turn left or time out.");
        }
    }
}
