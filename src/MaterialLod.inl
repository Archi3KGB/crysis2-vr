// One cache per upscaling configuration, retired with the stereo features.
// Preserve renderer state across eye and HUD boundaries.
struct MaterialLod {
    using Sampler=ID3D11SamplerState;
    struct Entry {ComPtr<Sampler> original,adjusted;};
    Entry entries[64]{};
    unsigned count=0;
    Sampler *restore[16]{};
    unsigned touched=0;
    float adjustment=0;
    void configure(){
        if(mode<3||!ow||!oh||iw>=ow||ih>=oh)return;
        adjustment=std::max(-1.f,0.5f*std::log2((float(iw)/ow)*(float(ih)/oh)));
    }
    Sampler* lookup(ID3D11Device* device,Sampler* s){
        if(!s)return s;
        for(unsigned i=0;i<count;i++){
            auto& a=entries[i];
            if(a.original.Get()==s)return a.adjusted?a.adjusted.Get():s;
        }
        if(count==64)return s;
        Entry& a=entries[count++];a.original=s;
        D3D11_SAMPLER_DESC desc{};s->GetDesc(&desc);
        if(desc.AddressU!=D3D11_TEXTURE_ADDRESS_WRAP||desc.AddressV!=D3D11_TEXTURE_ADDRESS_WRAP||
           (desc.Filter!=D3D11_FILTER_ANISOTROPIC&&desc.Filter!=D3D11_FILTER_MIN_MAG_MIP_LINEAR)||desc.MaxLOD<2||desc.MinLOD>0||
           desc.MipLODBias!=0.f)return s;
        desc.MipLODBias=adjustment;
        desc.Filter=D3D11_FILTER_ANISOTROPIC;
        desc.MaxAnisotropy=std::max(8u,desc.MaxAnisotropy);
        if(FAILED(device->CreateSamplerState(&desc,&a.adjusted)))return s;
        return a.adjusted.Get();
    }
    void apply(Context* c,ID3D11Device* device,UINT base,UINT n,Sampler* const* samplers){
        Sampler* states[16];
        for(unsigned i=0;i<n;i++){
            const auto slot=base+i;
            states[i]=lookup(device,samplers[i]);
            if(states[i]!=samplers[i]){
                restore[slot]=samplers[i];touched|=1u<<slot;
            }else touched&=~(1u<<slot);
        }
        using Bind=void(STDMETHODCALLTYPE*)(Context*,UINT,UINT,Sampler* const*);
        reinterpret_cast<Bind>(original[10])(c,base,n,states);
    }
    void finish(Context* c){
        if(!touched)return;
        Sampler* current[16]{};
        c->PSGetSamplers(0,16,current);
        for(unsigned i=0;i<16;i++){
            if(touched&(1u<<i)){
                for(unsigned j=0;j<count;j++){
                    auto& a=entries[j];
                    if(a.original.Get()==restore[i]&&current[i]==a.adjusted.Get()){
                        c->PSSetSamplers(i,1,restore+i);break;
                    }
                }
            }
            if(current[i])current[i]->Release();
        }
        touched=0;
    }
};
