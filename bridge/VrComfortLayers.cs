using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed class VrComfortLayers : IDisposable
    {
        private readonly nint instance,session,context;
        private VrQuadTexture vignette,timing;
        private int lastMask=-1, lastLevel=-1, lastFresh;
        private long frameSample;
        private float visible;
        public VrComfortLayers(nint instance,nint session,nint context) =>
            (this.instance,this.session,this.context)=(instance,session,context);

        public int Prepare(nint head,VrFitProfile fit,(float X,float Y,float Turn) stick,bool snapping,
            int fresh,long refreshPeriod,long now,Quad* target)
        {
            int count=0;
            bool inMotion=stick.X*stick.X+stick.Y*stick.Y>0.04f || MathF.Abs(stick.Turn)>0.20f;
            float wanted=snapping?1:fit.Vignette>0 && inMotion?0.82f:0;
            visible=snapping?1:visible+Math.Clamp(wanted-visible,-0.085f,0.11f);
            int opacity=Math.Clamp((int)MathF.Round(visible*12),0,12);
            int level=snapping?4:fit.Vignette;
            if(opacity>0 && level>0)
            {
                vignette??=new VrQuadTexture(instance,session,context,160,160);
                if(opacity!=lastMask || level!=lastLevel)
                {
                    using var mask=DrawMask(level,opacity);
                    vignette.Upload(mask);
                    lastMask=opacity;
                    lastLevel=level;
                }
                target[count++]=vignette.Place(head,new Pose { Qw=1,Z=-0.35f },1.36f,1.36f);
            }
            if(fit.FrameTiming)
            {
                timing??=new VrQuadTexture(instance,session,context,410,84);
                if(frameSample==0 || now-frameSample>=1000)
                {
                    double gameFps=frameSample==0?0:1000d*(fresh-lastFresh)/(now-frameSample);
                    using var image=new Bitmap(410,84,PixelFormat.Format32bppArgb);
                    using var g=Graphics.FromImage(image);
                    g.Clear(Color.FromArgb(212,15,31,43));
                    using var font=new Font("Segoe UI",25,FontStyle.Bold,GraphicsUnit.Pixel);
                    using var ink=new SolidBrush(Color.FromArgb(221,246,250));
                    string output=frameSample==0 ? "—" : $"{gameFps:0} fps";
                    g.DrawString($"PC {output}   ·   XR {refreshPeriod/1e6:0.0} ms",font,ink,16,24);
                    timing.Upload(image);
                    lastFresh=fresh;
                    frameSample=now;
                }
                target[count++]=timing.Place(head,new Pose { Qw=1,X=0.44f,Y=-0.28f,Z=-1.25f },0.40f,0.082f);
            }
            else frameSample=0;
            return count;
        }

        private static Bitmap DrawMask(int level,int opacity)
        {
            const int size=160;
            var bitmap=new Bitmap(size,size,PixelFormat.Format32bppArgb);
            var data=bitmap.LockBits(new Rectangle(0,0,size,size),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try
            {
                int[] row=new int[size];
                float edge=level==1?0.47f:level==2?0.34f:0.23f;
                for(int y=0;y<size;++y)
                {
                    float dy=(y+0.5f)/size*2-1;
                    for(int x=0;x<size;++x)
                    {
                        float dx=(x+0.5f)/size*2-1;
                        float distance=MathF.Sqrt(dx*dx+dy*dy);
                        float opacityAtPoint=level==4?1:Math.Clamp((distance-edge)/0.27f,0,1);
                        row[x]=(int)(255*opacityAtPoint*opacity/12)<<24;
                    }
                    Marshal.Copy(row,0,data.Scan0+y*data.Stride,size);
                }
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        public void Dispose() { timing?.Dispose(); vignette?.Dispose(); }
    }
}
