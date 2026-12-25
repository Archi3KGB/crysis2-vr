using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    // Display symbols already published by the single-player radar. No enemy search.
    private sealed class WristContacts
    {
        const int Revision=296, Tick=304, CountOffset=312, Scale=316, Threat=320, Sweep=324, Data=328, Max=32;
        public const int ByteCount=Data+Max*16;
        [StructLayout(LayoutKind.Sequential)]
        struct Symbol { public Vector2 Delta; public float Heading; public int Flags; }
        readonly Symbol[] scratch=new Symbol[Max], symbols=new Symbol[Max];
        long revision=-1;
        bool flash,combat;
        int sweep;
        public int Danger {get;private set;}
        public int Count {get;private set;}
        public int FirstFlags=>Count==0?0:symbols[0].Flags;
        public float FirstHeading=>Count==0?0:symbols[0].Heading;

        public bool Clear()
        {
            bool changed=Count!=0 || Danger!=0 || sweep!=0;
            Count=Danger=sweep=0;
            revision=-1;
            combat=flash=false;
            return changed;
        }
        static bool Red(int flags)=>(flags&8)!=0 || (flags&7)==4;
        public bool Update(MemoryMappedViewAccessor view,long now,float width,float height)
        {
            long next=view.ReadInt64(Revision);
            long stamp=view.ReadInt64(Tick);
            if(stamp<=0 || now-stamp is <0 or >250 || !(width>0 && height>0))return Clear();
            if((next&1)!=0)return false;
            bool changed=false;
            if(next!=revision){
                int n=view.ReadInt32(CountOffset);
                float scale=view.ReadSingle(Scale);
                int danger=view.ReadInt32(Threat), ripple=view.ReadInt32(Sweep);
                if(n is <0 or >Max || (n>0 && !(scale is >0 and <=2000)) ||
                   danger is <0 or >99 || ripple is <0 or >25)return Clear();
                if(n>0)view.ReadArray(Data,scratch,0,n);
                System.Threading.Thread.MemoryBarrier();
                if(next!=view.ReadInt64(Revision))return false;
                changed=n!=Count || danger!=Danger || ripple!=sweep;
                Count=n;Danger=danger;sweep=ripple;
                revision=next;
                combat=false;
                // Deltas and headings are already relative to the player. Flash
                // scale is a percentage of the original 512px map.
                for(int i=0;i<n;i++){
                    var m=scratch[i];
                    if(!(m.Delta.LengthSquared()<=256*256) || !(m.Heading is >=-180 and <=180) ||
                       m.Flags is <0 or >63 || (m.Flags&7) is <1 or >4)return Clear();
                    m.Delta*=new Vector2(width,height)*(WristMap.PixelsPerMeter/(5.12f*scale));
                    if(!float.IsFinite(m.Delta.LengthSquared()))return Clear();
                    combat|=Red(m.Flags);
                    changed|=symbols[i].Delta!=m.Delta || symbols[i].Flags!=m.Flags || symbols[i].Heading!=m.Heading;
                    symbols[i]=m;
                }
            }
            bool bright=combat && (now/220&1)==0;
            changed|=bright!=flash;
            flash=bright;
            return changed;
        }
        static Vector2 Place(Vector2 p,bool ammo)
        {
            float d=p.Length();
            if(d<.001f)return new(0,-41);
            p*=Math.Clamp(d,41f,119f)/d;
            if(ammo && p.Y>21f)p.Y=21f;
            return p;
        }

        public void PaintMapSignals(Graphics g)
        {
            if(Danger>0){
                // The red detection gauge sits inside the dial. No change to
                // the actual energy segments or their low-power color.
                using var shade=new SolidBrush(Color.FromArgb(Danger*32/99,235,29,9));
                g.FillEllipse(shade,-144,-144,288,288);
                using var tick=new Pen(Color.FromArgb(248,255,68,45),5);
                int bars=(Danger*15+98)/99;
                for(int i=0;i<bars;i++)g.DrawArc(tick,-133,-133,266,266,11-i*4,3);
            }
            if(sweep>0){
                float r=5+sweep*5.4f;
                using var ring=new Pen(Color.FromArgb((26-sweep)*9,92,255,220),3);
                g.DrawEllipse(ring,-r,-r,2*r,2*r);
            }
        }
        static readonly PointF[] chevron={new(0,-13),new(10,10),new(0,5),new(-10,10)};
        static Color Signal(int flags,bool bright)=>Red(flags)
            ? (bright?Color.FromArgb(255,119,90):Color.FromArgb(255,53,38))
            : (flags&7)==3?Color.FromArgb(255,221,50):Color.FromArgb(81,255,134);
        public void Paint(Graphics g,bool ammo)
        {
            if(Count==0)return;
            using var edge=new Pen(Color.FromArgb(245,12,14,19),5){LineJoin=LineJoin.Round};
            using var glow=new Pen(Color.Red,10){LineJoin=LineJoin.Round};
            using var ink=new SolidBrush(Color.White);
            using var floor=new Pen(Color.White,3){LineJoin=LineJoin.Round};
            for(int i=0;i<Count;i++){
                var m=symbols[i];
                var p=Place(m.Delta,ammo);
                var state=g.Save();
                g.TranslateTransform(p.X,p.Y);
                g.RotateTransform(m.Heading);
                var color=Signal(m.Flags,flash);
                ink.Color=color;
                glow.Color=Color.FromArgb(Red(m.Flags)&&flash?149:62,color);
                g.DrawPolygon(glow,chevron);
                g.DrawPolygon(edge,chevron);
                g.FillPolygon(ink,chevron);
                g.Restore(state);
                if((m.Flags&48)!=0){
                    int sign=(m.Flags&16)!=0?-1:1;
                    float x=p.X+(p.X>0?-17:17);
                    PointF[] mark={new(x-5,p.Y-sign*2),new(x,p.Y+sign*4),new(x+5,p.Y-sign*2)};
                    floor.Color=color;
                    g.DrawLines(edge,mark);
                    g.DrawLines(floor,mark);
                }
            }
        }

        public static void Check()
        {
            using var memory=MemoryMappedFile.CreateNew(null,ByteCount);
            using var view=memory.CreateViewAccessor();
            var contacts=new WristContacts();
            view.Write(Tick,1000L);view.Write(CountOffset,2);view.Write(Scale,200f);
            view.Write(Data,-1.85f);view.Write(Data+4,-4.85f);
            view.Write(Data+8,162f);view.Write(Data+12,2);
            view.Write(Data+16,41.35f);view.Write(Data+20,-46f);
            view.Write(Data+24,-138f);view.Write(Data+28,3);
            bool Update(long now=1000)=>contacts.Update(view,now,900,900);
            if(sizeof(Symbol)!=16 || !Update() || contacts.Count!=2 ||
               MathF.Abs(contacts.symbols[1].Delta.X-96.31f)>.05f ||
               contacts.symbols[0].Delta.Y>=0 || contacts.symbols[1].Heading!=-138f ||
               Update() || Place(new(0,100),true).Y!=21 ||
               MathF.Abs(Place(new(200,0),false).X-119)>.001f || Place(Vector2.Zero,true).Y>=-25)
                throw new InvalidDataException($"Watch marker position count={contacts.Count} data={contacts.symbols[1].Delta} h={contacts.symbols[1].Heading} rear={Place(new(0,100),true)}");
            view.Write(Revision,1L);view.Write(CountOffset,0);
            if(Update() || contacts.Count!=2)throw new InvalidDataException("Torn watch marker frame");
            view.Write(Revision,2L);
            if(!Update() || contacts.Count!=0)throw new InvalidDataException("Hidden watch markers");
            view.Write(Revision,4L);view.Write(CountOffset,2);
            if(!Update() || Update(1250) || !Update(1251) || contacts.Count!=0)
                throw new InvalidDataException("Expired watch markers");
            view.Write(CountOffset,33);
            if(Update() || contacts.Count!=0)throw new InvalidDataException("Oversize watch marker frame");
            view.Write(Revision,6L);view.Write(CountOffset,1);view.Write(Data+12,4|32);
            if(!Update() || !Update(1220) || Signal(4,true)==Signal(4,false) ||
               Signal(2,false).G<230 || Signal(3,false).R<240 || !Red(2|8))
                throw new InvalidDataException("Watch alert state");
            view.Write(Revision,8L);view.Write(Data+8,-40f);
            if(!Update(1220) || contacts.FirstHeading!=-40)throw new InvalidDataException("Heading-only change");
            view.Write(Revision,10L);view.Write(Data+8,float.NaN);
            if(!Update() || contacts.Count!=0)throw new InvalidDataException("Invalid bearing");
        }
    }
}