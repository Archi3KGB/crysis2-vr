using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Numerics;
using System.Xml.Linq;
using static System.MathF;

internal static unsafe partial class Program
{
    // Only the static vector shape records of the installed level map are read.
    // No Flash interpreter, scripts or external resource references.
    private sealed class WristMap : IDisposable
    {
        public readonly record struct Sample(WristMap Level, float X, float Y, float Heading);
        readonly GraphicsPath outlines = new();
        readonly Dictionary<int,GraphicsPath> solids = new();
        readonly List<int> alphas = new() { 0 };
        float left, top, width, height;
        public float Width=>width;
        public float Height=>height;
        public const float PixelsPerMeter=2.65f;
        public static WristMap Load(string folder, string level)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(level) ||
                level.Length > 64 || level.Any(c => !char.IsLetterOrDigit(c) && c!='_')) return null;
            var map = new WristMap();
            try
            {
                string root = Path.Combine(folder,"GameCrysis2","Levels",level);
                var xml = XDocument.Load(Path.Combine(root,level+".xml")).Root.Element("MiniMap");
                if(xml==null) throw new InvalidDataException("No map metadata.");
                map.left = (float)xml.Attribute("startX");
                map.top = (float)xml.Attribute("endY");
                map.width = (float)xml.Attribute("endX") - map.left;
                map.height = map.top - (float)xml.Attribute("startY");
                if (!(map.width is >0 and <100000 && map.height is >0 and <100000)) throw new InvalidDataException("Invalid bounds.");
                string asset = Path.GetFileName((string)xml.Attribute("Filename"));
                if(!asset.EndsWith(".gfx",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                using var input=File.OpenRead(Path.Combine(root,"Minimap",asset));
                using var data=new BinaryReader(input);
                int signature=data.ReadInt32()&0xffffff;
                int size=data.ReadInt32();
                if(signature!=0x584643 || size is <16 or >262144) throw new InvalidDataException("Map format");
                using var unzip=new ZLibStream(input,CompressionMode.Decompress);
                using var rd=new BinaryReader(unzip);
                var bytes=rd.ReadBytes(size-8);
                if(bytes.Length!=size-8) throw new EndOfStreamException();
                map.ReadShapes(bytes);
                return map;
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                Console.WriteLine($"Wrist map unavailable for {level}: {e.Message}");
                map.Dispose();return null;
            }
        }
        public Sample Locate(Vector4 pos)
        {
            if(!(pos.Z*pos.Z+pos.W*pos.W is >.001f and <1.1f &&
              Abs(pos.X-left)<width*2 && Abs(top-pos.Y)<height*2))return default;
            return new(this,Round((pos.X-left)*4)/4,Round((top-pos.Y)*4)/4,Round(Atan2(pos.Z,pos.W)*180/PI));
        }
        public void Paint(Graphics g, Sample at)
        {
            var state=g.Save();
            g.RotateTransform(-at.Heading);
            const float pixelsPerMeter=PixelsPerMeter;
            g.TranslateTransform(-at.X*pixelsPerMeter,-at.Y*pixelsPerMeter);
            g.ScaleTransform(pixelsPerMeter,pixelsPerMeter);
            foreach(var pair in solids){
                int alpha=alphas[pair.Key];
                if(alpha==0)continue;
                using var ink=new SolidBrush(Color.FromArgb(Math.Clamp(alpha+30,55,150),27,131,124));
                g.FillPath(ink,pair.Value);
            }
            using var line=new Pen(Color.FromArgb(175,94,205,187),.57f){LineJoin=LineJoin.Round};
            g.DrawPath(line,outlines);
            g.Restore(state);
        }
        public void Dispose(){outlines.Dispose();foreach(var p in solids.Values)p.Dispose();}
        sealed class Bits
        {
            public readonly byte[] b;
            public int pos,limit;
            public Bits(byte[] bytes){b=bytes;limit=bytes.Length*8;}
            public int Get(int n){
                if(n<0 || n>31 || pos+n>limit)throw new InvalidDataException("Map record bounds");
                int v=0;while(n-->0){v=(v<<1)|((b[pos>>3]>>(7-(pos&7)))&1);pos++;}return v;
            }
            public int Signed(int n){if(n==0)return 0;int v=Get(n);return v<<(32-n)>>(32-n);}
            public int Word()=>Get(8)|(Get(8)<<8);
            public void Align()=>pos=(pos+7)&~7;
            public (int,int,int,int) Rect(){int n=Get(5);var t=(Signed(n),Signed(n),Signed(n),Signed(n));Align();return t;}
        }
        void ReadShapes(byte[] bytes)
        {
            var r=new Bits(bytes);
            var (l,xmax,t,ymax)=r.Rect();
            if(xmax<=l||ymax<=t)throw new InvalidDataException();
            r.pos+=32;
            while(r.pos<r.limit){
                int h=r.Word(),tag=h>>6,len=h&63;
                if(len==63)len=r.Word()|(r.Word()<<16);
                if(tag==0)break;
                if(len<0||len>(r.limit-r.pos)/8)throw new InvalidDataException();
                if(tag!=32&&tag!=83){r.pos+=len*8;continue;}
                r.limit=r.pos+len*8;
                r.Word();r.Rect();if(tag==83){r.Rect();r.Get(8);}
                int fills=0,nf=0,ns=0,offset=0;
                void Styles(){
                r.Align();offset=alphas.Count-1;
                int extra=r.Get(8);if(extra==255)extra=r.Word();
                fills=extra+offset;
                if(fills>2048)throw new InvalidDataException("Map style limit");
                for(int i=0;i<extra;i++){
                    if(r.Get(8)!=0)throw new InvalidDataException("Unsupported gradient");
                    r.Get(24);alphas.Add(r.Get(8));
                }
                int strokes=r.Get(8);if(strokes==255)strokes=r.Word();
                for(int i=0;i<strokes;i++){
                    r.Word();if(tag==83){
                        var flags=r.Word();
                        if((flags&8)!=0)throw new InvalidDataException("Line fill");
                        if((flags&48)==32)r.Word(); // miter limit
                    }
                    r.Get(24);r.Get(8);
                }
                nf=r.Get(4);ns=r.Get(4);
                }
                Styles();
                int Fill(){int i=r.Get(nf);return i==0?0:i+offset;}
                int x=0,y=0,a=0,b=0;
                PointF P(int u,int v)=>new((u-l)*width/(xmax-l),(v-t)*height/(ymax-t));
                var edges=new Dictionary<int,List<(PointF from, PointF to)>>();
                void Add(int style,PointF from,PointF to){
                    if(style<=0||style>fills||from==to)return;
                    if(!edges.TryGetValue(style,out var list))edges[style]=list=new();
                    list.Add((from,to));
                }
                while(r.pos<r.limit){
                    if(r.Get(1)==0){
                        int flags=r.Get(5);if(flags==0)break;
                        if((flags&1)!=0){int m=r.Get(5);x=r.Signed(m);y=r.Signed(m);outlines.StartFigure();}
                        if((flags&2)!=0)a=Fill();
                        if((flags&4)!=0)b=Fill();
                        if((flags&8)!=0)r.Get(ns);
                        if((flags&16)!=0)Styles();
                        continue;
                    }
                    bool straight=r.Get(1)!=0;int n=r.Get(4)+2;
                    var start=P(x,y);
                    if(straight){
                        if(r.Get(1)!=0){x+=r.Signed(n);y+=r.Signed(n);}
                        else if(r.Get(1)!=0)y+=r.Signed(n);else x+=r.Signed(n);
                    }else{
                        x+=r.Signed(n);y+=r.Signed(n);
                        x+=r.Signed(n);y+=r.Signed(n);
                    }
                    var end=P(x,y);
                    if(start!=end){outlines.AddLine(start,end);Add(a,start,end);Add(b,end,start);}
                }
                foreach(var pair in edges){
                    var path=solids[pair.Key]=new GraphicsPath(FillMode.Alternate);
                    var rest=pair.Value.ToLookup(e=>e.from).ToDictionary(k=>k.Key,k=>new Stack<PointF>(k.Select(e=>e.to)));
                    foreach(var edge in pair.Value){
                        var p=edge.from;path.StartFigure();
                        while(rest.TryGetValue(p,out var next)&&next.Count>0){
                            var q=next.Pop();path.AddLine(p,q);p=q;
                            if(p==edge.from){path.CloseFigure();break;}
                        }
                    }
                }
                if(outlines.PointCount>0)return;
            }
            throw new InvalidDataException("No map contours");
        }
    }
}
