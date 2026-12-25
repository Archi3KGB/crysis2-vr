// Called on the camera thread. Validate the entire packet before eye 0.
// An eye that crosses the deadline still uses its own transform, but the
// pair's key is cancelled so it cannot be submitted as a fresh XR frame.
struct StereoPoseGate {
    ULONGLONG stamp;
    DWORD thread;
    unsigned expired,invalid,skipped,expiredFresh;
    static bool valid(const float* v){
        for(int i=0;i<16;++i)if(!(v[i]>=-1.5f&&v[i]<=1.5f))return false;
        return v[12]<v[13] && v[14]<v[15];
    }
    const float* get(RendererEyePacket& packet,int eye,ULONGLONG now,DWORD caller,bool paced=false){
        bool fresh=packet.tick && packet.tick<=now && now-packet.tick<=250;
        if(!eye){
            stamp=0;
            if(!fresh || !valid(packet.eyes[0]) || !valid(packet.eyes[1])){
                if(fresh)++invalid;
                packet.key=0;
                return nullptr;
            }
            // No XR publication is possible for a replay of a consumed key.
            // Avoid beginning tracked rendering on that replay within two
            // coarse clock ticks of expiry. Never reject a fresh key early.
            if(paced && !packet.key && now-packet.tick>=218){++skipped;return nullptr;}
            stamp=packet.tick;thread=caller;
        }else{
            bool matched=eye==1 && stamp && stamp==packet.tick && caller==thread;
            stamp=0;
            if(!matched){packet.key=0;return nullptr;}
            if(!fresh){if(packet.key)++expiredFresh;packet.key=0;++expired;}
        }
        return packet.eyes[eye];
    }
};
