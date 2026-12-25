using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
internal static unsafe partial class Program {
 private sealed partial class VrSettingsMenu {
    bool fitting;
    int suitExample;
    static readonly Rectangle PreviewBox=new(292,151,397,312);
    static readonly Rectangle FitButton=new(803,87,299,50);
    static Rectangle FitTool(int i)=>new(292+i%2*200,474+51*(i/2),196,47);
    static Rectangle FitRow(int i)=>new(699,149+55*i,400,51);
    static Rectangle FitStep(int i,int d)=>new(704+ (d<0?181:338),152+55*i,51,45);
    static readonly string[] FitLabels={"From wrist","Around arm","Size","Orientation","Length tilt","Side tilt","Height","Opacity"};
    static readonly string[] FitRu={"От кисти","Вокруг руки","Размер","Поворот","Вдоль","Поперёк","Высота","Яркость"};
    static string[] FitValues(VrFitProfile p)=>new[]{p.CuffDistance+" mm",Degrees(p.CuffAround),p.WristSize+"%",Degrees(p.CuffTurn),Degrees(p.CuffPitch),Degrees(p.CuffBank),p.CuffLift+" mm",p.WristHudOpacity+"%"};
    static int FitHit(int x,int y){
        if(PreviewBox.Contains(x,y)) return 401;
        for(int i=0;i<8;i++)for(int d=0;d<2;d++)if(FitStep(i,2*d-1).Contains(x,y))return 410+i*2+d;
        for(int i=0;i<4;i++)if(FitTool(i).Contains(x,y))return 430+i;
        return 0;
    }
    Command FitChange(int id,ref VrFitProfile p){
        if(id==432){suitExample=(suitExample+1)%3;++Revision;return Command.None;}
        int d=(id&1)==0?-1:1;
        var updated=id switch{
           410 or 411=>p with{CuffDistance=Math.Clamp(p.CuffDistance+d*5,20,190)},
           412 or 413=>p with{CuffAround=Math.Clamp(p.CuffAround+d*5,-100,100)},
           414 or 415=>p with{WristSize=Math.Clamp(p.WristSize+d*5,50,160)},
           416 or 417=>p with{CuffTurn=Math.Clamp(p.CuffTurn+d*5,-180,180)},
           418 or 419=>p with{CuffPitch=Math.Clamp(p.CuffPitch+d*5,-60,60)},
           420 or 421=>p with{CuffBank=Math.Clamp(p.CuffBank+d*5,-60,60)},
           422 or 423=>p with{CuffLift=Math.Clamp(p.CuffLift+d,0,35)},
           424 or 425=>p with{WristHudOpacity=Math.Clamp(p.WristHudOpacity+d*5,15,100)},
           430=>p with{CuffTurn=p.CuffTurn>0?p.CuffTurn-180:p.CuffTurn+180},
           431=>p with{CuffBank=0,CuffPitch=0,CuffTurn=0},
           433=>p with{CuffDistance=83,CuffAround=0,CuffLift=4,CuffPitch=0,CuffBank=0,CuffTurn=0,WristSize=100,WristHudOpacity=90},
           _=>p
        };
        if(updated==p)return Command.None;
        p=updated;return Command.Save;
    }
    Vector2? origin;
    VrFitProfile beforeDrag,ghost;
    long lastDrag;
    public bool DragFit(Vector2? cursor,bool pressed,bool down,long now,out VrFitProfile commit){
        commit=null;
        if(!fitting){origin=null;ghost=null;return false;}
        var at=cursor*new Vector2(VrMenuSurface.Width,VrMenuSurface.Height);
        if(pressed&&at is Vector2 start&&PreviewBox.Contains((int)start.X,(int)start.Y)){
            origin=start;beforeDrag=currentFit;lastDrag=0;
        }
        if(origin is not Vector2 from||beforeDrag==null)return false;
        if(!down){origin=null;commit=ghost;ghost=null;++Revision;return true;}
        if(at is Vector2 point&&now-lastDrag>=40){
           var delta=point-from;
           var adjusted=beforeDrag with{
               CuffDistance=Math.Clamp(beforeDrag.CuffDistance-(int)MathF.Round(delta.X/1.45f),20,190),
               CuffAround=Math.Clamp(beforeDrag.CuffAround+(int)MathF.Round(delta.Y*.9f),-100,100)};
           if(adjusted!=ghost){ghost=adjusted;++Revision;}
           lastDrag=now;
        }
        return true;
    }
    VrFitProfile currentFit;
    MenuArtwork DrawFit(VrMenuSurface surface,VrFitProfile saved,int hover,bool ru,string status){
       currentFit=saved;
       var p=ghost??saved;
       surface.Text(ru?"Настройка браслета":"Forearm fit",new(300,85,790,54),title:true);
       var values=FitValues(p);
       for(int i=0;i<8;i++){
           var r=FitRow(i);surface.Setting(r);
           surface.Text((ru?FitRu:FitLabels)[i],new(r.X+8,r.Y,173,r.Height));
           surface.Text(values[i],new(r.X+238,r.Y,102,r.Height),center:true);
           for(int d=0;d<2;d++)surface.Button(FitStep(i,d*2-1),d==0?"−":"+",hover==410+2*i+d,center:true);
       }
       string[] tools=ru?new[]{"Поворот 180°","Выровнять",new[]{"Обычный","Броня","Маскировка"}[suitExample],"Сброс HUD"}:
          new[]{"Flip 180°","Level",new[]{"Normal","Armor","Cloak"}[suitExample],"Reset HUD"};
       for(int i=0;i<4;i++)surface.Button(FitTool(i),tools[i],hover==430+i,center:true);
       surface.Button(BackBox,ru?"Назад":"Back",hover==1,center:true);
       surface.Footer(ru?"Перетащите дисплей курком. Сохранение при отпускании.":"Drag with the trigger. Release to save. Fine-tune with + / −.");
       surface.Text(!saved.WristHudEnabled?(ru?"HUD выключен":"Wrist HUD is off"):status,new(435,650,670,42),muted:true);
       var art=surface.Take();
       using var g=Graphics.FromImage(art.Image);
       g.SmoothingMode=SmoothingMode.AntiAlias;g.SetClip(PreviewBox);
       using var bg=new SolidBrush(Color.FromArgb(6,19,27));g.FillRectangle(bg,PreviewBox);
       using var arm=new LinearGradientBrush(new Point(0,213),new Point(0,395),Color.FromArgb(76,106,119),Color.FromArgb(13,28,39));
       PointF[] sleeve={new(286,216),new(606,249),new(627,252),new(627,366),new(286,393)};
       g.FillPolygon(arm,sleeve);
       using var rib=new Pen(Color.FromArgb(105,7,17,24),5);
       for(int i=-6;i<=6;i++)g.DrawLine(rib,288,305+i*13,626,309+i*8);
       g.FillEllipse(arm,618,247,120,120);g.FillRectangle(bg,607,247,10,122);
       using var seam=new Pen(Color.FromArgb(111,192,191),2);g.DrawLine(seam,616,247,616,369);
       using var image=WristHud.Draw(new(true,41,160,2,true,85),new(WristFireMode.Auto,(WristSuitMode)suitExample,false,false),85,extra:true,radarAngle:p.CuffTurn);
       var q=Quaternion.CreateFromAxisAngle(Vector3.UnitX,p.CuffAround*MathF.PI/180)*WristHud.CuffRotation(p);
       var center=new PointF(616-1.45f*p.CuffDistance,308+1.45f*((36+p.CuffLift)*MathF.Sin(p.CuffAround*MathF.PI/180)-p.CuffLift+4));
       PointF Corner(float x,float y){
           var a=Vector3.Transform(new Vector3(x,y,0),q)*(.0145f*p.WristSize);
           return new(center.X+a.X,center.Y-a.Y);
       }
       using var attr=new ImageAttributes();attr.SetColorMatrix(new ColorMatrix{Matrix33=p.WristHudOpacity*.01f});
       if(Vector3.Transform(Vector3.UnitZ,q).Z>.03f)
           g.DrawImage(image,new[]{Corner(-79,36),Corner(79,36),Corner(-79,-36)},new Rectangle(0,0,image.Width,image.Height),GraphicsUnit.Pixel,attr);
       else {using var font=new Font("Segoe UI",17);g.DrawString(ru?"Отвёрнут":"Facing away",font,Brushes.White,304,168);}
       if(hover==401)g.DrawRectangle(seam,293,152,394,309);
       return art;
    }
 }
}
internal static unsafe partial class Program {
 private sealed partial class VrSettingsMenu {
   static void TestFitMenu(string folder){
     var p=new VrFitProfile(IndependentHands:true,ScarabManualReload:true);
     var menu=new VrSettingsMenu();
     Vector2 At(int x,int y)=>new(x/1140f,y/720f);
     void Click(int x,int y,int expected){
        int hit=menu.Hit(At(x,y));if(hit!=expected)throw new Exception($"Fit hit {hit}, expected {expected}");
        menu.Select(hit,ref p);
     }
     Click(130,531,17);
     using(var art=menu.Draw(p,0,VrLanguage.English,""))art.Image.Save(Path.Combine(folder,"experimental.png"),ImageFormat.Png);
     Click(915,110,400);
     using(var art=menu.Draw(p,0,VrLanguage.English,""))art.Image.Save(Path.Combine(folder,"fit.png"),ImageFormat.Png);
     menu.DragFit(At(500,304),true,true,120,out _);
     menu.DragFit(At(471,313),false,true,220,out _);
     menu.DragFit(null,false,false,270,out var adjusted);
     if(adjusted is not {CuffDistance:103,CuffAround:8})throw new Exception("Drag release failed");
     p=adjusted;
     for(int i=0;i<8;i++)Click(1060,177+55*i,411+2*i);
     Click(344,545,432);
     using(var art=menu.Draw(p,0,VrLanguage.English,"Saved."))art.Image.Save(Path.Combine(folder,"adjusted.png"),ImageFormat.Png);
     var save=Path.Combine(folder,"cuff.json");p.Save(save);
     if(VrFitProfile.Load(save)!=p)throw new Exception("Cuff settings save failed");
     Click(537,545,433);
     if(p!=new VrFitProfile(IndependentHands:true,ScarabManualReload:true))throw new Exception("Reset changed unrelated settings");
     Click(308,673,1);if(menu.fitting||menu.section!=Section.Experimental)throw new Exception("Fit back failed");
     Console.WriteLine("Forearm fit drag, buttons, preview, persistence, reset and navigation passed.");
   }
 }
}

