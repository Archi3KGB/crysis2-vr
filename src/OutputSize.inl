// AA137 CE3, VS b3 c7. Only the high-resolution tone pass changes viewport.
    // Keep the engine buffer and the low-resolution reference pass untouched.
    ComPtr<Buffer> toneScreen, toneTransfer, toneRow;
    bool triedScreen=false,loggedScreen=false;
    void drawOutputTone(UINT n,UINT start, DrawFn draw) {
        auto ctx=c.Get();
        if(!triedScreen){
            triedScreen=true;
            D3D11_BUFFER_DESC spec{};
            spec.ByteWidth=320;
            spec.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
            HRESULT hr=d->CreateBuffer(&spec,nullptr,&toneScreen);
            spec.BindFlags=D3D11_BIND_SHADER_RESOURCE;
            if(SUCCEEDED(hr))hr=d->CreateBuffer(&spec,nullptr,&toneTransfer);
            const float screen[]={float(ow),float(oh),.5f/ow,.5f/oh};
            D3D11_SUBRESOURCE_DATA init{screen,0,0};
            spec.ByteWidth=sizeof(screen);
            spec.Usage=D3D11_USAGE_DEFAULT;
            if(SUCCEEDED(hr))hr=d->CreateBuffer(&spec,&init,&toneRow);
            if(FAILED(hr))fprintf(logFile,"AA grid: transfer setup unavailable, using original pass\n");
        }
        if(toneScreen && toneTransfer && toneRow && iw<ow && ih<oh){
            ComPtr<Buffer> source;
            UINT offset=0,length=0;
            ctx->VSGetConstantBuffers1(3,1,&source,&offset,&length);
            D3D11_BUFFER_DESC bd{};
            if(source)source->GetDesc(&bd);
            if(source && offset==0 && length>=20 && bd.ByteWidth==320 && bd.BindFlags==D3D11_BIND_CONSTANT_BUFFER){
                const D3D11_BOX row={0,0,0,16,1,1};
                ctx->CopyResource(toneTransfer.Get(),source.Get());
                ctx->CopySubresourceRegion(toneTransfer.Get(),0,112,0,0,toneRow.Get(),0,&row);
                ctx->CopyResource(toneScreen.Get(),toneTransfer.Get());
                ctx->VSSetConstantBuffers(3,1,toneScreen.GetAddressOf());
                draw(ctx,n,start);
                ctx->VSSetConstantBuffers1(3,1,source.GetAddressOf(),&offset,&length);
                if(!loggedScreen)fprintf(logFile,"AA grid: tone viewport %ux%u -> %ux%u, slot3 offset=%u length=%u\n",iw,ih,ow,oh,offset,length);
                loggedScreen=true;
                return;
            }
            if(!loggedScreen)fprintf(logFile,"AA grid: unexpected VS cbuffer bytes=%u flags=%u offset=%u length=%u, using original pass\n",bd.ByteWidth,bd.BindFlags,offset,length);
            loggedScreen=true;
        }
        draw(ctx,n,start);
    }


