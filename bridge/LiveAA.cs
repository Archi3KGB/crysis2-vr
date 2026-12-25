using System.IO.MemoryMappedFiles;
internal static unsafe partial class Program
{
    // Same 1024-byte process-local channel and mutex as Controller.inl.
    private sealed class LiveAA : IDisposable
    {
        readonly string name;
        MemoryMappedFile file;
        MemoryMappedViewAccessor bus;
        Mutex gate;
        long next;
        int pending;
        bool startupChecked;
        public int Active { get; private set; }
        public LiveAA(uint pid,int startup)
        {
            name=@"Local\C2VR-AA11-"+pid;
            Active=startup;
        }
        public void Dispose()
        {
            bus?.Dispose(); file?.Dispose(); gate?.Dispose();
            bus=null; file=null; gate=null;
        }
        public void Tick(PauseOverlay menu,VrLanguage lang)
        {
            long now=Environment.TickCount64;
            if(now<next && !menu.AaDirty)return;
            next=now+(pending==0?140:16);
            try {
                if(bus==null){
                    gate=Mutex.OpenExisting(name+"-lock");
                    file=MemoryMappedFile.OpenExisting(name);
                    bus=file.CreateViewAccessor(0,1024);
                }
                try {if(!gate.WaitOne(0))return;}catch(AbandonedMutexException){}
                int mode,hint,state,ack,error,seq;
                bool unavailable=false;
                try {
                    state=bus.ReadInt32(20);
                    if(state!=1 && state!=3)return;
                    ack=bus.ReadInt32(16);seq=bus.ReadInt32(0);
                    mode=bus.ReadInt32(24);hint=bus.ReadInt32(28);
                    error=bus.ReadInt32(96);
                    if(mode<0 || mode>6 || bus.ReadInt32(52)==0)return;
                    Active=mode;
                    if(seq!=ack)return;
                    if(menu.AaDirty){
                        var fit=menu.Fit;
                        int target=fit.AntiAliasing, preset=fit.NgxPreset;
                        unavailable=(bus.ReadInt32(52)&(1<<target))==0 ||
                            (target>=2 && (bus.ReadInt32(56)&(1<<preset))==0);
                        int scale=bus.ReadInt32(32); // Never apply a pending resolution edit here.
                        if(scale<70 || scale>130)return;
                        menu.AaDirty=false;
                        pending=0;
                        if(!unavailable && (target!=mode || (target>=2 && preset!=hint))){
                            pending=unchecked(seq+1);if(pending==0)pending=1;
                            bus.Write(4,target);bus.Write(8,preset);bus.Write(12,scale);
                            bus.Write(0,pending);
                            Console.WriteLine($"Live AA requested seq={pending} mode={target} hint={preset} scale={scale}");
                            next=now+16;
                            return;
                        }
                        error=unavailable?-1:0;
                    }else if(pending==0){
                        if(startupChecked)return;
                        startupChecked=true;
                        if(menu.Fit.AntiAliasing==mode && (mode<2 || menu.Fit.NgxPreset==hint))return;
                        menu.AaStartupFallback(mode,hint);
                        return;
                    }
                    startupChecked=true;
                    pending=0;
                } finally {gate.ReleaseMutex();}
                menu.AaResult(mode,hint,error,lang);
            }catch(Exception e) when(e is IOException or WaitHandleCannotBeOpenedException or UnauthorizedAccessException){
                Dispose();next=now+1000;
                if(menu.AaDirty){
                    menu.AaDirty=false;
                    menu.AaOffline(lang);
                    Console.WriteLine($"Live AA unavailable: {e.Message}");
                }
            }
        }
    }
}
