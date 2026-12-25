#pragma once
struct SightEye124 {
    float a[4], b[4]; // eye UV, eye-forward distance, far plane
    float style[4]; // mode, size, gap, shot animation
    float rgba[4];
};
static bool SightProject124(SightEye124& out,const float* c,const float* src,const float* dst,unsigned cfg,float pulse){
    if(!(c[18]>.001f && c[17]<0 && c[19]>0 && c[24]>c[18]))return false;
    float p[2][3];
    for(int k=0;k<2;k++){
        const float* t=k?dst:src;
        for(int j=0;j<3;j++)
            p[k][j]=(t[0]-c[3])*c[j]+(t[1]-c[7])*c[4+j]+(t[2]-c[11])*c[8+j];
    }
    if(!(p[1][1]>c[18] && p[1][1]<c[24]))return false;
    if(p[0][1]<c[18]){
        const float t=(c[18]-p[0][1])/(p[1][1]-p[0][1]);
        for(int j=0;j<3;++j)p[0][j]+=t*(p[1][j]-p[0][j]);
    }
    for(int k=0;k<2;k++){
        float* v=k?out.b:out.a;
        v[0]=.5f-.5f*p[k][0]*c[18]/(p[k][1]*c[17]);
        v[1]=.5f-.5f*p[k][2]*c[18]/(p[k][1]*c[19]);
        v[2]=p[k][1];v[3]=c[24];
        if(!(v[0]>-32 && v[0]<33 && v[1]>-32 && v[1]<33 && v[2]>0))return false;
    }
    static const float colors[][3]={{1,.065f,.045f},{.16f,1,.09f},{.06f,.9f,1},{1,.67f,.06f},{1,1,1},{1,.16f,.86f}};
    unsigned color=(cfg>>3)&7;
    if(color>=6)return false;
    out.style[0]=(float)(cfg&7);out.style[1]=((cfg>>6)&255)*.01f;
    out.style[2]=((cfg>>21)&255)*.01f;out.style[3]=pulse;
    for(int j=0;j<3;j++)out.rgba[j]=colors[color][j];
    out.rgba[3]=((cfg>>14)&127)*.01f;
    return out.style[1]>=.49f && out.style[1]<=2 && out.style[2]<=2 && out.rgba[3]<=1;
}
