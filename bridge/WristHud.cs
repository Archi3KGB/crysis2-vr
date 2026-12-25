using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Numerics;

internal static unsafe partial class Program
{
    private enum WristFireMode : byte { None, Single, Burst, Auto, Alternate }
    private enum WristSuitMode : byte { None, Armor, Cloak }
    private readonly record struct WristStatus(WristFireMode Fire, WristSuitMode Suit, bool Visor, bool Nanovision);

    private static partial class WristHud
    {
        // 03B inner forearm panel
        public const int Width=736, Height=336;
        public const float WidthMeters=.158f, HeightMeters=WidthMeters*Height/Width;
        private const float WristInset=.083f;
        private static readonly Color Ink=Color.FromArgb(249,255,255);
        private static readonly Color CyanInk=Color.FromArgb(94,255,233);
        private static readonly Color Amber=Color.FromArgb(255,191,67);
        private static readonly Color Track=Color.FromArgb(29,70,77);

        public static bool TryPlace(Pose eye, StereoForearmPose? forearm, out Pose panel, Pose? rightEye = null,VrFitProfile fit=null)
        {
            panel=default;
            if(forearm is not StereoForearmPose arm)return false;
            Vector3 axis=arm.Wrist-arm.Elbow;
            float length=axis.Length();
            if(!(length is >=.09f and <=.65f && arm.Radius is >=.015f and <=.065f))return false;
            axis/=length;
            Vector3 palm=axis*Vector3.Dot(arm.Dorsal,axis)-arm.Dorsal;
            if(!(palm.LengthSquared() is >.035f and <1.6f))return false;
            palm=Vector3.Normalize(palm);
            var q=new Quaternion(eye.Qx,eye.Qy,eye.Qz,eye.Qw);
            if(!(q.LengthSquared() is >=.95f and <=1.05f))return false;
            var origin=new Vector3(eye.X,eye.Y,eye.Z);
            var mid=rightEye is Pose right ? Vector3.Lerp(origin,new Vector3(right.X,right.Y,right.Z),.5f) : origin;
            // The solved bone is offset within the asymmetric suit cuff. Keep the
            // palm-side mount and correct its lateral drift toward the visible center.
            var center=arm.Wrist-axis*MathF.Min((fit?.CuffDistance??83)*.001f,length*.9f);
            var toEyes=Vector3.Transform(mid-origin,Quaternion.Inverse(q))-center;
            var radial=toEyes-axis*Vector3.Dot(toEyes,axis);
            float radius=arm.Radius+(fit?.CuffLift??4)*.001f;
            const float rad=MathF.PI/180;
            palm=Vector3.Transform(palm,Quaternion.CreateFromAxisAngle(axis,(fit?.CuffAround??0)*rad));
            if(!(radial.LengthSquared()>radius*radius))return false;
            var outward=palm;
            var point=origin+Vector3.Transform(center+outward*radius,q);
            var normal=mid-point;
            if(!(normal.LengthSquared() is >.015f and <2.25f))return false;
            normal=Vector3.Normalize(normal);
            if(!(Vector3.Dot(normal,Vector3.Transform(palm,q))>.06f))return false;
            // Rigid inner cuff. Gaze only determines visibility.
            var horizontal=Vector3.Normalize(Vector3.Transform(axis,q));
            normal=Vector3.Normalize(Vector3.Transform(palm,q));
            var up=Vector3.Cross(normal,horizontal);
            var orientation=Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                horizontal.X,horizontal.Y,horizontal.Z,0,up.X,up.Y,up.Z,0,normal.X,normal.Y,normal.Z,0,0,0,0,1));
            if(fit!=null)orientation=Quaternion.Normalize(orientation*CuffRotation(fit));
            if(Vector3.Dot(Vector3.Transform(Vector3.UnitZ,orientation),Vector3.Normalize(mid-point))<=.03f)return false;
            panel=new Pose{X=point.X,Y=point.Y,Z=point.Z,Qx=orientation.X,Qy=orientation.Y,Qz=orientation.Z,Qw=orientation.W};
            return true;
        }
        public static Quaternion CuffRotation(VrFitProfile p){
            const float rad=MathF.PI/180;
            return Quaternion.CreateFromAxisAngle(Vector3.UnitZ,p.CuffTurn*rad)
                 * Quaternion.CreateFromAxisAngle(Vector3.UnitX,p.CuffBank*rad)
                 * Quaternion.CreateFromAxisAngle(Vector3.UnitY,-p.CuffPitch*rad);
        }
        // The map is already camera-relative. Roll the whole radar in its
        // aperture using the horizontal perspective derivative at its center.
        public static float RadarAngle(Pose eye,Pose? right,Pose panel,float scale){
            var inv=Quaternion.Inverse(new Quaternion(eye.Qx,eye.Qy,eye.Qz,eye.Qw));
            var rel=inv*new Quaternion(panel.Qx,panel.Qy,panel.Qz,panel.Qw);
            var r=Vector3.Transform(Vector3.UnitX,rel);
            var u=Vector3.Transform(Vector3.UnitY,rel);
            var mid=new Vector3(eye.X,eye.Y,eye.Z);
            if(right is Pose e)mid=(mid+new Vector3(e.X,e.Y,e.Z))*.5f;
            var c=Vector3.Transform(new Vector3(panel.X,panel.Y,panel.Z)-mid,inv)
                -r*(204f/Width*WidthMeters*scale);
            float h=r.Z*c.X-r.X*c.Z,v=u.Z*c.X-u.X*c.Z;
            return MathF.Atan2(-v,h)*180/MathF.PI;
        }
        public static void CheckPlacement()
        {
            Pose eye=new(){Qw=1,Y=1.6f};
            var arm=new StereoForearmPose(new(-.14f,-.24f,-.53f),new(-.40f,-.24f,-.53f),-Vector3.UnitZ,.031f);
            if(!TryPlace(eye,arm,out var dial)||TryPlace(eye,null,out _)||
                TryPlace(eye,arm with{Dorsal=Vector3.UnitZ},out _)||
                MathF.Abs(dial.X+.223f)>.0001f||MathF.Abs(HeightMeters-.07213f)>.00001f)
                throw new InvalidOperationException("Inner wrist attachment or back-face rejection failed.");
            foreach(float roll in new[]{-.75f,0,.75f}){
                var q=Quaternion.CreateFromYawPitchRoll(.6f,.21f,-.3f);
                var turned=eye with{Qx=q.X,Qy=q.Y,Qz=q.Z,Qw=q.W};
                var offset=Vector3.Transform(new Vector3(.064f,0,0),q);
                var right=turned with{X=offset.X,Y=turned.Y+offset.Y,Z=offset.Z};
                var dorsal=Vector3.Transform(arm.Dorsal,Quaternion.CreateFromAxisAngle(Vector3.UnitX,roll));
                if(!TryPlace(turned,arm with{Dorsal=dorsal},out var p,right))throw new InvalidOperationException("Lost rolled wrist");
                var panelRotation=new Quaternion(p.Qx,p.Qy,p.Qz,p.Qw);
                var vector=new Vector3(p.X,p.Y-turned.Y,p.Z);
                var fromAxis=Vector3.Transform(vector,Quaternion.Inverse(q))-(arm.Wrist-WristInset*Vector3.UnitX);
                if(Vector3.Dot(Vector3.Transform(Vector3.UnitZ,panelRotation),Vector3.Transform(-dorsal,q))<.9999f ||
                   Vector3.Dot(Vector3.Transform(Vector3.UnitX,panelRotation),Vector3.Transform(Vector3.UnitX,q))<.9999f ||
                   Vector3.Distance(fromAxis,-dorsal*.035f)>.0001f)
                    throw new InvalidOperationException("Cuff slipped during wrist roll.");
            }
            foreach(float tilt in new[]{-1.3f,-.6f,.4f,1.25f}){
                var axis=new Vector3(MathF.Cos(tilt),MathF.Sin(tilt),0);
                var angled=arm with{Elbow=arm.Wrist-axis*.26f};
                if(!TryPlace(eye,angled,out var panel) ||
                    Vector3.Dot(axis,Vector3.Transform(Vector3.UnitX,new Quaternion(panel.Qx,panel.Qy,panel.Qz,panel.Qw)))<.9999f)
                    throw new InvalidOperationException("Cuff lost forearm direction.");
                if(MathF.Abs(RadarAngle(eye,null,panel,1)-tilt*180/MathF.PI)>.01f)
                    throw new InvalidOperationException("Radar did not compensate for forearm rotation.");
            }
        }
        private static void Numeral(Graphics g,string s,float x,float y,float size,Brush ink){
            using var font=new Font("Segoe UI",size,FontStyle.Bold,GraphicsUnit.Pixel);
            using var fmt=new StringFormat(StringFormat.GenericTypographic){Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
            using var shadow=new SolidBrush(Color.FromArgb(220,0,12,17));
            g.DrawString(s,font,shadow,x+1,y+2,fmt);
            g.DrawString(s,font,ink,x,y,fmt);
        }
        public static Bitmap Draw(EquipmentStatus equipment,WristStatus status,float energy,int warningPulse=0,
            VrLanguage language=VrLanguage.English,WristMap.Sample map=default,int shimmer=0,WristContacts contacts=null,WristSuitMode outgoing=WristSuitMode.None,int reveal=16,bool extra=false,float radarAngle=0)
        {
            var bmp=new Bitmap(Width,Height,PixelFormat.Format32bppArgb);
            using var g=Graphics.FromImage(bmp);
            g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            return Render03(g,bmp,equipment,status,energy,warningPulse,language,map,shimmer,contacts,outgoing,reveal,extra,radarAngle);
        }
        private static void DrawStatus(Graphics g, Brush ink, Pen pen, int icon, float x, float y)
        {
            var placement = g.Save();
            g.TranslateTransform(x, y);
            switch (icon)
            {
                case 1:
                    g.DrawPolygon(pen, new PointF[] { new(1, 4), new(11, 1), new(21, 4), new(19, 13), new(16, 18), new(11, 22), new(6, 18), new(3, 13) });
                    g.DrawLines(pen, new PointF[] { new(5, 8), new(11, 12), new(17, 8) });
                    g.DrawLines(pen, new PointF[] { new(7, 13), new(11, 16), new(15, 13) });
                    break;
                case 2:
                    g.DrawLines(pen, new PointF[] { new(2, 20), new(3, 15), new(8, 12), new(6, 9), new(6, 5), new(9, 2), new(13, 2), new(16, 5), new(16, 8) });
                    g.FillRectangle(ink, 12, 11, 3, 3);
                    g.FillRectangle(ink, 17, 15, 4, 4);
                    g.FillRectangle(ink, 20, 8, 2.5f, 2.5f);
                    g.FillRectangle(ink, 10, 18, 2.5f, 2.5f);
                    break;
                case 3:
                    g.DrawLines(pen, new PointF[] { new(2, 8), new(2, 3), new(6, 3) });
                    g.DrawLines(pen, new PointF[] { new(17, 3), new(21, 3), new(21, 8) });
                    g.DrawLines(pen, new PointF[] { new(2, 15), new(2, 20), new(6, 20) });
                    g.DrawLines(pen, new PointF[] { new(17, 20), new(21, 20), new(21, 15) });
                    g.DrawEllipse(pen, 7, 7, 9, 9);
                    g.FillEllipse(ink, 10, 10, 3, 3);
                    break;
                case 4:
                    for (int offset = 3; offset < 18; offset += 7)
                        g.DrawLines(pen, new PointF[] { new(offset, 17), new(offset - 1.4f, 13), new(offset + 1.6f, 8), new(offset, 4) });
                    g.DrawLine(pen, 2, 21, 21, 21);
                    break;
            }
            g.Restore(placement);
        }
    }
}







