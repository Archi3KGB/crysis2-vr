// The prepared scene submits a unit sky dome translated to the common camera.
// Use the actual eye translation for this draw only. Keep both eye projections,
// HDR, atmosphere and the depth/occlusion pipeline intact.
static bool bufferBytes(Buffer* b, unsigned size) {
    if (!b) return false;
    D3D11_BUFFER_DESC q{}; b->GetDesc(&q);
    return q.ByteWidth==size;
}
static bool drawSky136(Context* c,UINT n,UINT start,INT base){
    if (n!=2400 || c!=active || !eye || inside || !pipeAA || !(matched&(1<<(eye-1)))) return false;
    const int k=eye-1;
    const auto& p=skyPosition[k];
    if(!std::isfinite(p[0]+p[1]+p[2]))return false;
    // Stock DX11 sky layout: two three-row VS buffers and an eleven-row
    // atmospheric PS block. Reject other meshes and auxiliary render targets.
    ComPtr<Buffer> vs0,world,view,ps0;
    c->VSGetConstantBuffers(0,1,&vs0); if(!bufferBytes(vs0.Get(),48))return false;
    c->VSGetConstantBuffers(1,1,&world); if(!bufferBytes(world.Get(),48))return false;
    c->VSGetConstantBuffers(3,1,&view); if(!bufferBytes(view.Get(),320))return false;
    c->PSGetConstantBuffers(0,1,&ps0); if(!bufferBytes(ps0.Get(),176))return false;
    ComPtr<ID3D11RenderTargetView> target;
    c->OMGetRenderTargets(1,&target,nullptr);
    auto rt=desc(texture(target.Get()).Get());
    if(rt.Format!=DXGI_FORMAT_R16G16B16A16_FLOAT || rt.Width!=iw || rt.Height!=ih)return false;
    auto& buffer=pipeAA->skyWorld[k];
    if(!buffer){
        D3D11_BUFFER_DESC q{};
        q.ByteWidth=48;q.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        q.Usage=D3D11_USAGE_DYNAMIC;q.CPUAccessFlags=D3D11_CPU_ACCESS_WRITE;
        if(FAILED(pipeAA->d->CreateBuffer(&q,nullptr,&buffer)))return false;
    }
    const float matrix[12]={1,0,0,p[0],0,1,0,p[1],0,0,1,p[2]};
    D3D11_MAPPED_SUBRESOURCE mapped{};
    if(FAILED(c->Map(buffer.Get(),0,D3D11_MAP_WRITE_DISCARD,0,&mapped)))return false;
    memcpy(mapped.pData,matrix,sizeof(matrix)); c->Unmap(buffer.Get(),0);
    c->VSSetConstantBuffers(1,1,buffer.GetAddressOf());
    (IndexedFn(original[12]))(c,n,start,base);
    c->VSSetConstantBuffers(1,1,world.GetAddressOf());
    if(++pipeAA->skyCount[k]==1 && logFile)
        fprintf(logFile,"AA136 sky eye=%u mode=%u %ux%u\n",k,mode,iw,ih);
    return true;
}
