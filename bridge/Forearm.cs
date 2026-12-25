using System.Drawing;
using System.Drawing.Drawing2D;
internal static unsafe partial class Program {
 private static partial class WristHud {
 static readonly PointF[][][] type03={
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,100),new(0,100)},new PointF[]{new(16,15),new(16,60),new(44,15)},new PointF[]{new(45,85),new(45,40),new(17,85)}},
new PointF[][]{new PointF[]{new(9,0),new(42,0),new(42,100),new(23,100),new(23,16),new(9,16)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,56),new(18,56),new(18,84),new(61,84),new(61,100),new(0,100),new(0,41),new(43,41),new(43,16),new(0,16)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,100),new(0,100),new(0,84),new(43,84),new(43,57),new(11,57),new(11,42),new(43,42),new(43,16),new(0,16)}},
new PointF[][]{new PointF[]{new(0,0),new(18,0),new(18,60),new(39,60),new(39,0),new(56,0),new(56,60),new(64,60),new(64,76),new(56,76),new(56,100),new(39,100),new(39,76),new(0,76)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,16),new(18,16),new(18,41),new(61,41),new(61,100),new(0,100),new(0,84),new(43,84),new(43,56),new(0,56)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,15),new(18,15),new(18,40),new(61,40),new(61,100),new(0,100)},new PointF[]{new(18,55),new(18,85),new(43,85),new(43,55)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,15),new(33,100),new(14,100),new(42,16),new(0,16)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,100),new(0,100)},new PointF[]{new(18,15),new(18,42),new(43,42),new(43,15)},new PointF[]{new(18,57),new(18,85),new(43,85),new(43,57)}},
new PointF[][]{new PointF[]{new(0,0),new(61,0),new(61,100),new(0,100),new(0,85),new(43,85),new(43,59),new(0,59)},new PointF[]{new(18,15),new(18,44),new(43,44),new(43,15)}},
 };
 static void Number(Graphics g,string digits,float x,float y,float width,float h,Brush ink){
    var st=g.Save();g.TranslateTransform(x,y);
    float step=Math.Min(width/digits.Length,h*.72f);
    g.ScaleTransform(step/72,h/100);
    foreach(char c in digits){
        using var p=new GraphicsPath(FillMode.Alternate);
        foreach(var loop in type03[c-'0'])p.AddPolygon(loop);
        g.FillPath(ink,p);g.TranslateTransform(72,0);
    }
    g.Restore(st);
 }
 static PointF Rail(int i,int sign)=>new(276+4.38f*i,168+sign*(129-.128f*i*4.38f));
 public static Point EnergyPixel(int i)=>Point.Round(Rail(i,-1));
 static Bitmap Render03(Graphics g,Bitmap bmp,EquipmentStatus gear,WristStatus status,float energy,int warningPulse,
    VrLanguage language,WristMap.Sample map,int shimmer,WristContacts contacts,WristSuitMode outgoing,int reveal,bool extra,float radarAngle){
    using var white=new SolidBrush(Ink);using var cyan=new SolidBrush(CyanInk);
    using var gold=new SolidBrush(Color.FromArgb(255,218,78));
    using var dark=new SolidBrush(Color.FromArgb(235,2,19,26));
    using var line=new Pen(Color.FromArgb(154,89,202,198),1.6f);
    using var pen=new Pen(CyanInk,3);using var glow=new Pen(A(CyanInk,.21f),9);
    var effect=status.Suit==WristSuitMode.None?outgoing:status.Suit;
    int frame=shimmer==0?(status.Suit==WristSuitMode.Armor?SweepFrames:0):status.Suit==WristSuitMode.None?SweepFrames-shimmer+1:shimmer;
    float slide=S((reveal-5)/11f),open=S((reveal+1)/8f);
    var st=g.Save();
    g.SetClip(new RectangleF(162,0,570,336));g.TranslateTransform(-492*(1-slide),0);
    using var body=new GraphicsPath();
    body.AddPolygon(new PointF[]{new(168,47),new(641,102),new(702,117),new(720,134),new(720,202),new(702,219),new(641,234),new(168,289)});
    g.FillPath(dark,body);g.DrawPath(line,body);
    var fx=g.Save();g.SetClip(body,CombineMode.Intersect);g.TranslateTransform(368,168);PaintSweep(g,effect,frame);g.Restore(fx);
    if(gear.HasEnergy){
        bool low=energy<15;
        var color=low?Color.FromArgb(204+17*warningPulse,54+13*warningPulse,52+10*warningPulse):energy<30?Amber:CyanInk;
        using var on=new Pen(color,3.25f);using var off=new Pen(low?Color.FromArgb(68+warningPulse*23,32,36):Track,3.25f);
        foreach(int s in new[]{-1,1}){
            g.DrawLines(line,new PointF[]{new(248,168+s*148),new(642,168+s*98),new(684,168+s*84),new(716,168+s*84)});
            for(int i=0;i<96;i++){var p=Rail(i,s);g.DrawLine(i<energy*.96f?on:off,p.X-1,p.Y-9,p.X+1,p.Y+9);}
            for(int i=0;i<3;i++)g.DrawLine(pen,689+10*i,168+s*93,696+10*i,168+s*101);
        }
    }
    if(gear.HasAmmo){
        bool plus=extra&&gear.Magazine>0;
        Number(g,(gear.Magazine-(plus?1:0)).ToString(),335,111,plus?89:117,66,white);
        if(plus){g.DrawLine(pen,421,118,439,118);g.DrawLine(pen,430,108,430,128);Number(g,"1",439,105,17,26,white);}
        using var slash=new Pen(Ink,6);g.DrawLine(slash,460,177,479,114);
        Number(g,gear.Reserve.ToString(),486,128,106,48,white);
        int count=status.Fire switch{WristFireMode.Single=>1,WristFireMode.Burst=>2,WristFireMode.Auto=>3,_=>0};
        for(int i=0;i<count;i++){
            float y=152+(i-(count-1)*.5f)*13;
            g.FillPolygon(white,new PointF[]{new(601,y),new(610,y-4),new(635,y-4),new(635,y+4),new(610,y+4)});
            g.FillRectangle(white,637,y-4,4,8);
        }
        if(status.Fire==WristFireMode.Alternate)g.DrawPolygon(pen,new PointF[]{new(620,135),new(638,152),new(620,169),new(602,152)});
        g.DrawLine(line,653,127,653,209);
        g.DrawEllipse(pen,672,139,24,27);g.DrawLines(pen,new PointF[]{new(676,139),new(676,132),new(689,132),new(698,139)});g.DrawLine(pen,677,151,691,151);
        Number(g,gear.Belt.ToString(),gear.Belt>9?663:674,175,43,33,white);
    }
    for(int i=0;i<2;i++){
        int x=330+122*i;
        bool active=(int)status.Suit==i+1;
        using var tab=new SolidBrush(active?(i==0?Gold:Ice):Color.FromArgb(220,20,57,65));
        using var ink=new SolidBrush(active?Color.FromArgb(2,24,30):Color.FromArgb(159,207,205));
        PointF[] poly={new(x,191),new(x+105,191),new(x+116,208),new(x+109,226),new(x+11,226),new(x,209)};
        g.FillPolygon(tab,poly);g.DrawPolygon(active?Pens.White:line,poly);
        Numeral(g,i==0?"ARMR":"STLTH",x+58,207,24,ink);
    }
    if(status.Visor)DrawStatus(g,cyan,pen,3,585,195);
    if(status.Nanovision)DrawStatus(g,cyan,pen,4,615,195);
    if(!status.Visor&&!status.Nanovision)for(int i=0;i<3;i++)g.DrawLine(pen,594+i*11,216,602+i*11,195);
    g.Restore(st);
    using var hex=new GraphicsPath();
    hex.AddPolygon(new PointF[]{new(8,168),new(86,32),new(242,32),new(320,168),new(242,304),new(86,304)});
    st=g.Save();g.SetClip(new RectangleF(164-162*open,0,324*open,336));
    g.FillPath(dark,hex);
    var inside=g.Save();g.SetClip(hex,CombineMode.Intersect);
    g.TranslateTransform(164,168);g.ScaleTransform(.96f,.96f);
    g.RotateTransform(radarAngle);
    PaintMap(g,map,effect,frame);contacts?.PaintMapSignals(g);
    g.DrawEllipse(line,-70,-70,140,140);g.DrawEllipse(line,-133,-133,266,266);
    var overlay=g.Save();g.ResetTransform();g.TranslateTransform(368,168);PaintSweep(g,effect,frame);g.Restore(overlay);
    contacts?.Paint(g,false);g.FillPolygon(gold,new PointF[]{new(0,-23),new(15,13),new(0,6),new(-15,13)});
    if(warningPulse!=0){
        g.FillRectangle(dark,-103,-76,206,34);
        using var warn=new SolidBrush(Color.FromArgb(255,149,128));
        Numeral(g,VrText(language,"LOW ENERGY","МАЛО ЭНЕРГИИ"),0,-59,20,warn);
    }
    g.Restore(inside);g.DrawPath(glow,hex);g.DrawPath(pen,hex);
    g.TranslateTransform(164,168);g.ScaleTransform(.95f,.95f);g.TranslateTransform(-164,-168);g.DrawPath(line,hex);
    g.Restore(st);return bmp;
 }
 }
}

