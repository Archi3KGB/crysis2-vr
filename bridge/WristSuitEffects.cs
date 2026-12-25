using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using static System.MathF;

internal static unsafe partial class Program
{
    private static partial class WristHud
    {
        // Prepare the two 400 ms sweeps once, outside the render loop. Only the
        // artwork is cached. The map, markers, counters and ring stay live.
        public const int SweepFrames=10, FrameMs=40;
        private static readonly Color Gold=Color.FromArgb(255,179,43), Ice=Color.FromArgb(66,239,255);
        private static readonly Lazy<Bitmap[]> sweeps=new(CreateSweeps);
        public static void WarmSweeps()=>_=sweeps.Value;
        private static Bitmap[] CreateSweeps()
        {
            var layers=new Bitmap[SweepFrames*2];
            for(int i=0;i<layers.Length;i++){
                var bmp=new Bitmap(Width,Height,PixelFormat.Format32bppPArgb);
                using var g=Graphics.FromImage(bmp);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.TranslateTransform(368,168);
                SuitFx(g,i<SweepFrames,(i%SweepFrames+1f)/SweepFrames);
                layers[i]=bmp;
            }
            return layers;
        }
        private static void PaintSweep(Graphics g,WristSuitMode mode,int frame)
        {
            if(mode==WristSuitMode.None || frame<1 || frame>SweepFrames)return;
            int index=(mode==WristSuitMode.Armor?0:SweepFrames)+frame-1;
            g.DrawImageUnscaled(sweeps.Value[index],-368,-168);
        }
        private static float Sat(float v)=>Math.Clamp(v,0f,1f);
        private static float S(float v){v=Sat(v);return v*v*(3-2*v);}
        private static Color A(Color c,float alpha)=>Color.FromArgb((int)(Sat(alpha)*255),c);
        private static Color Mix(Color a,Color b,float f){
            f=Sat(f);
            return Color.FromArgb((int)(a.R+(b.R-a.R)*f),(int)(a.G+(b.G-a.G)*f),(int)(a.B+(b.B-a.B)*f));
        }
        private static void PaintMap(Graphics g,WristMap.Sample map,WristSuitMode mode,int frame)
        {
            if(map.Level==null)return;
            if(mode!=WristSuitMode.Cloak || frame<=0 || frame>=SweepFrames){
                map.Level.Paint(g,map);
                return;
            }
            // Refract only the moving band. Compass, glyphs and contacts never move.
            using var layer=new Bitmap(Width,Height,PixelFormat.Format32bppPArgb);
            using(var m=Graphics.FromImage(layer)){
                m.SmoothingMode=SmoothingMode.AntiAlias;
                m.TranslateTransform(192,192);
                map.Level.Paint(m,map);
            }
            float front=-205+466f*frame/SweepFrames;
            for(int y=-144;y<144;y+=4){
                float dy=y-front;
                float dx=(9*Sin(.087f*dy)+4*Sin(y*.48f))*Exp(-dy*dy/1350);
                g.DrawImage(layer,new Rectangle((int)dx-154,y,308,4),38,192+y,308,4,GraphicsUnit.Pixel);
            }
        }
        static void SuitFx(Graphics g,bool armor,float t){
            var save=g.Save();
            using var face=new GraphicsPath();
            face.AddPolygon(new PointF[]{new(-368,-168),new(368,-168),new(368,168),new(-368,168)});
            g.SetClip(face);
            const float radius=14;
            var pts=new PointF[6];
            using var halo=new Pen(Gold,5);using var edge=new Pen(Gold,1.6f);
            using var fill=new SolidBrush(Gold);
            var rng=new Random(763);
            float ring=445*t;
            for(int row=-8;row<=8;row++) for(int col=-16;col<=16;col++){
                float x=(col+.5f*(row&1))*radius*1.73205f,y=row*radius*1.5f;
                float d=Sqrt(x*x+y*y);
                float seed=(float)rng.NextDouble();
                float a,b,scale,light;
                if(armor){
                    float x0=ring-d+11;
                    a=S(x0/19); b=Exp(-Pow((x0-21)/24,2));
                    scale=.44f+.49f*a+.055f*b;
                    light=a*(.15f+.3f*(1-S((x0-24)/80))+.55f*b);
                    fill.Color=A(Mix(Gold,Color.FromArgb(255,235,150),.6f*b),a*(.045f+.49f*b+seed*.065f*(1-t)));
                    edge.Color=A(Mix(Gold,Color.FromArgb(255,246,190),b*.9f),light);
                    halo.Color=A(Gold,.28f*a*b);
                }else{
                    float v=(t-.14f)*540-(y+154+x*.19f)+52*(seed-.5f);
                    float loss=S(v/64);
                    a=(1-loss)*S((t-seed*.075f)/.13f);
                    b=Exp(-Pow((v-5)/39,2));
                    scale=.94f-.61f*loss;
                    x+=loss*(seed-.5f)*45;
                    y-=loss*24;
                    light=a*(.71f+.29f*b);
                    fill.Color=A(Ice,a*(.07f+.16f*seed+.36f*b));
                    edge.Color=A(Mix(Ice,Color.White,b*.75f),light);
                    halo.Color=A(Ice,.22f*a*(.4f+b));
                    if(v>0 && v<94){
                        for(int p=0;p<4;p++){
                            float f=Sat(v/94),size=(1-f)*3.7f+1;
                            float xx=x+Sin(p*11+row*3+col)*(8+f*22),yy=y+Cos(p*17+col)*(8+f*19);
                            using var spark=new SolidBrush(A(Mix(Ice,Color.White,.4f),Sin(PI*f)*Sat((1-t)*6)));
                            g.FillRectangle(spark,xx,yy,size*1.65f,size);
                        }
                    }
                }
                if(a<=.004f)continue;
                for(int k=0;k<6;k++){
                    float angle=k*PI/3+PI/6;
                    pts[k]=new(x+radius*scale*Cos(angle),y+radius*scale*Sin(angle));
                }
                g.FillPolygon(fill,pts);g.DrawPolygon(halo,pts);g.DrawPolygon(edge,pts);
            }

            g.Restore(save);
        }
    }
}
